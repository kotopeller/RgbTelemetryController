using System.Diagnostics;

namespace RgbTelemetryController.App.Runtime;

internal sealed class ProcessSnapshotSource : IProcessSnapshotSource
{
    private static readonly string[] ApprovedConflictNames =
    [
        "iCUE",
        // iCUE drives ASUS lighting from this host process even when the main window is closed.
        "iCUEDevicePluginHost",
        "Aura",
        "ArmouryCrate"
    ];

    private readonly Func<string, bool> _isRunning;

    public ProcessSnapshotSource()
        : this(IsProcessRunning)
    {
    }

    internal ProcessSnapshotSource(Func<string, bool> isRunning)
    {
        _isRunning = isRunning ?? throw new ArgumentNullException(nameof(isRunning));
    }

    public IReadOnlyList<string> GetProcessNames() =>
        ApprovedConflictNames.Where(_isRunning).ToArray();

    private static bool IsProcessRunning(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }
}

internal interface ITrayNotificationSink
{
    void ShowNotification(string key, string message);
}

internal sealed class WinFormsRuntimeNotifier(SynchronizationContext uiContext) : IRuntimeNotifier
{
    private readonly SynchronizationContext _uiContext =
        uiContext ?? throw new ArgumentNullException(nameof(uiContext));
    private ITrayNotificationSink? _sink;

    public void Attach(ITrayNotificationSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        if (Interlocked.CompareExchange(ref _sink, sink, null) is not null)
        {
            throw new InvalidOperationException("A tray notification sink is already attached.");
        }
    }

    public void Notify(string key, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        var sink = Volatile.Read(ref _sink)
            ?? throw new InvalidOperationException("The tray notification sink is not attached.");
        _uiContext.Post(
            static state =>
            {
                var notification = (PendingNotification)state!;
                notification.Sink.ShowNotification(notification.Key, notification.Message);
            },
            new PendingNotification(sink, key, message));
    }

    private sealed record PendingNotification(
        ITrayNotificationSink Sink,
        string Key,
        string Message);
}
