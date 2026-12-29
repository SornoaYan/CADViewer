using System.Collections.ObjectModel;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Avalonia.Media;
using CADViewer.Kernel;
using CADViewer.Renderer;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CADViewer.App.ViewModels;

public enum MeasureMode
{
    None,
    MinDistance,
    Angle
}

public sealed record PropertyRow(string Label, string Value);

public sealed record MeasurementRecord(string Kind, string Summary, string Detail);

public sealed partial class AssemblyNodeViewModel : ObservableObject
{
    public int NodeId { get; init; }
    public string Name { get; init; } = "Node";
    public string Kind { get; init; } = "part";
    public bool IsParametric { get; init; }
    public bool IsMeshOnly { get; init; }
    public string KindBadge => IsMeshOnly ? "STL" : (IsParametric ? "L1" : "L2");
    public IBrush ColorBrush { get; init; } = Brushes.SlateGray;
    public int[] FaceIds { get; init; } = [];
    public ObservableCollection<AssemblyNodeViewModel> Children { get; } = [];

    [ObservableProperty]
    private bool _isVisible = true;

    public event Action<AssemblyNodeViewModel>? VisibilityChanged;

    partial void OnIsVisibleChanged(bool value)
    {
        foreach (var child in Children)
        {
            child.IsVisible = value;
        }
        VisibilityChanged?.Invoke(this);
    }
}

public interface IUndoableAction
{
    string Description { get; }
    void Undo(CadSession session);
    void Redo(CadSession session);
}

internal sealed class TransformNodeAction(int nodeId, TransformSpec before, TransformSpec after, string desc) : IUndoableAction
{
    public string Description => desc;
    public void Undo(CadSession session) => session.SetNodeTransform(nodeId, before);
    public void Redo(CadSession session) => session.SetNodeTransform(nodeId, after);
}

internal sealed class AddPrimitiveAction(PrimitiveSpec spec, int initialNodeId, string desc) : IUndoableAction
{
    private int _currentNodeId = initialNodeId;
    public string Description => desc;
    public void Undo(CadSession session) => session.DeleteNode(_currentNodeId);
    public void Redo(CadSession session) => _currentNodeId = session.AddPrimitive(spec);
}

