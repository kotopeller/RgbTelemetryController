using System.Windows.Forms;
using RgbTelemetryController.App.Tray;
using RgbTelemetryController.Core.Configuration;

namespace RgbTelemetryController.App.Tests.Tray;

public sealed class ChannelMappingDialogServiceTests
{
    [Fact]
    public async Task Cancellation_after_show_begins_posts_cancel_and_completes_without_a_real_form()
    {
        var view = new FakeModalView();
        var service = new ChannelMappingDialogService(new FakeModalViewFactory(view));
        using var cancellation = new CancellationTokenSource();

        var showing = Task.Run(async () =>
            await service.ShowAsync(null, cancellation.Token));
        await view.ShowStarted;

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => showing);
        Assert.Equal(1, view.PostCancelCount);
        Assert.True(view.IsDisposed);
    }

    private sealed class FakeModalViewFactory(FakeModalView view) : IChannelMappingModalViewFactory
    {
        public IChannelMappingModalView Create(ChannelMapping? current) => view;
    }

    private sealed class FakeModalView : IChannelMappingModalView
    {
        private readonly TaskCompletionSource _showStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ManualResetEventSlim _closed = new();

        public ChannelMapping? Mapping => null;
        public Task ShowStarted => _showStarted.Task;
        public int PostCancelCount { get; private set; }
        public bool IsDisposed { get; private set; }

        public DialogResult ShowDialog()
        {
            _showStarted.TrySetResult();
            _closed.Wait();
            return DialogResult.Cancel;
        }

        public void PostCancel()
        {
            PostCancelCount++;
            _closed.Set();
        }

        public void Dispose()
        {
            IsDisposed = true;
            _closed.Dispose();
        }
    }
}
