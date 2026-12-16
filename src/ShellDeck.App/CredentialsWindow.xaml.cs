using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ShellDeck.Core;
using ShellDeck.Ssh;

namespace ShellDeck.App;

/// <summary>Lists credentials and edits one at a time. Changes are saved with the Save button.</summary>
public partial class CredentialsWindow : Window
{
    private readonly SessionStore _store;
    private Credential? _editing;      // working copy of the selected credential
    private string? _keyText;          // key in the working copy, not yet saved
    private string? _keyFileName;
    private KeyDetails? _keyDetails;
    private bool _suppressSelection;

    /// <summary>The credential to attach, when opened from the session dialog.</summary>
    public Guid? ChosenCredentialId { get; private set; }

    public CredentialsWindow(SessionStore store, Guid? select = null, bool picking = true)
    {
        InitializeComponent();
        _store = store;
        UseButton.Visibility = picking ? Visibility.Visible : Visibility.Collapsed;
        Reload(select ?? store.Credentials.FirstOrDefault()?.Id);
        Closing += (_, e) => { if (!ConfirmLeave()) e.Cancel = true; };
    }

    /// <summary>The fields differ from what's saved.</summary>
    private bool IsDirty()
    {
        if (_editing is null || _store.FindCredential(_editing.Id) is not { } saved) return false;
        return NameBox.Text.Trim() != saved.Name
            || UserBox.Text.Trim() != saved.Username
            || PasswordBox.Password != (saved.Password ?? "")
            || _keyText != saved.PrivateKey
            || (_keyText is not null && PassphraseBox.Password != (saved.PrivateKeyPassphrase ?? ""));
    }

