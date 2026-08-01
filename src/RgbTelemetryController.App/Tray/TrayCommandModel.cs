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
    private readonly SemaphoreSlim _mutationGate = new(1, 1);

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
        await _mutationGate.WaitAsync(cancellationToken);
        try
        {
            var updated = Config with { LastMode = mode };
            await _configStore.SaveAsync(updated, cancellationToken);
            await _controller.SetModeAsync(mode, CancellationToken.None);
            Config = updated;
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    public async Task<bool> IdentifyChannelsAsync(CancellationToken cancellationToken)
    {
        await _mutationGate.WaitAsync(cancellationToken);
        try
        {
            return await _controller.IdentifyChannelsAsync(ShowAndPersistMappingAsync, cancellationToken);
        }
        finally
        {
            _mutationGate.Release();
        }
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
