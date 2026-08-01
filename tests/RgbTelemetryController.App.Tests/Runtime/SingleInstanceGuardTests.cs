using RgbTelemetryController.App.Runtime;

namespace RgbTelemetryController.App.Tests.Runtime;

public sealed class SingleInstanceGuardTests
{
    [Fact]
    public void First_acquisition_succeeds_and_second_acquisition_fails_for_the_same_name()
    {
        var mutexName = CreateUniqueMutexName();

        Assert.True(SingleInstanceGuard.TryAcquire(mutexName, out var first));
        using (first!)
        {
            Assert.False(SingleInstanceGuard.TryAcquire(mutexName, out var second));
            Assert.Null(second);
        }
    }

    [Fact]
    public void Disposing_the_owner_releases_the_mutex_for_a_later_instance()
    {
        var mutexName = CreateUniqueMutexName();

        Assert.True(SingleInstanceGuard.TryAcquire(mutexName, out var first));
        first!.Dispose();

        Assert.True(SingleInstanceGuard.TryAcquire(mutexName, out var second));
        second!.Dispose();
    }

    [Fact]
    public void Disposal_is_idempotent()
    {
        var mutexName = CreateUniqueMutexName();

        Assert.True(SingleInstanceGuard.TryAcquire(mutexName, out var guard));
        guard!.Dispose();
        guard.Dispose();

        Assert.True(SingleInstanceGuard.TryAcquire(mutexName, out var replacement));
        replacement!.Dispose();
    }

    private static string CreateUniqueMutexName() => $"Local\\RgbTelemetryController.Tests.{Guid.NewGuid():N}";
}
