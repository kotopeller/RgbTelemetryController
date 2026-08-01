using RgbTelemetryController.App.Configuration;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.App.Tests.Configuration;

public sealed class JsonConfigStoreTests
{
    [Fact]
    public async Task Round_trip_preserves_mapping_mode_and_gradient_contents()
    {
        using var temp = new TemporaryDirectory();
        var store = new JsonConfigStore(temp.Path, TimeProvider.System);
        var expected = ControllerConfig.CreateDefault() with
        {
            LastMode = OperatingMode.InteriorOnly,
            Channels = new(ArgbChannel.Strip2, ArgbChannel.Strip1, ArgbChannel.Strip3)
        };

        await store.SaveAsync(expected, CancellationToken.None);
        var actual = await store.LoadOrCreateAsync(CancellationToken.None);

        Assert.Equal(expected.LastMode, actual.LastMode);
        Assert.Equal(expected.Channels, actual.Channels);
        Assert.Equal(expected.TemperatureGradient, actual.TemperatureGradient);
        Assert.Equal(expected.LoadGradient, actual.LoadGradient);
    }

    [Fact]
    public void Mapping_rejects_duplicate_strips() =>
        Assert.Throws<ArgumentException>(() =>
            new ChannelMapping(ArgbChannel.Strip1, ArgbChannel.Strip1, ArgbChannel.Strip3));

    [Fact]
    public void Mapping_properties_are_immutable()
    {
        foreach (var propertyName in new[] { nameof(ChannelMapping.Front), nameof(ChannelMapping.WaterBlock), nameof(ChannelMapping.Internal) })
        {
            var property = typeof(ChannelMapping).GetProperty(propertyName);

            Assert.NotNull(property);
            Assert.Null(property!.GetSetMethod(nonPublic: true));
        }
    }

