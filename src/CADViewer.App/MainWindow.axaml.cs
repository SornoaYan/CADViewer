using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CADViewer.App.ViewModels;
using CADViewer.Renderer;

namespace CADViewer.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;

        _vm.ModelLoaded += (faces, edges, vertices, bmin, bmax) =>
        {
            Viewport.SetModelData(faces, edges, vertices, bmin, bmax);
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
            foreach (var fid in _vm.CollectHiddenFaceIds())
            {
                Viewport.HiddenFaceIds.Add(fid);
            }
            Viewport.RefreshView();
        };

        Viewport.EntityPicked += entity =>
        {
            Dispatcher.UIThread.Post(() => _vm.HandleEntityPicked(entity));
        };

        Viewport.ViewportUpdated += () =>
        {
            Dispatcher.UIThread.Post(RedrawOverlayLabels, DispatcherPriority.Render);
        };

        Opened += (_, _) =>
        {
            // Auto-load built-in sample STEP so user immediately sees a live 3D model
            try
            {
                var sample = _vm.EnsureBuiltInSampleStep();
                _vm.LoadStepFile(sample);
            }
            catch (Exception ex)
            {
                _vm.StatusMessage = $"示例加载失败: {ex.Message}";
            }
        };

        Closed += (_, _) => _vm.Dispose();
    }

    private void RedrawOverlayLabels()
    {
        if (OverlayCanvas.Children.Count == 0 && Viewport.MeasurementLines.Count == 0) return;
        OverlayCanvas.Children.Clear();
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
    }

    private async void OnOpenStepClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择 STEP 数模文件",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("STEP CAD Files") { Patterns = ["*.step", "*.stp", "*.STEP", "*.STP"] },
                FilePickerFileTypes.All
            ]
        });

        if (files.Count == 0) return;
        var path = files[0].TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;

        try
        {
            _vm.LoadStepFile(path);
        }
        catch (Exception ex)
        {
            _vm.StatusMessage = $"加载失败: {ex.Message}";
        }
    }

    private void OnLoadSampleClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var sample = _vm.EnsureBuiltInSampleStep();
            _vm.LoadStepFile(sample);
        }
        catch (Exception ex)
        {
            _vm.StatusMessage = $"加载示例失败: {ex.Message}";
        }
    }

    private void SetSelectionFilter(SelectionFilter filter)
    {
        _vm.IsFreeFilter = filter == SelectionFilter.Free;
        _vm.IsVertexFilter = filter == SelectionFilter.Vertex;
        _vm.IsEdgeFilter = filter == SelectionFilter.Edge;
        _vm.IsFaceFilter = filter == SelectionFilter.Face;
        Viewport.SelectionFilter = filter;
        Viewport.RefreshView();
    }

    private void OnFilterFreeClick(object? sender, RoutedEventArgs e) => SetSelectionFilter(SelectionFilter.Free);
    private void OnFilterVertexClick(object? sender, RoutedEventArgs e) => SetSelectionFilter(SelectionFilter.Vertex);
    private void OnFilterEdgeClick(object? sender, RoutedEventArgs e) => SetSelectionFilter(SelectionFilter.Edge);
    private void OnFilterFaceClick(object? sender, RoutedEventArgs e) => SetSelectionFilter(SelectionFilter.Face);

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
