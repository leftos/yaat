namespace Yaat.Client.Services.Speech;

public sealed partial class SherpaCudaInstaller
{
    private const string InstallFailedMessage = "Could not install the GPU runtime. Try again; yaat-client.log has the details.";

    public const string InUseMessage = "The GPU runtime is in use. Set Settings › Speech › Device to CPU, restart YAAT, then try again.";
}
