using RgbTelemetryController.App.Lighting.Smbus;

namespace RgbTelemetryController.App.Lighting.Ene;

public static class EneDiscovery
{
    public const string SignaturePrefix = "AU";

    private static readonly byte[] CandidateAddresses = [0x40, 0x4E, 0x4F, 0x66, 0x67];

    public static IReadOnlyList<EneController> FindControllers(ISmbusTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);

        var found = new List<EneController>();
        foreach (var address in CandidateAddresses)
        {
            SmbusAddressGuard.ThrowIfForbidden(address);
            var controller = new EneController(transport, address);
            string signature;
            try
            {
                signature = controller.ReadSignature(SignaturePrefix.Length);
            }
            catch (Exception)
            {
                continue;
            }

            if (signature.StartsWith(SignaturePrefix, StringComparison.Ordinal))
            {
                found.Add(controller);
            }
        }

        return found;
    }
}
