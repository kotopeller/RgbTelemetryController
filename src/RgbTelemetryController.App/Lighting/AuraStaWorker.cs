using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace RgbTelemetryController.App.Lighting;

internal sealed class AuraStaWorker : IAsyncDisposable
{
    private readonly BlockingCollection<IWorkItem> _queue = new();
    private readonly object _lifecycleGate = new();
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _thread;
    private bool _accepting = true;
    private Task? _stopTask;

    public AuraStaWorker()
    {
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "Aura SDK STA worker"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    public ValueTask InvokeAsync(Action action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        return new ValueTask(InvokeAsync(
            () =>
            {
                action();
                return true;
            },
            cancellationToken).AsTask());
    }

    public ValueTask<T> InvokeAsync<T>(Func<T> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<T>(cancellationToken);
        }

        var workItem = new WorkItem<T>(action, cancellationToken);
        lock (_lifecycleGate)
        {
            if (!_accepting)
            {
                return ValueTask.FromException<T>(new ObjectDisposedException(nameof(AuraStaWorker)));
            }

            _queue.Add(workItem);
        }

        return new ValueTask<T>(workItem.Task);
    }

    public ValueTask StopAsync(Action finalAction)
    {
        ArgumentNullException.ThrowIfNull(finalAction);

        lock (_lifecycleGate)
        {
            if (_stopTask is null)
            {
                _accepting = false;
                var finalWorkItem = new WorkItem<bool>(
                    () =>
                    {
                        finalAction();
                        return true;
                    },
                    CancellationToken.None);
                _queue.Add(finalWorkItem);
                _queue.CompleteAdding();
                _stopTask = CompleteStopAsync(finalWorkItem.Task);
            }

            return new ValueTask(_stopTask);
        }
    }

    public ValueTask DisposeAsync() => StopAsync(static () => { });

    private async Task CompleteStopAsync(Task finalWorkTask)
    {
        Exception? failure = null;
        try
        {
            await finalWorkTask.ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        await _stopped.Task.ConfigureAwait(false);
        _thread.Join();

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private void Run()
    {
        try
        {
            foreach (var workItem in _queue.GetConsumingEnumerable())
            {
                workItem.Execute();
            }
        }
        finally
        {
            _queue.Dispose();
            _stopped.TrySetResult();
        }
    }

    private interface IWorkItem
    {
        void Execute();
    }

    private sealed class WorkItem<T>(Func<T> action, CancellationToken cancellationToken) : IWorkItem
    {
        private readonly TaskCompletionSource<T> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<T> Task => _completion.Task;

        public void Execute()
        {
            if (cancellationToken.IsCancellationRequested)
            {
                _completion.TrySetCanceled(cancellationToken);
                return;
            }

            try
            {
                _completion.TrySetResult(action());
            }
            catch (Exception exception)
            {
                _completion.TrySetException(exception);
            }
        }
    }
}
