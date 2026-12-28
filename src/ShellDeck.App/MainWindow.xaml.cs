using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShellDeck.Core;
using ShellDeck.Ssh;

namespace ShellDeck.App;

public partial class MainWindow : Window, ITabHost
{
    private readonly SessionStore _store;
    private readonly KnownHostsStore _knownHosts = new(AppPaths.KnownHostsFile);
    private readonly LaunchRequest _launch;
    private readonly HashSet<string> _expandedFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _pendingExpand = new(StringComparer.OrdinalIgnoreCase);

    public MainWindow(SessionStore store, LaunchRequest? launch = null)
    {
        _store = store;
        _launch = launch ?? LaunchRequest.None;
        InitializeComponent();

        foreach (var f in store.Folders) _expandedFolders.Add(f); // start with every folder open
        store.Changed += RefreshTree;
        store.Changed += SyncWindowsSearch;
        RefreshTree();
        UpdateVaultText();
        InitializeTabs();
        RestorePlacement();
        Closed += (_, _) => SavePlacement();

        InputBindings.Add(new KeyBinding(new RelayCommand(() => { SearchBox.Focus(); SearchBox.SelectAll(); }), Key.F, ModifierKeys.Control));
        Loaded += (_, _) =>
        {
            SyncWindowsSearch();
            if (_launch.IsEmpty) Tree.Focus();
            else HandleLaunch(_launch, activate: false);
        };
    }

    /// <summary>Opens where it was last time, if that spot is still on a screen.</summary>
    private void RestorePlacement()
    {
        var s = Theme.Settings;
        SidebarColumn.Width = new GridLength(s.SidebarWidth);
        if (s.Window is not { } w || !(w.Width >= MinWidth && w.Height >= MinHeight)) return;

        // Keep at least the title bar reachable: a monitor may have been unplugged since.
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var titleBar = new Rect(w.Left + 40, w.Top, Math.Max(1, w.Width - 80), 30);
        if (!screen.IntersectsWith(titleBar)) return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = w.Left; Top = w.Top;
        Width = Math.Min(w.Width, screen.Width); Height = Math.Min(w.Height, screen.Height);
        if (w.Maximized) WindowState = WindowState.Maximized;
    }

    private void SavePlacement()
    {
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (r.IsEmpty || !double.IsFinite(r.Width)) return;
        var s = Theme.Settings;
        s.Window = new WindowPlacement(r.Left, r.Top, r.Width, r.Height, WindowState == WindowState.Maximized);
        s.SidebarWidth = SidebarColumn.ActualWidth;
        try { s.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a read-only portable drive: keep going */ }
    }

    private void SyncWindowsSearch() => SearchIntegration.Sync(_store, Theme.Settings.WindowsSearchEnabled);

