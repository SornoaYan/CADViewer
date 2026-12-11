using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace CADViewer.App;

public partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desktop;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;

            var startupFiles = StartupFileResolver.ExtractFromCommandLineArgs(desktop.Args);
            if (startupFiles.Count > 0)
            {
                desktop.MainWindow = new MainWindow(startupFiles[0]);
                for (int i = 1; i < startupFiles.Count; i++)
                {
                    var extraPath = startupFiles[i];
                    Dispatcher.UIThread.Post(() => OpenFileInNewWindow(extraPath));
                }
            }
            else
            {
                desktop.MainWindow = new MainWindow();
            }

            if (this.TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatableLifetime)
            {
                activatableLifetime.Activated += OnPlatformActivated;
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void OnPlatformActivated(object? sender, ActivatedEventArgs e)
    {
        IReadOnlyList<string> files = [];
        if (e is FileActivatedEventArgs fileArgs && fileArgs.Kind == ActivationKind.File)
        {
            files = StartupFileResolver.ExtractFromStorageItems(fileArgs.Files);
        }
        else if (e is ProtocolActivatedEventArgs protocolArgs && protocolArgs.Uri.IsFile)
        {
            var normalized = StartupFileResolver.NormalizeCandidatePath(protocolArgs.Uri.LocalPath);
            if (normalized is not null)
            {
                files = [normalized];
            }
        }

        if (files.Count == 0) return;

        Dispatcher.UIThread.Post(() => OpenExternalFiles(files));
    }

    public void OpenExternalFiles(IReadOnlyList<string> filePaths)
    {
        if (_desktop is null || filePaths.Count == 0) return;

        // Reuse an existing empty initial window (e.g. macOS cold-launch via Finder double-click)
        // so we don't leave an unused blank window behind; otherwise open a fresh window per model.
        var emptyWindow = _desktop.Windows
            .OfType<MainWindow>()
            .FirstOrDefault(w => !w.HasLoadedModel && !w.HasPendingInitialFile);

        if (emptyWindow is null
            && _desktop.MainWindow is MainWindow mainWindow
            && !mainWindow.HasLoadedModel
            && !mainWindow.HasPendingInitialFile)
        {
            emptyWindow = mainWindow;
        }

        int startIndex = 0;
        if (emptyWindow is not null)
        {
            emptyWindow.OpenStepFile(filePaths[0]);
            BringWindowToFront(emptyWindow);
            startIndex = 1;
        }

        for (int i = startIndex; i < filePaths.Count; i++)
        {
            OpenFileInNewWindow(filePaths[i]);
        }
    }

    public void OpenFileInNewWindow(string filePath)
    {
        var window = new MainWindow(filePath);
        window.Show();
        BringWindowToFront(window);
    }

    private static void BringWindowToFront(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }
        window.Activate();
    }
}
