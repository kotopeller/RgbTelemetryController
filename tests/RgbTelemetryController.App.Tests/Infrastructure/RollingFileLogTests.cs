using RgbTelemetryController.App.Infrastructure;
using System.Text;

namespace RgbTelemetryController.App.Tests.Infrastructure;

public sealed class RollingFileLogTests
{
    [Fact]
    public void Rotates_at_one_mebibyte_and_keeps_exactly_three_files()
    {
        using var temp = new TemporaryDirectory();
        using var log = new RollingFileLog(temp.Path, TimeProvider.System, @"C:\Users\TestUser");
        var payload = new string('x', 600_000);

        log.LogError("rotation-test", payload);
        log.LogError("rotation-test", payload);
        log.LogError("rotation-test", payload);

        var files = Directory.GetFiles(temp.Path).Select(Path.GetFileName).OrderBy(name => name).ToArray();
        Assert.Equal(new[] { "controller.log", "controller.log.1", "controller.log.2" }, files);
        Assert.All(Directory.GetFiles(temp.Path), path => Assert.InRange(new FileInfo(path).Length, 1, RollingFileLog.MaxFileBytes));
        Assert.False(File.Exists(Path.Combine(temp.Path, "controller.log.3")));
    }

    [Fact]
    public void Replaces_profile_prefix_case_insensitively()
    {
        using var temp = new TemporaryDirectory();
        using var log = new RollingFileLog(temp.Path, TimeProvider.System, @"C:\Users\TestUser");

        log.LogError("profile-test", @"c:\users\testuser\Documents\secret.txt");

        var entry = File.ReadAllText(Path.Combine(temp.Path, "controller.log"));
        Assert.Contains("<profile>\\Documents\\secret.txt", entry, StringComparison.Ordinal);
        Assert.DoesNotContain("TestUser", entry, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Uses_utc_iso_timestamp()
    {
        using var temp = new TemporaryDirectory();
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 8, 1, 12, 34, 56, TimeSpan.FromHours(3)));
        using var log = new RollingFileLog(temp.Path, clock, @"C:\Users\TestUser");

        log.LogError("utc-test", "InvalidOperationException");

        var entry = File.ReadAllText(Path.Combine(temp.Path, "controller.log"));
        Assert.StartsWith("2026-08-01T09:34:56.0000000+00:00 ", entry, StringComparison.Ordinal);
    }

    [Fact]
    public void Never_exceeds_the_one_mebibyte_limit_at_the_exact_entry_boundary()
    {
        using var temp = new TemporaryDirectory();
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 8, 1, 12, 34, 56, TimeSpan.FromHours(3)));
        using var log = new RollingFileLog(temp.Path, clock, @"C:\Users\TestUser");
        const string timestamp = "2026-08-01T09:34:56.0000000+00:00";
        var overhead = Encoding.UTF8.GetByteCount($"{timestamp} boundary-test {Environment.NewLine}");
        var payload = new string('x', checked((int)(RollingFileLog.MaxFileBytes - overhead)));

        log.LogError("boundary-test", payload);

        var length = new FileInfo(Path.Combine(temp.Path, "controller.log")).Length;
        Assert.Equal(RollingFileLog.MaxFileBytes, length);
    }

    [Fact]
    public void Rotation_removes_a_stale_fourth_archive()
    {
        using var temp = new TemporaryDirectory();
        var activePath = Path.Combine(temp.Path, "controller.log");
        File.WriteAllBytes(activePath, new byte[RollingFileLog.MaxFileBytes]);
        File.WriteAllText($"{activePath}.1", "first archive");
        File.WriteAllText($"{activePath}.2", "second archive");
        File.WriteAllText($"{activePath}.3", "stale archive");
        using var log = new RollingFileLog(temp.Path, TimeProvider.System, @"C:\Users\TestUser");

        log.LogError("rotation-test", "InvalidOperationException");

        Assert.False(File.Exists($"{activePath}.3"));
        Assert.Equal(
            new[] { "controller.log", "controller.log.1", "controller.log.2" },
            Directory.GetFiles(temp.Path).Select(Path.GetFileName).OrderBy(name => name));
    }

    [Fact]
    public async Task Concurrent_writers_emit_complete_serialized_entries()
    {
        using var temp = new TemporaryDirectory();
        using var log = new RollingFileLog(temp.Path, TimeProvider.System, @"C:\Users\TestUser");

        await Task.WhenAll(Enumerable.Range(0, 100).Select(index => Task.Run(() =>
            log.LogError($"event-{index}", "InvalidOperationException"))));

        var entries = File.ReadAllLines(Path.Combine(temp.Path, "controller.log"));
        Assert.Equal(100, entries.Length);
        Assert.All(Enumerable.Range(0, 100), index => Assert.Contains(entries, entry => entry.Contains($"event-{index} ", StringComparison.Ordinal)));
    }

    [Fact]
    public void Logging_after_disposal_throws_and_disposal_is_idempotent()
    {
        using var temp = new TemporaryDirectory();
        var log = new RollingFileLog(temp.Path, TimeProvider.System, @"C:\Users\TestUser");

        log.Dispose();
        log.Dispose();

        Assert.Throws<ObjectDisposedException>(() => log.LogError("after-dispose", "InvalidOperationException"));
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"RgbTelemetryController.Tests.{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
