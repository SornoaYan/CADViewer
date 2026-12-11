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

    // Grid & measurement line dynamic buffer
    private uint _gridVao, _gridVbo;
    private int _gridVertexCount;
    private uint _measureVao, _measureVbo;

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

    // Interaction state
    private bool _isDragging;
    private bool _isPanning;
    private Point _pressPos;
    private Point _lastPos;

    public OrbitCamera Camera { get; } = new();
    public ShadingMode ShadingMode { get; set; } = ShadingMode.Shaded;
    public SelectionFilter SelectionFilter { get; set; } = SelectionFilter.Free;
    public bool ShowGrid { get; set; } = true;
    public bool ShowEdges { get; set; } = true;

    public HashSet<int> HiddenFaceIds { get; } = [];
    public HashSet<int> HighlightedFaceIds { get; } = [];
    public EntityRef SelectedEntity { get; set; }
    public EntityRef SecondarySelectedEntity { get; set; }
    public List<MeasurementOverlayLine> MeasurementLines { get; } = [];

    public event Action<EntityRef>? EntityPicked;
    public event Action? ViewportUpdated;

    public CadViewportControl()
    {
        Focusable = true;
    }

    public void SetModelData(FaceMeshData faces, EdgeLinesData edges, VertexPointsData vertices, Vector3 bboxMin, Vector3 bboxMax)
    {
        _pendingFaces = faces;
        _pendingEdges = edges;
        _pendingVertices = vertices;
        _raycaster = new SceneRaycaster(faces, bboxMin, bboxMax);
        _hasPendingUpload = true;

        HiddenFaceIds.Clear();
        HighlightedFaceIds.Clear();
        SelectedEntity = default;
        SecondarySelectedEntity = default;
        MeasurementLines.Clear();

        Camera.SetStandardView("Iso");
        Camera.FitToBounds(bboxMin, bboxMax);
        RequestNextFrameRendering();
        ViewportUpdated?.Invoke();
    }

    public void RefreshView()
    {
        RequestNextFrameRendering();
    }

    public void SetStandardView(string viewName)
    {
        Camera.SetStandardView(viewName);
        RequestNextFrameRendering();
        ViewportUpdated?.Invoke();
    }

    public Point? ProjectToScreen(Vector3 worldPos)
    {
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w <= 1 || h <= 1) return null;

        var view = Camera.GetViewMatrix();
        var proj = Camera.GetProjectionMatrix((float)(w / h));
        var clip = Vector4.Transform(new Vector4(worldPos, 1f), view * proj);
        if (clip.W <= 1e-5f) return null;

        float ndcX = clip.X / clip.W;
        float ndcY = clip.Y / clip.W;
        if (ndcX < -1.2f || ndcX > 1.2f || ndcY < -1.2f || ndcY > 1.2f) return null;

        double sx = (ndcX * 0.5 + 0.5) * w;
        double sy = (1.0 - (ndcY * 0.5 + 0.5)) * h;
        return new Point(sx, sy);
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

        _gridVao = _gl.GenVertexArray();
        _gridVbo = _gl.GenBuffer();
        BuildGridGeometry(200f, 10f);

        _measureVao = _gl.GenVertexArray();
        _measureVbo = _gl.GenBuffer();

        if (_hasPendingUpload)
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
            _gl.DeleteVertexArray(_gridVao);
            _gl.DeleteBuffer(_gridVbo);
            _gl.DeleteVertexArray(_measureVao);
            _gl.DeleteBuffer(_measureVbo);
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

        // Dark slate CAD studio background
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

        if (_vertexIds.Length > 0)
        {
            DrawVertices(vp, scaling);
        }

        if (MeasurementLines.Count > 0)
        {
            DrawMeasurementLines(vp);
        }

        _gl.UseProgram(0);
        _gl.BindVertexArray(0);
        _gl.Disable(EnableCap.DepthTest);
    }

    private unsafe void UploadPendingBuffers()
    {
        if (_gl == null || _pendingFaces == null || _pendingEdges == null) return;

        // Upload face positions, normals, indices
        _gl.BindVertexArray(_faceVao);

        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _facePosVbo);
        fixed (float* p = _pendingFaces.Positions)
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_pendingFaces.Positions.Length * sizeof(float)), p, BufferUsageARB.StaticDraw);
        }
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), (void*)0);
        _gl.EnableVertexAttribArray(0);

        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _faceNormVbo);
        fixed (float* n = _pendingFaces.Normals)
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_pendingFaces.Normals.Length * sizeof(float)), n, BufferUsageARB.StaticDraw);
        }
        _gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), (void*)0);
        _gl.EnableVertexAttribArray(1);

        _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, _faceEbo);
        fixed (uint* idx = _pendingFaces.Indices)
        {
            _gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(_pendingFaces.Indices.Length * sizeof(uint)), idx, BufferUsageARB.StaticDraw);
        }

        _faceRanges = _pendingFaces.FaceRanges;
        _faceIndexCount = _pendingFaces.Indices.Length;

        // Upload edge polylines
        _gl.BindVertexArray(_edgeVao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _edgeVbo);
        fixed (float* ep = _pendingEdges.Positions)
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(_pendingEdges.Positions.Length * sizeof(float)), ep, BufferUsageARB.StaticDraw);
        }
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), (void*)0);
        _gl.EnableVertexAttribArray(0);

        _edgeRanges = _pendingEdges.EdgeRanges;

        // Upload B-Rep vertices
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
        }
        else
        {
            _vertexIds = [];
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

    private unsafe void DrawGrid(Matrix4x4 vp)
    {
        if (_gl == null) return;
        _gl.UseProgram(_lineProgram);
        SetMatrix(_lineProgram, "uViewProj", vp);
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
        for (int i = 0; i < _faceRanges.Length; i++)
        {
            var fr = _faceRanges[i];
            if (HiddenFaceIds.Contains(fr.FaceId)) continue;

            Vector4 baseColor = ShadingMode == ShadingMode.ColorByFaceType
                ? SurfaceTypePalette.GetColor(fr.SurfaceType)
                : new Vector4(fr.ColorRgba[0], fr.ColorRgba[1], fr.ColorRgba[2], fr.ColorRgba[3]);

            bool isPrimary = SelectedEntity.Kind == EntityKind.Face && SelectedEntity.Id == fr.FaceId;
            bool isSecondary = SecondarySelectedEntity.Kind == EntityKind.Face && SecondarySelectedEntity.Id == fr.FaceId;
            bool isPartHighlight = HighlightedFaceIds.Contains(fr.FaceId);

            if (isPrimary)
                baseColor = new Vector4(0.18f, 0.78f, 0.98f, 1.0f); // Glowing Cyan
            else if (isSecondary)
                baseColor = new Vector4(0.98f, 0.62f, 0.16f, 1.0f); // Warm Orange
            else if (isPartHighlight)
                baseColor = Vector4.Lerp(baseColor, new Vector4(0.35f, 0.80f, 1.0f, 1.0f), 0.35f);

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

    private unsafe void DrawEdges(Matrix4x4 vp)
    {
        if (_gl == null) return;
        _gl.UseProgram(_lineProgram);
        SetMatrix(_lineProgram, "uViewProj", vp);
        _gl.BindVertexArray(_edgeVao);

        for (int i = 0; i < _edgeRanges.Length; i++)
        {
            var er = _edgeRanges[i];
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
            _gl.DrawArrays(PrimitiveType.Points, 0, (uint)_vertexIds.Length);
            _gl.DepthFunc(DepthFunction.Less);
        }

        if (hasSelectedVertex)
        {
            _gl.Disable(EnableCap.DepthTest);
            SetFloat(_pointProgram, "uPointSize", 11.0f * (float)scaling);
            for (int i = 0; i < _vertexIds.Length; i++)
            {
                int vid = _vertexIds[i];
                if (SelectedEntity.Kind == EntityKind.Vertex && SelectedEntity.Id == vid)
                {
                    SetVec4(_pointProgram, "uColor", new Vector4(0.18f, 0.88f, 1.0f, 1.0f));
                    _gl.DrawArrays(PrimitiveType.Points, i, 1);
                }
                else if (SecondarySelectedEntity.Kind == EntityKind.Vertex && SecondarySelectedEntity.Id == vid)
                {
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
            pts[i * 6 + 0] = m.PointA.X;
            pts[i * 6 + 1] = m.PointA.Y;
            pts[i * 6 + 2] = m.PointA.Z;
            pts[i * 6 + 3] = m.PointB.X;
            pts[i * 6 + 4] = m.PointB.Y;
            pts[i * 6 + 5] = m.PointB.Z;
        }

        _gl.Disable(EnableCap.DepthTest);
        _gl.UseProgram(_lineProgram);
        SetMatrix(_lineProgram, "uViewProj", vp);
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

        EntityRef result = default;

        if (SelectionFilter == SelectionFilter.Vertex)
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
        else // SelectionFilter.Free: hierarchical priority Vertex -> Edge -> Face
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
                // Reuse depth buffer from face pre-pass; only clear color buffer
                _gl.Clear(ClearBufferMask.ColorBufferBit);
                int eid = PickEdgeFromFbo(vp, px, py, pixelW, pixelH, Math.Max(5, (int)Math.Ceiling(5.0 * scaling)));
                if (eid > 0)
                {
                    result = new EntityRef(EntityKind.Edge, eid);
                }
                else if (occludeByFaces)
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
        for (int i = 0; i < _faceRanges.Length; i++)
        {
            var fr = _faceRanges[i];
            if (HiddenFaceIds.Contains(fr.FaceId)) continue;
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
        for (int i = 0; i < _vertexIds.Length; i++)
        {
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
        for (int i = 0; i < _edgeRanges.Length; i++)
        {
            var er = _edgeRanges[i];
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
        for (int i = 0; i < _faceRanges.Length; i++)
        {
            var fr = _faceRanges[i];
            if (HiddenFaceIds.Contains(fr.FaceId)) continue;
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

        var status = _gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (status != GLEnum.FramebufferComplete)
        {
            Console.Error.WriteLine($"[CadViewportControl] Pick framebuffer incomplete: {status}");
        }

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
        _isDragging = true;
        _isPanning = props.IsRightButtonPressed || props.IsMiddleButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isDragging) return;
        var pos = e.GetPosition(this);
        float dx = (float)(pos.X - _lastPos.X);
        float dy = (float)(pos.Y - _lastPos.Y);
        _lastPos = pos;

        if (_isPanning)
            Camera.Pan(dx, dy, (float)Math.Max(Bounds.Height, 1));
        else
            Camera.Orbit(dx, dy);

        RequestNextFrameRendering();
        ViewportUpdated?.Invoke();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isDragging)
        {
            var pos = e.GetPosition(this);
            double dist = double.Hypot(pos.X - _pressPos.X, pos.Y - _pressPos.Y);
            if (dist < 4.0 && !_isPanning)
            {
                _pendingPickDip = pos;
                RequestNextFrameRendering();
            }
        }
        _isDragging = false;
        e.Pointer.Capture(null);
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
        out vec3 vWorldPos;
        out vec3 vNormal;
        void main() {
            vWorldPos = aPos;
            vNormal = aNormal;
            gl_Position = uViewProj * vec4(aPos, 1.0);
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
        void main() {
            gl_Position = uViewProj * vec4(aPos, 1.0);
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
        uniform float uPointSize;
        void main() {
            gl_Position = uViewProj * vec4(aPos, 1.0);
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
