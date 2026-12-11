using System.IO;
using System.ComponentModel;
using System.Windows;
using SmartWeighing.Desktop.ClientConfig;
using SmartWeighing.Desktop.Security;

namespace SmartWeighing.Desktop;

public partial class RemoteTerminalProvisioningWindow : Window
{
    public RemoteTerminalProvisioningWindow()
    {
        InitializeComponent();
        CertificatePinInput.IsEnabled = true;
    }

    private void PinTrustOption_Checked(object sender, RoutedEventArgs e)
    {
        if (CertificatePinInput is not null)
            CertificatePinInput.IsEnabled = true;
    }

    private void SystemCaTrustOption_Checked(object sender, RoutedEventArgs e)
    {
        if (CertificatePinInput is not null)
            CertificatePinInput.IsEnabled = false;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var useSystemCa = SystemCaTrustOption.IsChecked == true;
        var config = new RemoteClientConfig
        {
            ServerUrl = ServerUrlInput.Text,
            TerminalId = TerminalIdInput.Text,
            CertificatePinSha256 = useSystemCa ? null : CertificatePinInput.Text,
            AllowSystemCaTrust = useSystemCa,
        };

        try
        {
            RemoteTerminalProvisioner.Provision(config, TerminalSecretInput.Password);
            TerminalSecretInput.Clear();
            MessageBox.Show(
                this,
                $"Remote configuration saved to:\n{RemoteClientConfig.GetDefaultFilePath()}\n\n" +
                $"The DPAPI-protected terminal credential was saved for the current Windows user to:\n{DpapiTerminalSecretStore.GetDefaultFilePath()}\n\n" +
                "Set SMARTWEIGHING_MODE=remote and restart SmartWeighing Desktop to enable remote mode.",
                "Remote Terminal Configured",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            DialogResult = true;
        }
        catch (Exception ex) when (
            ex is InvalidOperationException or IOException or UnauthorizedAccessException or
            ArgumentException or PlatformNotSupportedException or Win32Exception)
        {
            MessageBox.Show(
                this,
                ex.Message,
                "Remote Terminal Configuration Failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            TerminalSecretInput.Clear();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        TerminalSecretInput.Clear();
        DialogResult = false;
    }
}
