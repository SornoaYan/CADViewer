using System.Collections.ObjectModel;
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
    public string Name { get; init; } = "Node";
    public string Kind { get; init; } = "part";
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

public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly CadSession _session = new();
    private EntityRef _measureFirstEntity;

    public ObservableCollection<AssemblyNodeViewModel> AssemblyNodes { get; } = [];
    public ObservableCollection<PropertyRow> InspectorRows { get; } = [];
    public ObservableCollection<MeasurementRecord> Measurements { get; } = [];

    [ObservableProperty] private string _windowTitle = "CADViewer — STEP B-Rep 查看器";
    [ObservableProperty] private string _statusStats = "未加载模型";
    [ObservableProperty] private string _statusMessage = "请点击「打开 STEP」或「内置示例」加载数模";
    [ObservableProperty] private string _cameraModeText = "透视";
    [ObservableProperty] private string _selectionSummary = "单击 3D 模型上的点、边或面以查看 B-Rep 属性";
    [ObservableProperty] private bool _isFreeFilter = true;
    [ObservableProperty] private bool _isVertexFilter;
    [ObservableProperty] private bool _isEdgeFilter;
    [ObservableProperty] private bool _isFaceFilter;
    [ObservableProperty] private bool _isShadedMode = true;
    [ObservableProperty] private bool _isWireframeMode;
    [ObservableProperty] private bool _isColorByFaceTypeMode;
    [ObservableProperty] private MeasureMode _activeMeasureMode = MeasureMode.None;
    [ObservableProperty] private string _measureBannerText = string.Empty;

    public bool HasMeasureBanner => !string.IsNullOrEmpty(MeasureBannerText);

    partial void OnMeasureBannerTextChanged(string value) => OnPropertyChanged(nameof(HasMeasureBanner));

    public event Action<FaceMeshData, EdgeLinesData, VertexPointsData, Vector3, Vector3>? ModelLoaded;
    public event Action<EntityRef, EntityRef>? SelectionChanged;
    public event Action<MeasurementOverlayLine>? MeasurementLineAdded;
    public event Action? MeasurementLinesCleared;
    public event Action? VisibilityUpdated;

    public void LoadStepFile(string path)
    {
        _session.LoadStep(path);
        var stats = _session.GetModelStats();
        _session.Tessellate(linearDeflection: 0.1, angularDeflection: 0.5);

        var faces = _session.GetFaceMesh();
        var edges = _session.GetEdgeLines();
        var vertices = _session.GetVertexPoints();

        Vector3 bmin, bmax;
        unsafe
        {
            bmin = new Vector3((float)stats.BBoxMin[0], (float)stats.BBoxMin[1], (float)stats.BBoxMin[2]);
            bmax = new Vector3((float)stats.BBoxMax[0], (float)stats.BBoxMax[1], (float)stats.BBoxMax[2]);
        }

        RebuildAssemblyTree(_session.GetAssemblyTreeJson());

        WindowTitle = $"CADViewer — {Path.GetFileName(path)}";
        StatusStats = $"实体: {stats.SolidCount}  |  面: {stats.FaceCount}  |  边: {stats.EdgeCount}  |  顶点: {stats.VertexCount}";
        StatusMessage = $"已加载 {Path.GetFileName(path)} ({faces.Indices.Length / 3} 三角面片)";
        SelectionSummary = "单击 3D 模型上的点、边或面以查看 B-Rep 属性";
        InspectorRows.Clear();
        Measurements.Clear();
        _measureFirstEntity = default;
        ActiveMeasureMode = MeasureMode.None;
        MeasureBannerText = string.Empty;

        ModelLoaded?.Invoke(faces, edges, vertices, bmin, bmax);
    }

    public string EnsureBuiltInSampleStep()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.GetFullPath(Path.Combine(baseDir, "..", "Resources", "samples", "demo_block_with_hole.step")),
            Path.Combine(baseDir, "samples", "demo_block_with_hole.step"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "samples", "demo_block_with_hole.step"))
        };

        foreach (var c in candidates)
        {
            if (File.Exists(c)) return c;
        }

        // Write generated sample to user-writable AppData/Temp (never mutate a signed .app bundle)
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var root = string.IsNullOrWhiteSpace(appData) ? Path.GetTempPath() : appData;
        var target = Path.Combine(root, "CADViewer", "samples", "demo_block_with_hole.step");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        CadSession.GenerateSampleStep(target);
        return target;
    }

    public void HandleEntityPicked(EntityRef entity)
    {
        if (entity.Kind == EntityKind.None || entity.Id <= 0)
        {
            InspectorRows.Clear();
            SelectionSummary = "未命中几何实体";
            SelectionChanged?.Invoke(default, default);
            return;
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
                InspectorRows.Add(new PropertyRow("特征原点", $"({info.Location[0]:F2}, {info.Location[1]:F2}, {info.Location[2]:F2})"));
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
        AssemblyNodes.Clear();
        if (string.IsNullOrWhiteSpace(json)) return;

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("children", out var children))
        {
            foreach (var child in children.EnumerateArray())
            {
                AssemblyNodes.Add(ParseAssemblyNode(child));
            }
        }
    }

    private AssemblyNodeViewModel ParseAssemblyNode(JsonElement el)
    {
        string name = el.TryGetProperty("name", out var n) ? n.GetString() ?? "Part" : "Part";
        string kind = el.TryGetProperty("kind", out var k) ? k.GetString() ?? "part" : "part";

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
            Name = name,
            Kind = kind,
            ColorBrush = brush,
            FaceIds = faceIds.ToArray()
        };
        node.VisibilityChanged += _ => VisibilityUpdated?.Invoke();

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
