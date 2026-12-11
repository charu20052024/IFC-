using SmartWeighing.Desktop.Security;

namespace SmartWeighing.Desktop.ClientConfig;

internal static class RemoteTerminalProvisioner
{
    public static void Provision(
        RemoteClientConfig config,
        string terminalSecret,
        string? configFilePath = null,
        string? secretFilePath = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();

        if (string.IsNullOrWhiteSpace(terminalSecret))
            throw new InvalidOperationException("TERMINAL_SECRET_REQUIRED:Enter the one-time terminal credential.");

        var secretStore = new DpapiTerminalSecretStore(secretFilePath);
        secretStore.SaveSecret(config.TerminalId, terminalSecret);
        config.Save(configFilePath);
    }
}
