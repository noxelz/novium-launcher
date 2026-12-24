using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using NoviumLauncher.Core;

namespace NoviumLauncher;

/// <summary>
/// The launcher is a bootstrapper: a small window with one loading bar.
///
/// It does one of two things and then gets out of the way:
///   - handed a Play from novium.win (bbclient:// / novium://), it makes sure
///     the 2021E client is on disk - downloading it, with the bar, if not -
///     then starts the game and closes;
///   - opened on its own, it makes sure the client is downloaded so the first
///     Play is instant, then points the player at novium.win.
/// </summary>
public partial class MainWindow : Window
{
    private readonly NoviumApi api = new();
    private readonly Progress<DownloadProgress> progress;
    private JoinRequest? pendingJoin;
    private bool closing;
    private bool updating;
    private bool downloadingStudio;

    public MainWindow()
    {
        InitializeComponent();
        // Created on the UI thread, so its callback marshals back here for us.
        progress = new Progress<DownloadProgress>(OnProgress);
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // So the website can hand future launches straight to this copy.
        try { if (!ProtocolRegistration.IsRegistered()) ProtocolRegistration.Register(); }
        catch (Exception ex) { Log.Warn("protocol registration failed: " + ex.Message); }

        // Update to the published build before doing anything else. If an update
        // starts, the helper relaunches us with the same arguments, so a Play
        // still goes through on the new build.
        BeginWork("Checking for updates...", "Contacting Novium");
        updating = true;
        bool updateStarted = await SelfUpdater.TryUpdateAsync(api, App.RawArgs, progress);
        updating = false;
        if (updateStarted)
        {
            Bar.IsIndeterminate = false;
            Bar.Value = 100;
            StatusText.Text = "Updating launcher...";
            SubText.Text = "Novium will restart in a moment";
            FootText.Text = "";
            await Task.Delay(700);
            CloseSelf();
            return;
        }

        pendingJoin = JoinRequest.Parse(App.PendingLaunchUrl);

        if (pendingJoin != null)
            await RunJoinAsync(pendingJoin);
        else if (App.PendingLaunchUrl != null)
        {
            // A launch link arrived but was not one we could read.
            ShowIdle("That launch link was not valid.",
                     "Press Play on novium.win to start a game.");
        }
        else
            await RunIdleAsync();
    }

    // ------------------------------------------------------------- join path

    private async Task RunJoinAsync(JoinRequest request)
    {
        BeginWork($"Joining place {request.PlaceId}...", "Preparing Novium");
        try
        {
            var outcome = await ClassicJoin.PlayAsync(api, new VersionManager(api), request, progress);
            if (outcome.Started)
            {
                Bar.IsIndeterminate = false;
                Bar.Value = 100;
                StatusText.Text = "Starting the game...";
                SubText.Text = outcome.Message;
                FootText.Text = "";
                Log.Info("client started for " + request.ToSafeString());
                await Task.Delay(1400);
                CloseSelf();
                return;
            }

            Log.Warn("join refused: " + outcome.Message);
            ShowError("Could not start the game", outcome.Message, retry: true);
        }
        catch (Exception ex)
        {
            Log.Error("join failed", ex);
            ShowError("Could not start the game", ex.Message, retry: true);
        }
    }

    // ------------------------------------------------------------- idle path

    private async Task RunIdleAsync()
    {
        BeginWork("Getting Novium ready...", "Checking your game files");
        try
        {
            await new VersionManager(api).EnsureInstalledAsync("2021E", progress);
            ShowIdle("Ready to play", "Press Play on novium.win to start a game.");
        }
        catch (Exception ex)
        {
            Log.Error("client install failed", ex);
            ShowError("Could not download Novium", ex.Message, retry: true);
        }
    }

    // ------------------------------------------------------------- progress

