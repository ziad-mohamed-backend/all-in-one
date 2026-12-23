using System.Windows;

namespace AllInOne.Desktop;

public partial class ServerSetupWindow : Window
{
    public string ServerUrl { get; private set; } = "";

    public ServerSetupWindow(string currentUrl)
    {
        InitializeComponent();
        ServerUrlBox.Text = currentUrl;
        ServerUrlBox.Focus();
        ServerUrlBox.SelectAll();
    }

    private void Connect_Click(object sender, RoutedEventArgs e)
    {
        var url = ServerUrlBox.Text.Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            ErrorText.Text = "Enter a valid http or https address.";
            return;
        }

        ServerUrl = url;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