    /// <summary>Unsaved changes: save them, drop them, or stay. Returns false to stay.</summary>
    private bool ConfirmLeave()
    {
        if (!IsDirty()) return true;
        var answer = MessageBox.Show(this, $"Save changes to \"{NameBox.Text.Trim()}\"?", "Credentials",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer switch
        {
            MessageBoxResult.Yes => SaveCurrent(),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    private void Reload(Guid? select)
    {
        _suppressSelection = true;
        var items = _store.Credentials.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        List.ItemsSource = items;
        List.SelectedItem = items.FirstOrDefault(c => c.Id == select);
        _suppressSelection = false;
        Edit(List.SelectedItem as Credential);
    }

    private void ListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSelection) return;
        var target = (List.SelectedItem as Credential)?.Id;
        if (!ConfirmLeave())
        {
            // Stay on the credential being edited.
            _suppressSelection = true;
            List.SelectedItem = e.RemovedItems.Count > 0 ? e.RemovedItems[0] : null;
            _suppressSelection = false;
            return;
        }
        Reload(target); // saving may have rebuilt the list
    }

    private void Edit(Credential? credential)
    {
        _editing = credential?.Clone();
        var has = _editing is not null;
        Fields.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
        SaveButton.IsEnabled = DeleteButton.IsEnabled = UseButton.IsEnabled = has;
        HideError();
        if (_editing is null) return;

        NameBox.Text = _editing.Name;
        UserBox.Text = _editing.Username;
        PasswordBox.Password = _editing.Password ?? "";
        PassphraseBox.Password = _editing.PrivateKeyPassphrase ?? "";
        _keyText = _editing.PrivateKey;
        _keyFileName = _editing.PrivateKeyFileName;
        _keyDetails = null;
        if (_keyText is not null)
            SshKeyInspector.Inspect(_keyText, _editing.PrivateKeyPassphrase, out _keyDetails);
        ShowKey();

        var uses = _store.CountSessionsUsing(_editing.Id);
        UsageText.Text = uses switch
        {
            0 => "Not used by any session yet.",
            1 => "Used by 1 session.",
            _ => $"Used by {uses} sessions.",
        };
        if (string.IsNullOrEmpty(_editing.Name)) NameBox.Focus();
    }

    private void ShowKey()
    {
        if (_keyText is null)
        {
            KeyText.Text = "No key. Import one to sign in without a password.";
        }
        else
        {
            var source = _keyFileName is null ? "Pasted key" : _keyFileName;
            KeyText.Text = _keyDetails is null
                ? $"{source} (enter its passphrase below)"
                : $"{source}\n{_keyDetails.Description}";
        }
        RemoveKeyButton.IsEnabled = _keyText is not null;
        CopyPublicButton.IsEnabled = _keyDetails is not null;
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmLeave()) return;
        var name = "New credential";
        for (var i = 2; _store.Credentials.Any(c => c.Name == name); i++) name = $"New credential {i}";
        var cred = new Credential { Name = name, Username = Environment.UserName.ToLowerInvariant() };
        _store.SaveCredential(cred);
        Reload(cred.Id);
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void DeleteClick(object sender, RoutedEventArgs e)
    {
        if (_editing is null) return;
        var uses = _store.CountSessionsUsing(_editing.Id);
        var text = uses == 0
            ? $"Delete \"{_editing.Name}\"?"
            : $"Delete \"{_editing.Name}\"? {uses} session(s) use it. They'll keep the username and ask for a password when connecting.";
        if (MessageBox.Show(this, text, "Delete credential", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        _store.DeleteCredential(_editing.Id);
        Reload(_store.Credentials.FirstOrDefault()?.Id);
    }

    private void ImportKeyClick(object sender, RoutedEventArgs e)
    {
        var sshDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh");
        var dlg = new OpenFileDialog
        {
            Title = "Import a private key",
            Filter = "All files (*.*)|*.*|PuTTY keys (*.ppk)|*.ppk|PEM keys (*.pem)|*.pem",
            InitialDirectory = Directory.Exists(sshDir) ? sshDir : null,
        };
        if (dlg.ShowDialog(this) != true) return;

        var info = new FileInfo(dlg.FileName);
        if (info.Length > 64 * 1024) { ShowError("That file is too big to be a private key."); return; }
        if (dlg.FileName.EndsWith(".pub", StringComparison.OrdinalIgnoreCase))
        { ShowError("That's a public key (.pub). Choose the private key file without .pub."); return; }
        SetKey(File.ReadAllText(dlg.FileName), info.Name);
    }

    private void PasteKeyClick(object sender, RoutedEventArgs e)
    {
        var text = Clipboard.ContainsText() ? Clipboard.GetText() : "";
        if (text.Length is 0 or > 64 * 1024) { ShowError("The clipboard doesn't contain a private key."); return; }
        SetKey(text, null);
    }

    private void SetKey(string text, string? fileName)
    {
        HideError();
        var result = SshKeyInspector.Inspect(text, PassphraseBox.Password, out var details);
        if (result == KeyCheckResult.NotAKey)
        {
            ShowError("That isn't a private key ShellDeck can read. Use an OpenSSH, PEM or PuTTY .ppk private key.");
            return;
        }
        _keyText = text.Replace("\r\n", "\n");
        _keyFileName = fileName;
        _keyDetails = details;
        ShowKey();
        if (result is KeyCheckResult.NeedsPassphrase or KeyCheckResult.WrongPassphrase)
        {
            ShowError(result == KeyCheckResult.NeedsPassphrase
                ? "This key is protected. Enter its passphrase, then click Save."
                : "The passphrase doesn't unlock this key. Enter the right one, then click Save.");
            PassphraseBox.Focus();
        }
    }

    private void RemoveKeyClick(object sender, RoutedEventArgs e)
    {
        _keyText = _keyFileName = null;
        _keyDetails = null;
        PassphraseBox.Password = "";
        ShowKey();
    }

    private void CopyPublicClick(object sender, RoutedEventArgs e)
    {
        if (_keyDetails is null) return;
        Clipboard.SetText($"{_keyDetails.PublicKeyLine} {UserBox.Text.Trim()}@shelldeck".TrimEnd());
        KeyText.Text = KeyText.Text.Split('\n')[0] + "\n" + _keyDetails.Description + "\nPublic key copied.";
    }

    private bool SaveCurrent()
    {
        if (_editing is null) return true;
        HideError();
        var name = NameBox.Text.Trim();
        var user = UserBox.Text.Trim();
        if (name.Length == 0) { ShowError("Enter a name for this credential."); return false; }
        if (user.Length == 0) { ShowError("Enter a username."); return false; }

        var phrase = PassphraseBox.Password;
        if (_keyText is not null)
        {
            var result = SshKeyInspector.Inspect(_keyText, phrase, out var details);
            if (result == KeyCheckResult.NeedsPassphrase) { ShowError("This key is protected. Enter its passphrase."); PassphraseBox.Focus(); return false; }
            if (result == KeyCheckResult.WrongPassphrase) { ShowError("The passphrase doesn't unlock this key."); PassphraseBox.Focus(); return false; }
            if (result == KeyCheckResult.NotAKey) { ShowError("The key can't be read. Import it again."); return false; }
            _keyDetails = details;
        }

        _editing.Name = name;
        _editing.Username = user;
        _editing.Password = PasswordBox.Password.Length > 0 ? PasswordBox.Password : null;
        _editing.PrivateKey = _keyText;
        _editing.PrivateKeyFileName = _keyText is null ? null : _keyFileName;
        _editing.PrivateKeyDescription = _keyDetails?.Description;
        _editing.PrivateKeyPassphrase = _keyText is not null && phrase.Length > 0 ? phrase : null;
        _store.SaveCredential(_editing);
        Reload(_editing.Id);
        return true;
    }

    private void SaveClick(object sender, RoutedEventArgs e) => SaveCurrent();

    private void UseClick(object sender, RoutedEventArgs e)
    {
        if (_editing is null || !SaveCurrent()) return;
        ChosenCredentialId = _editing.Id;
        Close();
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void HideError() => ErrorText.Visibility = Visibility.Collapsed;
}