internal sealed class DuplicateNodeAction(int sourceNodeId, int initialCopyId, string desc) : IUndoableAction
{
    private int _currentCopyId = initialCopyId;
    public string Description => desc;
    public void Undo(CadSession session) => session.DeleteNode(_currentCopyId);
    public void Redo(CadSession session) => _currentCopyId = session.DuplicateNode(sourceNodeId);
}

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly CadSession _session = new();
    private readonly Stack<IUndoableAction> _undoStack = new();
    private readonly Stack<IUndoableAction> _redoStack = new();

    private EntityRef _measureFirstEntity;
    private bool _suppressEditorSync;
    private bool _suppressVisibilityCallbacks;
    private float _sceneScale = 100f;
    private NodeSnapshot? _selectedNodeSnapshot;
    private Vector3 _ghostRefOrigin = Vector3.Zero;
    private Vector3 _ghostAxisZ = Vector3.UnitZ;

    public ObservableCollection<AssemblyNodeViewModel> AssemblyNodes { get; } = [];
    public ObservableCollection<PropertyRow> InspectorRows { get; } = [];
    public ObservableCollection<MeasurementRecord> Measurements { get; } = [];

    [ObservableProperty] private string _windowTitle = "CADViewer — 3D CAD 查看与轻建模器";
    [ObservableProperty] private string _statusStats = "未加载模型";
    [ObservableProperty] private string _statusMessage = "请点击「打开数模」、「新建空白」或将 3D 数模文件拖入窗口";
    [ObservableProperty] private string _cameraModeText = "透视";
    [ObservableProperty] private string _selectionSummary = "单击 3D 模型上的点、边、面或实体";
    [ObservableProperty] private bool _hasLoadedModel;

    // Selection Filters
    [ObservableProperty] private bool _isFreeFilter = true;
    [ObservableProperty] private bool _isVertexFilter;
    [ObservableProperty] private bool _isEdgeFilter;
    [ObservableProperty] private bool _isFaceFilter;
    [ObservableProperty] private bool _isSolidFilter;

    // Shading Modes
    [ObservableProperty] private bool _isShadedMode = true;
    [ObservableProperty] private bool _isWireframeMode;
    [ObservableProperty] private bool _isColorByFaceTypeMode;

    // Gizmo Modes
    [ObservableProperty] private bool _isScaleGizmoMode = true;
    [ObservableProperty] private bool _isTranslateGizmoMode;

    // OSNAP Flags
    [ObservableProperty] private bool _osnapEnabled = true;
    [ObservableProperty] private bool _snapVertex = true;
    [ObservableProperty] private bool _snapEdgeMidpoint = true;
    [ObservableProperty] private bool _snapCircleCenter = true;
    [ObservableProperty] private bool _snapFaceCenter = true;
    [ObservableProperty] private bool _stepSnapEnabled;

    // Measure State
    [ObservableProperty] private MeasureMode _activeMeasureMode = MeasureMode.None;
    [ObservableProperty] private string _measureBannerText = string.Empty;

    // Undo / Redo & Export
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;
    [ObservableProperty] private bool _exportVisibleOnly = true;

    // Ghost Primitive Placement State
    [ObservableProperty] private bool _hasGhostPreview;
    [ObservableProperty] private bool _isGhostPickMode;
    [ObservableProperty] private string _ghostBannerText = string.Empty;
    [ObservableProperty] private string _ghostRefLabel = "◎ 世界原点 (0.0, 0.0, 0.0)";
    [ObservableProperty] private PrimitiveKind _ghostKind = PrimitiveKind.Cylinder;
    [ObservableProperty] private string _ghostDim0Label = "半径 R (mm)";
    [ObservableProperty] private string _ghostDim1Label = "高度 H (mm)";
    [ObservableProperty] private string _ghostDim2Label = "高度 H (mm)";
    [ObservableProperty] private bool _showGhostDim1 = true;
    [ObservableProperty] private bool _showGhostDim2;
    [ObservableProperty] private string _ghostDim0Text = "12.0";
    [ObservableProperty] private string _ghostDim1Text = "28.0";
    [ObservableProperty] private string _ghostDim2Text = "24.0";
    [ObservableProperty] private string _ghostOriginXText = "0.0";
    [ObservableProperty] private string _ghostOriginYText = "0.0";
    [ObservableProperty] private string _ghostOriginZText = "0.0";
    [ObservableProperty] private string _ghostOffsetXText = "0.0";
    [ObservableProperty] private string _ghostOffsetYText = "0.0";
    [ObservableProperty] private string _ghostOffsetZText = "0.0";
    [ObservableProperty] private string _ghostAxisSummary = "(0.0, 0.0, 1.0)";
    [ObservableProperty] private int _ghostAnchorIndex; // 0=BottomCenter, 1=BodyCenter
    [ObservableProperty] private int _ghostCombineIndex; // 0=Independent, 1=Fuse, 2=Cut

    // Selected Node Transform & Scale Editor State
    [ObservableProperty] private int _selectedNodeId;
    [ObservableProperty] private bool _hasSelectedNode;
    [ObservableProperty] private string _selectedNodeName = string.Empty;
    [ObservableProperty] private string _selectedNodeTag = string.Empty;
    [ObservableProperty] private bool _hasNurbsWarning;
    [ObservableProperty] private bool _lockUniformScale;
    [ObservableProperty] private int _pivotModeIndex; // 0=BottomCenter, 1=BBoxCenter, 2=WorldOrigin
    [ObservableProperty] private double _scaleX = 1.0;
    [ObservableProperty] private double _scaleY = 1.0;
    [ObservableProperty] private double _scaleZ = 1.0;
    [ObservableProperty] private string _targetSizeXText = "100.0";
    [ObservableProperty] private string _targetSizeYText = "60.0";
    [ObservableProperty] private string _targetSizeZText = "30.0";
    [ObservableProperty] private string _translateXText = "0.0";
    [ObservableProperty] private string _translateYText = "0.0";
    [ObservableProperty] private string _translateZText = "0.0";

    public bool HasMeasureBanner => !string.IsNullOrEmpty(MeasureBannerText);
    public bool ShowBRepInspector => !HasGhostPreview && !HasSelectedNode;
    public bool ShowNodeEditor => !HasGhostPreview && HasSelectedNode;
    public bool ShowGhostRepickButton => HasGhostPreview && !IsGhostPickMode;

    public SnapMask CurrentSnapMask
    {
        get
        {
            var m = SnapMask.None;
            if (SnapVertex) m |= SnapMask.Vertex;
            if (SnapEdgeMidpoint) m |= SnapMask.EdgeMidpoint;
            if (SnapCircleCenter) m |= SnapMask.CircleCenter;
            if (SnapFaceCenter) m |= SnapMask.FaceCenter;
            return m;
        }
    }

    public GizmoMode CurrentGizmoMode => IsTranslateGizmoMode ? GizmoMode.Translate : GizmoMode.Scale;

    public PivotMode CurrentPivotMode => PivotModeIndex switch
    {
        1 => PivotMode.BoundingBoxCenter,
        2 => PivotMode.WorldOrigin,
        _ => PivotMode.BottomCenter
    };

    partial void OnMeasureBannerTextChanged(string value) => OnPropertyChanged(nameof(HasMeasureBanner));
    partial void OnHasGhostPreviewChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowBRepInspector));
        OnPropertyChanged(nameof(ShowNodeEditor));
        OnPropertyChanged(nameof(ShowGhostRepickButton));
    }
    partial void OnIsGhostPickModeChanged(bool value) => OnPropertyChanged(nameof(ShowGhostRepickButton));
    partial void OnHasSelectedNodeChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowBRepInspector));
        OnPropertyChanged(nameof(ShowNodeEditor));
    }

    partial void OnOsnapEnabledChanged(bool value) => OsnapSettingsChanged?.Invoke();
    partial void OnSnapVertexChanged(bool value) => OsnapSettingsChanged?.Invoke();
    partial void OnSnapEdgeMidpointChanged(bool value) => OsnapSettingsChanged?.Invoke();
    partial void OnSnapCircleCenterChanged(bool value) => OsnapSettingsChanged?.Invoke();
    partial void OnSnapFaceCenterChanged(bool value) => OsnapSettingsChanged?.Invoke();
    partial void OnStepSnapEnabledChanged(bool value) => OsnapSettingsChanged?.Invoke();
    partial void OnLockUniformScaleChanged(bool value) => GizmoStateChanged?.Invoke();

    partial void OnPivotModeIndexChanged(int value)
    {
        if (_suppressEditorSync) return;
        GizmoStateChanged?.Invoke();
    }

    partial void OnScaleXChanged(double value) => HandleScaleSliderChanged(0, value);
    partial void OnScaleYChanged(double value) => HandleScaleSliderChanged(1, value);
    partial void OnScaleZChanged(double value) => HandleScaleSliderChanged(2, value);

    partial void OnGhostAnchorIndexChanged(int value) => EmitGhostPreview();
    partial void OnGhostCombineIndexChanged(int value) => EmitGhostPreview();

    public event Action<FaceMeshData, EdgeLinesData, VertexPointsData, SnapPointData[], Vector3, Vector3, bool>? SceneUpdated;
    public event Action<EntityRef, EntityRef>? SelectionChanged;
    public event Action<MeasurementOverlayLine>? MeasurementLineAdded;
    public event Action? MeasurementLinesCleared;
    public event Action? VisibilityUpdated;
    public event Action<GhostPreviewSpec?>? GhostPreviewChanged;
    public event Action? GizmoStateChanged;
    public event Action? OsnapSettingsChanged;
    public event Action<int, Matrix4x4>? NodePreviewMatrixChanged;

    public void LoadStepFile(string path) => LoadModelFile(path);

    public void LoadModelFile(string path)
    {
        CancelGhostPreview();
        ClearUndoHistory();
        _session.LoadModel(path);
        HasLoadedModel = true;
        WindowTitle = $"CADViewer — {Path.GetFileName(path)}";
        InspectorRows.Clear();
        Measurements.Clear();
        _measureFirstEntity = default;
        ActiveMeasureMode = MeasureMode.None;
        MeasureBannerText = string.Empty;
        SelectNode(0);

        RefreshSceneFromSession(resetCamera: true, statusOverride: $"已加载 {Path.GetFileName(path)}");
    }

    public void NewEmptyScene()
    {
        CancelGhostPreview();
        ClearUndoHistory();
        _session.NewEmpty();
        HasLoadedModel = true;
        WindowTitle = "CADViewer — 新建空白建模场景";
        InspectorRows.Clear();
        Measurements.Clear();
        _measureFirstEntity = default;
        ActiveMeasureMode = MeasureMode.None;
        MeasureBannerText = string.Empty;
        SelectNode(0);
        _sceneScale = 100f;

        RefreshSceneFromSession(resetCamera: true, statusOverride: "已创建空白建模场景：点击上方「+ 长方体 / + 圆柱 / ...」添加几何基元");
    }

    public void RefreshSceneFromSession(bool resetCamera, int? selectNodeId = null, string? statusOverride = null)
    {
        var stats = _session.GetModelStats();
        _session.Tessellate(linearDeflection: 0.1, angularDeflection: 0.5);

        var faces = _session.GetFaceMesh();
        var edges = _session.GetEdgeLines();
        var vertices = _session.GetVertexPoints();
        var snaps = _session.GetSnapPoints();

        Vector3 bmin, bmax;
        unsafe
        {
            bmin = new Vector3((float)stats.BBoxMin[0], (float)stats.BBoxMin[1], (float)stats.BBoxMin[2]);
            bmax = new Vector3((float)stats.BBoxMax[0], (float)stats.BBoxMax[1], (float)stats.BBoxMax[2]);
        }

        float diag = Vector3.Distance(bmin, bmax);
        if (diag > 1e-3f) _sceneScale = diag;

        RebuildAssemblyTree(_session.GetAssemblyTreeJson());
        StatusStats = $"节点: {AssemblyNodes.Count}  |  实体: {stats.SolidCount}  |  面: {stats.FaceCount}  |  边: {stats.EdgeCount}  |  捕捉点: {snaps.Length}";
        if (!string.IsNullOrEmpty(statusOverride))
        {
            StatusMessage = statusOverride;
        }

        SceneUpdated?.Invoke(faces, edges, vertices, snaps, bmin, bmax, resetCamera);
        VisibilityUpdated?.Invoke();

        if (selectNodeId.HasValue)
        {
            SelectNode(selectNodeId.Value);
        }
        else if (SelectedNodeId > 0)
        {
            // Refresh selected node snapshot after rebuild
            SelectNode(AssemblyNodes.Any(n => n.NodeId == SelectedNodeId) ? SelectedNodeId : 0);
        }
    }

    public void BeginAddPrimitive(PrimitiveKind kind)
    {
        if (!HasLoadedModel)
        {
            NewEmptyScene();
        }

        ActiveMeasureMode = MeasureMode.None;
        MeasureBannerText = string.Empty;

        GhostKind = kind;
        float unit = Math.Clamp(_sceneScale * 0.25f, 8f, 120f);
        unit = MathF.Round(unit);

        _suppressEditorSync = true;
        switch (kind)
        {
            case PrimitiveKind.Box:
                GhostDim0Label = "长度 L (mm)"; GhostDim1Label = "宽度 W (mm)"; GhostDim2Label = "高度 H (mm)";
                ShowGhostDim1 = true; ShowGhostDim2 = true;
                GhostDim0Text = $"{unit:F1}"; GhostDim1Text = $"{MathF.Max(4f, MathF.Round(unit * 0.8f)):F1}"; GhostDim2Text = $"{MathF.Max(4f, MathF.Round(unit * 0.6f)):F1}";
                break;
            case PrimitiveKind.Cylinder:
                GhostDim0Label = "半径 R (mm)"; GhostDim1Label = "高度 H (mm)"; GhostDim2Label = "";
                ShowGhostDim1 = true; ShowGhostDim2 = false;
                GhostDim0Text = $"{MathF.Max(2f, MathF.Round(unit * 0.35f)):F1}"; GhostDim1Text = $"{unit:F1}";
                break;
            case PrimitiveKind.Cone:
                GhostDim0Label = "底半径 R1"; GhostDim1Label = "顶半径 R2"; GhostDim2Label = "高度 H (mm)";
                ShowGhostDim1 = true; ShowGhostDim2 = true;
                GhostDim0Text = $"{MathF.Max(3f, MathF.Round(unit * 0.45f)):F1}"; GhostDim1Text = $"{MathF.Max(1f, MathF.Round(unit * 0.15f)):F1}"; GhostDim2Text = $"{unit:F1}";
                break;
            case PrimitiveKind.Sphere:
                GhostDim0Label = "半径 R (mm)"; GhostDim1Label = ""; GhostDim2Label = "";
                ShowGhostDim1 = false; ShowGhostDim2 = false;
                GhostDim0Text = $"{MathF.Max(3f, MathF.Round(unit * 0.45f)):F1}";
                break;
            case PrimitiveKind.Torus:
                GhostDim0Label = "主半径 Rmaj"; GhostDim1Label = "管半径 Rmin"; GhostDim2Label = "";
                ShowGhostDim1 = true; ShowGhostDim2 = false;
                GhostDim0Text = $"{MathF.Max(5f, MathF.Round(unit * 0.55f)):F1}"; GhostDim1Text = $"{MathF.Max(1.5f, MathF.Round(unit * 0.18f)):F1}";
                break;
        }

        _ghostRefOrigin = Vector3.Zero;
        _ghostAxisZ = Vector3.UnitZ;
        GhostRefLabel = "◎ 世界原点 (0.0, 0.0, 0.0)";
        GhostAnchorIndex = 0;
        GhostCombineIndex = 0;
        SetGhostOriginAndZeroOffset(_ghostRefOrigin);
        GhostAxisSummary = FormatVec3(_ghostAxisZ);
        _suppressEditorSync = false;

        HasGhostPreview = true;
        IsGhostPickMode = AssemblyNodes.Count > 0;
        GhostBannerText = IsGhostPickMode
            ? $"🎯 悬停捕捉 ■顶点 ▲边中点 ◎圆心 ◆面中心，单击锁定 {FormatPrimitiveName(kind)} 落位"
            : $"🔒 预览 {FormatPrimitiveName(kind)} 于世界原点，调参后按 Enter 提交";
        StatusMessage = IsGhostPickMode
            ? "移动鼠标至模型上的顶点■ / 边中点▲ / 圆心◎ / 面中心◆ 自动对齐，单击锁定落点（拖空白可旋转）"
            : "空白场景预览中：可修改尺寸与坐标后点击「确认提交」或按 Enter";

        EmitGhostPreview();
        GizmoStateChanged?.Invoke();
    }

    public void ReenterGhostPickMode()
    {
        if (!HasGhostPreview) return;
        IsGhostPickMode = true;
        GhostBannerText = $"🎯 悬停捕捉 ■顶点 ▲边中点 ◎圆心 ◆面中心，单击锁定 {FormatPrimitiveName(GhostKind)} 落位";
        StatusMessage = "重新拾取落位点：移动鼠标至目标特征点后单击锁定";
        GizmoStateChanged?.Invoke();
    }

    public void HandlePlacementSnapHovered(SnapPointData snap, string label)
    {
        if (!HasGhostPreview || !IsGhostPickMode) return;
        _ghostRefOrigin = snap.Position;
        _ghostAxisZ = snap.Normal.LengthSquared() > 1e-6f ? Vector3.Normalize(snap.Normal) : Vector3.UnitZ;
        GhostRefLabel = $"{label} ({snap.Position.X:F1}, {snap.Position.Y:F1}, {snap.Position.Z:F1})";
        _suppressEditorSync = true;
        SetGhostOriginAndZeroOffset(snap.Position);
        GhostAxisSummary = FormatVec3(_ghostAxisZ);
        _suppressEditorSync = false;
        EmitGhostPreview();
    }

    public void HandlePlacementSurfaceHovered(Vector3 hitPoint, int faceId)
    {
        if (!HasGhostPreview || !IsGhostPickMode) return;
        Vector3 normal = Vector3.UnitZ;
        if (faceId > 0)
        {
            try
            {
                var info = _session.InspectFace(faceId);
                unsafe
                {
                    var d = new Vector3((float)info.AxisDir[0], (float)info.AxisDir[1], (float)info.AxisDir[2]);
                    if (d.LengthSquared() > 1e-4f) normal = Vector3.Normalize(d);
                }
            }
            catch { }
        }
        _ghostRefOrigin = hitPoint;
        _ghostAxisZ = normal;
        GhostRefLabel = $"⊕ 面 #{faceId} 落点 ({hitPoint.X:F1}, {hitPoint.Y:F1}, {hitPoint.Z:F1})";
        _suppressEditorSync = true;
        SetGhostOriginAndZeroOffset(hitPoint);
        GhostAxisSummary = FormatVec3(_ghostAxisZ);
        _suppressEditorSync = false;
        EmitGhostPreview();
    }

    public void HandlePlacementPointLocked(SnapPointData? snap, Vector3? surfacePt, int faceId)
    {
        if (!HasGhostPreview || !IsGhostPickMode) return;
        if (snap.HasValue)
        {
            HandlePlacementSnapHovered(snap.Value, SnapEngine.FormatSnapLabel(snap.Value.Kind));
        }
        else if (surfacePt.HasValue)
        {
            HandlePlacementSurfaceHovered(surfacePt.Value, faceId);
        }
        IsGhostPickMode = false;
        var org = ParseGhostOrigin();
        GhostBannerText = $"🔒 已锁定 {GhostRefLabel} · 可设偏移 ΔXYZ 或尺寸后按 Enter 提交";
        StatusMessage = $"已精确锁定落位于 ({org.X:F2}, {org.Y:F2}, {org.Z:F2})，可输入相对偏移 ΔX/ΔY/ΔZ 后提交";
        GizmoStateChanged?.Invoke();
    }

    public void SetGhostAxisPreset(Vector3 axisZ)
    {
        if (!HasGhostPreview) return;
        _ghostAxisZ = Vector3.Normalize(axisZ);
        GhostAxisSummary = FormatVec3(_ghostAxisZ);
        EmitGhostPreview();
    }

    public void ApplyGhostOffsetInput()
    {
        if (_suppressEditorSync || !HasGhostPreview) return;
        var off = new Vector3(ParseDouble(GhostOffsetXText, 0), ParseDouble(GhostOffsetYText, 0), ParseDouble(GhostOffsetZText, 0));
        var org = _ghostRefOrigin + off;
        _suppressEditorSync = true;
        GhostOriginXText = org.X.ToString("F2", CultureInfo.InvariantCulture);
        GhostOriginYText = org.Y.ToString("F2", CultureInfo.InvariantCulture);
        GhostOriginZText = org.Z.ToString("F2", CultureInfo.InvariantCulture);
        _suppressEditorSync = false;
        EmitGhostPreview();
    }

    public void ApplyGhostOriginInput()
    {
        if (_suppressEditorSync || !HasGhostPreview) return;
        var org = ParseGhostOrigin();
        var off = org - _ghostRefOrigin;
        _suppressEditorSync = true;
        GhostOffsetXText = off.X.ToString("F2", CultureInfo.InvariantCulture);
        GhostOffsetYText = off.Y.ToString("F2", CultureInfo.InvariantCulture);
        GhostOffsetZText = off.Z.ToString("F2", CultureInfo.InvariantCulture);
        _suppressEditorSync = false;
        EmitGhostPreview();
    }

    public void NotifyGhostDimsChanged() => EmitGhostPreview();

    public void CommitGhostPrimitive()
    {
        if (!HasGhostPreview) return;
        try
        {
            var spec = BuildCurrentPrimitiveSpec();
            int newNodeId = _session.AddPrimitive(spec);
            int finalNodeId = newNodeId;

            if (GhostCombineIndex is 1 or 2)
            {
                int targetId = FindBooleanTargetNode(newNodeId);
                if (targetId > 0)
                {
                    var op = GhostCombineIndex == 1 ? BooleanOpKind.Fuse : BooleanOpKind.Cut;
                    finalNodeId = _session.BooleanOp(targetId, newNodeId, op, keepTools: false);
                    ClearUndoHistory(); // Boolean replaces topology across nodes
                    StatusMessage = $"已完成布尔 {(op == BooleanOpKind.Fuse ? "合并 (Fuse)" : "切除 (Cut)")}，生成节点 #{finalNodeId}";
                }
                else
                {
                    PushUndo(new AddPrimitiveAction(spec, newNodeId, $"添加 {FormatPrimitiveName(spec.Kind)}"));
                    StatusMessage = $"已添加 {FormatPrimitiveName(spec.Kind)} #{newNodeId}（无其他 B-Rep 目标实体可供布尔运算）";
                }
            }
            else
            {
                PushUndo(new AddPrimitiveAction(spec, newNodeId, $"添加 {FormatPrimitiveName(spec.Kind)}"));
                StatusMessage = $"已精确落位并提交 {FormatPrimitiveName(spec.Kind)} #{newNodeId} 至 ({spec.Origin.X:F1}, {spec.Origin.Y:F1}, {spec.Origin.Z:F1})";
            }

            HasGhostPreview = false;
            IsGhostPickMode = false;
            GhostBannerText = string.Empty;
            GhostPreviewChanged?.Invoke(null);
            RefreshSceneFromSession(resetCamera: AssemblyNodes.Count == 0, selectNodeId: finalNodeId);
        }
        catch (Exception ex)
        {
            StatusMessage = $"创建基元失败: {ex.Message}";
        }
    }

    public void CancelGhostPreview()
    {
        if (!HasGhostPreview) return;
        HasGhostPreview = false;
        IsGhostPickMode = false;
        GhostBannerText = string.Empty;
        GhostPreviewChanged?.Invoke(null);
        GizmoStateChanged?.Invoke();
        StatusMessage = "已取消基元创建预览";
    }

    public void SelectNode(int nodeId)
    {
        if (nodeId <= 0)
        {
            SelectedNodeId = 0;
            HasSelectedNode = false;
            _selectedNodeSnapshot = null;
            SelectedNodeName = string.Empty;
            SelectedNodeTag = string.Empty;
            HasNurbsWarning = false;
            GizmoStateChanged?.Invoke();
            return;
        }

        try
        {
            var snap = _session.GetNodeInfo(nodeId);
            _selectedNodeSnapshot = snap;
            SelectedNodeId = nodeId;
            HasSelectedNode = true;

            var vm = AssemblyNodes.FirstOrDefault(n => n.NodeId == nodeId);
            SelectedNodeName = vm?.Name ?? $"Node #{nodeId}";
            SelectedNodeTag = snap.IsMeshOnly ? "纯网格 STL" : (snap.IsParametric ? "L1 参数基元" : "L2 导入实体");

            _suppressEditorSync = true;
            ScaleX = snap.Transform.Scale.X;
            ScaleY = snap.Transform.Scale.Y;
            ScaleZ = snap.Transform.Scale.Z;

            var size = snap.BBoxMax - snap.BBoxMin;
            TargetSizeXText = size.X.ToString("F2", CultureInfo.InvariantCulture);
            TargetSizeYText = size.Y.ToString("F2", CultureInfo.InvariantCulture);
            TargetSizeZText = size.Z.ToString("F2", CultureInfo.InvariantCulture);

            TranslateXText = snap.Transform.Translation.X.ToString("F2", CultureInfo.InvariantCulture);
            TranslateYText = snap.Transform.Translation.Y.ToString("F2", CultureInfo.InvariantCulture);
            TranslateZText = snap.Transform.Translation.Z.ToString("F2", CultureInfo.InvariantCulture);

            bool nonUniform = Math.Abs(ScaleX - ScaleY) > 1e-4 || Math.Abs(ScaleY - ScaleZ) > 1e-4;
            HasNurbsWarning = !snap.IsParametric && !snap.IsMeshOnly && nonUniform;
            _suppressEditorSync = false;

            GizmoStateChanged?.Invoke();
        }
        catch
        {
            SelectNode(0);
        }
    }

    public Vector3 GetSelectedNodePivotWorld()
    {
        if (_selectedNodeSnapshot == null) return Vector3.Zero;
        return ComputePivot(_selectedNodeSnapshot.BBoxMin, _selectedNodeSnapshot.BBoxMax, CurrentPivotMode);
    }

    public Vector3 GetSelectedNodeSize()
    {
        if (_selectedNodeSnapshot == null) return new Vector3(50f, 50f, 50f);
        var s = _selectedNodeSnapshot.BBoxMax - _selectedNodeSnapshot.BBoxMin;
        return new Vector3(MathF.Max(s.X, 1e-3f), MathF.Max(s.Y, 1e-3f), MathF.Max(s.Z, 1e-3f));
    }

    public void ApplyGizmoDragCommitted(GizmoDragResult drag)
    {
        if (_selectedNodeSnapshot == null || drag.NodeId != SelectedNodeId) return;
        var before = _selectedNodeSnapshot.Transform;
        var basePivot = ComputePivot(_selectedNodeSnapshot.BaseBBoxMin, _selectedNodeSnapshot.BaseBBoxMax, CurrentPivotMode);

        TransformSpec after;
        string actionDesc;
        if (drag.Mode == GizmoMode.Translate)
        {
            after = before with { Translation = before.Translation + drag.DeltaTranslation };
            string snapInfo = string.IsNullOrEmpty(drag.SnapNote) ? "" : $" [磁吸 {drag.SnapNote}]";
            actionDesc = $"平移 {SelectedNodeName}{snapInfo}";
        }
        else
        {
            var newScale = new Vector3(
                MathF.Max(0.01f, before.Scale.X * drag.ScaleFactor.X),
                MathF.Max(0.01f, before.Scale.Y * drag.ScaleFactor.Y),
                MathF.Max(0.01f, before.Scale.Z * drag.ScaleFactor.Z));
            // Keep current visual pivot fixed while scaling from base_shape
            var curPivot = ComputePivot(_selectedNodeSnapshot.BBoxMin, _selectedNodeSnapshot.BBoxMax, CurrentPivotMode);
            var effectivePivot = CurrentPivotMode == PivotMode.WorldOrigin ? Vector3.Zero : basePivot;
            // Adjust translation so curPivot remains anchored if user already translated before scaling
            var nextTrans = before.Translation;
            if (CurrentPivotMode == PivotMode.WorldOrigin)
            {
                nextTrans = before.Translation * drag.ScaleFactor;
            }
            after = before with { Scale = newScale, Pivot = effectivePivot, Translation = nextTrans };
            actionDesc = $"缩放 {SelectedNodeName} ({newScale.X:F2}×{newScale.Y:F2}×{newScale.Z:F2})";
        }

        CommitNodeTransformInternal(drag.NodeId, before, after, actionDesc);
    }

    public void CommitTransformFromEditor()
    {
        if (_selectedNodeSnapshot == null || SelectedNodeId <= 0) return;
        var before = _selectedNodeSnapshot.Transform;
        var pivot = ComputePivot(_selectedNodeSnapshot.BaseBBoxMin, _selectedNodeSnapshot.BaseBBoxMax, CurrentPivotMode);
        var newScale = new Vector3(
            MathF.Max(0.01f, (float)ScaleX),
            MathF.Max(0.01f, (float)ScaleY),
            MathF.Max(0.01f, (float)ScaleZ));
        var newTrans = new Vector3(
            ParseDouble(TranslateXText, before.Translation.X),
            ParseDouble(TranslateYText, before.Translation.Y),
            ParseDouble(TranslateZText, before.Translation.Z));
        var after = new TransformSpec(newTrans, before.Rotation, newScale, pivot);

        CommitNodeTransformInternal(SelectedNodeId, before, after, $"变换 {SelectedNodeName}");
    }

    public void ApplyTargetSizeFromEditor(int axisIndex)
    {
        if (_suppressEditorSync || _selectedNodeSnapshot == null) return;
        var baseSize = _selectedNodeSnapshot.BaseBBoxMax - _selectedNodeSnapshot.BaseBBoxMin;
        float baseDim = axisIndex == 0 ? baseSize.X : axisIndex == 1 ? baseSize.Y : baseSize.Z;
        if (baseDim < 1e-4f) return;

        string text = axisIndex == 0 ? TargetSizeXText : axisIndex == 1 ? TargetSizeYText : TargetSizeZText;
        float targetMm = MathF.Max(0.1f, ParseDouble(text, baseDim));
        double newScale = Math.Clamp(targetMm / baseDim, 0.01, 100.0);

        _suppressEditorSync = true;
        if (LockUniformScale)
        {
            ScaleX = newScale; ScaleY = newScale; ScaleZ = newScale;
        }
        else if (axisIndex == 0) ScaleX = newScale;
        else if (axisIndex == 1) ScaleY = newScale;
        else ScaleZ = newScale;
        _suppressEditorSync = false;

        CommitTransformFromEditor();
    }

    public void ResetSelectedNodeTransform()
    {
        if (_selectedNodeSnapshot == null || SelectedNodeId <= 0) return;
        CommitNodeTransformInternal(SelectedNodeId, _selectedNodeSnapshot.Transform, TransformSpec.Identity, $"重置 {SelectedNodeName} 变换");
    }

    public void DuplicateSelectedNode()
    {
        if (SelectedNodeId <= 0) return;
        try
        {
            int srcId = SelectedNodeId;
            int newId = _session.DuplicateNode(srcId);
            // Offset duplicate slightly so user immediately sees it
            var info = _session.GetNodeInfo(newId);
            float shift = Math.Clamp(_sceneScale * 0.15f, 10f, 50f);
            var shifted = info.Transform with { Translation = info.Transform.Translation + new Vector3(shift, 0f, 0f) };
            _session.SetNodeTransform(newId, shifted);

            PushUndo(new DuplicateNodeAction(srcId, newId, $"复制节点 #{srcId}"));
            RefreshSceneFromSession(resetCamera: false, selectNodeId: newId, statusOverride: $"已复制为节点 #{newId}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"复制失败: {ex.Message}";
        }
    }

    public void DeleteSelectedNode()
    {
        if (SelectedNodeId <= 0) return;
        try
        {
            int id = SelectedNodeId;
            string name = SelectedNodeName;
            _session.DeleteNode(id);
            ClearUndoHistory();
            RefreshSceneFromSession(resetCamera: false, selectNodeId: 0, statusOverride: $"已删除节点 {name}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"删除失败: {ex.Message}";
        }
    }

    public void RunBooleanOnSelected(BooleanOpKind op)
    {
        if (SelectedNodeId <= 0)
        {
            StatusMessage = "请先在装配树选中作为刀具/第二实体的 B-Rep 节点";
            return;
        }
        int otherId = FindBooleanTargetNode(SelectedNodeId);
        if (otherId <= 0)
        {
            StatusMessage = "布尔运算需要场景中至少存在两个 B-Rep 实体节点";
            return;
        }

        try
        {
            int resId = _session.BooleanOp(otherId, SelectedNodeId, op, keepTools: false);
            ClearUndoHistory();
            string opName = op switch { BooleanOpKind.Fuse => "合并 (Fuse)", BooleanOpKind.Cut => "切除 (Cut)", _ => "求交 (Common)" };
            RefreshSceneFromSession(resetCamera: false, selectNodeId: resId, statusOverride: $"布尔 {opName} 完成 → 节点 #{resId}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"布尔运算失败: {ex.Message}";
        }
    }

    public void Undo()
    {
        if (_undoStack.Count == 0) return;
        var action = _undoStack.Pop();
        try
        {
            action.Undo(_session);
            _redoStack.Push(action);
            UpdateUndoFlags();
            RefreshSceneFromSession(resetCamera: false, statusOverride: $"已撤销: {action.Description}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"撤销失败: {ex.Message}";
            ClearUndoHistory();
        }
    }

    public void Redo()
    {
        if (_redoStack.Count == 0) return;
        var action = _redoStack.Pop();
        try
        {
            action.Redo(_session);
            _undoStack.Push(action);
            UpdateUndoFlags();
            RefreshSceneFromSession(resetCamera: false, statusOverride: $"已重做: {action.Description}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"重做失败: {ex.Message}";
            ClearUndoHistory();
        }
    }

    public (bool HasBRep, bool HasMesh) InspectExportEligibility()
    {
        bool hasBrep = false, hasMesh = false;
        foreach (var n in AssemblyNodes)
        {
            if (ExportVisibleOnly && !n.IsVisible) continue;
            if (n.IsMeshOnly) hasMesh = true;
            else hasBrep = true;
        }
        return (hasBrep, hasMesh);
    }

    public void ExportModelToFile(string path, bool skipMeshNodes = false)
    {
        var opts = new ExportOptions
        {
            VisibleOnly = ExportVisibleOnly ? 1 : 0,
            SkipMeshNodes = skipMeshNodes ? 1 : 0,
            LinearDeflection = 0.1,
            AngularDeflection = 0.5
        };
        _session.ExportModel(path, opts);
        StatusMessage = $"已导出数模至 {Path.GetFileName(path)}（已烘焙全部缩放变换）";
    }

    public void HandleEntityPicked(EntityRef entity)
    {
        if (entity.Kind == EntityKind.Solid && entity.Id > 0)
        {
            SelectNode(entity.Id);
            SelectionChanged?.Invoke(default, default);
            StatusMessage = $"已选中实体 {SelectedNodeName}（可拖动 3D Gizmo 或在右侧面板调整缩放与位置）";
            return;
        }

        if (entity.Kind == EntityKind.None || entity.Id <= 0)
        {
            InspectorRows.Clear();
            SelectionSummary = "未命中几何实体";
            SelectionChanged?.Invoke(default, default);
            return;
        }

        // Switch right panel back to B-Rep inspector when picking vertex/edge/face
        if (HasSelectedNode && ActiveMeasureMode == MeasureMode.None)
        {
            SelectNode(0);
        }

        InspectEntity(entity);

        if (ActiveMeasureMode == MeasureMode.None)
        {
            SelectionChanged?.Invoke(entity, default);
            return;
        }

        if (_measureFirstEntity.Kind == EntityKind.None)
        {
            _measureFirstEntity = entity;
            SelectionChanged?.Invoke(entity, default);
            var label = FormatEntityName(entity);
            MeasureBannerText = ActiveMeasureMode == MeasureMode.MinDistance
                ? $"最短距离：已选实体 A ({label})，请单击第二个点、边或面..."
                : $"夹角测量：已选实体 A ({label})，请单击第二个面或边...";
        }
        else
        {
            var first = _measureFirstEntity;
            _measureFirstEntity = default;
            SelectionChanged?.Invoke(first, entity);

            try
            {
                if (ActiveMeasureMode == MeasureMode.MinDistance)
                {
                    var res = _session.MeasureMinDistance(first, entity);
                    Vector3 pa, pb;
                    double dx, dy, dz;
                    unsafe
                    {
                        pa = new Vector3((float)res.PointA[0], (float)res.PointA[1], (float)res.PointA[2]);
                        pb = new Vector3((float)res.PointB[0], (float)res.PointB[1], (float)res.PointB[2]);
                        dx = res.Delta[0]; dy = res.Delta[1]; dz = res.Delta[2];
                    }

                    string summary = $"{res.Distance:F3} mm";
                    string detail = $"{FormatEntityName(first)} ↔ {FormatEntityName(entity)}  (ΔX={dx:F2}, ΔY={dy:F2}, ΔZ={dz:F2})";
                    Measurements.Insert(0, new MeasurementRecord("最短距离", summary, detail));
                    MeasurementLineAdded?.Invoke(new MeasurementOverlayLine(pa, pb, summary));
                    StatusMessage = $"最短距离: {summary} — {detail}";
                }
                else if (ActiveMeasureMode == MeasureMode.Angle)
                {
                    var res = _session.MeasureAngle(first, entity);
                    string summary = $"{res.Degrees:F2}°";
                    string detail = $"{FormatEntityName(first)} ∠ {FormatEntityName(entity)} ({res.Radians:F4} rad)";
                    Measurements.Insert(0, new MeasurementRecord("夹角", summary, detail));
                    StatusMessage = $"夹角: {summary} — {detail}";
                }
            }
            catch (CadKernelException ex)
            {
                StatusMessage = $"测量失败: {ex.Message}";
            }

            MeasureBannerText = ActiveMeasureMode == MeasureMode.MinDistance
                ? "最短距离模式：请单击两个点、边或面进行下一次测量"
                : "夹角测量模式：请单击两个面或边进行下一次测量";
        }
    }

    public void MeasureWholeModelMassProps()
    {
        try
        {
            var props = _session.MeasureMassProps();
            double cx, cy, cz;
            unsafe
            {
                cx = props.CenterOfMass[0];
                cy = props.CenterOfMass[1];
                cz = props.CenterOfMass[2];
            }
            string summary = $"{props.Volume:F2} mm³";
            string detail = $"表面积 {props.SurfaceArea:F2} mm² | 重心 ({cx:F2}, {cy:F2}, {cz:F2})";
            Measurements.Insert(0, new MeasurementRecord("体积与面积", summary, detail));
            StatusMessage = $"模型体积: {summary}，{detail}";
        }
        catch (CadKernelException ex)
        {
            StatusMessage = $"无法计算体积属性: {ex.Message}";
        }
    }

    public void SetMeasureMode(MeasureMode mode)
    {
        ActiveMeasureMode = ActiveMeasureMode == mode ? MeasureMode.None : mode;
        _measureFirstEntity = default;
        MeasureBannerText = ActiveMeasureMode switch
        {
            MeasureMode.MinDistance => "最短距离模式：请依次单击两个点、边或面",
            MeasureMode.Angle => "夹角测量模式：请依次单击两个面或边（支持平面、圆柱/圆锥轴线、直线/圆弧）",
            _ => string.Empty
        };
    }

    public void ClearMeasurements()
    {
        Measurements.Clear();
        _measureFirstEntity = default;
        MeasurementLinesCleared?.Invoke();
        StatusMessage = "已清空测量记录";
    }

    public string ExportMeasurementsCsv()
    {
        var lines = new List<string> { "类型,数值,详情" };
        foreach (var m in Measurements)
        {
            lines.Add($"\"{m.Kind}\",\"{m.Summary}\",\"{m.Detail.Replace("\"", "\"\"")}\"");
        }
        return string.Join(Environment.NewLine, lines);
    }

    public IEnumerable<int> CollectHiddenFaceIds()
    {
        var hidden = new HashSet<int>();
        void Walk(AssemblyNodeViewModel node)
        {
            if (!node.IsVisible)
            {
                foreach (var fid in node.FaceIds) hidden.Add(fid);
            }
            foreach (var c in node.Children) Walk(c);
        }
        foreach (var root in AssemblyNodes) Walk(root);
        return hidden;
    }

    public IEnumerable<int> CollectHiddenNodeIds()
    {
        foreach (var node in AssemblyNodes)
        {
            if (!node.IsVisible && node.NodeId > 0)
            {
                yield return node.NodeId;
            }
        }
    }

    private void HandleScaleSliderChanged(int axisIdx, double value)
    {
        if (_suppressEditorSync || _selectedNodeSnapshot == null || SelectedNodeId <= 0) return;
        double clamped = Math.Clamp(value, 0.05, 10.0);

        _suppressEditorSync = true;
        if (LockUniformScale)
        {
            ScaleX = clamped; ScaleY = clamped; ScaleZ = clamped;
        }
        var baseSize = _selectedNodeSnapshot.BaseBBoxMax - _selectedNodeSnapshot.BaseBBoxMin;
        TargetSizeXText = (baseSize.X * ScaleX).ToString("F2", CultureInfo.InvariantCulture);
        TargetSizeYText = (baseSize.Y * ScaleY).ToString("F2", CultureInfo.InvariantCulture);
        TargetSizeZText = (baseSize.Z * ScaleZ).ToString("F2", CultureInfo.InvariantCulture);
        _suppressEditorSync = false;

        // 60fps GPU uModel preview relative to current committed scale!
        var curS = _selectedNodeSnapshot.Transform.Scale;
        var ratio = new Vector3(
            (float)(ScaleX / Math.Max(curS.X, 1e-4f)),
            (float)(ScaleY / Math.Max(curS.Y, 1e-4f)),
            (float)(ScaleZ / Math.Max(curS.Z, 1e-4f)));
        var pivot = GetSelectedNodePivotWorld();
        var previewMat = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateScale(ratio) * Matrix4x4.CreateTranslation(pivot);
        NodePreviewMatrixChanged?.Invoke(SelectedNodeId, previewMat);
    }

    private void CommitNodeTransformInternal(int nodeId, TransformSpec before, TransformSpec after, string desc)
    {
        try
        {
            _session.SetNodeTransform(nodeId, after);
            PushUndo(new TransformNodeAction(nodeId, before, after, desc));
            RefreshSceneFromSession(resetCamera: false, selectNodeId: nodeId, statusOverride: $"已提交 B-Rep 变换: {desc}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"变换失败: {ex.Message}";
            SelectNode(nodeId);
        }
    }

    private void EmitGhostPreview()
    {
        if (!HasGhostPreview)
        {
            GhostPreviewChanged?.Invoke(null);
            return;
        }
        var spec = BuildCurrentPrimitiveSpec();
        var color = GhostCombineIndex switch
        {
            1 => new Vector4(0.20f, 0.83f, 0.60f, 0.52f), // Fuse emerald
            2 => new Vector4(0.97f, 0.44f, 0.44f, 0.52f), // Cut coral
            _ => new Vector4(0.22f, 0.74f, 0.97f, 0.52f)  // New sky blue
        };
        GhostPreviewChanged?.Invoke(new GhostPreviewSpec(
            spec.Kind,
            (float)spec.Dim0,
            (float)spec.Dim1,
            (float)spec.Dim2,
            spec.Origin,
            spec.AxisZ,
            spec.AnchorMode,
            color));
    }

    private PrimitiveSpec BuildCurrentPrimitiveSpec()
    {
        double d0 = Math.Max(0.1, ParseDouble(GhostDim0Text, 20));
        double d1 = Math.Max(0.0, ParseDouble(GhostDim1Text, 20));
        double d2 = Math.Max(0.1, ParseDouble(GhostDim2Text, 20));
        if (GhostKind != PrimitiveKind.Cone && d1 < 0.1) d1 = 0.1;

        Vector4 color = GhostKind switch
        {
            PrimitiveKind.Box => new Vector4(0.38f, 0.65f, 0.98f, 1f),
            PrimitiveKind.Cylinder => new Vector4(0.22f, 0.64f, 0.94f, 1f),
            PrimitiveKind.Cone => new Vector4(0.20f, 0.78f, 0.56f, 1f),
            PrimitiveKind.Sphere => new Vector4(0.95f, 0.74f, 0.22f, 1f),
            _ => new Vector4(0.74f, 0.44f, 0.94f, 1f)
        };

        return new PrimitiveSpec(
            GhostKind,
            d0, d1, d2, 0.0,
            ParseGhostOrigin(),
            _ghostAxisZ,
            Vector3.Zero,
            GhostAnchorIndex == 1 ? AnchorMode.BodyCenter : AnchorMode.BottomCenter,
            color,
            null);
    }

    private int FindBooleanTargetNode(int excludeNodeId)
    {
        if (SelectedNodeId > 0 && SelectedNodeId != excludeNodeId)
        {
            var sel = AssemblyNodes.FirstOrDefault(n => n.NodeId == SelectedNodeId && !n.IsMeshOnly);
            if (sel != null) return sel.NodeId;
        }
        var first = AssemblyNodes.FirstOrDefault(n => n.NodeId != excludeNodeId && !n.IsMeshOnly && n.IsVisible);
        return first?.NodeId ?? 0;
    }

    private void SetGhostOriginAndZeroOffset(Vector3 pos)
    {
        GhostOriginXText = pos.X.ToString("F2", CultureInfo.InvariantCulture);
        GhostOriginYText = pos.Y.ToString("F2", CultureInfo.InvariantCulture);
        GhostOriginZText = pos.Z.ToString("F2", CultureInfo.InvariantCulture);
        GhostOffsetXText = "0.0";
        GhostOffsetYText = "0.0";
        GhostOffsetZText = "0.0";
    }

    private Vector3 ParseGhostOrigin() => new(
        ParseDouble(GhostOriginXText, 0),
        ParseDouble(GhostOriginYText, 0),
        ParseDouble(GhostOriginZText, 0));

    private static Vector3 ComputePivot(Vector3 bmin, Vector3 bmax, PivotMode mode) => mode switch
    {
        PivotMode.WorldOrigin => Vector3.Zero,
        PivotMode.BoundingBoxCenter => (bmin + bmax) * 0.5f,
        _ => new Vector3((bmin.X + bmax.X) * 0.5f, (bmin.Y + bmax.Y) * 0.5f, bmin.Z)
    };

    private static float ParseDouble(string? s, double fallback) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v)
            ? (float)v
            : (float)fallback;

    private static string FormatVec3(Vector3 v) => $"({v.X:F2}, {v.Y:F2}, {v.Z:F2})";

    private static string FormatPrimitiveName(PrimitiveKind k) => k switch
    {
        PrimitiveKind.Box => "长方体",
        PrimitiveKind.Cylinder => "圆柱体",
        PrimitiveKind.Cone => "圆锥/圆台",
        PrimitiveKind.Sphere => "球体",
        PrimitiveKind.Torus => "圆环",
        _ => "基元"
    };

    private void PushUndo(IUndoableAction action)
    {
        _undoStack.Push(action);
        _redoStack.Clear();
        UpdateUndoFlags();
    }

    private void ClearUndoHistory()
    {
        _undoStack.Clear();
        _redoStack.Clear();
        UpdateUndoFlags();
    }

    private void UpdateUndoFlags()
    {
        CanUndo = _undoStack.Count > 0;
        CanRedo = _redoStack.Count > 0;
    }

    private void InspectEntity(EntityRef entity)
    {
        InspectorRows.Clear();
        if (entity.Kind == EntityKind.Face)
        {
            var info = _session.InspectFace(entity.Id);
            SelectionSummary = $"面 #{info.FaceId} — {FormatSurfaceType(info.SurfaceType)}";
            InspectorRows.Add(new PropertyRow("实体编号", $"Face #{info.FaceId}"));
            InspectorRows.Add(new PropertyRow("曲面类型", FormatSurfaceType(info.SurfaceType)));
            InspectorRows.Add(new PropertyRow("表面积", $"{info.Area:F3} mm²"));

            unsafe
            {
                if (info.Radius > 0)
                {
                    InspectorRows.Add(new PropertyRow("主半径 (R)", $"{info.Radius:F4} mm"));
                    InspectorRows.Add(new PropertyRow("直径 (Ø)", $"{info.Radius * 2.0:F4} mm"));
                }
                if (info.MinorRadius > 0)
                {
                    InspectorRows.Add(new PropertyRow("次半径 (r)", $"{info.MinorRadius:F4} mm"));
                }
                if (info.SurfaceType == SurfaceType.Cone)
                {
                    InspectorRows.Add(new PropertyRow("半顶角", $"{info.SemiAngle * 180.0 / Math.PI:F3}°"));
                }
                if (info.SurfaceType is SurfaceType.Plane or SurfaceType.Cylinder or SurfaceType.Cone or SurfaceType.Torus)
                {
                    InspectorRows.Add(new PropertyRow("法向 / 轴向", $"({info.AxisDir[0]:F3}, {info.AxisDir[1]:F3}, {info.AxisDir[2]:F3})"));
                }
                InspectorRows.Add(new PropertyRow(
                    info.SurfaceType == SurfaceType.Mesh ? "包围盒中心" : "特征原点",
                    $"({info.Location[0]:F2}, {info.Location[1]:F2}, {info.Location[2]:F2})"));
                InspectorRows.Add(new PropertyRow("包围盒尺寸",
                    $"{info.BBoxMax[0] - info.BBoxMin[0]:F2} × {info.BBoxMax[1] - info.BBoxMin[1]:F2} × {info.BBoxMax[2] - info.BBoxMin[2]:F2} mm"));
            }
        }
        else if (entity.Kind == EntityKind.Edge)
        {
            var info = _session.InspectEdge(entity.Id);
            SelectionSummary = $"边 #{info.EdgeId} — {FormatCurveType(info.CurveType)}";
            InspectorRows.Add(new PropertyRow("实体编号", $"Edge #{info.EdgeId}"));
            InspectorRows.Add(new PropertyRow("曲线类型", FormatCurveType(info.CurveType)));
            InspectorRows.Add(new PropertyRow("曲线长度", $"{info.Length:F4} mm"));
            InspectorRows.Add(new PropertyRow("是否闭合", info.IsClosed != 0 ? "是" : "否"));

            unsafe
            {
                if (info.Radius > 0)
                {
                    InspectorRows.Add(new PropertyRow("半径 (R)", $"{info.Radius:F4} mm"));
                    InspectorRows.Add(new PropertyRow("直径 (Ø)", $"{info.Radius * 2.0:F4} mm"));
                    InspectorRows.Add(new PropertyRow("圆心", $"({info.Center[0]:F2}, {info.Center[1]:F2}, {info.Center[2]:F2})"));
                }
                if (info.MinorRadius > 0)
                {
                    InspectorRows.Add(new PropertyRow("短半轴", $"{info.MinorRadius:F4} mm"));
                }
                if (info.CurveType is CurveType.Line or CurveType.Circle or CurveType.Ellipse)
                {
                    InspectorRows.Add(new PropertyRow("方向 / 法向", $"({info.AxisDir[0]:F3}, {info.AxisDir[1]:F3}, {info.AxisDir[2]:F3})"));
                }
                InspectorRows.Add(new PropertyRow("起点", $"({info.StartPt[0]:F2}, {info.StartPt[1]:F2}, {info.StartPt[2]:F2})"));
                InspectorRows.Add(new PropertyRow("终点", $"({info.EndPt[0]:F2}, {info.EndPt[1]:F2}, {info.EndPt[2]:F2})"));
            }
        }
        else if (entity.Kind == EntityKind.Vertex)
        {
            var info = _session.InspectVertex(entity.Id);
            SelectionSummary = $"顶点 #{info.VertexId} — B-Rep 顶点 (Vertex)";
            InspectorRows.Add(new PropertyRow("实体编号", $"Vertex #{info.VertexId}"));
            InspectorRows.Add(new PropertyRow("实体类型", "顶点 (Vertex)"));
            unsafe
            {
                InspectorRows.Add(new PropertyRow("X 坐标", $"{info.Position[0]:F4} mm"));
                InspectorRows.Add(new PropertyRow("Y 坐标", $"{info.Position[1]:F4} mm"));
                InspectorRows.Add(new PropertyRow("Z 坐标", $"{info.Position[2]:F4} mm"));
                InspectorRows.Add(new PropertyRow("三维坐标", $"({info.Position[0]:F3}, {info.Position[1]:F3}, {info.Position[2]:F3})"));
            }
            InspectorRows.Add(new PropertyRow("拓扑公差", $"{info.Tolerance:G4} mm"));
            InspectorRows.Add(new PropertyRow("关联边数", $"{info.IncidentEdgeCount} 条"));
            InspectorRows.Add(new PropertyRow("关联面数", $"{info.IncidentFaceCount} 个"));
        }
    }

    private void RebuildAssemblyTree(string json)
    {
        _suppressVisibilityCallbacks = true;
        AssemblyNodes.Clear();
        if (!string.IsNullOrWhiteSpace(json))
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("children", out var children))
            {
                foreach (var child in children.EnumerateArray())
                {
                    AssemblyNodes.Add(ParseAssemblyNode(child));
                }
            }
        }
        _suppressVisibilityCallbacks = false;
    }

    private AssemblyNodeViewModel ParseAssemblyNode(JsonElement el)
    {
        int nodeId = el.TryGetProperty("nodeId", out var nid) ? nid.GetInt32() : 0;
        string name = el.TryGetProperty("name", out var n) ? n.GetString() ?? "Part" : "Part";
        string kind = el.TryGetProperty("kind", out var k) ? k.GetString() ?? "part" : "part";
        bool visible = !el.TryGetProperty("visible", out var v) || v.GetBoolean();
        bool isParam = el.TryGetProperty("isParametric", out var ip) && ip.GetBoolean();
        bool isMesh = el.TryGetProperty("isMeshOnly", out var im) && im.GetBoolean();

        IBrush brush = Brushes.SteelBlue;
        if (el.TryGetProperty("color", out var col) && col.ValueKind == JsonValueKind.Array && col.GetArrayLength() >= 3)
        {
            byte r = (byte)Math.Clamp(col[0].GetDouble() * 255.0, 0, 255);
            byte g = (byte)Math.Clamp(col[1].GetDouble() * 255.0, 0, 255);
            byte b = (byte)Math.Clamp(col[2].GetDouble() * 255.0, 0, 255);
            brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        }

        var faceIds = new List<int>();
        if (el.TryGetProperty("faceIds", out var fids) && fids.ValueKind == JsonValueKind.Array)
        {
            foreach (var fid in fids.EnumerateArray()) faceIds.Add(fid.GetInt32());
        }

        var node = new AssemblyNodeViewModel
        {
            NodeId = nodeId,
            Name = name,
            Kind = kind,
            IsParametric = isParam,
            IsMeshOnly = isMesh,
            ColorBrush = brush,
            FaceIds = faceIds.ToArray(),
            IsVisible = visible
        };

        node.VisibilityChanged += changed =>
        {
            if (_suppressVisibilityCallbacks) return;
            if (changed.NodeId > 0)
            {
                try { _session.SetNodeMeta(changed.NodeId, visible: changed.IsVisible); } catch { }
            }
            VisibilityUpdated?.Invoke();
        };

        if (el.TryGetProperty("children", out var kids) && kids.ValueKind == JsonValueKind.Array)
        {
            foreach (var kid in kids.EnumerateArray())
            {
                node.Children.Add(ParseAssemblyNode(kid));
            }
        }

        return node;
    }

    private static string FormatEntityName(EntityRef e) => e.Kind switch
    {
        EntityKind.Face => $"Face #{e.Id}",
        EntityKind.Edge => $"Edge #{e.Id}",
        EntityKind.Vertex => $"Vertex #{e.Id}",
        EntityKind.Solid => $"Body #{e.Id}",
        _ => $"Entity #{e.Id}"
    };

    private static string FormatSurfaceType(SurfaceType t) => t switch
    {
        SurfaceType.Plane => "平面 (Plane)",
        SurfaceType.Cylinder => "圆柱面 (Cylinder)",
        SurfaceType.Cone => "圆锥面 (Cone)",
        SurfaceType.Sphere => "球面 (Sphere)",
        SurfaceType.Torus => "环面 (Torus)",
        SurfaceType.Bezier => "Bezier 曲面",
        SurfaceType.BSpline => "B-Spline 自由曲面",
        SurfaceType.Revolution => "旋转面 (Revolution)",
        SurfaceType.Extrusion => "拉伸面 (Extrusion)",
        SurfaceType.Offset => "偏置面 (Offset)",
        SurfaceType.Mesh => "三角网格 (Mesh)",
        _ => "其他曲面 (Other)"
    };

    private static string FormatCurveType(CurveType t) => t switch
    {
        CurveType.Line => "直线 (Line)",
        CurveType.Circle => "圆 / 圆弧 (Circle)",
        CurveType.Ellipse => "椭圆 (Ellipse)",
        CurveType.Hyperbola => "双曲线 (Hyperbola)",
        CurveType.Parabola => "抛物线 (Parabola)",
        CurveType.Bezier => "Bezier 曲线",
        CurveType.BSpline => "B-Spline 样条曲线",
        CurveType.Offset => "偏置曲线 (Offset)",
        _ => "其他曲线 (Other)"
    };

    public void Dispose()
    {
        _session.Dispose();
    }
}