    [Fact]
    public async Task Malformed_json_is_backed_up_and_replaced_with_defaults()
    {
        using var temp = new TemporaryDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Path, "config.json"), "{broken");
        var store = new JsonConfigStore(temp.Path, TimeProvider.System);

        var loaded = await store.LoadOrCreateAsync(CancellationToken.None);

        var defaults = ControllerConfig.CreateDefault();
        Assert.Equal(defaults.LastMode, loaded.LastMode);
        Assert.Equal(defaults.TemperatureGradient, loaded.TemperatureGradient);
        Assert.Equal(defaults.LoadGradient, loaded.LoadGradient);
        Assert.Single(Directory.GetFiles(temp.Path, "config.invalid-*.json"));
        Assert.True(File.Exists(Path.Combine(temp.Path, "config.json")));
    }

    [Fact]
    public async Task Version_zero_migrates_to_schema_version_one_with_defaults()
    {
        using var temp = new TemporaryDirectory();
        await File.WriteAllTextAsync(
            Path.Combine(temp.Path, "config.json"),
            "{\"SchemaVersion\":0,\"LastMode\":\"AllOff\"}");
        var store = new JsonConfigStore(temp.Path, TimeProvider.System);

        var loaded = await store.LoadOrCreateAsync(CancellationToken.None);

        Assert.Equal(1, loaded.SchemaVersion);
        Assert.Equal(OperatingMode.AllOff, loaded.LastMode);
        Assert.Equal(ControllerConfig.CreateDefault().TemperatureGradient, loaded.TemperatureGradient);
        Assert.DoesNotContain("\"SchemaVersion\": 0", await File.ReadAllTextAsync(Path.Combine(temp.Path, "config.json")));
    }

    [Fact]
    public async Task Future_schema_is_backed_up_and_replaced_with_defaults()
    {
        using var temp = new TemporaryDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Path, "config.json"), "{\"SchemaVersion\":2}");
        var store = new JsonConfigStore(temp.Path, TimeProvider.System);

        var loaded = await store.LoadOrCreateAsync(CancellationToken.None);

        var defaults = ControllerConfig.CreateDefault();
        Assert.Equal(defaults.LastMode, loaded.LastMode);
        Assert.Equal(defaults.TemperatureGradient, loaded.TemperatureGradient);
        Assert.Equal(defaults.LoadGradient, loaded.LoadGradient);
        Assert.Single(Directory.GetFiles(temp.Path, "config.invalid-*.json"));
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("2147483648")]
    public async Task Non_integer_or_out_of_range_schema_is_backed_up_and_replaced_with_defaults(string schemaVersion)
    {
        using var temp = new TemporaryDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Path, "config.json"), $"{{\"SchemaVersion\":{schemaVersion}}}");
        var store = new JsonConfigStore(temp.Path, TimeProvider.System);

        var loaded = await store.LoadOrCreateAsync(CancellationToken.None);

        var defaults = ControllerConfig.CreateDefault();
        Assert.Equal(defaults.LastMode, loaded.LastMode);
        Assert.Equal(defaults.TemperatureGradient, loaded.TemperatureGradient);
        Assert.Equal(defaults.LoadGradient, loaded.LoadGradient);
        Assert.Single(Directory.GetFiles(temp.Path, "config.invalid-*.json"));
    }

    [Theory]
    [InlineData("SchemaVersion", "SchemaVersion")]
    [InlineData("SchemaVersion", "schemaversion")]
    public async Task Duplicate_case_insensitive_schema_properties_are_backed_up_and_replaced_with_defaults(
        string firstName,
        string secondName)
    {
        using var temp = new TemporaryDirectory();
        await File.WriteAllTextAsync(
            Path.Combine(temp.Path, "config.json"),
            $"{{\"{firstName}\":0,\"{secondName}\":1,\"LastMode\":\"AllOff\"}}");
        var store = new JsonConfigStore(temp.Path, TimeProvider.System);

        var loaded = await store.LoadOrCreateAsync(CancellationToken.None);

        Assert.Equal(ControllerConfig.CreateDefault(), loaded);
        Assert.Single(Directory.GetFiles(temp.Path, "config.invalid-*.json"));
    }

    [Theory]
    [InlineData("\"SampleIntervalSeconds\":1e-12")]
    [InlineData("\"SampleIntervalSeconds\":1e100")]
    [InlineData("\"SmoothingTimeConstantSeconds\":1e-12")]
    [InlineData("\"SmoothingTimeConstantSeconds\":1e100")]
    [InlineData("\"SensorHoldSeconds\":0")]
    [InlineData("\"SensorHoldSeconds\":2147483647")]
    public async Task Unsafe_timing_configuration_is_backed_up_and_replaced_with_defaults(string property)
    {
        using var temp = new TemporaryDirectory();
        await File.WriteAllTextAsync(
            Path.Combine(temp.Path, "config.json"),
            $"{{\"SchemaVersion\":1,{property}}}");
        var store = new JsonConfigStore(temp.Path, TimeProvider.System);

        var loaded = await store.LoadOrCreateAsync(CancellationToken.None);

        Assert.Equal(ControllerConfig.CreateDefault(), loaded);
        Assert.Single(Directory.GetFiles(temp.Path, "config.invalid-*.json"));
    }

    [Fact]
    public async Task Save_leaves_no_temporary_file()
    {
        using var temp = new TemporaryDirectory();
        var store = new JsonConfigStore(temp.Path, TimeProvider.System);

        await store.SaveAsync(ControllerConfig.CreateDefault(), CancellationToken.None);

        Assert.False(File.Exists(Path.Combine(temp.Path, "config.json.tmp")));
    }

    [Fact]
    public async Task Temporary_cleanup_failure_does_not_mask_the_primary_save_failure()
    {
        using var temp = new TemporaryDirectory();
        var primaryFailure = new IOException("primary move failure");
        var fileSystem = new FaultingConfigFileSystem(primaryFailure);
        var store = new JsonConfigStore(temp.Path, TimeProvider.System, fileSystem);

        var thrown = await Assert.ThrowsAsync<IOException>(
            () => store.SaveAsync(ControllerConfig.CreateDefault(), CancellationToken.None));

        Assert.Same(primaryFailure, thrown);
        Assert.Equal(1, fileSystem.CleanupAttempts);
    }

    [Fact]
    public async Task Temporary_cleanup_probe_failure_does_not_mask_the_primary_save_failure()
    {
        using var temp = new TemporaryDirectory();
        var primaryFailure = new IOException("primary move failure");
        var fileSystem = new FaultingConfigFileSystem(primaryFailure)
        {
            FailCleanupProbe = true
        };
        var store = new JsonConfigStore(temp.Path, TimeProvider.System, fileSystem);

        var thrown = await Assert.ThrowsAsync<IOException>(
            () => store.SaveAsync(ControllerConfig.CreateDefault(), CancellationToken.None));

        Assert.Same(primaryFailure, thrown);
        Assert.Equal(1, fileSystem.CleanupProbeAttempts);
        Assert.Equal(0, fileSystem.CleanupAttempts);
    }

    [Fact]
    public async Task Concurrent_saves_are_serialized_around_the_shared_temporary_file()
    {
        using var temp = new TemporaryDirectory();
        var store = new JsonConfigStore(temp.Path, TimeProvider.System);
        var first = ControllerConfig.CreateDefault() with { LastMode = OperatingMode.InteriorOnly };
        var second = ControllerConfig.CreateDefault() with { LastMode = OperatingMode.AllOff };

        await Task.WhenAll(
            store.SaveAsync(first, CancellationToken.None),
            store.SaveAsync(second, CancellationToken.None));

        var loaded = await store.LoadOrCreateAsync(CancellationToken.None);
        Assert.Equal(OperatingMode.AllOff, loaded.LastMode);
        Assert.False(File.Exists(Path.Combine(temp.Path, "config.json.tmp")));
    }

    [Fact]
    public async Task Backup_names_use_utc_time_and_avoid_collisions()
    {
        using var temp = new TemporaryDirectory();
        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 8, 1, 12, 34, 56, TimeSpan.Zero));
        var store = new JsonConfigStore(temp.Path, clock);
        var configPath = Path.Combine(temp.Path, "config.json");

        await File.WriteAllTextAsync(configPath, "{broken");
        await store.LoadOrCreateAsync(CancellationToken.None);
        await File.WriteAllTextAsync(configPath, "{also broken");
        await store.LoadOrCreateAsync(CancellationToken.None);

        Assert.Contains(Directory.GetFiles(temp.Path), path => Path.GetFileName(path) == "config.invalid-20260801T1234560000000Z.json");
        Assert.Contains(Directory.GetFiles(temp.Path), path => Path.GetFileName(path) == "config.invalid-20260801T1234560000000Z-1.json");
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class FaultingConfigFileSystem(Exception primaryFailure) : IConfigFileSystem
    {
        public int CleanupAttempts { get; private set; }

        public int CleanupProbeAttempts { get; private set; }

        public bool FailCleanupProbe { get; init; }

        private bool PrimaryFailureThrown { get; set; }

        public bool FileExists(string path)
        {
            if (PrimaryFailureThrown)
            {
                CleanupProbeAttempts++;
                if (FailCleanupProbe)
                {
                    throw new UnauthorizedAccessException("temporary cleanup probe failure");
                }
            }

            return File.Exists(path);
        }

        public void MoveFile(string sourcePath, string destinationPath, bool overwrite)
        {
            if (sourcePath.EndsWith("config.json.tmp", StringComparison.Ordinal))
            {
                PrimaryFailureThrown = true;
                throw primaryFailure;
            }

            File.Move(sourcePath, destinationPath, overwrite);
        }

        public void DeleteFile(string path)
        {
            CleanupAttempts++;
            throw new UnauthorizedAccessException("temporary cleanup failure");
        }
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
