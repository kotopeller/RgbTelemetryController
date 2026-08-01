using RgbTelemetryController.App.Runtime;

namespace RgbTelemetryController.App;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        SynchronizationContext.SetSynchronizationContext(
            new WindowsFormsSynchronizationContext());

        if (!SingleInstanceGuard.TryAcquire(out var instance) || instance is null)
        {
            return;
        }

        using (instance)
        {
            AppHost? host = null;
            try
            {
                host = AppHost.CreateProduction();
                host.Start();
                Application.Run(host.TrayContext);
            }
            finally
            {
                // AppHost is the sole cleanup owner. The tray Exit path may have
                // already requested this same idempotent disposal operation.
                host?.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
    }
}
