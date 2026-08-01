using System.Collections.Concurrent;

namespace RgbTelemetryController.App.Lighting;

internal sealed class AuraStaWorker : IAsyncDisposable
{
    private readonly BlockingCollection<IWorkItem> _queue = new();
    private readonly object _lifecycleGate = new();
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Thread _thread;
    private bool _accepting = true;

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

    public ValueTask DisposeAsync()
    {
        lock (_lifecycleGate)
        {
            if (_accepting)
            {
                _accepting = false;
                _queue.CompleteAdding();
            }
        }

        if (Environment.CurrentManagedThreadId == _thread.ManagedThreadId)
        {
            return ValueTask.CompletedTask;
        }

        _thread.Join();
        return new ValueTask(_stopped.Task);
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
