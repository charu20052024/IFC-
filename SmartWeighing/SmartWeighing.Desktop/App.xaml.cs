using System.Windows;

namespace SmartWeighing.Desktop;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            if (e.Args.Contains("--provision-remote-terminal", StringComparer.OrdinalIgnoreCase))
            {
                var provisioningWindow = new RemoteTerminalProvisioningWindow();
                MainWindow = provisioningWindow;
                provisioningWindow.ShowDialog();
                Shutdown();
                return;
            }

            var mode = DesktopOperatingModeConfiguration.ReadFromEnvironment();
            var window = new MainWindow(mode);
            MainWindow = window;
            window.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Smart Weighing could not start in the configured operating mode.\n\n{ex.Message}",
                "Smart Weighing — Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }
}

