using System.Numerics;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CADViewer.App.ViewModels;
using CADViewer.Kernel;
using CADViewer.Renderer;

namespace CADViewer.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private string? _pendingInitialFilePath;

    public bool HasLoadedModel => _vm.HasLoadedModel;
    public bool HasPendingInitialFile => !string.IsNullOrEmpty(_pendingInitialFilePath);

    public MainWindow() : this(null)
    {
    }

    public MainWindow(string? initialFilePath)
    {
        InitializeComponent();
        DataContext = _vm;
        _pendingInitialFilePath = initialFilePath;

        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnWindowDragLeave);
        AddHandler(DragDrop.DropEvent, OnWindowDrop);
        KeyDown += OnWindowKeyDown;

        _vm.SceneUpdated += (faces, edges, vertices, snaps, bmin, bmax, resetCamera) =>
        {
            Viewport.SetModelData(faces, edges, vertices, bmin, bmax, resetCamera, snaps);
            SyncViewportGizmoAndOsnap();
            RedrawOverlayLabels();
        };

        _vm.SelectionChanged += (primary, secondary) =>
        {
            Viewport.SelectedEntity = primary;
            Viewport.SecondarySelectedEntity = secondary;
            Viewport.RefreshView();
        };

        _vm.MeasurementLineAdded += line =>
        {
            Viewport.MeasurementLines.Add(line);
            Viewport.RefreshView();
            RedrawOverlayLabels();
        };

        _vm.MeasurementLinesCleared += () =>
        {
            Viewport.MeasurementLines.Clear();
            Viewport.RefreshView();
            RedrawOverlayLabels();
        };

        _vm.VisibilityUpdated += () =>
        {
            Viewport.HiddenFaceIds.Clear();
            foreach (var fid in _vm.CollectHiddenFaceIds()) Viewport.HiddenFaceIds.Add(fid);
            Viewport.HiddenNodeIds.Clear();
            foreach (var nid in _vm.CollectHiddenNodeIds()) Viewport.HiddenNodeIds.Add(nid);
            Viewport.RefreshView();
        };

        _vm.GhostPreviewChanged += spec =>
        {
            Viewport.SetGhostPreview(spec);
            SyncViewportGizmoAndOsnap();
        };

        _vm.GizmoStateChanged += SyncViewportGizmoAndOsnap;
        _vm.OsnapSettingsChanged += SyncViewportGizmoAndOsnap;

        _vm.NodePreviewMatrixChanged += (nodeId, mat) =>
        {
            Viewport.NodePreviewTransforms[nodeId] = mat;
            Viewport.RefreshView();
        };

        Viewport.EntityPicked += entity =>
        {
            Dispatcher.UIThread.Post(() => _vm.HandleEntityPicked(entity));
        };

        Viewport.GizmoDragCommitted += result =>
        {
            Dispatcher.UIThread.Post(() => _vm.ApplyGizmoDragCommitted(result));
        };

        Viewport.PlacementSnapHovered += (snap, label) =>
        {
            Dispatcher.UIThread.Post(() => _vm.HandlePlacementSnapHovered(snap, label));
        };

        Viewport.PlacementSurfaceHovered += (pt, faceId) =>
        {
            Dispatcher.UIThread.Post(() => _vm.HandlePlacementSurfaceHovered(pt, faceId));
        };

        Viewport.PlacementPointLocked += (snap, surfPt, faceId) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                _vm.HandlePlacementPointLocked(snap, surfPt, faceId);
                Viewport.ClearLiveOverlayState();
            });
        };

        Viewport.ViewportUpdated += () =>
        {
            Dispatcher.UIThread.Post(RedrawOverlayLabels, DispatcherPriority.Render);
        };

        Opened += (_, _) =>
        {
            SyncViewportGizmoAndOsnap();
            var initial = _pendingInitialFilePath;
            _pendingInitialFilePath = null;
            if (!string.IsNullOrEmpty(initial))
            {
                OpenModelFile(initial);
            }
        };

        Closed += (_, _) => _vm.Dispose();
    }

    public void OpenStepFile(string path) => OpenModelFile(path);

    public void OpenModelFile(string path)
    {
        _pendingInitialFilePath = null;
        try
        {
            _vm.LoadModelFile(path);
        }
        catch (Exception ex)
        {
            _vm.StatusMessage = $"加载失败 ({System.IO.Path.GetFileName(path)}): {ex.Message}";
        }
    }

    private void SyncViewportGizmoAndOsnap()
    {
        Viewport.OsnapEnabled = _vm.OsnapEnabled;
        Viewport.ActiveSnapMask = _vm.CurrentSnapMask;
        Viewport.StepSnapEnabled = _vm.StepSnapEnabled;
        Viewport.IsPlacementPickMode = _vm.IsGhostPickMode;

        Viewport.LockUniformScale = _vm.LockUniformScale;
        if (_vm.HasSelectedNode && !_vm.HasGhostPreview)
        {
            Viewport.GizmoNodeId = _vm.SelectedNodeId;
            Viewport.ActiveGizmoMode = _vm.CurrentGizmoMode;
            Viewport.GizmoPivotWorld = _vm.GetSelectedNodePivotWorld();
            Viewport.GizmoBaseSize = _vm.GetSelectedNodeSize();
        }
        else
        {
            Viewport.GizmoNodeId = 0;
            Viewport.ActiveGizmoMode = GizmoMode.None;
        }

        Viewport.RefreshView();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        bool cmdOrCtrl = e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control);

        if (cmdOrCtrl && e.Key == Key.Z)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _vm.Redo();
            else _vm.Undo();
            e.Handled = true;
            return;
        }
        if (cmdOrCtrl && e.Key == Key.Y)
        {
            _vm.Redo();
            e.Handled = true;
            return;
        }

        if (_vm.HasGhostPreview)
        {
            if (e.Key == Key.Escape)
            {
                _vm.CancelGhostPreview();
                Viewport.ClearLiveOverlayState();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox)
            {
                _vm.CommitGhostPrimitive();
                Viewport.ClearLiveOverlayState();
                e.Handled = true;
            }
        }
    }

    private void OnWindowDragOver(object? sender, DragEventArgs e)
    {
        var modelFiles = StartupFileResolver.ExtractFromStorageItems(e.DataTransfer.TryGetFiles(), supportedOnly: true);
        if (modelFiles.Count > 0)
        {
            e.DragEffects = DragDropEffects.Copy;
            DragDropHintText.Text = modelFiles.Count == 1
                ? $"即将打开: {System.IO.Path.GetFileName(modelFiles[0])}"
                : $"即将打开 {modelFiles.Count} 个 3D 数模文件（其余自动新开窗口）";
            DragDropOverlay.IsVisible = true;
        }
        else
        {
            e.DragEffects = DragDropEffects.None;
            DragDropOverlay.IsVisible = false;
        }

        e.Handled = true;
    }

    private void OnWindowDragLeave(object? sender, DragEventArgs e)
    {
        DragDropOverlay.IsVisible = false;
    }

    private void OnWindowDrop(object? sender, DragEventArgs e)
    {
        DragDropOverlay.IsVisible = false;
        var modelFiles = StartupFileResolver.ExtractFromStorageItems(e.DataTransfer.TryGetFiles(), supportedOnly: true);
        if (modelFiles.Count == 0)
        {
            _vm.StatusMessage = "仅支持拖入 STEP / IGES / B-Rep / STL / OBJ / glTF / GLB 数模文件";
            return;
        }

        OpenModelFile(modelFiles[0]);

        if (modelFiles.Count > 1 && Application.Current is App app)
        {
            for (int i = 1; i < modelFiles.Count; i++)
            {
                app.OpenFileInNewWindow(modelFiles[i]);
            }
        }

        e.Handled = true;
    }

    private void RedrawOverlayLabels()
    {
        bool showCandidates = Viewport.OsnapEnabled && (Viewport.IsPlacementPickMode || Viewport.IsGizmoTranslateDragging);
        bool hasAny =
            Viewport.MeasurementLines.Count > 0 ||
            Viewport.ActiveHoveredSnap != null ||
            Viewport.ActiveSnapGuide != null ||
            !string.IsNullOrEmpty(Viewport.ActiveHudLabel) ||
            showCandidates;

        if (!hasAny && OverlayCanvas.Children.Count == 0) return;
        OverlayCanvas.Children.Clear();

        // 1. Subtle OSNAP candidate dots during placement hover or translate drag
        if (showCandidates)
        {
            int excludeId = Viewport.IsGizmoTranslateDragging ? Viewport.GizmoNodeId : -999;
            int count = 0;
            foreach (var pt in Viewport.SnapEngine.GetCandidates(excludeId, Viewport.ActiveSnapMask, Viewport.HiddenNodeIds))
            {
                if (++count > 260) break; // keep UI overlay crisp on dense meshes
                var sc = Viewport.ProjectToScreen(pt.Position);
                if (!sc.HasValue) continue;
                var dot = new Ellipse
                {
                    Width = 5,
                    Height = 5,
                    Fill = GetOsnapBrush(pt.Kind),
                    Opacity = 0.50
                };
                Canvas.SetLeft(dot, sc.Value.X - 2.5);
                Canvas.SetTop(dot, sc.Value.Y - 2.5);
                OverlayCanvas.Children.Add(dot);
            }
        }

        // 2. Smart Alignment Guide Line during Translate Gizmo drag
        if (Viewport.ActiveSnapGuide is { } guide)
        {
            var sFrom = Viewport.ProjectToScreen(guide.FromWorld);
            var sTo = Viewport.ProjectToScreen(guide.ToWorld);
            if (sFrom.HasValue && sTo.HasValue)
            {
                var brush = GetOsnapBrush(guide.TargetSnap.Kind);
                var line = new Line
                {
                    StartPoint = sFrom.Value,
                    EndPoint = sTo.Value,
                    Stroke = brush,
                    StrokeThickness = 2,
                    StrokeDashArray = new AvaloniaList<double> { 5, 4 }
                };
                OverlayCanvas.Children.Add(line);
                DrawOsnapGlyph(sTo.Value, guide.TargetSnap.Kind, 8);
            }
        }
        else if (Viewport.ActiveHoveredSnap is { } hovered)
        {
            // 3. Hovered OSNAP glyph + normal indicator during placement
            var s0 = Viewport.ProjectToScreen(hovered.Point.Position);
            if (s0.HasValue)
            {
                if (Viewport.IsPlacementPickMode && hovered.Point.Normal.LengthSquared() > 1e-4f)
                {
                    float normLen = MathF.Max(Viewport.Camera.SceneRadius * 0.18f, 12f);
                    var s1 = Viewport.ProjectToScreen(hovered.Point.Position + Vector3.Normalize(hovered.Point.Normal) * normLen);
                    if (s1.HasValue)
                    {
                        OverlayCanvas.Children.Add(new Line
                        {
                            StartPoint = s0.Value,
                            EndPoint = s1.Value,
                            Stroke = GetOsnapBrush(hovered.Point.Kind),
                            StrokeThickness = 2,
                            StrokeDashArray = new AvaloniaList<double> { 4, 3 }
                        });
                    }
                }
                DrawOsnapGlyph(s0.Value, hovered.Point.Kind, Viewport.IsPlacementPickMode ? 8 : 6.5);
            }
        }

        // 4. Measurement callout badges
        foreach (var m in Viewport.MeasurementLines)
        {
            var mid = (m.PointA + m.PointB) * 0.5f;
            var screen = Viewport.ProjectToScreen(mid);
            if (!screen.HasValue) continue;

            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(220, 16, 38, 52)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(52, 211, 153)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 3),
                Child = new TextBlock
                {
                    Text = m.Label,
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = Brushes.White
                }
            };

            Canvas.SetLeft(badge, screen.Value.X + 6);
            Canvas.SetTop(badge, screen.Value.Y - 14);
            OverlayCanvas.Children.Add(badge);
        }

        // 5. Floating cursor HUD callout (live drag delta / scale / snap lock readout)
        if (!string.IsNullOrEmpty(Viewport.ActiveHudLabel) && Viewport.ActiveHudScreenPos is { } hudPos)
        {
            var hud = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(238, 15, 23, 42)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4),
                Child = new TextBlock
                {
                    Text = Viewport.ActiveHudLabel,
                    FontSize = 11.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = Brushes.White
                }
            };
            Canvas.SetLeft(hud, hudPos.X + 16);
            Canvas.SetTop(hud, Math.Max(8, hudPos.Y - 30));
            OverlayCanvas.Children.Add(hud);
        }
    }

    private void DrawOsnapGlyph(Point center, SnapKind kind, double size)
    {
        var brush = GetOsnapBrush(kind);
        switch (kind)
        {
            case SnapKind.Vertex:
            {
                var rect = new Rectangle
                {
                    Width = size * 2,
                    Height = size * 2,
                    Stroke = brush,
                    StrokeThickness = 2,
                    Fill = new SolidColorBrush(Color.FromArgb(70, 52, 211, 153))
                };
                Canvas.SetLeft(rect, center.X - size);
                Canvas.SetTop(rect, center.Y - size);
                OverlayCanvas.Children.Add(rect);
                break;
            }
            case SnapKind.EdgeMidpoint:
            {
                var tri = new Polygon
                {
                    Points =
                    [
                        new Point(center.X, center.Y - size - 1),
                        new Point(center.X + size + 1, center.Y + size),
                        new Point(center.X - size - 1, center.Y + size)
                    ],
                    Stroke = brush,
                    StrokeThickness = 2,
                    Fill = new SolidColorBrush(Color.FromArgb(70, 56, 189, 248))
                };
                OverlayCanvas.Children.Add(tri);
                break;
            }
            case SnapKind.CircleCenter:
            {
                var ring = new Ellipse
                {
                    Width = (size + 1) * 2,
                    Height = (size + 1) * 2,
                    Stroke = brush,
                    StrokeThickness = 2
                };
                Canvas.SetLeft(ring, center.X - size - 1);
                Canvas.SetTop(ring, center.Y - size - 1);
                OverlayCanvas.Children.Add(ring);

                var dot = new Ellipse { Width = 4, Height = 4, Fill = brush };
                Canvas.SetLeft(dot, center.X - 2);
                Canvas.SetTop(dot, center.Y - 2);
                OverlayCanvas.Children.Add(dot);
                break;
            }
            default:
            {
                var diamond = new Polygon
                {
                    Points =
                    [
                        new Point(center.X, center.Y - size - 1),
                        new Point(center.X + size + 1, center.Y),
                        new Point(center.X, center.Y + size + 1),
                        new Point(center.X - size - 1, center.Y)
                    ],
                    Stroke = brush,
                    StrokeThickness = 2,
                    Fill = new SolidColorBrush(Color.FromArgb(70, 189, 112, 240))
                };
                OverlayCanvas.Children.Add(diamond);
                break;
            }
        }
    }

    private static IBrush GetOsnapBrush(SnapKind kind) => kind switch
    {
        SnapKind.Vertex => new SolidColorBrush(Color.FromRgb(52, 211, 153)),       // Emerald
        SnapKind.EdgeMidpoint => new SolidColorBrush(Color.FromRgb(56, 189, 248)), // Sky Blue
        SnapKind.CircleCenter => new SolidColorBrush(Color.FromRgb(245, 158, 11)), // Amber
        SnapKind.FaceCenter => new SolidColorBrush(Color.FromRgb(189, 112, 240)),  // Purple
        _ => Brushes.White
    };

    // File & Export Handlers
    private async void OnOpenStepClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择 3D 数模文件",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("所有支持的 3D 数模")
                {
                    Patterns =
                    [
                        "*.step", "*.stp", "*.STEP", "*.STP",
                        "*.igs", "*.iges", "*.IGS", "*.IGES",
                        "*.brep", "*.brp", "*.BREP", "*.BRP",
                        "*.stl", "*.STL",
                        "*.obj", "*.OBJ",
                        "*.gltf", "*.glb", "*.GLTF", "*.GLB"
                    ]
                },
                new FilePickerFileType("STEP (*.step; *.stp)") { Patterns = ["*.step", "*.stp", "*.STEP", "*.STP"] },
                new FilePickerFileType("IGES (*.igs; *.iges)") { Patterns = ["*.igs", "*.iges", "*.IGS", "*.IGES"] },
                new FilePickerFileType("OCCT B-Rep (*.brep; *.brp)") { Patterns = ["*.brep", "*.brp", "*.BREP", "*.BRP"] },
                new FilePickerFileType("网格模型 (*.stl; *.obj; *.gltf; *.glb)") { Patterns = ["*.stl", "*.obj", "*.gltf", "*.glb", "*.STL", "*.OBJ", "*.GLTF", "*.GLB"] },
                FilePickerFileTypes.All
            ]
        });

        if (files.Count == 0) return;
        var path = files[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;

        OpenModelFile(path);
    }

    private void OnNewEmptyClick(object? sender, RoutedEventArgs e) => _vm.NewEmptyScene();

    private async void OnExportModelClick(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出 3D 数模（自动烘焙缩放）",
            SuggestedFileName = "exported_model.step",
            DefaultExtension = "step",
            FileTypeChoices =
            [
                new FilePickerFileType("STEP (*.step) — 推荐，保留装配树与颜色") { Patterns = ["*.step", "*.stp"] },
                new FilePickerFileType("IGES (*.igs)") { Patterns = ["*.igs", "*.iges"] },
                new FilePickerFileType("OCCT B-Rep (*.brep)") { Patterns = ["*.brep"] },
                new FilePickerFileType("STL 二进制网格 (*.stl)") { Patterns = ["*.stl"] },
                new FilePickerFileType("glTF Binary (*.glb)") { Patterns = ["*.glb"] },
                new FilePickerFileType("glTF (*.gltf)") { Patterns = ["*.gltf"] },
                new FilePickerFileType("Wavefront OBJ (*.obj)") { Patterns = ["*.obj"] }
            ]
        });

        if (file == null) return;
        var path = file.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;

        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        bool isCad = ext is ".step" or ".stp" or ".igs" or ".iges" or ".brep" or ".brp";
        var (hasBrep, hasMesh) = _vm.InspectExportEligibility();

        try
        {
            if (isCad && hasMesh && !hasBrep)
            {
                _vm.StatusMessage = $"无法导出 {ext.ToUpperInvariant()}：当前可见节点均为纯三角网格（STL/OBJ/glTF），请改导出为 .stl / .glb / .obj";
                return;
            }
            if (isCad && hasMesh && hasBrep)
            {
                _vm.ExportModelToFile(path, skipMeshNodes: true);
                _vm.StatusMessage = $"已导出 B-Rep 实体至 {file.Name}（已自动跳过纯网格节点；如需导出全部请改存 STL/GLB）";
                return;
            }
            _vm.ExportModelToFile(path, skipMeshNodes: false);
        }
        catch (Exception ex)
        {
            _vm.StatusMessage = $"导出失败: {ex.Message}";
        }
    }

    // Modeling Primitives Handlers
    private void OnAddBoxClick(object? sender, RoutedEventArgs e) => _vm.BeginAddPrimitive(PrimitiveKind.Box);
    private void OnAddCylinderClick(object? sender, RoutedEventArgs e) => _vm.BeginAddPrimitive(PrimitiveKind.Cylinder);
    private void OnAddConeClick(object? sender, RoutedEventArgs e) => _vm.BeginAddPrimitive(PrimitiveKind.Cone);
    private void OnAddSphereClick(object? sender, RoutedEventArgs e) => _vm.BeginAddPrimitive(PrimitiveKind.Sphere);
    private void OnAddTorusClick(object? sender, RoutedEventArgs e) => _vm.BeginAddPrimitive(PrimitiveKind.Torus);

    private void OnGhostRepickClick(object? sender, RoutedEventArgs e) => _vm.ReenterGhostPickMode();
    private void OnGhostCommitClick(object? sender, RoutedEventArgs e)
    {
        _vm.CommitGhostPrimitive();
        Viewport.ClearLiveOverlayState();
    }
    private void OnGhostCancelClick(object? sender, RoutedEventArgs e)
    {
        _vm.CancelGhostPreview();
        Viewport.ClearLiveOverlayState();
    }

    private void OnGhostAxisZClick(object? sender, RoutedEventArgs e) => _vm.SetGhostAxisPreset(Vector3.UnitZ);
    private void OnGhostAxisXClick(object? sender, RoutedEventArgs e) => _vm.SetGhostAxisPreset(Vector3.UnitX);
    private void OnGhostAxisYClick(object? sender, RoutedEventArgs e) => _vm.SetGhostAxisPreset(Vector3.UnitY);

    private void OnGhostOffsetChanged(object? sender, RoutedEventArgs e) => _vm.ApplyGhostOffsetInput();
    private void OnGhostOffsetKeyDown(object? sender, KeyEventArgs e) { if (e.Key == Key.Enter) _vm.ApplyGhostOffsetInput(); }
    private void OnGhostOriginChanged(object? sender, RoutedEventArgs e) => _vm.ApplyGhostOriginInput();
    private void OnGhostOriginKeyDown(object? sender, KeyEventArgs e) { if (e.Key == Key.Enter) _vm.ApplyGhostOriginInput(); }
    private void OnGhostDimChanged(object? sender, RoutedEventArgs e) => _vm.NotifyGhostDimsChanged();
    private void OnGhostDimKeyDown(object? sender, KeyEventArgs e) { if (e.Key == Key.Enter) _vm.NotifyGhostDimsChanged(); }

    // Gizmo / Booleans / Undo / Redo Handlers
    private void OnGizmoScaleClick(object? sender, RoutedEventArgs e)
    {
        _vm.IsScaleGizmoMode = true;
        _vm.IsTranslateGizmoMode = false;
        SyncViewportGizmoAndOsnap();
    }
    private void OnGizmoTranslateClick(object? sender, RoutedEventArgs e)
    {
        _vm.IsScaleGizmoMode = false;
        _vm.IsTranslateGizmoMode = true;
        SyncViewportGizmoAndOsnap();
    }
    private void OnBooleanFuseClick(object? sender, RoutedEventArgs e) => _vm.RunBooleanOnSelected(BooleanOpKind.Fuse);
    private void OnBooleanCutClick(object? sender, RoutedEventArgs e) => _vm.RunBooleanOnSelected(BooleanOpKind.Cut);
    private void OnUndoClick(object? sender, RoutedEventArgs e) => _vm.Undo();
    private void OnRedoClick(object? sender, RoutedEventArgs e) => _vm.Redo();
    private void OnDuplicateNodeClick(object? sender, RoutedEventArgs e) => _vm.DuplicateSelectedNode();
    private void OnDeleteNodeClick(object? sender, RoutedEventArgs e) => _vm.DeleteSelectedNode();

    // Node Editor Handlers
    private void OnScaleSliderPointerReleased(object? sender, PointerReleasedEventArgs e) => _vm.CommitTransformFromEditor();
    private void OnTargetSizeXLostFocus(object? sender, RoutedEventArgs e) => _vm.ApplyTargetSizeFromEditor(0);
    private void OnTargetSizeXKeyDown(object? sender, KeyEventArgs e) { if (e.Key == Key.Enter) _vm.ApplyTargetSizeFromEditor(0); }
    private void OnTargetSizeYLostFocus(object? sender, RoutedEventArgs e) => _vm.ApplyTargetSizeFromEditor(1);
    private void OnTargetSizeYKeyDown(object? sender, KeyEventArgs e) { if (e.Key == Key.Enter) _vm.ApplyTargetSizeFromEditor(1); }
    private void OnTargetSizeZLostFocus(object? sender, RoutedEventArgs e) => _vm.ApplyTargetSizeFromEditor(2);
    private void OnTargetSizeZKeyDown(object? sender, KeyEventArgs e) { if (e.Key == Key.Enter) _vm.ApplyTargetSizeFromEditor(2); }
    private void OnTranslateCommit(object? sender, RoutedEventArgs e) => _vm.CommitTransformFromEditor();
    private void OnTranslateKeyDown(object? sender, KeyEventArgs e) { if (e.Key == Key.Enter) _vm.CommitTransformFromEditor(); }
    private void OnCommitTransformClick(object? sender, RoutedEventArgs e) => _vm.CommitTransformFromEditor();
    private void OnResetTransformClick(object? sender, RoutedEventArgs e) => _vm.ResetSelectedNodeTransform();

    // OSNAP Toggle Handlers
    private void OnToggleOsnapMasterClick(object? sender, RoutedEventArgs e) => _vm.OsnapEnabled = !_vm.OsnapEnabled;
    private void OnToggleSnapVertexClick(object? sender, RoutedEventArgs e) => _vm.SnapVertex = !_vm.SnapVertex;
    private void OnToggleSnapMidpointClick(object? sender, RoutedEventArgs e) => _vm.SnapEdgeMidpoint = !_vm.SnapEdgeMidpoint;
    private void OnToggleSnapCenterClick(object? sender, RoutedEventArgs e) => _vm.SnapCircleCenter = !_vm.SnapCircleCenter;
    private void OnToggleSnapFaceCenterClick(object? sender, RoutedEventArgs e) => _vm.SnapFaceCenter = !_vm.SnapFaceCenter;
    private void OnToggleStepSnapClick(object? sender, RoutedEventArgs e) => _vm.StepSnapEnabled = !_vm.StepSnapEnabled;

    // Selection Filters
    private void SetSelectionFilter(SelectionFilter filter)
    {
        _vm.IsFreeFilter = filter == SelectionFilter.Free;
        _vm.IsVertexFilter = filter == SelectionFilter.Vertex;
        _vm.IsEdgeFilter = filter == SelectionFilter.Edge;
        _vm.IsFaceFilter = filter == SelectionFilter.Face;
        _vm.IsSolidFilter = filter == SelectionFilter.Solid;
        Viewport.SelectionFilter = filter;
        Viewport.RefreshView();
    }

    private void OnFilterFreeClick(object? sender, RoutedEventArgs e) => SetSelectionFilter(SelectionFilter.Free);
    private void OnFilterVertexClick(object? sender, RoutedEventArgs e) => SetSelectionFilter(SelectionFilter.Vertex);
    private void OnFilterEdgeClick(object? sender, RoutedEventArgs e) => SetSelectionFilter(SelectionFilter.Edge);
    private void OnFilterFaceClick(object? sender, RoutedEventArgs e) => SetSelectionFilter(SelectionFilter.Face);
    private void OnFilterSolidClick(object? sender, RoutedEventArgs e) => SetSelectionFilter(SelectionFilter.Solid);

    // Shading Modes
    private void OnShadedClick(object? sender, RoutedEventArgs e)
    {
        _vm.IsShadedMode = true;
        _vm.IsWireframeMode = false;
        _vm.IsColorByFaceTypeMode = false;
        Viewport.ShadingMode = ShadingMode.Shaded;
        Viewport.RefreshView();
    }

    private void OnWireframeClick(object? sender, RoutedEventArgs e)
    {
        _vm.IsShadedMode = false;
        _vm.IsWireframeMode = true;
        _vm.IsColorByFaceTypeMode = false;
        Viewport.ShadingMode = ShadingMode.Wireframe;
        Viewport.RefreshView();
    }

    private void OnColorByFaceClick(object? sender, RoutedEventArgs e)
    {
        _vm.IsShadedMode = false;
        _vm.IsWireframeMode = false;
        _vm.IsColorByFaceTypeMode = true;
        Viewport.ShadingMode = ShadingMode.ColorByFaceType;
        Viewport.RefreshView();
    }

    // Measure & Views
    private void OnMeasureDistClick(object? sender, RoutedEventArgs e) => _vm.SetMeasureMode(MeasureMode.MinDistance);
    private void OnMeasureAngleClick(object? sender, RoutedEventArgs e) => _vm.SetMeasureMode(MeasureMode.Angle);
    private void OnMeasureMassClick(object? sender, RoutedEventArgs e) => _vm.MeasureWholeModelMassProps();
    private void OnClearMeasurementsClick(object? sender, RoutedEventArgs e) => _vm.ClearMeasurements();

    private void OnViewIsoClick(object? sender, RoutedEventArgs e) => Viewport.SetStandardView("Iso");
    private void OnViewTopClick(object? sender, RoutedEventArgs e) => Viewport.SetStandardView("Top");
    private void OnViewFrontClick(object? sender, RoutedEventArgs e) => Viewport.SetStandardView("Front");
    private void OnViewRightClick(object? sender, RoutedEventArgs e) => Viewport.SetStandardView("Right");

    private void OnToggleProjectionClick(object? sender, RoutedEventArgs e)
    {
        Viewport.Camera.IsOrthographic = !Viewport.Camera.IsOrthographic;
        _vm.CameraModeText = Viewport.Camera.IsOrthographic ? "正交" : "透视";
        Viewport.RefreshView();
        RedrawOverlayLabels();
    }

    private void OnAssemblySelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        Viewport.HighlightedFaceIds.Clear();
        if (sender is TreeView tv && tv.SelectedItem is AssemblyNodeViewModel node)
        {
            void AddFaces(AssemblyNodeViewModel n)
            {
                foreach (var fid in n.FaceIds) Viewport.HighlightedFaceIds.Add(fid);
                foreach (var c in n.Children) AddFaces(c);
            }
            AddFaces(node);
            if (node.NodeId > 0 && !_vm.HasGhostPreview)
            {
                _vm.SelectNode(node.NodeId);
            }
        }
        Viewport.RefreshView();
    }

    private async void OnExportCsvClick(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出测量记录 (CSV)",
            SuggestedFileName = "measurements.csv",
            DefaultExtension = "csv"
        });
        if (file == null) return;
        await using var stream = await file.OpenWriteAsync();
        await using var writer = new StreamWriter(stream);
        await writer.WriteAsync(_vm.ExportMeasurementsCsv());
        _vm.StatusMessage = $"已导出测量记录至 {file.Name}";
    }
}
