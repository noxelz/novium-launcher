using System.Diagnostics;
using System.Windows;

namespace NoviumInstaller;

public partial class SetupWindow : Window
{
    private readonly Installer installer = new();
    private CancellationTokenSource? cts;
    private bool finished;

    public SetupWindow()
    {
        InitializeComponent();
        PathText.Text = Installer.InstallRoot;

        if (File.Exists(Installer.LauncherExe))
        {
            HeadlineText.Text = "Reinstall the Novium Launcher";
            InstallButton.Content = "Reinstall";
            ReinstallText.Visibility = Visibility.Visible;
        }

        if (App.Silent)
        {
            Loaded += async (_, _) =>
            {
                Hide();
                try { await InstallAsync(); Application.Current.Shutdown(0); }
                catch { Application.Current.Shutdown(1); }
            };
        }
    }

    private async void InstallButton_Click(object sender, RoutedEventArgs e) => await InstallAsync();

    private async Task InstallAsync()
    {
        InstallButton.IsEnabled = false;
        Bar.Visibility = Visibility.Visible;
        cts = new CancellationTokenSource();

        var progress = new Progress<Step>(s =>
        {
            StatusText.Text = s.Text;
            StatusText.Foreground = (System.Windows.Media.Brush)FindResource("Text2");
            if (s.Fraction is { } f) { Bar.IsIndeterminate = false; Bar.Value = f * 100; }
            else Bar.IsIndeterminate = true;
        });

        try
        {
            await installer.RunAsync(progress, cts.Token);
            finished = true;
            Bar.IsIndeterminate = false;
            Bar.Value = 100;
            HeadlineText.Text = "Novium Launcher is installed";
            StatusText.Text = "Installed to " + Installer.InstallRoot;
            LaunchButton.Visibility = Visibility.Visible;
            InstallButton.Visibility = Visibility.Collapsed;
            CloseButton.Content = "Finish";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Setup was cancelled.";
            InstallButton.IsEnabled = true;
            Bar.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Bar.Visibility = Visibility.Collapsed;
            StatusText.Foreground = (System.Windows.Media.Brush)FindResource("Bad");
            StatusText.Text = ex.Message;
            InstallButton.IsEnabled = true;
            InstallButton.Content = "Try again";
            if (App.Silent) throw;
        }
    }

    private void LaunchButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Installer.LauncherExe)
            {
                WorkingDirectory = Installer.InstallRoot,
                UseShellExecute = true,
            });
            Close();
        }
        catch (Exception ex)
        {
            StatusText.Foreground = (System.Windows.Media.Brush)FindResource("Bad");
            StatusText.Text = "Could not start the launcher: " + ex.Message;
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        // Closing mid-download should stop the download, not leave it running.
        if (!finished) cts?.Cancel();
        Close();
    }
}
