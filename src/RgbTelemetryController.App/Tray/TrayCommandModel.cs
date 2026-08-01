using RgbTelemetryController.App.Configuration;
using RgbTelemetryController.App.Runtime;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.App.Tray;

public interface IChannelMappingDialog
{
    ValueTask<ChannelMapping?> ShowAsync(
        ChannelMapping? current,
        CancellationToken cancellationToken);
}

public sealed class TrayCommandModel
{
    private readonly ControllerLoop _controller;
    private readonly IControllerConfigStore _configStore;
    private readonly IChannelMappingDialog _mappingDialog;

    public TrayCommandModel(
        ControllerLoop controller,
        IControllerConfigStore configStore,
        IChannelMappingDialog mappingDialog,
        ControllerConfig config)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _mappingDialog = mappingDialog ?? throw new ArgumentNullException(nameof(mappingDialog));
        Config = config ?? throw new ArgumentNullException(nameof(config));
    }

    public ControllerConfig Config { get; private set; }

    public bool IsModeChecked(OperatingMode mode) =>
        _controller.GetStateSnapshot().Mode == mode;

    public async Task SelectModeAsync(OperatingMode mode, CancellationToken cancellationToken)
    {
        await _controller.SetModeAsync(mode, cancellationToken);
        var updated = Config with { LastMode = mode };
        await _configStore.SaveAsync(updated, cancellationToken);
        Config = updated;
    }

    public async Task<bool> IdentifyChannelsAsync(CancellationToken cancellationToken)
    {
        return await _controller.IdentifyChannelsAsync(ShowAndPersistMappingAsync, cancellationToken);
    }

    private async ValueTask<ChannelMapping?> ShowAndPersistMappingAsync(CancellationToken cancellationToken)
    {
        var mapping = await _mappingDialog.ShowAsync(Config.Channels, cancellationToken);
        if (mapping is null)
        {
            return null;
        }

        var updated = Config with { Channels = mapping };
        await _configStore.SaveAsync(updated, cancellationToken);
        Config = updated;
        return mapping;
    }
}
