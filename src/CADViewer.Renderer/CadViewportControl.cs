using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Rendering;
using CADViewer.Kernel;
using Silk.NET.OpenGL;

namespace CADViewer.Renderer;

public sealed class CadViewportControl : OpenGlControlBase, ICustomHitTest
{
    public bool HitTest(Point point) =>
        point.X >= 0 && point.Y >= 0 && point.X <= Bounds.Width && point.Y <= Bounds.Height;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
    }

    private GL? _gl;
    private uint _faceProgram;
    private uint _lineProgram;
    private uint _pickProgram;
    private uint _pointProgram;
    private uint _pointPickProgram;
    private float _maxLineWidth = 1.0f;

    // Face GPU buffers
    private uint _faceVao, _facePosVbo, _faceNormVbo, _faceEbo;
    private FaceRange[] _faceRanges = [];
    private int _faceIndexCount;

    // Edge GPU buffers
    private uint _edgeVao, _edgeVbo;
    private EdgeRange[] _edgeRanges = [];

    // Vertex GPU buffers
    private uint _vertexVao, _vertexVbo;
    private int[] _vertexIds = [];
    private int[] _vertexNodeIds = [];

    // Ghost translucent preview GPU buffers
    private uint _ghostVao, _ghostPosVbo, _ghostNormVbo, _ghostEbo;
    private int _ghostIndexCount;
    private Vector4 _ghostColor = new(0.22f, 0.74f, 0.97f, 0.50f);
    private (float[] Positions, float[] Normals, uint[] Indices)? _pendingGhostMesh;
    private bool _hasPendingGhostUpload;
    private bool _clearGhostMesh;

    // Grid, measurement, and 3D gizmo dynamic buffers
    private uint _gridVao, _gridVbo;
    private int _gridVertexCount;
    private uint _measureVao, _measureVbo;
    private uint _gizmoVao, _gizmoVbo;

    // Offscreen picking FBO
    private uint _pickFbo, _pickColorTex, _pickDepthRbo;
    private int _pickFboW, _pickFboH;

    // Pending upload / pick state
    private FaceMeshData? _pendingFaces;
    private EdgeLinesData? _pendingEdges;
    private VertexPointsData? _pendingVertices;
    private SceneRaycaster? _raycaster;
    private bool _hasPendingUpload;
    private Point? _pendingPickDip;

    // Orbit / Pan interaction state
    private bool _isDragging;
    private bool _isPanning;
    private Point _pressPos;
    private Point _lastPos;

    // 3D Gizmo drag state
    private enum GizmoAxis { None, X, Y, Z, All }
    private sealed record GizmoHandleScreen(GizmoAxis Axis, Point StartDip, Point EndDip, Vector3 WorldDir, float WorldLength);
    private readonly List<GizmoHandleScreen> _gizmoHandles = [];
    private Point? _gizmoOriginDip;

    private bool _isGizmoDragging;
    private GizmoAxis _dragGizmoAxis = GizmoAxis.None;
    private Point _gizmoDragStartDip;
    private Vector3 _gizmoDragAxisDir;
    private Vector2 _gizmoDragScreenDir;
    private float _gizmoWorldPerDip = 1f;
    private Vector3 _gizmoCurrentDeltaTrans;
    private Vector3 _gizmoCurrentScale = Vector3.One;
    private string? _gizmoCurrentSnapNote;

    public OrbitCamera Camera { get; } = new();
    public SnapEngine SnapEngine { get; } = new();
    public ShadingMode ShadingMode { get; set; } = ShadingMode.Shaded;
    public SelectionFilter SelectionFilter { get; set; } = SelectionFilter.Free;
    public bool ShowGrid { get; set; } = true;
    public bool ShowEdges { get; set; } = true;

    public HashSet<int> HiddenFaceIds { get; } = [];
    public HashSet<int> HiddenNodeIds { get; } = [];
    public HashSet<int> HighlightedFaceIds { get; } = [];
    public Dictionary<int, Matrix4x4> NodePreviewTransforms { get; } = [];

    public EntityRef SelectedEntity { get; set; }
    public EntityRef SecondarySelectedEntity { get; set; }
    public List<MeasurementOverlayLine> MeasurementLines { get; } = [];

    // 3D Gizmo & OSNAP Properties
    public GizmoMode ActiveGizmoMode { get; set; } = GizmoMode.None;
    public int GizmoNodeId { get; set; }
    public Vector3 GizmoPivotWorld { get; set; }
    public Vector3 GizmoBaseSize { get; set; } = new(100f, 60f, 30f);
    public bool LockUniformScale { get; set; }

    public bool OsnapEnabled { get; set; } = true;
    public SnapMask ActiveSnapMask { get; set; } = SnapMask.All;
    public bool StepSnapEnabled { get; set; }
    public float StepSnapMm { get; set; } = 5f;
    public bool IsPlacementPickMode { get; set; }

    // Live overlay state rendered by MainWindow's OverlayCanvas
    public SnapHit? ActiveHoveredSnap { get; private set; }
    public AxisSnapGuide? ActiveSnapGuide { get; private set; }
    public string? ActiveHudLabel { get; private set; }
    public Point? ActiveHudScreenPos { get; private set; }
    public bool IsGizmoTranslateDragging => _isGizmoDragging && ActiveGizmoMode == GizmoMode.Translate;

    public event Action<EntityRef>? EntityPicked;
    public event Action? ViewportUpdated;
    public event Action<GizmoDragResult>? GizmoDragCommitted;
    public event Action<SnapPointData, string>? PlacementSnapHovered;
    public event Action<Vector3, int>? PlacementSurfaceHovered;
    public event Action<SnapPointData?, Vector3?, int>? PlacementPointLocked;

    public CadViewportControl()
    {
        Focusable = true;
    }

    public void SetModelData(
        FaceMeshData faces,
        EdgeLinesData edges,
        VertexPointsData vertices,
        Vector3 bboxMin,
        Vector3 bboxMax,
        bool resetCamera = true,
        SnapPointData[]? snapPoints = null)
    {
        _pendingFaces = faces;
        _pendingEdges = edges;
        _pendingVertices = vertices;
        _raycaster = faces.Indices.Length > 0 ? new SceneRaycaster(faces, bboxMin, bboxMax) : null;
        SnapEngine.SetSnapPoints(snapPoints);
        NodePreviewTransforms.Clear();
        _hasPendingUpload = true;

        bool hasValidBounds = Vector3.DistanceSquared(bboxMin, bboxMax) > 1e-6f;

        if (resetCamera)
        {
            HiddenFaceIds.Clear();
            HiddenNodeIds.Clear();
            HighlightedFaceIds.Clear();
            SelectedEntity = default;
            SecondarySelectedEntity = default;
            MeasurementLines.Clear();
            Camera.SetStandardView("Iso");
            if (hasValidBounds)
            {
                Camera.FitToBounds(bboxMin, bboxMax);
            }
            else
            {
                Camera.FitToBounds(new Vector3(-60f, -60f, -10f), new Vector3(60f, 60f, 60f));
            }
        }
        else if (hasValidBounds)
        {
            Camera.UpdateBounds(bboxMin, bboxMax);
        }

        RequestNextFrameRendering();
        ViewportUpdated?.Invoke();
    }

    public void ClearModelData(bool resetCamera = true)
    {
        SetModelData(
            new FaceMeshData([], [], [], []),
            new EdgeLinesData([], []),
            new VertexPointsData([], [], []),
            Vector3.Zero,
            Vector3.Zero,
            resetCamera,
            []);
    }

    public void SetGhostPreview(GhostPreviewSpec? spec)
    {
        if (spec == null)
        {
            _pendingGhostMesh = null;
            _hasPendingGhostUpload = false;
            _clearGhostMesh = true;
        }
        else
        {
            _ghostColor = spec.ColorRgba;
            _pendingGhostMesh = GhostMeshBuilder.Build(spec);
            _hasPendingGhostUpload = true;
            _clearGhostMesh = false;
        }
        RequestNextFrameRendering();
    }

    public void ClearLiveOverlayState()
    {
        ActiveHoveredSnap = null;
        ActiveSnapGuide = null;
        ActiveHudLabel = null;
        ActiveHudScreenPos = null;
        ViewportUpdated?.Invoke();
    }

    public void RefreshView()
    {
        RequestNextFrameRendering();
        ViewportUpdated?.Invoke();
    }

    public void SetStandardView(string viewName)
    {
        Camera.SetStandardView(viewName);
        RequestNextFrameRendering();
        ViewportUpdated?.Invoke();
    }

    public Point? ProjectToScreen(Vector3 worldPos)
    {
        var res = ProjectToScreenWithDepth(worldPos);
        return res?.Screen;
    }

    public (Point Screen, float Depth)? ProjectToScreenWithDepth(Vector3 worldPos)
    {
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w <= 1 || h <= 1) return null;

        var view = Camera.GetViewMatrix();
        var proj = Camera.GetProjectionMatrix((float)(w / h));
        var viewPos = Vector3.Transform(worldPos, view);
        var clip = Vector4.Transform(new Vector4(worldPos, 1f), view * proj);
        if (clip.W <= 1e-5f) return null;

        float ndcX = clip.X / clip.W;
        float ndcY = clip.Y / clip.W;
        if (ndcX < -1.25f || ndcX > 1.25f || ndcY < -1.25f || ndcY > 1.25f) return null;

        double sx = (ndcX * 0.5 + 0.5) * w;
        double sy = (1.0 - (ndcY * 0.5 + 0.5)) * h;
        return (new Point(sx, sy), -viewPos.Z);
    }

    protected override void OnOpenGlInit(GlInterface glInterface)
    {
        base.OnOpenGlInit(glInterface);
        _gl = GL.GetApi(glInterface.GetProcAddress);

        Span<float> lineRange = stackalloc float[2];
        _gl.GetFloat(GetPName.AliasedLineWidthRange, lineRange);
        _maxLineWidth = lineRange[1] >= 1.0f ? lineRange[1] : 1.0f;

        _faceProgram = CreateProgram(FaceVertexShader, FaceFragmentShader);
        _lineProgram = CreateProgram(LineVertexShader, LineFragmentShader);
        _pickProgram = CreateProgram(PickVertexShader, PickFragmentShader);
        _pointProgram = CreateProgram(PointVertexShader, PointFragmentShader);
        _pointPickProgram = CreateProgram(PointVertexShader, PointPickFragmentShader);

        if (GlVersion.Type == GlProfileType.OpenGL)
        {
            _gl.Enable(EnableCap.ProgramPointSize);
        }

        _faceVao = _gl.GenVertexArray();
        _facePosVbo = _gl.GenBuffer();
        _faceNormVbo = _gl.GenBuffer();
        _faceEbo = _gl.GenBuffer();

        _edgeVao = _gl.GenVertexArray();
        _edgeVbo = _gl.GenBuffer();

        _vertexVao = _gl.GenVertexArray();
        _vertexVbo = _gl.GenBuffer();

        _ghostVao = _gl.GenVertexArray();
        _ghostPosVbo = _gl.GenBuffer();
        _ghostNormVbo = _gl.GenBuffer();
        _ghostEbo = _gl.GenBuffer();

        _gridVao = _gl.GenVertexArray();
        _gridVbo = _gl.GenBuffer();
        BuildGridGeometry(200f, 10f);

        _measureVao = _gl.GenVertexArray();
        _measureVbo = _gl.GenBuffer();

        _gizmoVao = _gl.GenVertexArray();
        _gizmoVbo = _gl.GenBuffer();

        if (_hasPendingUpload || _hasPendingGhostUpload)
        {
            RequestNextFrameRendering();
        }
    }

    protected override void OnOpenGlDeinit(GlInterface glInterface)
    {
        if (_gl != null)
        {
            if (_pickFbo != 0) _gl.DeleteFramebuffer(_pickFbo);
            if (_pickColorTex != 0) _gl.DeleteTexture(_pickColorTex);
            if (_pickDepthRbo != 0) _gl.DeleteRenderbuffer(_pickDepthRbo);
            _gl.DeleteProgram(_faceProgram);
            _gl.DeleteProgram(_lineProgram);
            _gl.DeleteProgram(_pickProgram);
            _gl.DeleteProgram(_pointProgram);
            _gl.DeleteProgram(_pointPickProgram);
            _gl.DeleteVertexArray(_faceVao);
            _gl.DeleteBuffer(_facePosVbo);
            _gl.DeleteBuffer(_faceNormVbo);
            _gl.DeleteBuffer(_faceEbo);
            _gl.DeleteVertexArray(_edgeVao);
            _gl.DeleteBuffer(_edgeVbo);
            _gl.DeleteVertexArray(_vertexVao);
            _gl.DeleteBuffer(_vertexVbo);
            _gl.DeleteVertexArray(_ghostVao);
            _gl.DeleteBuffer(_ghostPosVbo);
            _gl.DeleteBuffer(_ghostNormVbo);
            _gl.DeleteBuffer(_ghostEbo);
            _gl.DeleteVertexArray(_gridVao);
            _gl.DeleteBuffer(_gridVbo);
            _gl.DeleteVertexArray(_measureVao);
            _gl.DeleteBuffer(_measureVbo);
            _gl.DeleteVertexArray(_gizmoVao);
            _gl.DeleteBuffer(_gizmoVbo);
            _gl.Dispose();
            _gl = null;
        }
        base.OnOpenGlDeinit(glInterface);
    }

    protected override unsafe void OnOpenGlRender(GlInterface glInterface, int fb)
    {
        if (_gl == null) return;

        if (_hasPendingUpload)
        {
            UploadPendingBuffers();
            _hasPendingUpload = false;
        }

        if (_clearGhostMesh)
        {
            _ghostIndexCount = 0;
            _clearGhostMesh = false;
        }
        else if (_hasPendingGhostUpload)
        {
            UploadPendingGhostMesh();
            _hasPendingGhostUpload = false;
        }

        double scaling = VisualRoot?.RenderScaling ?? 1.0;
        int pixelW = Math.Max(1, (int)(Bounds.Width * scaling));
        int pixelH = Math.Max(1, (int)(Bounds.Height * scaling));
        float aspect = (float)pixelW / pixelH;

        var view = Camera.GetViewMatrix();
        var proj = Camera.GetProjectionMatrix(aspect);
        var vp = view * proj;

        // 1. Handle pending GPU Color-ID pick before main pass
        if (_pendingPickDip.HasValue)
        {
            var pt = _pendingPickDip.Value;
            _pendingPickDip = null;
            var picked = PerformGpuPick(pt, pixelW, pixelH, scaling, vp);
            EntityPicked?.Invoke(picked);
        }

        // 2. Main scene pass into Avalonia framebuffer
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)fb);
        _gl.Viewport(0, 0, (uint)pixelW, (uint)pixelH);
        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthFunc(DepthFunction.Less);

        _gl.ClearColor(0.105f, 0.120f, 0.145f, 1.0f);
        _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

        if (ShowGrid && _gridVertexCount > 0)
        {
            DrawGrid(vp);
        }

        if (_faceRanges.Length > 0 && ShadingMode != ShadingMode.Wireframe)
        {
            DrawFaces(vp, Camera.EyePosition);
        }

        if (_edgeRanges.Length > 0 && (ShowEdges || ShadingMode == ShadingMode.Wireframe))
        {
            DrawEdges(vp);
        }
        else if (_faceRanges.Length > 0 && ShadingMode == ShadingMode.Wireframe)
        {
            DrawFaceWireframe(vp);
        }

        if (_vertexIds.Length > 0)
        {
            DrawVertices(vp, scaling);
        }

        if (_ghostIndexCount > 0)
        {
            DrawGhostPreview(vp, Camera.EyePosition);
        }

        if (MeasurementLines.Count > 0)
        {
            DrawMeasurementLines(vp);
        }

        if (!IsPlacementPickMode && ActiveGizmoMode != GizmoMode.None && GizmoNodeId > 0)
        {
            DrawTransformGizmo(vp, scaling);
        }
        else
        {
            _gizmoHandles.Clear();
            _gizmoOriginDip = null;
        }

        _gl.UseProgram(0);
        _gl.BindVertexArray(0);
        _gl.Disable(EnableCap.DepthTest);
    }

    private Matrix4x4 GetNodeModelMatrix(int nodeId)
    {
        if (nodeId > 0 && NodePreviewTransforms.TryGetValue(nodeId, out var mat))
        {
            return mat;
        }
        return Matrix4x4.Identity;
    }

    private unsafe void UploadPendingBuffers()
    {
        if (_gl == null || _pendingFaces == null || _pendingEdges == null) return;

        _gl.BindVertexArray(_faceVao);

        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _facePosVbo);
        if (_pendingFaces.Positions.Length > 0)
        {
            fixed (float* p = _pendingFaces.Positions)
            {
                _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_pendingFaces.Positions.Length * sizeof(float)), p, BufferUsageARB.StaticDraw);
            }
        }
        else
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, 0, (void*)null, BufferUsageARB.StaticDraw);
        }
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), (void*)0);
        _gl.EnableVertexAttribArray(0);

        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _faceNormVbo);
        if (_pendingFaces.Normals.Length > 0)
        {
            fixed (float* n = _pendingFaces.Normals)
            {
                _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_pendingFaces.Normals.Length * sizeof(float)), n, BufferUsageARB.StaticDraw);
            }
        }
        else
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, 0, (void*)null, BufferUsageARB.StaticDraw);
        }
        _gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), (void*)0);
        _gl.EnableVertexAttribArray(1);

        _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, _faceEbo);
        if (_pendingFaces.Indices.Length > 0)
        {
            fixed (uint* idx = _pendingFaces.Indices)
            {
                _gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(_pendingFaces.Indices.Length * sizeof(uint)), idx, BufferUsageARB.StaticDraw);
            }
        }
        else
        {
            _gl.BufferData(BufferTargetARB.ElementArrayBuffer, 0, (void*)null, BufferUsageARB.StaticDraw);
        }

        _faceRanges = _pendingFaces.FaceRanges;
        _faceIndexCount = _pendingFaces.Indices.Length;

        _gl.BindVertexArray(_edgeVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _edgeVbo);
        if (_pendingEdges.Positions.Length > 0)
        {
            fixed (float* ep = _pendingEdges.Positions)
            {
                _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_pendingEdges.Positions.Length * sizeof(float)), ep, BufferUsageARB.StaticDraw);
            }
        }
        else
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, 0, (void*)null, BufferUsageARB.StaticDraw);
        }
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), (void*)0);
        _gl.EnableVertexAttribArray(0);
        _edgeRanges = _pendingEdges.EdgeRanges;

        if (_pendingVertices != null && _pendingVertices.Positions.Length > 0)
        {
            _gl.BindVertexArray(_vertexVao);
            _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vertexVbo);
            fixed (float* vpPtr = _pendingVertices.Positions)
            {
                _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_pendingVertices.Positions.Length * sizeof(float)), vpPtr, BufferUsageARB.StaticDraw);
            }
            _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), (void*)0);
            _gl.EnableVertexAttribArray(0);
            _vertexIds = _pendingVertices.VertexIds;
            _vertexNodeIds = _pendingVertices.NodeIds;
        }
        else
        {
            _vertexIds = [];
            _vertexNodeIds = [];
        }

        _gl.BindVertexArray(0);
    }

    private unsafe void UploadPendingGhostMesh()
    {
        if (_gl == null || !_pendingGhostMesh.HasValue) return;
        var (positions, normals, indices) = _pendingGhostMesh.Value;
        _ghostIndexCount = indices.Length;
        if (_ghostIndexCount == 0) return;

        _gl.BindVertexArray(_ghostVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _ghostPosVbo);
        fixed (float* p = positions)
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(positions.Length * sizeof(float)), p, BufferUsageARB.DynamicDraw);
        }
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), (void*)0);
        _gl.EnableVertexAttribArray(0);

        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _ghostNormVbo);
        fixed (float* n = normals)
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(normals.Length * sizeof(float)), n, BufferUsageARB.DynamicDraw);
        }
        _gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), (void*)0);
        _gl.EnableVertexAttribArray(1);

        _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, _ghostEbo);
        fixed (uint* idx = indices)
        {
            _gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(indices.Length * sizeof(uint)), idx, BufferUsageARB.DynamicDraw);
        }
        _gl.BindVertexArray(0);
    }

    private unsafe void BuildGridGeometry(float halfSize, float step)
    {
        if (_gl == null) return;
        var verts = new List<float>();
        for (float v = -halfSize; v <= halfSize + 0.001f; v += step)
        {
            verts.AddRange([-halfSize, v, -0.02f, halfSize, v, -0.02f]);
            verts.AddRange([v, -halfSize, -0.02f, v, halfSize, -0.02f]);
        }
        _gridVertexCount = verts.Count / 3;
        var arr = verts.ToArray();

        _gl.BindVertexArray(_gridVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _gridVbo);
        fixed (float* p = arr)
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(arr.Length * sizeof(float)), p, BufferUsageARB.StaticDraw);
        }
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), (void*)0);
        _gl.EnableVertexAttribArray(0);
        _gl.BindVertexArray(0);
    }

    private void DrawGrid(Matrix4x4 vp)
    {
        if (_gl == null) return;
        _gl.UseProgram(_lineProgram);
        SetMatrix(_lineProgram, "uViewProj", vp);
        SetMatrix(_lineProgram, "uModel", Matrix4x4.Identity);
        SetVec4(_lineProgram, "uColor", new Vector4(0.20f, 0.23f, 0.28f, 1.0f));
        _gl.BindVertexArray(_gridVao);
        SetLineWidth(1.0f);
        _gl.DrawArrays(PrimitiveType.Lines, 0, (uint)_gridVertexCount);
        _gl.BindVertexArray(0);
    }

    private unsafe void DrawFaces(Matrix4x4 vp, Vector3 eye)
    {
        if (_gl == null) return;
        _gl.Enable(EnableCap.PolygonOffsetFill);
        _gl.PolygonOffset(1.0f, 1.0f);

        _gl.UseProgram(_faceProgram);
        SetMatrix(_faceProgram, "uViewProj", vp);
        SetVec3(_faceProgram, "uCameraPos", eye);

        _gl.BindVertexArray(_faceVao);
        int lastNodeId = int.MinValue;

        for (int i = 0; i < _faceRanges.Length; i++)
        {
            var fr = _faceRanges[i];
            if (HiddenFaceIds.Contains(fr.FaceId) || (fr.NodeId > 0 && HiddenNodeIds.Contains(fr.NodeId))) continue;

            if (fr.NodeId != lastNodeId)
            {
                var model = GetNodeModelMatrix(fr.NodeId);
                SetMatrix(_faceProgram, "uModel", model);
                SetNormalMatrix(_faceProgram, "uNormalMat", model);
                lastNodeId = fr.NodeId;
            }

            Vector4 baseColor = ShadingMode == ShadingMode.ColorByFaceType
                ? SurfaceTypePalette.GetColor(fr.SurfaceType)
                : new Vector4(fr.ColorRgba[0], fr.ColorRgba[1], fr.ColorRgba[2], fr.ColorRgba[3]);

            bool isPrimary = SelectedEntity.Kind == EntityKind.Face && SelectedEntity.Id == fr.FaceId;
            bool isSecondary = SecondarySelectedEntity.Kind == EntityKind.Face && SecondarySelectedEntity.Id == fr.FaceId;
            bool isPartHighlight = HighlightedFaceIds.Contains(fr.FaceId) || (GizmoNodeId > 0 && fr.NodeId == GizmoNodeId);

            if (isPrimary)
                baseColor = new Vector4(0.18f, 0.78f, 0.98f, 1.0f);
            else if (isSecondary)
                baseColor = new Vector4(0.98f, 0.62f, 0.16f, 1.0f);
            else if (isPartHighlight)
                baseColor = Vector4.Lerp(baseColor, new Vector4(0.35f, 0.80f, 1.0f, 1.0f), 0.25f);

            SetVec4(_faceProgram, "uColor", baseColor);
            _gl.DrawElements(
                PrimitiveType.Triangles,
                fr.IndexCount,
                DrawElementsType.UnsignedInt,
                (void*)(fr.IndexOffset * sizeof(uint)));
        }

        _gl.BindVertexArray(0);
        _gl.Disable(EnableCap.PolygonOffsetFill);
    }

    private unsafe void DrawGhostPreview(Matrix4x4 vp, Vector3 eye)
    {
        if (_gl == null || _ghostIndexCount <= 0) return;
        _gl.Enable(EnableCap.Blend);
        _gl.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        _gl.DepthMask(false);

        _gl.UseProgram(_faceProgram);
        SetMatrix(_faceProgram, "uViewProj", vp);
        SetMatrix(_faceProgram, "uModel", Matrix4x4.Identity);
        SetNormalMatrix(_faceProgram, "uNormalMat", Matrix4x4.Identity);
        SetVec3(_faceProgram, "uCameraPos", eye);
        SetVec4(_faceProgram, "uColor", _ghostColor);

        _gl.BindVertexArray(_ghostVao);
        _gl.DrawElements(PrimitiveType.Triangles, (uint)_ghostIndexCount, DrawElementsType.UnsignedInt, (void*)0);
        _gl.BindVertexArray(0);

        _gl.DepthMask(true);
        _gl.Disable(EnableCap.Blend);
    }

    private unsafe void DrawFaceWireframe(Matrix4x4 vp)
    {
        if (_gl == null || GlVersion.Type == GlProfileType.OpenGLES) return;
        _gl.UseProgram(_lineProgram);
        SetMatrix(_lineProgram, "uViewProj", vp);
        SetVec4(_lineProgram, "uColor", new Vector4(0.72f, 0.80f, 0.88f, 1.0f));
        SetLineWidth(1.0f);

        _gl.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Line);
        _gl.BindVertexArray(_faceVao);
        int lastNodeId = int.MinValue;
        for (int i = 0; i < _faceRanges.Length; i++)
        {
            var fr = _faceRanges[i];
            if (HiddenFaceIds.Contains(fr.FaceId) || (fr.NodeId > 0 && HiddenNodeIds.Contains(fr.NodeId))) continue;
            if (fr.NodeId != lastNodeId)
            {
                SetMatrix(_lineProgram, "uModel", GetNodeModelMatrix(fr.NodeId));
                lastNodeId = fr.NodeId;
            }
            _gl.DrawElements(
                PrimitiveType.Triangles,
                fr.IndexCount,
                DrawElementsType.UnsignedInt,
                (void*)(fr.IndexOffset * sizeof(uint)));
        }
        _gl.BindVertexArray(0);
        _gl.PolygonMode(TriangleFace.FrontAndBack, PolygonMode.Fill);
    }

    private void DrawEdges(Matrix4x4 vp)
    {
        if (_gl == null) return;
        _gl.UseProgram(_lineProgram);
        SetMatrix(_lineProgram, "uViewProj", vp);
        _gl.BindVertexArray(_edgeVao);

        int lastNodeId = int.MinValue;
        for (int i = 0; i < _edgeRanges.Length; i++)
        {
            var er = _edgeRanges[i];
            if (er.NodeId > 0 && HiddenNodeIds.Contains(er.NodeId)) continue;

            if (er.NodeId != lastNodeId)
            {
                SetMatrix(_lineProgram, "uModel", GetNodeModelMatrix(er.NodeId));
                lastNodeId = er.NodeId;
            }

            bool isPrimary = SelectedEntity.Kind == EntityKind.Edge && SelectedEntity.Id == er.EdgeId;
            bool isSecondary = SecondarySelectedEntity.Kind == EntityKind.Edge && SecondarySelectedEntity.Id == er.EdgeId;

            if (isPrimary)
            {
                SetVec4(_lineProgram, "uColor", new Vector4(0.18f, 0.85f, 1.0f, 1.0f));
                SetLineWidth(2.5f);
            }
            else if (isSecondary)
            {
                SetVec4(_lineProgram, "uColor", new Vector4(1.0f, 0.65f, 0.18f, 1.0f));
                SetLineWidth(2.5f);
            }
            else
            {
                SetVec4(_lineProgram, "uColor", ShadingMode == ShadingMode.Wireframe
                    ? new Vector4(0.75f, 0.82f, 0.90f, 1.0f)
                    : new Vector4(0.08f, 0.10f, 0.13f, 1.0f));
                SetLineWidth(1.2f);
            }

            _gl.DrawArrays(PrimitiveType.LineStrip, (int)er.VertexOffset, er.VertexCount);
        }

        _gl.BindVertexArray(0);
    }

    private void DrawVertices(Matrix4x4 vp, double scaling)
    {
        if (_gl == null || _vertexIds.Length == 0) return;

        bool showAll = SelectionFilter is SelectionFilter.Vertex or SelectionFilter.Free;
        bool hasSelectedVertex = SelectedEntity.Kind == EntityKind.Vertex || SecondarySelectedEntity.Kind == EntityKind.Vertex;
        if (!showAll && !hasSelectedVertex) return;

        _gl.UseProgram(_pointProgram);
        SetMatrix(_pointProgram, "uViewProj", vp);
        _gl.BindVertexArray(_vertexVao);

        if (showAll)
        {
            _gl.DepthFunc(DepthFunction.Lequal);
            float baseSize = SelectionFilter == SelectionFilter.Vertex ? 7.5f : 5.5f;
            var baseColor = SelectionFilter == SelectionFilter.Vertex
                ? new Vector4(0.98f, 0.80f, 0.25f, 1.0f)
                : new Vector4(0.82f, 0.88f, 0.96f, 1.0f);
            SetFloat(_pointProgram, "uPointSize", baseSize * (float)scaling);
            SetVec4(_pointProgram, "uColor", baseColor);

            if (NodePreviewTransforms.Count == 0 && HiddenNodeIds.Count == 0)
            {
                SetMatrix(_pointProgram, "uModel", Matrix4x4.Identity);
                _gl.DrawArrays(PrimitiveType.Points, 0, (uint)_vertexIds.Length);
            }
            else
            {
                int lastNid = int.MinValue;
                for (int i = 0; i < _vertexIds.Length; i++)
                {
                    int nid = i < _vertexNodeIds.Length ? _vertexNodeIds[i] : 0;
                    if (nid > 0 && HiddenNodeIds.Contains(nid)) continue;
                    if (nid != lastNid)
                    {
                        SetMatrix(_pointProgram, "uModel", GetNodeModelMatrix(nid));
                        lastNid = nid;
                    }
                    _gl.DrawArrays(PrimitiveType.Points, i, 1);
                }
            }
            _gl.DepthFunc(DepthFunction.Less);
        }

        if (hasSelectedVertex)
        {
            _gl.Disable(EnableCap.DepthTest);
            SetFloat(_pointProgram, "uPointSize", 11.0f * (float)scaling);
            for (int i = 0; i < _vertexIds.Length; i++)
            {
                int vid = _vertexIds[i];
                int nid = i < _vertexNodeIds.Length ? _vertexNodeIds[i] : 0;
                if (SelectedEntity.Kind == EntityKind.Vertex && SelectedEntity.Id == vid)
                {
                    SetMatrix(_pointProgram, "uModel", GetNodeModelMatrix(nid));
                    SetVec4(_pointProgram, "uColor", new Vector4(0.18f, 0.88f, 1.0f, 1.0f));
                    _gl.DrawArrays(PrimitiveType.Points, i, 1);
                }
                else if (SecondarySelectedEntity.Kind == EntityKind.Vertex && SecondarySelectedEntity.Id == vid)
                {
                    SetMatrix(_pointProgram, "uModel", GetNodeModelMatrix(nid));
                    SetVec4(_pointProgram, "uColor", new Vector4(1.0f, 0.65f, 0.18f, 1.0f));
                    _gl.DrawArrays(PrimitiveType.Points, i, 1);
                }
            }
            _gl.Enable(EnableCap.DepthTest);
        }

        _gl.BindVertexArray(0);
    }

    private unsafe void DrawMeasurementLines(Matrix4x4 vp)
    {
        if (_gl == null) return;
        var pts = new float[MeasurementLines.Count * 6];
        for (int i = 0; i < MeasurementLines.Count; i++)
        {
            var m = MeasurementLines[i];
            pts[i * 6 + 0] = m.PointA.X; pts[i * 6 + 1] = m.PointA.Y; pts[i * 6 + 2] = m.PointA.Z;
            pts[i * 6 + 3] = m.PointB.X; pts[i * 6 + 4] = m.PointB.Y; pts[i * 6 + 5] = m.PointB.Z;
        }

        _gl.Disable(EnableCap.DepthTest);
        _gl.UseProgram(_lineProgram);
        SetMatrix(_lineProgram, "uViewProj", vp);
        SetMatrix(_lineProgram, "uModel", Matrix4x4.Identity);
        SetVec4(_lineProgram, "uColor", new Vector4(0.22f, 0.92f, 0.68f, 1.0f));

        _gl.BindVertexArray(_measureVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _measureVbo);
        fixed (float* p = pts)
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(pts.Length * sizeof(float)), p, BufferUsageARB.DynamicDraw);
        }
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), (void*)0);
        _gl.EnableVertexAttribArray(0);
        SetLineWidth(2.0f);
        _gl.DrawArrays(PrimitiveType.Lines, 0, (uint)(MeasurementLines.Count * 2));
        _gl.BindVertexArray(0);
        _gl.Enable(EnableCap.DepthTest);
    }

    private unsafe void DrawTransformGizmo(Matrix4x4 vp, double scaling)
    {
        if (_gl == null) return;

        // Apply active preview translation so gizmo follows dragged node in real time
        Vector3 origin = GizmoPivotWorld;
        if (_isGizmoDragging && ActiveGizmoMode == GizmoMode.Translate)
        {
            origin += _gizmoCurrentDeltaTrans;
        }

        var originScreen = ProjectToScreen(origin);
        _gizmoOriginDip = originScreen;
        _gizmoHandles.Clear();
        if (!originScreen.HasValue) return;

        float distToOrigin = Vector3.Distance(Camera.EyePosition, origin);
        float axisLen = MathF.Max(distToOrigin * 0.16f, Camera.SceneRadius * 0.12f);

        (GizmoAxis Axis, Vector3 Dir, Vector4 Color)[] axes =
        [
            (GizmoAxis.X, Vector3.UnitX, new Vector4(0.94f, 0.27f, 0.27f, 1f)),
            (GizmoAxis.Y, Vector3.UnitY, new Vector4(0.13f, 0.77f, 0.37f, 1f)),
            (GizmoAxis.Z, Vector3.UnitZ, new Vector4(0.23f, 0.51f, 0.96f, 1f))
        ];

        _gl.Disable(EnableCap.DepthTest);
        _gl.BindVertexArray(_gizmoVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _gizmoVbo);

        // Draw shafts
        _gl.UseProgram(_lineProgram);
        SetMatrix(_lineProgram, "uViewProj", vp);
        SetMatrix(_lineProgram, "uModel", Matrix4x4.Identity);
        SetLineWidth(3.0f);

        foreach (var ax in axes)
        {
            Vector3 endW = origin + ax.Dir * axisLen;
            var endDip = ProjectToScreen(endW);
            if (endDip.HasValue)
            {
                _gizmoHandles.Add(new GizmoHandleScreen(ax.Axis, originScreen.Value, endDip.Value, ax.Dir, axisLen));
            }

            float[] line = [origin.X, origin.Y, origin.Z, endW.X, endW.Y, endW.Z];
            fixed (float* lp = line)
            {
                _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(line.Length * sizeof(float)), lp, BufferUsageARB.DynamicDraw);
            }
            _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), (void*)0);
            _gl.EnableVertexAttribArray(0);

            bool active = _isGizmoDragging && _dragGizmoAxis == ax.Axis;
            SetVec4(_lineProgram, "uColor", active ? Vector4.One : ax.Color);
            _gl.DrawArrays(PrimitiveType.Lines, 0, 2);
        }

        // Draw crisp tip handles + center pivot handle via point shader
        _gl.UseProgram(_pointProgram);
        SetMatrix(_pointProgram, "uViewProj", vp);
        SetMatrix(_pointProgram, "uModel", Matrix4x4.Identity);

        float tipSize = (ActiveGizmoMode == GizmoMode.Scale ? 13.0f : 11.5f) * (float)scaling;
        SetFloat(_pointProgram, "uPointSize", tipSize);
        foreach (var ax in axes)
        {
            Vector3 endW = origin + ax.Dir * axisLen;
            float[] pt = [endW.X, endW.Y, endW.Z];
            fixed (float* pp = pt)
            {
                _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(pt.Length * sizeof(float)), pp, BufferUsageARB.DynamicDraw);
            }
            _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), (void*)0);
            _gl.EnableVertexAttribArray(0);
            bool active = _isGizmoDragging && _dragGizmoAxis == ax.Axis;
            SetVec4(_pointProgram, "uColor", active ? Vector4.One : ax.Color);
            _gl.DrawArrays(PrimitiveType.Points, 0, 1);
        }

        // Center uniform/free handle
        float[] centerPt = [origin.X, origin.Y, origin.Z];
        fixed (float* cp = centerPt)
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(centerPt.Length * sizeof(float)), cp, BufferUsageARB.DynamicDraw);
        }
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), (void*)0);
        _gl.EnableVertexAttribArray(0);
        SetFloat(_pointProgram, "uPointSize", 14.0f * (float)scaling);
        SetVec4(_pointProgram, "uColor", _isGizmoDragging && _dragGizmoAxis == GizmoAxis.All
            ? Vector4.One
            : new Vector4(0.22f, 0.74f, 0.97f, 1f));
        _gl.DrawArrays(PrimitiveType.Points, 0, 1);

        _gl.BindVertexArray(0);
        _gl.Enable(EnableCap.DepthTest);
    }

    private GizmoHandleScreen? HitTestGizmo(Point dipPos)
    {
        if (!_gizmoOriginDip.HasValue) return null;
        var o = _gizmoOriginDip.Value;
        if (double.Hypot(dipPos.X - o.X, dipPos.Y - o.Y) <= 13.0)
        {
            return new GizmoHandleScreen(GizmoAxis.All, o, o, Vector3.UnitZ, 1f);
        }

        foreach (var h in _gizmoHandles)
        {
            if (double.Hypot(dipPos.X - h.EndDip.X, dipPos.Y - h.EndDip.Y) <= 15.0 ||
                DistancePointToSegment(dipPos, h.StartDip, h.EndDip) <= 8.0)
            {
                return h;
            }
        }
        return null;
    }

    private static double DistancePointToSegment(Point p, Point a, Point b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double len2 = dx * dx + dy * dy;
        if (len2 < 1e-6) return double.Hypot(p.X - a.X, p.Y - a.Y);
        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0.0, 1.0);
        return double.Hypot(p.X - (a.X + t * dx), p.Y - (a.Y + t * dy));
    }

    private unsafe EntityRef PerformGpuPick(Point dipPos, int pixelW, int pixelH, double scaling, Matrix4x4 vp)
    {
        if (_gl == null || (_faceRanges.Length == 0 && _edgeRanges.Length == 0 && _vertexIds.Length == 0)) return default;

        EnsurePickFramebuffer(pixelW, pixelH);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _pickFbo);
        _gl.Viewport(0, 0, (uint)pixelW, (uint)pixelH);
        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthFunc(DepthFunction.Less);

        int px = Math.Clamp((int)(dipPos.X * scaling), 0, pixelW - 1);
        int py = Math.Clamp(pixelH - 1 - (int)(dipPos.Y * scaling), 0, pixelH - 1);
        bool occludeByFaces = ShadingMode != ShadingMode.Wireframe && _faceRanges.Length > 0;
        bool allowMeshFacePickInWireframe = ShadingMode == ShadingMode.Wireframe && _edgeRanges.Length == 0 && _faceRanges.Length > 0;

        EntityRef result = default;

        if (SelectionFilter == SelectionFilter.Solid)
        {
            _gl.ClearColor(0f, 0f, 0f, 0f);
            _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
            int fid = PickFaceFromFbo(vp, px, py, pixelW, pixelH);
            if (fid > 0)
            {
                for (int i = 0; i < _faceRanges.Length; i++)
                {
                    if (_faceRanges[i].FaceId == fid && _faceRanges[i].NodeId > 0)
                    {
                        result = new EntityRef(EntityKind.Solid, _faceRanges[i].NodeId);
                        break;
                    }
                }
            }
        }
        else if (SelectionFilter == SelectionFilter.Vertex)
        {
            _gl.ClearColor(0f, 0f, 0f, 0f);
            _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
            if (occludeByFaces) RenderFaceDepthPrePass(vp);
            int vid = PickVertexFromFbo(vp, scaling, px, py, pixelW, pixelH, Math.Max(7, (int)Math.Ceiling(7.0 * scaling)));
            if (vid > 0) result = new EntityRef(EntityKind.Vertex, vid);
        }
        else if (SelectionFilter == SelectionFilter.Edge)
        {
            _gl.ClearColor(0f, 0f, 0f, 0f);
            _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
            if (occludeByFaces) RenderFaceDepthPrePass(vp);
            int eid = PickEdgeFromFbo(vp, px, py, pixelW, pixelH, Math.Max(6, (int)Math.Ceiling(6.0 * scaling)));
            if (eid > 0) result = new EntityRef(EntityKind.Edge, eid);
        }
        else if (SelectionFilter == SelectionFilter.Face)
        {
            _gl.ClearColor(0f, 0f, 0f, 0f);
            _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
            int fid = PickFaceFromFbo(vp, px, py, pixelW, pixelH);
            if (fid > 0) result = new EntityRef(EntityKind.Face, fid);
        }
        else
        {
            _gl.ClearColor(0f, 0f, 0f, 0f);
            _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
            if (occludeByFaces) RenderFaceDepthPrePass(vp);

            int vid = PickVertexFromFbo(vp, scaling, px, py, pixelW, pixelH, Math.Max(7, (int)Math.Ceiling(7.0 * scaling)));
            if (vid > 0)
            {
                result = new EntityRef(EntityKind.Vertex, vid);
            }
            else
            {
                _gl.Clear(ClearBufferMask.ColorBufferBit);
                int eid = PickEdgeFromFbo(vp, px, py, pixelW, pixelH, Math.Max(5, (int)Math.Ceiling(5.0 * scaling)));
                if (eid > 0)
                {
                    result = new EntityRef(EntityKind.Edge, eid);
                }
                else if (occludeByFaces || allowMeshFacePickInWireframe)
                {
                    _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
                    int fid = PickFaceFromFbo(vp, px, py, pixelW, pixelH);
                    if (fid > 0) result = new EntityRef(EntityKind.Face, fid);
                }
            }
        }

        _gl.BindVertexArray(0);
        return result;
    }

    private unsafe void RenderFaceDepthPrePass(Matrix4x4 vp)
    {
        if (_gl == null || _faceRanges.Length == 0) return;
        _gl.UseProgram(_pickProgram);
        SetMatrix(_pickProgram, "uViewProj", vp);
        _gl.Enable(EnableCap.PolygonOffsetFill);
        _gl.PolygonOffset(2.0f, 2.0f);
        _gl.ColorMask(false, false, false, false);
        _gl.BindVertexArray(_faceVao);
        int lastNodeId = int.MinValue;
        for (int i = 0; i < _faceRanges.Length; i++)
        {
            var fr = _faceRanges[i];
            if (HiddenFaceIds.Contains(fr.FaceId) || (fr.NodeId > 0 && HiddenNodeIds.Contains(fr.NodeId))) continue;
            if (fr.NodeId != lastNodeId)
            {
                SetMatrix(_pickProgram, "uModel", GetNodeModelMatrix(fr.NodeId));
                lastNodeId = fr.NodeId;
            }
            _gl.DrawElements(PrimitiveType.Triangles, fr.IndexCount, DrawElementsType.UnsignedInt, (void*)(fr.IndexOffset * sizeof(uint)));
        }
        _gl.ColorMask(true, true, true, true);
        _gl.Disable(EnableCap.PolygonOffsetFill);
    }

    private int PickVertexFromFbo(Matrix4x4 vp, double scaling, int px, int py, int pixelW, int pixelH, int radius)
    {
        if (_gl == null || _vertexIds.Length == 0) return 0;
        _gl.UseProgram(_pointPickProgram);
        SetMatrix(_pointPickProgram, "uViewProj", vp);
        SetFloat(_pointPickProgram, "uPointSize", MathF.Max(10f, 10f * (float)scaling));
        _gl.DepthFunc(DepthFunction.Lequal);
        _gl.BindVertexArray(_vertexVao);
        int lastNodeId = int.MinValue;
        for (int i = 0; i < _vertexIds.Length; i++)
        {
            int nid = i < _vertexNodeIds.Length ? _vertexNodeIds[i] : 0;
            if (nid > 0 && HiddenNodeIds.Contains(nid)) continue;
            if (nid != lastNodeId)
            {
                SetMatrix(_pointPickProgram, "uModel", GetNodeModelMatrix(nid));
                lastNodeId = nid;
            }
            SetVec4(_pointPickProgram, "uPickColor", EncodeId(_vertexIds[i]));
            _gl.DrawArrays(PrimitiveType.Points, i, 1);
        }
        _gl.DepthFunc(DepthFunction.Less);
        _gl.Finish();
        return ReadNearestIdInBox(px, py, pixelW, pixelH, radius);
    }

    private int PickEdgeFromFbo(Matrix4x4 vp, int px, int py, int pixelW, int pixelH, int radius)
    {
        if (_gl == null || _edgeRanges.Length == 0) return 0;
        _gl.UseProgram(_pickProgram);
        SetMatrix(_pickProgram, "uViewProj", vp);
        _gl.DepthFunc(DepthFunction.Lequal);
        _gl.BindVertexArray(_edgeVao);
        SetLineWidth(4.0f);
        int lastNodeId = int.MinValue;
        for (int i = 0; i < _edgeRanges.Length; i++)
        {
            var er = _edgeRanges[i];
            if (er.NodeId > 0 && HiddenNodeIds.Contains(er.NodeId)) continue;
            if (er.NodeId != lastNodeId)
            {
                SetMatrix(_pickProgram, "uModel", GetNodeModelMatrix(er.NodeId));
                lastNodeId = er.NodeId;
            }
            SetVec4(_pickProgram, "uPickColor", EncodeId(er.EdgeId));
            _gl.DrawArrays(PrimitiveType.LineStrip, (int)er.VertexOffset, er.VertexCount);
        }
        _gl.DepthFunc(DepthFunction.Less);
        _gl.Finish();
        return ReadNearestIdInBox(px, py, pixelW, pixelH, radius);
    }

    private unsafe int PickFaceFromFbo(Matrix4x4 vp, int px, int py, int pixelW, int pixelH)
    {
        if (_gl == null || _faceRanges.Length == 0) return 0;
        _gl.UseProgram(_pickProgram);
        SetMatrix(_pickProgram, "uViewProj", vp);
        _gl.DepthFunc(DepthFunction.Less);
        _gl.BindVertexArray(_faceVao);
        int lastNodeId = int.MinValue;
        for (int i = 0; i < _faceRanges.Length; i++)
        {
            var fr = _faceRanges[i];
            if (HiddenFaceIds.Contains(fr.FaceId) || (fr.NodeId > 0 && HiddenNodeIds.Contains(fr.NodeId))) continue;
            if (fr.NodeId != lastNodeId)
            {
                SetMatrix(_pickProgram, "uModel", GetNodeModelMatrix(fr.NodeId));
                lastNodeId = fr.NodeId;
            }
            SetVec4(_pickProgram, "uPickColor", EncodeId(fr.FaceId));
            _gl.DrawElements(PrimitiveType.Triangles, fr.IndexCount, DrawElementsType.UnsignedInt, (void*)(fr.IndexOffset * sizeof(uint)));
        }
        _gl.Finish();
        return ReadNearestIdInBox(px, py, pixelW, pixelH, 0);
    }

    private unsafe int ReadNearestIdInBox(int px, int py, int pixelW, int pixelH, int radius)
    {
        if (_gl == null) return 0;
        int x0 = Math.Max(0, px - radius);
        int y0 = Math.Max(0, py - radius);
        int x1 = Math.Min(pixelW - 1, px + radius);
        int y1 = Math.Min(pixelH - 1, py + radius);
        int rw = x1 - x0 + 1;
        int rh = y1 - y0 + 1;

        byte[] pixels = new byte[rw * rh * 4];
        fixed (byte* ptr = pixels)
        {
            _gl.ReadPixels(x0, y0, (uint)rw, (uint)rh, PixelFormat.Rgba, PixelType.UnsignedByte, ptr);
        }

        int bestId = 0;
        int bestDistSq = int.MaxValue;
        for (int iy = 0; iy < rh; iy++)
        {
            int dy = (y0 + iy) - py;
            for (int ix = 0; ix < rw; ix++)
            {
                int idx = (iy * rw + ix) * 4;
                int id = pixels[idx] | (pixels[idx + 1] << 8) | (pixels[idx + 2] << 16);
                if (id <= 0) continue;

                int dx = (x0 + ix) - px;
                int distSq = dx * dx + dy * dy;
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestId = id;
                }
            }
        }
        return bestId;
    }

    private unsafe void EnsurePickFramebuffer(int w, int h)
    {
        if (_gl == null || (_pickFbo != 0 && _pickFboW == w && _pickFboH == h)) return;

        if (_pickFbo != 0) _gl.DeleteFramebuffer(_pickFbo);
        if (_pickColorTex != 0) _gl.DeleteTexture(_pickColorTex);
        if (_pickDepthRbo != 0) _gl.DeleteRenderbuffer(_pickDepthRbo);

        _pickFbo = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _pickFbo);

        _pickColorTex = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, _pickColorTex);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)w, (uint)h, 0, PixelFormat.Rgba, PixelType.UnsignedByte, (void*)null);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _pickColorTex, 0);

        _pickDepthRbo = _gl.GenRenderbuffer();
        _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _pickDepthRbo);
        _gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, (uint)w, (uint)h);
        _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, _pickDepthRbo);

        _pickFboW = w;
        _pickFboH = h;
    }

    private static Vector4 EncodeId(int id) =>
        new((id & 0xFF) / 255f, ((id >> 8) & 0xFF) / 255f, ((id >> 16) & 0xFF) / 255f, 1f);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var props = e.GetCurrentPoint(this).Properties;
        _pressPos = e.GetPosition(this);
        _lastPos = _pressPos;

        // Priority 1: 3D Gizmo drag hit-test (left button, not in placement pick mode)
        if (props.IsLeftButtonPressed && !IsPlacementPickMode && ActiveGizmoMode != GizmoMode.None && GizmoNodeId > 0)
        {
            var gizmoHit = HitTestGizmo(_pressPos);
            if (gizmoHit != null)
            {
                _isGizmoDragging = true;
                _dragGizmoAxis = gizmoHit.Axis;
                _gizmoDragStartDip = _pressPos;
                _gizmoDragAxisDir = gizmoHit.WorldDir;
                var screenVec = new Vector2((float)(gizmoHit.EndDip.X - gizmoHit.StartDip.X), (float)(gizmoHit.EndDip.Y - gizmoHit.StartDip.Y));
                float screenLen = screenVec.Length();
                _gizmoDragScreenDir = screenLen > 1f ? screenVec / screenLen : Vector2.UnitX;
                _gizmoWorldPerDip = screenLen > 1f ? gizmoHit.WorldLength / screenLen : 0.5f;
                _gizmoCurrentDeltaTrans = Vector3.Zero;
                _gizmoCurrentScale = Vector3.One;
                _gizmoCurrentSnapNote = null;
                ActiveSnapGuide = null;
                e.Pointer.Capture(this);
                RequestNextFrameRendering();
                return;
            }
        }

        _isDragging = true;
        _isPanning = props.IsRightButtonPressed || props.IsMiddleButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pos = e.GetPosition(this);

        // 1. Active 3D Gizmo Drag (60fps GPU uModel preview + magnetic OSNAP!)
        if (_isGizmoDragging)
        {
            UpdateGizmoDrag(pos, e.KeyModifiers);
            return;
        }

        // 2. Orbit / Pan camera drag
        if (_isDragging)
        {
            float dx = (float)(pos.X - _lastPos.X);
            float dy = (float)(pos.Y - _lastPos.Y);
            _lastPos = pos;

            if (_isPanning)
                Camera.Pan(dx, dy, (float)Math.Max(Bounds.Height, 1));
            else
                Camera.Orbit(dx, dy);

            RequestNextFrameRendering();
            ViewportUpdated?.Invoke();
            return;
        }

        // 3. Hover OSNAP tracking (active in placement pick mode & passive preview when OSNAP is on)
        bool altHeld = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        bool overGizmo = !IsPlacementPickMode && HitTestGizmo(pos) != null;

        if (!overGizmo && OsnapEnabled && !altHeld)
        {
            double radius = IsPlacementPickMode ? 22.0 : 14.0;
            var hit = SnapEngine.QueryScreenSnap(pos, ProjectToScreenWithDepth, -999, ActiveSnapMask, HiddenNodeIds, radius);
            bool changed = ActiveHoveredSnap?.Point != hit?.Point;
            ActiveHoveredSnap = hit;

            if (IsPlacementPickMode)
            {
                if (hit != null)
                {
                    ActiveHudLabel = $"{hit.DisplayLabel} ({hit.Point.Position.X:F1}, {hit.Point.Position.Y:F1}, {hit.Point.Position.Z:F1}) · 单击锁定";
                    ActiveHudScreenPos = pos;
                    PlacementSnapHovered?.Invoke(hit.Point, hit.DisplayLabel);
                }
                else if (TryRaycastSurface(pos, out var surfPt, out int faceId))
                {
                    ActiveHudLabel = $"⊕ 面落点 ({surfPt.X:F1}, {surfPt.Y:F1}, {surfPt.Z:F1}) · 单击锁定";
                    ActiveHudScreenPos = pos;
                    PlacementSurfaceHovered?.Invoke(surfPt, faceId);
                }
                else
                {
                    ActiveHudLabel = null;
                    ActiveHudScreenPos = null;
                }
                ViewportUpdated?.Invoke();
            }
            else if (changed)
            {
                ViewportUpdated?.Invoke();
            }
        }
        else if (ActiveHoveredSnap != null || ActiveHudLabel != null)
        {
            ActiveHoveredSnap = null;
            ActiveHudLabel = null;
            ActiveHudScreenPos = null;
            ViewportUpdated?.Invoke();
        }
    }

    private void UpdateGizmoDrag(Point pos, KeyModifiers mods)
    {
        float dx = (float)(pos.X - _gizmoDragStartDip.X);
        float dy = (float)(pos.Y - _gizmoDragStartDip.Y);
        bool altHeld = mods.HasFlag(KeyModifiers.Alt);
        bool shiftHeld = mods.HasFlag(KeyModifiers.Shift);

        ActiveSnapGuide = null;
        _gizmoCurrentSnapNote = null;

        if (ActiveGizmoMode == GizmoMode.Scale)
        {
            bool uniform = _dragGizmoAxis == GizmoAxis.All || shiftHeld || LockUniformScale;
            float projPx = _dragGizmoAxis == GizmoAxis.All
                ? (dx - dy) * 0.7f
                : dx * _gizmoDragScreenDir.X + dy * _gizmoDragScreenDir.Y;

            float factor = MathF.Max(0.05f, 1.0f + projPx * 0.008f);
            Vector3 scale = Vector3.One;
            if (uniform)
            {
                scale = new Vector3(factor, factor, factor);
                var sz = GizmoBaseSize * factor;
                ActiveHudLabel = $"等比 ×{factor:F2} ({sz.X:F1}×{sz.Y:F1}×{sz.Z:F1} mm)";
            }
            else
            {
                int axisIdx = _dragGizmoAxis switch { GizmoAxis.X => 0, GizmoAxis.Y => 1, _ => 2 };
                float baseDim = axisIdx == 0 ? GizmoBaseSize.X : axisIdx == 1 ? GizmoBaseSize.Y : GizmoBaseSize.Z;
                if (StepSnapEnabled && !altHeld && baseDim > 1e-3f)
                {
                    float targetMm = MathF.Max(StepSnapMm, MathF.Round(baseDim * factor / StepSnapMm) * StepSnapMm);
                    factor = targetMm / baseDim;
                }
                scale = axisIdx switch
                {
                    0 => new Vector3(factor, 1f, 1f),
                    1 => new Vector3(1f, factor, 1f),
                    _ => new Vector3(1f, 1f, factor)
                };
                string axisName = axisIdx == 0 ? "X" : axisIdx == 1 ? "Y" : "Z";
                ActiveHudLabel = $"{axisName}轴 ×{factor:F2} ({baseDim * factor:F1} mm){(StepSnapEnabled && !altHeld ? $" [{StepSnapMm:F0}mm步进]" : "")}";
            }

            _gizmoCurrentScale = scale;
            _gizmoCurrentDeltaTrans = Vector3.Zero;
            NodePreviewTransforms[GizmoNodeId] =
                Matrix4x4.CreateTranslation(-GizmoPivotWorld) *
                Matrix4x4.CreateScale(scale) *
                Matrix4x4.CreateTranslation(GizmoPivotWorld);
        }
        else if (ActiveGizmoMode == GizmoMode.Translate)
        {
            bool useOsnap = OsnapEnabled && !altHeld;
            Vector3 delta = Vector3.Zero;

            if (_dragGizmoAxis == GizmoAxis.All)
            {
                var snapHit = useOsnap
                    ? SnapEngine.QueryScreenSnap(pos, ProjectToScreenWithDepth, GizmoNodeId, ActiveSnapMask, HiddenNodeIds, 22.0)
                    : null;

                if (snapHit != null)
                {
                    delta = snapHit.Point.Position - GizmoPivotWorld;
                    ActiveSnapGuide = new AxisSnapGuide(GizmoPivotWorld, snapHit.Point.Position, snapHit.Point, snapHit.DisplayLabel);
                    _gizmoCurrentSnapNote = snapHit.DisplayLabel;
                    ActiveHudLabel = $"🧲 磁吸落位 · {snapHit.DisplayLabel} ({snapHit.Point.Position.X:F1}, {snapHit.Point.Position.Y:F1}, {snapHit.Point.Position.Z:F1})";
                }
                else
                {
                    Camera.GetBasis(out _, out _, out var right, out var up);
                    float worldPerPx = (2f * Camera.Distance * MathF.Tan(Camera.FovYRadians * 0.5f)) / (float)Math.Max(Bounds.Height, 1.0);
                    delta = right * (dx * worldPerPx) - up * (dy * worldPerPx);
                    if (StepSnapEnabled && !altHeld)
                    {
                        delta = new Vector3(
                            MathF.Round(delta.X / StepSnapMm) * StepSnapMm,
                            MathF.Round(delta.Y / StepSnapMm) * StepSnapMm,
                            MathF.Round(delta.Z / StepSnapMm) * StepSnapMm);
                    }
                    ActiveHudLabel = $"Δ({delta.X:F1}, {delta.Y:F1}, {delta.Z:F1}) mm";
                }
            }
            else
            {
                float projPx = dx * _gizmoDragScreenDir.X + dy * _gizmoDragScreenDir.Y;
                float rawDelta = projPx * _gizmoWorldPerDip;
                string axisName = _dragGizmoAxis == GizmoAxis.X ? "X" : _dragGizmoAxis == GizmoAxis.Y ? "Y" : "Z";

                var axisSnap = useOsnap
                    ? SnapEngine.QueryAxisSnap(GizmoPivotWorld, _gizmoDragAxisDir, rawDelta, ProjectToScreenWithDepth, GizmoNodeId, ActiveSnapMask, HiddenNodeIds, 14.0)
                    : null;

                if (axisSnap.HasValue)
                {
                    delta = _gizmoDragAxisDir * axisSnap.Value.SnappedDelta;
                    ActiveSnapGuide = axisSnap.Value.Guide;
                    _gizmoCurrentSnapNote = axisSnap.Value.Guide.Label;
                    float coord = Vector3.Dot(axisSnap.Value.Guide.TargetSnap.Position, _gizmoDragAxisDir);
                    ActiveHudLabel = $"🧲 {axisName}轴对齐 {axisSnap.Value.Guide.Label} · {axisName}={coord:F1} mm";
                }
                else
                {
                    float d = StepSnapEnabled && !altHeld ? MathF.Round(rawDelta / StepSnapMm) * StepSnapMm : rawDelta;
                    delta = _gizmoDragAxisDir * d;
                    string sign = d >= 0 ? "+" : "";
                    ActiveHudLabel = $"Δ{axisName} = {sign}{d:F1} mm{(StepSnapEnabled && !altHeld ? $" [{StepSnapMm:F0}mm步进]" : "")}";
                }
            }

            _gizmoCurrentDeltaTrans = delta;
            _gizmoCurrentScale = Vector3.One;
            NodePreviewTransforms[GizmoNodeId] = Matrix4x4.CreateTranslation(delta);
        }

        ActiveHudScreenPos = pos;
        RequestNextFrameRendering();
        ViewportUpdated?.Invoke();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var pos = e.GetPosition(this);

        if (_isGizmoDragging)
        {
            _isGizmoDragging = false;
            var result = new GizmoDragResult(
                GizmoNodeId,
                ActiveGizmoMode,
                _gizmoCurrentDeltaTrans,
                _gizmoCurrentScale,
                GizmoPivotWorld,
                _gizmoCurrentSnapNote);
            _dragGizmoAxis = GizmoAxis.None;
            ActiveSnapGuide = null;
            ActiveHudLabel = null;
            ActiveHudScreenPos = null;
            e.Pointer.Capture(null);

            bool changed = (result.Mode == GizmoMode.Translate && result.DeltaTranslation.LengthSquared() > 1e-6f) ||
                           (result.Mode == GizmoMode.Scale && Vector3.DistanceSquared(result.ScaleFactor, Vector3.One) > 1e-6f);
            if (changed)
            {
                GizmoDragCommitted?.Invoke(result);
            }
            else
            {
                NodePreviewTransforms.Clear();
                RequestNextFrameRendering();
                ViewportUpdated?.Invoke();
            }
            return;
        }

        if (_isDragging)
        {
            double dist = double.Hypot(pos.X - _pressPos.X, pos.Y - _pressPos.Y);
            if (dist < 4.0 && !_isPanning)
            {
                if (IsPlacementPickMode)
                {
                    if (ActiveHoveredSnap != null)
                    {
                        PlacementPointLocked?.Invoke(ActiveHoveredSnap.Point, null, 0);
                    }
                    else if (TryRaycastSurface(pos, out var surfPt, out int faceId))
                    {
                        PlacementPointLocked?.Invoke(null, surfPt, faceId);
                    }
                    else
                    {
                        PlacementPointLocked?.Invoke(null, null, 0);
                    }
                }
                else
                {
                    _pendingPickDip = pos;
                    RequestNextFrameRendering();
                }
            }
        }

        _isDragging = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (!_isGizmoDragging && (ActiveHoveredSnap != null || ActiveHudLabel != null))
        {
            ActiveHoveredSnap = null;
            ActiveHudLabel = null;
            ActiveHudScreenPos = null;
            ViewportUpdated?.Invoke();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var pos = e.GetPosition(this);
        Camera.ZoomAtCursor((float)e.Delta.Y, pos.X, pos.Y, Bounds.Width, Bounds.Height, _raycaster, HiddenFaceIds);
        e.Handled = true;
        RequestNextFrameRendering();
        ViewportUpdated?.Invoke();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        ViewportUpdated?.Invoke();
    }

    private bool TryRaycastSurface(Point dipPos, out Vector3 hitPoint, out int faceId)
    {
        hitPoint = default;
        faceId = 0;
        if (_raycaster == null) return false;
        Camera.GetPickRay(dipPos.X, dipPos.Y, Bounds.Width, Bounds.Height, out var rayOrigin, out var rayDir);
        return _raycaster.RaycastMeshWithFace(rayOrigin, rayDir, HiddenFaceIds, 0f, out hitPoint, out _, out faceId);
    }

    private void SetLineWidth(float width) => _gl!.LineWidth(Math.Clamp(width, 1.0f, _maxLineWidth));

    private uint CreateProgram(string vsSrc, string fsSrc)
    {
        string header = GlVersion.Type == GlProfileType.OpenGLES
            ? "#version 300 es\nprecision highp float;\n"
            : "#version 330 core\n";
        uint vs = CompileShader(ShaderType.VertexShader, header + vsSrc);
        uint fs = CompileShader(ShaderType.FragmentShader, header + fsSrc);
        uint prog = _gl!.CreateProgram();
        _gl.AttachShader(prog, vs);
        _gl.AttachShader(prog, fs);
        _gl.LinkProgram(prog);
        _gl.GetProgram(prog, ProgramPropertyARB.LinkStatus, out int ok);
        if (ok == 0)
        {
            Console.Error.WriteLine($"[CadViewportControl] Program link error: {_gl.GetProgramInfoLog(prog)}");
        }
        _gl.DeleteShader(vs);
        _gl.DeleteShader(fs);
        return prog;
    }

    private uint CompileShader(ShaderType type, string src)
    {
        uint shader = _gl!.CreateShader(type);
        _gl.ShaderSource(shader, src);
        _gl.CompileShader(shader);
        _gl.GetShader(shader, ShaderParameterName.CompileStatus, out int ok);
        if (ok == 0)
        {
            Console.Error.WriteLine($"[CadViewportControl] {type} compile error: {_gl.GetShaderInfoLog(shader)}");
        }
        return shader;
    }

    private unsafe void SetMatrix(uint prog, string name, Matrix4x4 mat)
    {
        int loc = _gl!.GetUniformLocation(prog, name);
        if (loc >= 0) _gl.UniformMatrix4(loc, 1, false, (float*)&mat);
    }

    private unsafe void SetNormalMatrix(uint prog, string name, Matrix4x4 model)
    {
        int loc = _gl!.GetUniformLocation(prog, name);
        if (loc < 0) return;
        if (!Matrix4x4.Invert(model, out var inv))
        {
            inv = Matrix4x4.Identity;
        }
        float* m3 = stackalloc float[9];
        m3[0] = inv.M11; m3[1] = inv.M12; m3[2] = inv.M13;
        m3[3] = inv.M21; m3[4] = inv.M22; m3[5] = inv.M23;
        m3[6] = inv.M31; m3[7] = inv.M32; m3[8] = inv.M33;
        _gl.UniformMatrix3(loc, 1, true, m3);
    }

    private void SetFloat(uint prog, string name, float v)
    {
        int loc = _gl!.GetUniformLocation(prog, name);
        if (loc >= 0) _gl.Uniform1(loc, v);
    }

    private void SetVec3(uint prog, string name, Vector3 v)
    {
        int loc = _gl!.GetUniformLocation(prog, name);
        if (loc >= 0) _gl.Uniform3(loc, v.X, v.Y, v.Z);
    }

    private void SetVec4(uint prog, string name, Vector4 v)
    {
        int loc = _gl!.GetUniformLocation(prog, name);
        if (loc >= 0) _gl.Uniform4(loc, v.X, v.Y, v.Z, v.W);
    }

    private const string FaceVertexShader = """
        layout(location = 0) in vec3 aPos;
        layout(location = 1) in vec3 aNormal;
        uniform mat4 uViewProj;
        uniform mat4 uModel;
        uniform mat3 uNormalMat;
        out vec3 vWorldPos;
        out vec3 vNormal;
        void main() {
            vec4 worldPos = uModel * vec4(aPos, 1.0);
            vWorldPos = worldPos.xyz;
            vNormal = normalize(uNormalMat * aNormal);
            gl_Position = uViewProj * worldPos;
        }
        """;

    private const string FaceFragmentShader = """
        in vec3 vWorldPos;
        in vec3 vNormal;
        uniform vec3 uCameraPos;
        uniform vec4 uColor;
        out vec4 FragColor;
        void main() {
            vec3 N = normalize(vNormal);
            vec3 V = normalize(uCameraPos - vWorldPos);
            if (dot(N, V) < 0.0) N = -N;

            vec3 L1 = normalize(vec3(0.55, 0.45, 0.70));
            vec3 L2 = normalize(vec3(-0.60, -0.35, 0.40));
            float diff1 = max(dot(N, L1), 0.0);
            float diff2 = max(dot(N, L2), 0.0) * 0.35;

            vec3 H = normalize(L1 + V);
            float spec = pow(max(dot(N, H), 0.0), 42.0) * 0.28;
            float rim = pow(1.0 - max(dot(N, V), 0.0), 3.0) * 0.14;

            vec3 lit = uColor.rgb * (0.28 + diff1 * 0.62 + diff2) + vec3(spec + rim);
            FragColor = vec4(lit, uColor.a);
        }
        """;

    private const string LineVertexShader = """
        layout(location = 0) in vec3 aPos;
        uniform mat4 uViewProj;
        uniform mat4 uModel;
        void main() {
            gl_Position = uViewProj * uModel * vec4(aPos, 1.0);
        }
        """;

    private const string LineFragmentShader = """
        uniform vec4 uColor;
        out vec4 FragColor;
        void main() {
            FragColor = uColor;
        }
        """;

    private const string PickVertexShader = LineVertexShader;

    private const string PickFragmentShader = """
        uniform vec4 uPickColor;
        out vec4 FragColor;
        void main() {
            FragColor = uPickColor;
        }
        """;

    private const string PointVertexShader = """
        layout(location = 0) in vec3 aPos;
        uniform mat4 uViewProj;
        uniform mat4 uModel;
        uniform float uPointSize;
        void main() {
            gl_Position = uViewProj * uModel * vec4(aPos, 1.0);
            gl_PointSize = uPointSize;
        }
        """;

    private const string PointFragmentShader = """
        uniform vec4 uColor;
        out vec4 FragColor;
        void main() {
            vec2 c = gl_PointCoord - vec2(0.5);
            float r2 = dot(c, c);
            if (r2 > 0.25) discard;
            vec3 col = r2 > 0.16 ? uColor.rgb * 0.35 : uColor.rgb;
            FragColor = vec4(col, uColor.a);
        }
        """;

    private const string PointPickFragmentShader = """
        uniform vec4 uPickColor;
        out vec4 FragColor;
        void main() {
            vec2 c = gl_PointCoord - vec2(0.5);
            if (dot(c, c) > 0.25) discard;
            FragColor = uPickColor;
        }
        """;
}
