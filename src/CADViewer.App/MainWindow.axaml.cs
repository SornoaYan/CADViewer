using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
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
            var initial = _pendingInitialFilePath;
            _pendingInitialFilePath = null;
            if (!string.IsNullOrEmpty(initial))
            {
                OpenStepFile(initial);
            }
        };

        Closed += (_, _) => _vm.Dispose();
    }

    public void OpenStepFile(string path)
    {
        _pendingInitialFilePath = null;
        try
        {
            _vm.LoadStepFile(path);
        }
        catch (Exception ex)
        {
            _vm.StatusMessage = $"加载失败 ({Path.GetFileName(path)}): {ex.Message}";
        }
    }

    private void OnWindowDragOver(object? sender, DragEventArgs e)
    {
        var stepFiles = StartupFileResolver.ExtractFromStorageItems(e.DataTransfer.TryGetFiles(), stepOnly: true);
        if (stepFiles.Count > 0)
        {
            e.DragEffects = DragDropEffects.Copy;
            DragDropHintText.Text = stepFiles.Count == 1
                ? $"即将打开: {Path.GetFileName(stepFiles[0])}"
                : $"即将打开 {stepFiles.Count} 个 STEP 文件（其余自动新开窗口）";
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
        var stepFiles = StartupFileResolver.ExtractFromStorageItems(e.DataTransfer.TryGetFiles(), stepOnly: true);
        if (stepFiles.Count == 0)
        {
            _vm.StatusMessage = "仅支持拖入 .step / .stp 数模文件";
            return;
        }

        OpenStepFile(stepFiles[0]);

        if (stepFiles.Count > 1 && Application.Current is App app)
        {
            for (int i = 1; i < stepFiles.Count; i++)
            {
                app.OpenFileInNewWindow(stepFiles[i]);
            }
        }

        e.Handled = true;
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

        OpenStepFile(path);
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
