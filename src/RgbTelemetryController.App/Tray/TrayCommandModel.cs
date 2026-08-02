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
    private readonly IChannelMappingDialog _mappingDialog;
    private readonly SemaphoreSlim _mutationGate = new(1, 1);

    public TrayCommandModel(
        ControllerLoop controller,
        IChannelMappingDialog mappingDialog,
        ControllerConfig config)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _mappingDialog = mappingDialog ?? throw new ArgumentNullException(nameof(mappingDialog));
        ArgumentNullException.ThrowIfNull(config);
    }

    public ControllerConfig Config => _controller.GetConfigSnapshot();

    public bool IsModeChecked(OperatingMode mode) =>
        _controller.GetStateSnapshot().Mode == mode;

    public async Task SelectModeAsync(OperatingMode mode, CancellationToken cancellationToken)
    {
        await _mutationGate.WaitAsync(cancellationToken);
        try
        {
            await _controller.SetModeAsync(mode, cancellationToken);
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    public bool IsBrightnessChecked(int percent) => Config.BrightnessPercent == percent;

    public async Task SelectBrightnessAsync(int percent, CancellationToken cancellationToken)
    {
        await _mutationGate.WaitAsync(cancellationToken);
        try
        {
            await _controller.SetBrightnessAsync(percent, cancellationToken);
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
            return await _controller.IdentifyChannelsAsync(ShowMappingAsync, cancellationToken);
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    private ValueTask<ChannelMapping?> ShowMappingAsync(CancellationToken cancellationToken) =>
        _mappingDialog.ShowAsync(Config.Channels, cancellationToken);
}
