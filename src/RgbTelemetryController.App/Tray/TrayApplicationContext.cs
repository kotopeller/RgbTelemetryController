using System.Diagnostics;
using Microsoft.Win32;
using RgbTelemetryController.App.Runtime;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.App.Tray;

public interface ILogFileLauncher
{
    void Select(string logFilePath);
}

public sealed class ExplorerLogFileLauncher : ILogFileLauncher
{
    public void Select(string logFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logFilePath);
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = ResolveExplorerArguments(logFilePath),
            UseShellExecute = true
        });
    }

    // Nothing is written until the first error, and /select on a missing path drops
    // Explorer into an unrelated default folder, so fall back to the closest real one.
    internal static string ResolveExplorerArguments(string logFilePath)
    {
        var fullPath = Path.GetFullPath(logFilePath);
        if (File.Exists(fullPath))
        {
            return $"/select,\"{fullPath}\"";
        }

        var directory = Path.GetDirectoryName(fullPath);
        while (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            directory = Path.GetDirectoryName(directory);
        }

        return $"\"{(string.IsNullOrEmpty(directory) ? Path.GetPathRoot(fullPath) ?? fullPath : directory)}\"";
    }
}

public sealed class TrayApplicationContext : ApplicationContext, IAppTrayLifetime, ITrayNotificationSink
{
    private static readonly TimeSpan ResumeSettleDelay = TimeSpan.FromSeconds(5);

    private readonly TrayCommandModel _commands;
    private readonly ControllerLoop _controller;
    private readonly IRuntimeNotifier _notifier;
    private readonly ISanitizedAppLogger _logger;
    private readonly ILogFileLauncher _logLauncher;
    private readonly string _logFilePath;
    private readonly IAsyncDisposable _cleanup;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _shutdownGate = new();
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _dynamicItem;
    private readonly ToolStripMenuItem _interiorItem;
    private readonly ToolStripMenuItem _allOffItem;
    private readonly IReadOnlyDictionary<int, ToolStripMenuItem> _brightnessItems;
    private readonly System.Windows.Forms.Timer _tooltipTimer;
    private Task? _loopTask;
    private Task? _stopTask;
    private bool _notifiedUnconfigured;
    private bool _exiting;
    private bool _traySurfaceDisposed;
    private int _disposeStarted;
    private int _startScheduled;

    public TrayApplicationContext(
        TrayCommandModel commands,
        ControllerLoop controller,
        IRuntimeNotifier notifier,
        ISanitizedAppLogger logger,
        ILogFileLauncher logLauncher,
        string logFilePath,
        IAsyncDisposable cleanup)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _logLauncher = logLauncher ?? throw new ArgumentNullException(nameof(logLauncher));
        ArgumentException.ThrowIfNullOrWhiteSpace(logFilePath);
        _logFilePath = logFilePath;
        _cleanup = cleanup ?? throw new ArgumentNullException(nameof(cleanup));

        var menuItems = TrayMenuDefinition.Entries.Select(CreateMenuItem).ToArray();
        _dynamicItem = FindModeItem(menuItems, OperatingMode.Dynamic);
        _interiorItem = FindModeItem(menuItems, OperatingMode.InteriorOnly);
        _allOffItem = FindModeItem(menuItems, OperatingMode.AllOff);
        _brightnessItems = TrayMenuDefinition.BrightnessLevels
            .ToDictionary(level => level, level => FindBrightnessItem(menuItems, level));
        var menu = new ContextMenuStrip();
        menu.Items.AddRange(menuItems);

