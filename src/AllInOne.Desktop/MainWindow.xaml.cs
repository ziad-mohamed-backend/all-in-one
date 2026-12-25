using System.Net.Http;
using System.Windows;

namespace AllInOne.Desktop;

public partial class MainWindow : Window
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(4) };
    private bool _permissionsBound;
    private DesktopSettings _settings = DesktopSettings.Load();

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) => await StartAsync();
    }

    private async Task StartAsync()
    {
        if (!DesktopSettings.Exists())
        {
            if (!PromptForServer())
            {
                Close();
                return;
            }
        }

        await ConnectAsync();
    }

    private async Task ConnectAsync()
    {
        ShowStatus("Connecting to the office server...", canRetry: false);

        if (!await IsServerReachableAsync(_settings.ServerUrl))
        {
            ShowStatus(
                "Cannot reach the office server. Make sure the Expertex PC is on and the server is running.",
                canRetry: true);
            return;
        }

        try
        {
            await Browser.EnsureCoreWebView2Async();
            if (!_permissionsBound)
            {
                _permissionsBound = true;
                Browser.CoreWebView2.PermissionRequested += OnPermissionRequested;
            }

            Browser.CoreWebView2.Navigate(_settings.ServerUrl);
            StatusPanel.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            ShowStatus($"The desktop window could not start. {ex.Message}", canRetry: true);
        }
    }

    // Audio and video clips need the microphone and camera; allow them only for the office server.
    private void OnPermissionRequested(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2PermissionRequestedEventArgs e)
    {
        if (e.PermissionKind is not (Microsoft.Web.WebView2.Core.CoreWebView2PermissionKind.Microphone or Microsoft.Web.WebView2.Core.CoreWebView2PermissionKind.Camera))
        {
            return;
        }

        if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var requested) &&
            Uri.TryCreate(_settings.ServerUrl, UriKind.Absolute, out var server) &&
            string.Equals(requested.Host, server.Host, StringComparison.OrdinalIgnoreCase) &&
            requested.Port == server.Port)
        {
            e.State = Microsoft.Web.WebView2.Core.CoreWebView2PermissionState.Allow;
        }
    }

    private async Task<bool> IsServerReachableAsync(string serverUrl)
    {
        try
        {
            using var response = await _http.GetAsync($"{serverUrl.TrimEnd('/')}/health");
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private bool PromptForServer()
    {
        var dialog = new ServerSetupWindow(_settings.ServerUrl) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        _settings.ServerUrl = dialog.ServerUrl;
        _settings.Save();
        return true;
    }

    private void ShowStatus(string message, bool canRetry)
    {
        StatusPanel.Visibility = Visibility.Visible;
        StatusText.Text = message;
        RetryButton.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
        ChangeServerButton.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Retry_Click(object sender, RoutedEventArgs e) => await ConnectAsync();

    private async void ChangeServer_Click(object sender, RoutedEventArgs e)
    {
        if (PromptForServer())
        {
            await ConnectAsync();
        }
    }
}
