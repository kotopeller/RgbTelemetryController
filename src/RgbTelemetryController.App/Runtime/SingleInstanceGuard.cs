namespace RgbTelemetryController.App.Runtime;

public sealed class SingleInstanceGuard : IDisposable
{
    public const string DefaultMutexName = @"Local\RgbTelemetryController";

    private static readonly object ProcessGate = new();
    private static readonly HashSet<string> OwnedMutexNames = new(StringComparer.Ordinal);
    private readonly Mutex _mutex;
    private readonly string _mutexName;
    private readonly int _ownerThreadId;
    private bool _ownsMutex;
    private bool _disposed;

    private SingleInstanceGuard(Mutex mutex, string mutexName)
    {
        _mutex = mutex;
        _mutexName = mutexName;
        _ownerThreadId = Environment.CurrentManagedThreadId;
        _ownsMutex = true;
    }

    public static bool TryAcquire(out SingleInstanceGuard? guard) => TryAcquire(DefaultMutexName, out guard);

    public static bool TryAcquire(string mutexName, out SingleInstanceGuard? guard)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mutexName);

        lock (ProcessGate)
        {
            if (OwnedMutexNames.Contains(mutexName))
            {
                guard = null;
                return false;
            }

            Mutex? mutex = null;
            try
            {
                mutex = new Mutex(initiallyOwned: false, mutexName);
                try
                {
                    if (!mutex.WaitOne(0))
                    {
                        mutex.Dispose();
                        guard = null;
                        return false;
                    }
                }
                catch (AbandonedMutexException)
                {
                    // Waiting on an abandoned mutex grants ownership to this instance.
                }

                OwnedMutexNames.Add(mutexName);
                guard = new SingleInstanceGuard(mutex, mutexName);
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                mutex?.Dispose();
                guard = null;
                return false;
            }
        }
    }

    public void Dispose()
    {
        var shouldDispose = false;
        try
        {
            lock (ProcessGate)
            {
                if (Environment.CurrentManagedThreadId != _ownerThreadId)
                {
                    throw new InvalidOperationException("SingleInstanceGuard must be disposed on its owner thread.");
                }

                if (_disposed)
                {
                    return;
                }

                if (_ownsMutex)
                {
                    _mutex.ReleaseMutex();
                    _ownsMutex = false;
                    OwnedMutexNames.Remove(_mutexName);
                }

                _disposed = true;
                shouldDispose = true;
            }
        }
        finally
        {
            if (shouldDispose)
            {
                _mutex.Dispose();
            }
        }
    }
}
