using System.Windows;
using System.Windows.Controls;
using ShellDeck.Core;

namespace ShellDeck.App;

/// <summary>Creates or edits a saved session. The store is updated only when Save is clicked.</summary>
public partial class SessionDialog : Window
{
    private sealed record LoginChoice(string Label, Guid? CredentialId)
    {
        public override string ToString() => Label;
    }

    /// <summary>One script in the "Run after connecting" list.</summary>
    public sealed class ScriptChoice(Script script, bool isChecked)
    {
        public Script Script { get; } = script;
        public string Name => Script.Name;
        public bool IsChecked { get; set; } = isChecked;
    }

    private const string AskLabel = "Ask for password when connecting";
    private readonly SessionStore _store;
    private readonly SavedSession _session;
    private readonly bool _isNew;
    private bool _nameTouched;

    public SavedSession? Result { get; private set; }
    public bool ConnectRequested => ConnectAfterSave.IsChecked == true;

    public SessionDialog(SessionStore store, SavedSession? existing, string? folder = null)
    {
        InitializeComponent();
        _store = store;
        _isNew = existing is null;
        _session = existing?.Clone() ?? new SavedSession { Folder = folder ?? "" };
        Title = _isNew ? "New session" : $"Edit session — {_session.Name}";
        ConnectAfterSave.Visibility = _isNew ? Visibility.Visible : Visibility.Collapsed;
        ConnectAfterSave.IsChecked = _isNew;

        NameBox.Text = _session.Name;
        _nameTouched = !_isNew;
        NameBox.TextChanged += (_, _) => _nameTouched = NameBox.IsKeyboardFocusWithin || _nameTouched;
        FolderBox.ItemsSource = store.Folders;
        FolderBox.Text = _session.Folder;
        HostBox.Text = _session.Host;
        PortBox.Text = _session.Port.ToString();
        UserBox.Text = _session.Username ?? "";
        LoadCredentials(_session.CredentialId);
        LoadScripts(_session.ScriptIds);
        LegacyBox.IsChecked = _session.AllowLegacyAlgorithms;

        Loaded += (_, _) => (_isNew ? HostBox : NameBox).Focus();
        if (_isNew) HostBox.Focus();
    }

    private void LoadCredentials(Guid? select)
    {
        var choices = new List<LoginChoice> { new(AskLabel, null) };
        choices.AddRange(_store.Credentials
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => new LoginChoice($"{c.Name}  ({c.Summary})", c.Id)));
        CredentialBox.ItemsSource = choices;
        CredentialBox.SelectedItem = choices.FirstOrDefault(c => c.CredentialId == select) ?? choices[0];
    }

    /// <summary>Checked scripts run in the order they're listed: the session's order first, then the rest.</summary>
    private void LoadScripts(IReadOnlyCollection<Guid> chosen)
    {
        var order = chosen.ToList();
        var choices = _store.Scripts
            .OrderBy(s => order.IndexOf(s.Id) is var i and >= 0 ? i : int.MaxValue)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select(s => new ScriptChoice(s, order.Contains(s.Id)))
            .ToList();
        ScriptList.ItemsSource = choices;
        ScriptList.Visibility = choices.Count == 0 ? Visibility.Hidden : Visibility.Visible;
        NoScripts.Visibility = choices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private List<Guid> CheckedScripts() =>
        ((IEnumerable<ScriptChoice>?)ScriptList.ItemsSource ?? []).Where(c => c.IsChecked).Select(c => c.Script.Id).ToList();

    private void ManageScripts(object sender, RoutedEventArgs e)
    {
        var chosen = CheckedScripts();
        new ScriptsWindow(_store, canRun: false) { Owner = this }.ShowDialog();
        LoadScripts(chosen);
    }

    private void CredentialChanged(object sender, SelectionChangedEventArgs e)
    {
        var none = (CredentialBox.SelectedItem as LoginChoice)?.CredentialId is null;
        UsernamePanel.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HostChanged(object sender, TextChangedEventArgs e)
    {
        // Suggest a name from the host until the user types their own.
        if (!_nameTouched) NameBox.Text = HostBox.Text.Trim();
    }

    private void ManageCredentials(object sender, RoutedEventArgs e)
    {
        var current = (CredentialBox.SelectedItem as LoginChoice)?.CredentialId;
        var win = new CredentialsWindow(_store, current) { Owner = this };
        win.ShowDialog();
        LoadCredentials(win.ChosenCredentialId ?? current);
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        var host = HostBox.Text.Trim();
        var user = UserBox.Text.Trim();
        var at = host.LastIndexOf('@');
        if (at > 0)
        {
            if (user.Length == 0) user = host[..at];
            host = host[(at + 1)..];
        }
        if (host.Length == 0) { ShowError("Enter a host name or IP address."); return; }
        if (!int.TryParse(PortBox.Text.Trim(), out var port) || port is < 1 or > 65535)
        { ShowError("Port must be a number from 1 to 65535."); return; }

        var credentialId = (CredentialBox.SelectedItem as LoginChoice)?.CredentialId;
        var name = NameBox.Text.Trim();

        _session.Name = name.Length > 0 ? name : host;
        _session.Folder = SessionStore.NormalizeFolder(FolderBox.Text);
        _session.Host = host;
        _session.Port = port;
        _session.CredentialId = credentialId;
        _session.Username = user.Length > 0 ? user : null;
        _session.ScriptIds = CheckedScripts();
        _session.AllowLegacyAlgorithms = LegacyBox.IsChecked == true;
        Result = _session;
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