    /// <summary>Opens what a shortcut or the command line asked for.</summary>
    public void HandleLaunch(LaunchRequest request, bool activate)
    {
        if (activate)
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }
        if (OwnedWindows.Count > 0) return; // a dialog is open: don't stack another on it
        if (request.SessionId is { } id)
        {
            if (_store.FindSession(id) is { } session) _ = ConnectSavedAsync(session, request.Mode);
            else MessageBox.Show(this, "That saved session no longer exists.", "ShellDeck", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else if (request.ShowQuickConnect) ShowQuickConnect(request.QuickConnect);
    }

    // ───────────── Sidebar ─────────────

    private void RefreshTree()
    {
        var selected = Tree.SelectedItem switch
        {
            SessionNode s => s.Session.Id.ToString(),
            FolderNode f => "folder:" + f.Path,
            _ => null,
        };
        CollectExpanded(Tree.Items.OfType<TreeNode>());
        _expandedFolders.UnionWith(_pendingExpand);
        _pendingExpand.Clear();

        var nodes = SessionTreeBuilder.Build(_store, SearchBox.Text, _expandedFolders, _connectedSessions);
        Tree.ItemsSource = nodes;
        if (selected is not null) Select(nodes, selected);

        var empty = _store.Sessions.Count == 0 && _store.Folders.Count == 0;
        EmptyState.Visibility = empty && SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Opens a folder and all its parents at the next refresh.</summary>
    private void ExpandTo(string folder)
    {
        var parts = SessionStore.NormalizeFolder(folder).Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 1; i <= parts.Length; i++) _pendingExpand.Add(string.Join('/', parts[..i]));
    }

    private void CollectExpanded(IEnumerable<TreeNode> nodes)
    {
        if (SearchBox.Text.Trim().Length > 0) return; // search expands everything temporarily
        foreach (var f in nodes.OfType<FolderNode>())
        {
            if (f.IsExpanded) _expandedFolders.Add(f.Path);
            else _expandedFolders.Remove(f.Path);
            CollectExpanded(f.Children);
        }
    }

    private static bool Select(IEnumerable<TreeNode> nodes, string key)
    {
        foreach (var n in nodes)
        {
            var k = n switch { SessionNode s => s.Session.Id.ToString(), FolderNode f => "folder:" + f.Path, _ => "" };
            if (k == key) { n.IsSelected = true; return true; }
            if (n is FolderNode folder && Select(folder.Children, key)) return true;
        }
        return false;
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshTree();
    }

    private string SelectedFolderPath => Tree.SelectedItem switch
    {
        FolderNode f => f.Path,
        SessionNode s => s.Session.Folder,
        _ => "",
    };

    private void TreeDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnderMouse(e) is { DataContext: SessionNode node })
        {
            e.Handled = true;
            _ = ConnectSavedAsync(node.Session);
        }
    }

    private void TreeKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key, Tree.SelectedItem)
        {
            case (Key.Enter, SessionNode s): _ = ConnectSavedAsync(s.Session); break;
            case (Key.F2, SessionNode s): EditSession(s.Session); break;
            case (Key.F2, FolderNode f): RenameFolder(f.Path); break;
            case (Key.Delete, SessionNode s): DeleteSession(s.Session); break;
            case (Key.Delete, FolderNode f): DeleteFolder(f.Path); break;
            default: return;
        }
        e.Handled = true;
    }

    private void TreeRightMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ItemUnderMouse(e) is { } item) { item.IsSelected = true; item.Focus(); }
        else if (Tree.SelectedItem is TreeNode n) n.IsSelected = false;
    }

    private TreeViewItem? ItemUnderMouse(MouseEventArgs e)
    {
        var d = e.OriginalSource as DependencyObject;
        while (d is not null and not TreeViewItem) d = VisualTreeHelper.GetParent(d);
        return d as TreeViewItem;
    }

    private void TreeContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = Tree.ContextMenu!;
        menu.Items.Clear();
        MenuItem Item(string header, Action action, string? gesture = null)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "" };
            mi.Click += (_, _) => action();
            return mi;
        }

        switch (Tree.SelectedItem)
        {
            case SessionNode s:
                var connect = Item("Connect", () => _ = ConnectSavedAsync(s.Session), "Enter");
                connect.FontWeight = FontWeights.SemiBold;
                menu.Items.Add(connect);
                menu.Items.Add(Item("Open files (SFTP)", () => _ = ConnectSavedAsync(s.Session, TabMode.Files)));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Edit…", () => EditSession(s.Session), "F2"));
                menu.Items.Add(Item("Duplicate", () => DuplicateSession(s.Session)));
                menu.Items.Add(Item("Delete", () => DeleteSession(s.Session), "Del"));
                break;
            case FolderNode f:
                menu.Items.Add(Item("New session here…", () => NewSession(f.Path)));
                menu.Items.Add(Item("New subfolder…", () => NewFolder(f.Path)));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("Rename…", () => RenameFolder(f.Path), "F2"));
                menu.Items.Add(Item("Delete folder", () => DeleteFolder(f.Path), "Del"));
                break;
            default:
                menu.Items.Add(Item("New session…", () => NewSession("")));
                menu.Items.Add(Item("New folder…", () => NewFolder("")));
                break;
        }
    }

    private void NewSessionClick(object sender, RoutedEventArgs e) => NewSession(SelectedFolderPath);
    private void NewFolderClick(object sender, RoutedEventArgs e) => NewFolder(Tree.SelectedItem is FolderNode f ? f.Path : "");

    private void CredentialsClick(object sender, RoutedEventArgs e) =>
        new CredentialsWindow(_store, picking: false) { Owner = this }.ShowDialog();

    private void NewSession(string folder)
    {
        var dlg = new SessionDialog(_store, null, folder) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result is null) return;
        ExpandTo(dlg.Result.Folder);
        _store.SaveSession(dlg.Result);
        Select(Tree.Items.OfType<TreeNode>(), dlg.Result.Id.ToString());
        if (dlg.ConnectRequested) _ = ConnectSavedAsync(dlg.Result);
    }

    private void EditSession(SavedSession session)
    {
        var dlg = new SessionDialog(_store, session) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.Result is not null)
        {
            ExpandTo(dlg.Result.Folder);
            _store.SaveSession(dlg.Result);
        }
    }

    private void DuplicateSession(SavedSession session)
    {
        var copy = session.Clone();
        copy.Id = Guid.NewGuid();
        copy.Name = session.Name + " (copy)";
        copy.CreatedAt = DateTimeOffset.Now;
        copy.LastConnectedAt = null;
        _store.SaveSession(copy);
        Select(Tree.Items.OfType<TreeNode>(), copy.Id.ToString());
    }

    private void DeleteSession(SavedSession session)
    {
        if (MessageBox.Show(this, $"Delete the session \"{session.Name}\"?", "Delete session",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            _store.DeleteSession(session.Id);
    }

    private void NewFolder(string parent)
    {
        var dlg = new PromptDialog("New folder", parent.Length > 0 ? $"Inside {parent}" : "", "Folder name", echo: true) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var name = SessionStore.NormalizeFolder(dlg.Value);
        if (name.Length == 0) return;
        var path = parent.Length > 0 ? $"{parent}/{name}" : name;
        ExpandTo(path);
        _store.AddFolder(path);
        Select(Tree.Items.OfType<TreeNode>(), "folder:" + path);
    }

    private void RenameFolder(string path)
    {
        var dlg = new PromptDialog("Rename folder", "Use / to move it into another folder.", "Folder path", echo: true, initial: path) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        var newPath = SessionStore.NormalizeFolder(dlg.Value);
        if (newPath.Length == 0 || newPath.Equals(path, StringComparison.Ordinal)) return;
        ExpandTo(newPath);
        _store.RenameFolder(path, newPath);
    }

    private void DeleteFolder(string path)
    {
        var count = _store.Sessions.Count(s => s.Folder.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                                               s.Folder.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase));
        var text = count == 0
            ? $"Delete the folder \"{path}\"?"
            : $"Delete the folder \"{path}\"? Its {count} session(s) won't be deleted; they move up one level.";
        if (MessageBox.Show(this, text, "Delete folder", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            _store.DeleteFolder(path);
    }

    // ───────────── Security settings ─────────────

    private void SettingsClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = SettingsButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(string header, Action action)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }
        Add("Settings…", OpenSettings);
        menu.Items.Add(new Separator());
        if (_store.Protection == VaultProtection.WindowsAccount)
        {
            Add("Protect with a master password…", SetMasterPassword);
        }
        else
        {
            Add("Change master password…", ChangeMasterPassword);
            Add("Remove master password…", RemoveMasterPassword);
        }
        menu.Items.Add(new Separator());
        Add("Open data folder", () => System.Diagnostics.Process.Start("explorer.exe", AppPaths.DataDirOnDisk));
        Add("About ShellDeck", () => Owned(new AboutWindow()).ShowDialog());
        menu.IsOpen = true;
    }

    private void OpenSettings()
    {
        if (new SettingsWindow { Owner = this }.ShowDialog() == true) SyncWindowsSearch();
    }

    private void SetMasterPassword()
    {
        var dlg = MasterPasswordDialog.ForNew("Set master password",
            "A master password encrypts your saved sessions and credentials so they can be opened on any PC. You'll enter it each time ShellDeck starts.");
        if (Owned(dlg).ShowDialog() != true) return;
        _store.SetMasterPassword(dlg.Password);
        UpdateVaultText();
    }

    private bool ConfirmCurrentPassword(string title) =>
        Owned(MasterPasswordDialog.ForUnlock(title, "Enter your current master password.",
            pw => _store.CheckMasterPassword(pw) ? null : "That password is incorrect.")).ShowDialog() == true;

    private Window Owned(Window dialog)
    {
        dialog.Owner = this;
        dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        return dialog;
    }

    private void ChangeMasterPassword()
    {
        if (!ConfirmCurrentPassword("Change master password")) return;
        SetMasterPassword();
    }

    private void RemoveMasterPassword()
    {
        if (!ConfirmCurrentPassword("Remove master password")) return;
        var portableNote = AppPaths.IsPortable
            ? "\n\nShellDeck is in portable mode: without a master password, your sessions won't open on other PCs."
            : "";
        if (MessageBox.Show(this,
                "Your sessions will be protected by your Windows account instead, and ShellDeck won't ask for a password at startup." + portableNote,
                "Remove master password", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
            return;
        _store.SetMasterPassword(null);
        UpdateVaultText();
    }

    private void UpdateVaultText()
    {
        VaultText.Text = _store.Protection == VaultProtection.MasterPassword
            ? "Protected with master password"
            : "Protected by your Windows account";
        if (AppPaths.IsPortable) VaultText.Text += " · portable";
    }
}

internal sealed class RelayCommand(Action execute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute();
}