    private void OnProgress(DownloadProgress p)
    {
        switch (p.Stage)
        {
            case "Downloading":
                StatusText.Text = updating ? "Updating launcher..."
                    : downloadingStudio ? "Downloading Studio..." : "Downloading Novium...";
                if (p.Fraction is { } f)
                {
                    Bar.IsIndeterminate = false;
                    Bar.Value = f * 100;
                    SubText.Text = $"{p.BytesRead / 1048576.0:0.#} MB of {p.TotalBytes!.Value / 1048576.0:0.#} MB";
                    FootText.Text = $"{f * 100:0}%";
                }
                else
                {
                    Bar.IsIndeterminate = true;
                    SubText.Text = $"{p.BytesRead / 1048576.0:0.#} MB";
                    FootText.Text = "";
                }
                break;

            case "Extracting":
                StatusText.Text = downloadingStudio ? "Installing Studio..." : "Installing Novium...";
                if (p.Fraction is { } ef)
                {
                    Bar.IsIndeterminate = false;
                    Bar.Value = ef * 100;
                    FootText.Text = $"{ef * 100:0}%";
                }
                else Bar.IsIndeterminate = true;
                SubText.Text = "Unpacking game files";
                break;

            case "Verifying":
                StatusText.Text = "Verifying download...";
                SubText.Text = "Almost there";
                Bar.IsIndeterminate = true;
                FootText.Text = "";
                break;

            case "Installed":
            case "Already downloaded":
                Bar.IsIndeterminate = false;
                Bar.Value = 100;
                FootText.Text = "";
                break;

            default:
                StatusText.Text = string.IsNullOrEmpty(p.Stage) ? StatusText.Text : p.Stage + "...";
                Bar.IsIndeterminate = true;
                FootText.Text = "";
                break;
        }
    }

    // ----------------------------------------------------------- ui helpers

    private void BeginWork(string status, string sub)
    {
        ActionPanel.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;
        Bar.IsIndeterminate = true;
        Bar.Value = 0;
        StatusText.Text = status;
        SubText.Text = sub;
        SubText.Foreground = (System.Windows.Media.Brush)FindResource("Text3");
        FootText.Text = "";
    }

    private void ShowIdle(string status, string sub)
    {
        Bar.IsIndeterminate = false;
        Bar.Value = 100;
        StatusText.Text = status;
        SubText.Text = sub;
        SubText.Foreground = (System.Windows.Media.Brush)FindResource("Text2");
        FootText.Text = "";
        RetryButton.Visibility = Visibility.Collapsed;
        ActionPanel.Visibility = Visibility.Visible;
    }

    private void ShowError(string status, string detail, bool retry)
    {
        Bar.IsIndeterminate = false;
        Bar.Value = 0;
        StatusText.Text = status;
        SubText.Text = detail;
        SubText.Foreground = (System.Windows.Media.Brush)FindResource("Bad");
        FootText.Text = "";
        RetryButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        ActionPanel.Visibility = Visibility.Visible;
    }

    private void CloseSelf()
    {
        closing = true;
        Close();
    }

    // -------------------------------------------------------------- actions

    private void OpenSite_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://novium.win") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn("could not open site: " + ex.Message); }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => CloseSelf();

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (closing) return;
        if (pendingJoin != null) await RunJoinAsync(pendingJoin);
        else await RunIdleAsync();
    }

    private async void OpenStudio_Click(object sender, RoutedEventArgs e)
    {
        if (closing) return;
        BeginWork("Getting Studio ready...", "Checking your Studio files");
        downloadingStudio = true;
        try
        {
            var outcome = await new StudioManager(api).OpenAsync(progress);
            if (outcome.Started)
            {
                Bar.IsIndeterminate = false;
                Bar.Value = 100;
                StatusText.Text = "Studio is opening...";
                SubText.Text = outcome.Message;
                FootText.Text = "";
                Log.Info("studio started");
                await Task.Delay(1400);
                CloseSelf();
                return;
            }

            Log.Warn("studio open refused: " + outcome.Message);
            ShowError("Could not open Studio", outcome.Message, retry: false);
        }
        catch (Exception ex)
        {
            Log.Error("studio open failed", ex);
            ShowError("Could not open Studio", ex.Message, retry: false);
        }
        finally
        {
            downloadingStudio = false;
        }
    }
}