        _notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = menu,
            Icon = LoadTrayIcon(),
            Text = TrayTooltip.Format(_controller.GetStateSnapshot()),
            Visible = true
        };
        UpdateModeChecks();

        _tooltipTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _tooltipTimer.Tick += OnTooltipTick;
        _tooltipTimer.Start();
    }

    public async Task StartAsync()
    {
        StartLoop();
        if (_commands.Config.Channels is null)
        {
            NotifyUnconfiguredOnce();
            _ = await _commands.IdentifyChannelsAsync(_lifetime.Token);

            return;
        }
    }

    internal void ScheduleStart()
    {
        if (Interlocked.Exchange(ref _startScheduled, 1) != 0)
        {
            throw new InvalidOperationException("Tray startup has already been scheduled.");
        }

        Application.Idle += OnApplicationIdle;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposeStarted, 1) == 0)
        {
            _ = StopAsync();
        }

        base.Dispose(disposing);
    }

    Task IAppTrayLifetime.StopAsync() => StopAsync();

    void ITrayNotificationSink.ShowNotification(string key, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        if (_traySurfaceDisposed)
        {
            return;
        }

        _notifyIcon.BalloonTipTitle = "RGB Telemetry Controller";
        _notifyIcon.BalloonTipText = message;
        _notifyIcon.BalloonTipIcon = ToolTipIcon.Info;
        _notifyIcon.ShowBalloonTip(5000);
    }

    // Picks the size the notification area actually asks for, so the ring stays crisp at 16 px.
    private static Icon LoadTrayIcon()
    {
        using var stream = typeof(TrayApplicationContext).Assembly
            .GetManifestResourceStream("RgbTelemetryController.App.app.ico");
        return stream is null ? SystemIcons.Application : new Icon(stream, SystemInformation.SmallIconSize);
    }

    private ToolStripMenuItem CreateModeItem(string text, OperatingMode mode)
    {
        var item = new ToolStripMenuItem(text) { CheckOnClick = false, Tag = mode };
        item.Click += OnModeClick;
        return item;
    }

    private ToolStripItem CreateMenuItem(TrayMenuEntry entry)
    {
        if (entry.Command is null)
        {
            return new ToolStripSeparator();
        }

        var item = entry.Command switch
        {
            TrayMenuCommand.Dynamic => CreateModeItem(entry.Label!, OperatingMode.Dynamic),
            TrayMenuCommand.InteriorOnly => CreateModeItem(entry.Label!, OperatingMode.InteriorOnly),
            TrayMenuCommand.AllOff => CreateModeItem(entry.Label!, OperatingMode.AllOff),
            TrayMenuCommand.Brightness => CreateBrightnessItem(entry.Label!, entry.Value!.Value),
            _ => new ToolStripMenuItem(entry.Label)
        };

        switch (entry.Command)
        {
            case TrayMenuCommand.Identify:
                item.Click += OnIdentifyClick;
                break;
            case TrayMenuCommand.OpenLog:
                item.Click += OnOpenLogClick;
                break;
            case TrayMenuCommand.Exit:
                item.Click += OnExitClick;
                break;
        }

        return item;
    }

    private ToolStripMenuItem CreateBrightnessItem(string label, int percent)
    {
        var item = new ToolStripMenuItem(label) { Tag = new BrightnessLevel(percent) };
        item.Click += OnBrightnessClick;
        return item;
    }

    private static ToolStripMenuItem FindBrightnessItem(IEnumerable<ToolStripItem> items, int percent) =>
        items.OfType<ToolStripMenuItem>().Single(item => Equals(item.Tag, new BrightnessLevel(percent)));

    private async void OnBrightnessClick(object? sender, EventArgs e)
    {
        await ExecuteUiCommandAsync(async () =>
        {
            var level = (BrightnessLevel)((ToolStripMenuItem)sender!).Tag!;
            await _commands.SelectBrightnessAsync(level.Percent, _lifetime.Token);
            UpdateModeChecks();
        });
    }

    private static ToolStripMenuItem FindModeItem(
        IEnumerable<ToolStripItem> items,
        OperatingMode mode) =>
        items.OfType<ToolStripMenuItem>().Single(item => Equals(item.Tag, mode));

    private async void OnModeClick(object? sender, EventArgs e)
    {
        await ExecuteUiCommandAsync(async () =>
        {
            var item = (ToolStripMenuItem)sender!;
            await _commands.SelectModeAsync((OperatingMode)item.Tag!, _lifetime.Token);
            UpdateModeChecks();
        });
    }

    private async void OnIdentifyClick(object? sender, EventArgs e)
    {
        await ExecuteUiCommandAsync(async () =>
        {
            _ = await _commands.IdentifyChannelsAsync(_lifetime.Token);
        });
    }

    private async void OnOpenLogClick(object? sender, EventArgs e)
    {
        await ExecuteUiCommandAsync(() =>
        {
            _logLauncher.Select(_logFilePath);
            return Task.CompletedTask;
        });
    }

    private async void OnExitClick(object? sender, EventArgs e)
    {
        await ExecuteUiCommandAsync(ExitAsync);
    }

    private void OnTooltipTick(object? sender, EventArgs e)
    {
        try
        {
            _notifyIcon.Text = TrayTooltip.Format(_controller.GetStateSnapshot());
        }
        catch (Exception exception)
        {
            ReportError("tray-tooltip", exception);
        }
    }

    private async void OnApplicationIdle(object? sender, EventArgs e)
    {
        Application.Idle -= OnApplicationIdle;
        await ExecuteUiCommandAsync(StartAsync);
    }

    private async Task ExecuteUiCommandAsync(Func<Task> command)
    {
        try
        {
            await command();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            ReportError("tray-command", exception);
        }
    }

    private async Task ExitAsync()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        try
        {
            await _cleanup.DisposeAsync();
        }
        finally
        {
            ExitThread();
        }
    }

    private Task StopAsync()
    {
        lock (_shutdownGate)
        {
            if (_stopTask is null)
            {
                Application.Idle -= OnApplicationIdle;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                _lifetime.Cancel();
                DisposeTraySurface();
                _stopTask = CompleteStopAsync(_loopTask);
            }

            return _stopTask;
        }
    }

    private async Task CompleteStopAsync(Task? loopTask)
    {
        try
        {
            if (loopTask is not null)
            {
                await loopTask.ConfigureAwait(false);
            }
        }
        finally
        {
            _lifetime.Dispose();
        }
    }

    private void StartLoop()
    {
        if (_loopTask is null)
        {
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            _loopTask = _controller.RunAsync(_lifetime.Token);
        }
    }

    // The USB controller and the card reset themselves in sleep and wake up on their defaults,
    // behind handles that still accept writes. Start over once the devices have settled.
    private async void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume)
        {
            return;
        }

        try
        {
            await Task.Delay(ResumeSettleDelay, _lifetime.Token);
            await _controller.ResetLightingAsync(_lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            ReportError("resume-reset", exception);
        }
    }

    private void NotifyUnconfiguredOnce()
    {
        if (_notifiedUnconfigured)
        {
            return;
        }

        _notifiedUnconfigured = true;
        try
        {
            _notifier.Notify(
                "channels-unconfigured",
                "Identify the ARGB channels before dynamic lighting can start.");
        }
        catch (Exception exception)
        {
            ReportError("notification", exception);
        }
    }

    private void UpdateModeChecks()
    {
        _dynamicItem.Checked = _commands.IsModeChecked(OperatingMode.Dynamic);
        _interiorItem.Checked = _commands.IsModeChecked(OperatingMode.InteriorOnly);
        _allOffItem.Checked = _commands.IsModeChecked(OperatingMode.AllOff);
        foreach (var (percent, item) in _brightnessItems)
        {
            item.Checked = _commands.IsBrightnessChecked(percent);
        }
    }

    private void DisposeTraySurface()
    {
        if (_traySurfaceDisposed)
        {
            return;
        }

        _traySurfaceDisposed = true;
        _tooltipTimer.Stop();
        _tooltipTimer.Dispose();
        _notifyIcon.Visible = false;
        _notifyIcon.ContextMenuStrip?.Dispose();
        _notifyIcon.Dispose();
    }

    private void ReportError(string eventName, Exception exception)
    {
        try
        {
            _logger.LogError(eventName, exception.GetType().Name);
        }
        catch
        {
        }

        try
        {
            _notifier.Notify("tray-error", "A tray command failed. See the log for details.");
        }
        catch
        {
        }
    }
}
