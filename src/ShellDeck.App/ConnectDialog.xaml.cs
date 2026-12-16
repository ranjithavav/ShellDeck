using System.IO;
using System.Windows;
using Microsoft.Win32;
using ShellDeck.Ssh;

namespace ShellDeck.App;

public partial class ConnectDialog : Window
{
    public SshConnectionOptions? Result { get; private set; }

    public ConnectDialog(SshConnectionOptions? previous = null)
    {
        InitializeComponent();
        if (previous is not null)
        {
            HostBox.Text = previous.Host;
            PortBox.Text = previous.Port.ToString();
            UserBox.Text = previous.Username;
            LegacyBox.IsChecked = previous.AllowLegacyAlgorithms;
            if (!string.IsNullOrEmpty(previous.PrivateKeyPath))
            {
                UseKey.IsChecked = true;
                KeyPathBox.Text = previous.PrivateKeyPath;
            }
        }
        Loaded += (_, _) =>
        {
            if (string.IsNullOrEmpty(HostBox.Text)) HostBox.Focus();
            else if (UseKey.IsChecked == true) PassphraseBox.Focus();
            else PasswordBox.Focus();
        };
    }

    private void AuthChanged(object sender, RoutedEventArgs e)
    {
        if (PasswordPanel is null || KeyPanel is null) return;
        var key = UseKey.IsChecked == true;
        PasswordPanel.Visibility = key ? Visibility.Collapsed : Visibility.Visible;
        KeyPanel.Visibility = key ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BrowseKey(object sender, RoutedEventArgs e)
    {
        var sshDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        var dlg = new OpenFileDialog
        {
            Title = "Choose a private key",
            Filter = "All files (*.*)|*.*|PuTTY keys (*.ppk)|*.ppk|PEM keys (*.pem)|*.pem",
            InitialDirectory = Directory.Exists(sshDir) ? sshDir : null,
        };
        if (dlg.ShowDialog(this) == true) KeyPathBox.Text = dlg.FileName;
    }

    private void ConnectClick(object sender, RoutedEventArgs e)
    {
        var host = HostBox.Text.Trim();
        var user = UserBox.Text.Trim();

        // Accept "user@host" typed into the host box.
        var at = host.LastIndexOf('@');
        if (at > 0)
        {
            if (user.Length == 0) user = host[..at];
            host = host[(at + 1)..];
        }

        if (host.Length == 0) { ShowError("Enter a host name or IP address."); return; }
        if (!int.TryParse(PortBox.Text.Trim(), out var port) || port is < 1 or > 65535)
        { ShowError("Port must be a number from 1 to 65535."); return; }
        if (user.Length == 0) { ShowError("Enter a username."); return; }

        var useKey = UseKey.IsChecked == true;
        var keyPath = KeyPathBox.Text.Trim().Trim('"');
        if (useKey && keyPath.Length == 0) { ShowError("Choose a private key file."); return; }
        if (useKey && !File.Exists(keyPath)) { ShowError("That key file doesn't exist."); return; }

        Result = new SshConnectionOptions
        {
            Host = host,
            Port = port,
            Username = user,
            Password = useKey ? null : NullIfEmpty(PasswordBox.Password),
            PrivateKeyPath = useKey ? keyPath : null,
            PrivateKeyPassphrase = useKey ? NullIfEmpty(PassphraseBox.Password) : null,
            AllowLegacyAlgorithms = LegacyBox.IsChecked == true,
        };
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;
}
