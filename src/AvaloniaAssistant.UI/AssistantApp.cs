using AppLaunchOptions = AvaloniaAssistant.UI.Services.AppLaunchOptions;
using System.Runtime.InteropServices;
using AwA.Arc;
using AwAUI;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;
using AvaloniaAssistant.UI.AwaViews;
using AvaloniaAssistant.UI.Services;
using AvaloniaAssistant.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace AvaloniaAssistant.UI;

public sealed class AssistantApp(IServiceProvider services) : Application
{
    private MainWindowViewModel? _viewModel;
    private Window? _window;
    private AwAUI.Graphics.Bitmap? _icon;
    private bool _closeConfirmed;
    private bool _confirmingClose;
    private bool _lastRunFailed;
    private Size _lastSize;
    private Point _lastPosition;
    private WindowState _lastState;
    private UiTimer? _saveTimer;
    private AwaShell? _shell;

    private MainWindowViewModel ViewModel => _viewModel ??= services.GetRequiredService<MainWindowViewModel>();
    private static bool ScreenshotRun => !string.IsNullOrWhiteSpace(AppLaunchOptions.ScreenshotPath);

    public override void Initialize()
    {
        ArcControls.Register();
        AddStyleSheet(AwAUI.Css.StyleSheet.Parse(AwaShell.StyleSheet, "crafto-shell"));
        ArcHighlighting.Enable();
        if (Lifetime is DesktopApplicationLifetime { PlatformBackend.Dispatcher: { } dispatcher })
        {
            Ui.UseDispatcher(dispatcher);
        }

        ViewModel.SettingsProvider.LoadAsync().GetAwaiter().GetResult();
    }

    protected override void ConfigureMainWindow(WindowOptions options)
    {
        options.Title = ViewModel.WindowTitle;
        options.Size = new Size(1280, 820);
        options.MinWidth = 1000;
        options.MinHeight = 680;
        options.StartupLocation = WindowStartupLocation.CenterScreen;
        options.Theme = WindowTheme.Light;
        using var icon = typeof(AssistantApp).Assembly.GetManifestResourceStream("Crafto.AppIcon.png");
        if (icon is not null)
        {
            using var stream = new MemoryStream();
            icon.CopyTo(stream);
            _icon = ImageDecoder.Decode(stream.ToArray());
            options.Icon = _icon;
        }

        if (!ScreenshotRun)
        {
            var settings = ViewModel.Settings;
            options.Size = new Size((float)Math.Max(1000, settings.WindowWidth), (float)Math.Max(680, settings.WindowHeight));
            if (settings.WindowLeft is int left && settings.WindowTop is int top
                && Application.Current?.Platform?.Screens.All.Any(screen => screen.Bounds.Contains(new Point(left, top))) == true)
            {
                options.Position = new Point(left, top);
                options.StartupLocation = WindowStartupLocation.Manual;
            }
            if (settings.WindowMaximized)
            {
                options.State = WindowState.Maximized;
            }
        }
    }

    protected override Node CreateMainView() => _shell = new AwaShell(ViewModel);

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (Lifetime is not DesktopApplicationLifetime desktop) return;
        if (desktop.MainWindow is { Host: not null } existing)
        {
            AttachMainWindow(desktop, existing);
        }
        else
        {
            desktop.WindowOpened += OnOpened;
        }

        void OnOpened(Window window)
        {
            if (!ReferenceEquals(window, desktop.MainWindow)) return;
            desktop.WindowOpened -= OnOpened;
            AttachMainWindow(desktop, window);
        }
    }

    private void AttachMainWindow(DesktopApplicationLifetime desktop, Window window)
    {
        if (window.Host is not { } host) return;
        _window = window;
        window.ClosingRequested += OnClosing;
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.WindowTitle)) window.Title = ViewModel.WindowTitle;
        };
        ViewModel.AttentionRequested += (_, _) => NotifyAttention(window);
        ViewModel.RunFinished += (_, e) => _lastRunFailed = e.Failed;
        ViewModel.FontScaleChanged += (_, _) => host.SetContentScale(ViewModel.FontScale);
        if (!ScreenshotRun) host.SetContentScale(ViewModel.FontScale);

        _lastSize = window.ClientSize;
        _lastState = window.WindowState;
        _lastPosition = window.Position;
        host.FrameCompleted += _ => TrackPlacement(window);

        // Keep await continuations for business commands and view-model changes on the native UI thread.
        if (SynchronizationContext.Current is null && host.Dispatcher is { } dispatcher)
        {
            SynchronizationContext.SetSynchronizationContext(new NativeUiContext(dispatcher));
        }
        _ = LaunchAutomation.RunAsync(ViewModel, window, desktop, _shell!);
    }

    private void TrackPlacement(Window window)
    {
        if (ScreenshotRun || (_lastSize == window.ClientSize && _lastState == window.WindowState && _lastPosition == window.Position))
        {
            return;
        }
        _lastSize = window.ClientSize;
        _lastState = window.WindowState;
        _lastPosition = window.Position;
        CapturePlacement(window);
        _saveTimer?.Stop();
        _saveTimer = new UiTimer { Interval = TimeSpan.FromMilliseconds(550) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer?.Stop();
            _ = ViewModel.SaveSettingsQuietlyAsync();
        };
        _saveTimer.Start();
    }

    private void CapturePlacement(Window window)
    {
        var settings = ViewModel.Settings;
        settings.WindowMaximized = window.WindowState == WindowState.Maximized;
        if (window.WindowState != WindowState.Normal) return;
        settings.WindowWidth = Math.Max(1000, window.ClientSize.Width);
        settings.WindowHeight = Math.Max(680, window.ClientSize.Height);
        settings.WindowLeft = (int)window.Position.X;
        settings.WindowTop = (int)window.Position.Y;
    }

    private void OnClosing(WindowClosingEventArgs e)
    {
        if (!_closeConfirmed && ViewModel.RunningChatCount > 0 && !ScreenshotRun)
        {
            e.Cancel = true;
            if (!_confirmingClose) _ = ConfirmCloseAsync();
            return;
        }

        _saveTimer?.Stop();
        ViewModel.PersistReadingPosition();
        if (!ScreenshotRun && _window is { } window)
        {
            CapturePlacement(window);
            try { ViewModel.SettingsProvider.SaveAsync(ViewModel.Settings).GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private async Task ConfirmCloseAsync()
    {
        _confirmingClose = true;
        try
        {
            if (await Ui.ConfirmAsync("还有任务在运行", $"{ViewModel.RunningChatCount} 个任务还没完成。退出会停止运行并保存已有对话。", "停止并退出", dangerous: true))
            {
                ViewModel.StopAllRuns();
                _closeConfirmed = true;
                _window?.Close();
            }
        }
        finally { _confirmingClose = false; }
    }

    private void NotifyAttention(Window window)
    {
        if (window.IsActive) return;
        window.RequestAttention(_lastRunFailed ? WindowAttentionKind.Critical : WindowAttentionKind.Informational);
        if (OperatingSystem.IsWindows() && ViewModel.Settings.PlayFinishSound)
        {
            MessageBeep(_lastRunFailed ? 0x10u : 0x40u);
        }
    }

    public override void OnExit(int exitCode)
    {
        _saveTimer?.Stop();
        _icon?.Dispose();
    }

    private sealed class NativeUiContext(IDispatcher dispatcher) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => dispatcher.Post(() => d(state));
        public override SynchronizationContext CreateCopy() => new NativeUiContext(dispatcher);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MessageBeep(uint type);
}
