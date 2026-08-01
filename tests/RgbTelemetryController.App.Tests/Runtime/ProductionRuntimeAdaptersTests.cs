using RgbTelemetryController.App.Runtime;

namespace RgbTelemetryController.App.Tests.Runtime;

public sealed class ProductionRuntimeAdaptersTests
{
    [Fact]
    public void Process_snapshot_queries_only_the_approved_conflict_names()
    {
        var queried = new List<string>();
        var source = new ProcessSnapshotSource(name =>
        {
            queried.Add(name);
            return name == "iCUE";
        });

        var running = source.GetProcessNames();

        Assert.Equal(["iCUE", "iCUEDevicePluginHost", "Aura", "ArmouryCrate"], queried);
        Assert.Equal(["iCUE"], running);
    }

    [Fact]
    public void Runtime_notification_is_posted_to_the_captured_ui_context()
    {
        var uiContext = new QueueingSynchronizationContext();
        var sink = new RecordingNotificationSink();
        var notifier = new WinFormsRuntimeNotifier(uiContext);
        notifier.Attach(sink);

        notifier.Notify("conflict:icue", "RGB output paused while iCUE is running.");

        Assert.Empty(sink.Items);
        uiContext.Drain();
        Assert.Equal(
            [("conflict:icue", "RGB output paused while iCUE is running.")],
            sink.Items);
    }

    private sealed class QueueingSynchronizationContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _items = [];

        public override void Post(SendOrPostCallback callback, object? state) =>
            _items.Enqueue((callback, state));

        public void Drain()
        {
            while (_items.TryDequeue(out var item))
            {
                item.Callback(item.State);
            }
        }
    }

    private sealed class RecordingNotificationSink : ITrayNotificationSink
    {
        public List<(string Key, string Message)> Items { get; } = [];

        public void ShowNotification(string key, string message) => Items.Add((key, message));
    }
}
