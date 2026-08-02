using RgbTelemetryController.App.Runtime;

namespace RgbTelemetryController.App.Tests.Runtime;

public sealed class ConflictDetectorTests
{
    [Theory]
    [InlineData("iCUE")]
    [InlineData("iCUEDevicePluginHost")]
    [InlineData("Aura")]
    [InlineData("ArmouryCrate")]
    public void Known_rgb_process_is_a_conflict(string name)
    {
        var detector = new ConflictDetector(new FakeProcessSnapshotSource(name));

        Assert.Equal(name, detector.GetConflict());
    }

    [Theory]
    [InlineData("ICUE.exe")]
    [InlineData("iCUE5.exe")]
    [InlineData("auraservice.EXE")]
    [InlineData("AuraCreator.exe")]
    [InlineData("AuraWallpaperService.exe")]
    [InlineData("ArmouryCrate.Service.exe")]
    [InlineData("LightingService.exe")]
    public void Conflict_matching_uses_executable_base_names_case_insensitively(string name)
    {
        var detector = new ConflictDetector(new FakeProcessSnapshotSource(name));

        Assert.Equal(name, detector.GetConflict());
    }

    [Theory]
    [InlineData("RgbTelemetryController")]
    [InlineData("NotiCUE")]
    [InlineData("Aurora")]
    [InlineData("MyAuraHelper")]
    [InlineData("Armoury")]
    public void Unrelated_process_is_not_a_conflict(string name)
    {
        var detector = new ConflictDetector(new FakeProcessSnapshotSource(name));

        Assert.Null(detector.GetConflict());
    }

    private sealed class FakeProcessSnapshotSource(params string[] names) : IProcessSnapshotSource
    {
        public IReadOnlyList<string> GetProcessNames() => names;
    }
}
