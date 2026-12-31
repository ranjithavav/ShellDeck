using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShellDeck.Core;
using ShellDeck.Ssh;

namespace ShellDeck.App;

/// <summary>Tabs: opening, switching, closing and reordering connections.</summary>
public partial class MainWindow
{
    private static readonly string AppTitle = $"ShellDeck v{AboutWindow.Version}";
    private static readonly Brush Green = new SolidColorBrush(Color.FromRgb(0x1D, 0x9E, 0x75));
    private static readonly Brush Amber = new SolidColorBrush(Color.FromRgb(0xBA, 0x75, 0x17));
    private static readonly Brush Gray = new SolidColorBrush(Color.FromRgb(0x88, 0x87, 0x80));
    private static readonly Brush Red = new SolidColorBrush(Color.FromRgb(0xE2, 0x4B, 0x4A));

    private readonly ObservableCollection<TerminalTab> _tabs = [];
    private HashSet<Guid> _connectedSessions = [];
    private TerminalTab? _selected;
    private SshConnectionOptions? _lastQuickConnect;
    private Point _dragStart;
    private TerminalTab? _dragCandidate;
    private bool _closingConfirmed;

    private TerminalTab? SelectedTab => _selected;

    private void InitializeTabs()
    {
        TabStrip.ItemsSource = _tabs;
        UpdateChrome();

        // Same shortcuts as inside the terminal, for when the sidebar has focus.
        void Bind(Key key, ModifierKeys mods, Action action) => InputBindings.Add(new KeyBinding(new RelayCommand(action), key, mods));
        var cs = ModifierKeys.Control | ModifierKeys.Shift;
        Bind(Key.T, cs, () => ShowQuickConnect());
        Bind(Key.N, cs, () => ShowQuickConnect());
        Bind(Key.W, cs, () => { if (SelectedTab is { } t) CloseTab(t); });
        Bind(Key.D, cs, () => { if (SelectedTab is { } t) DuplicateTab(t); });
        Bind(Key.F, cs, () => ToggleFiles());
        Bind(Key.P, cs, OpenCommandPalette);
        Bind(Key.Tab, ModifierKeys.Control, () => CycleTab(+1));
        Bind(Key.Tab, cs, () => CycleTab(-1));
        for (var i = 1; i <= 9; i++)
        {
            var n = i;
            Bind(Key.D0 + i, ModifierKeys.Alt, () => GoToTab(n));
        }

        Closing += OnWindowClosing;
        Closed += (_, _) => { foreach (var t in _tabs) t.Dispose(); };
    }

    // ───────────── Opening tabs ─────────────

    private void QuickConnectClick(object sender, RoutedEventArgs e) => ShowQuickConnect();
    private void ReconnectClick(object sender, RoutedEventArgs e) => SelectedTab?.Reconnect();
    private void DisconnectClick(object sender, RoutedEventArgs e) => SelectedTab?.Disconnect();

    private void ShowQuickConnect(SshConnectionOptions? prefill = null)
    {
        var dlg = new ConnectDialog(prefill ?? _lastQuickConnect) { Owner = this };
        if (dlg.ShowDialog() == true && dlg.Result is not null)
        {
            _lastQuickConnect = dlg.Result;
            _ = OpenTab(dlg.Result, null, dlg.Result.Display);
        }
        else
        {
            SelectedTab?.Focus();
        }
    }

    /// <summary>Opens a saved session in a new tab, asking for anything that isn't saved.</summary>
    private Task ConnectSavedAsync(SavedSession session, TabMode mode = TabMode.Terminal)
    {
        var cred = _store.FindCredential(session.CredentialId);
        var user = cred?.Username ?? session.Username;
        var target = session.Port == 22 ? session.Host : $"{session.Host}:{session.Port}";

        if (string.IsNullOrEmpty(user))
        {
            var ask = new PromptDialog(session.Name, $"Connecting to {target}", "Username", echo: true) { Owner = this };
            if (ask.ShowDialog() != true || string.IsNullOrWhiteSpace(ask.Value)) return Task.CompletedTask;
            user = ask.Value.Trim();
        }

        var password = cred?.Password;
        if (password is null && cred?.PrivateKey is null)
        {
            // Nothing saved: ask now, the way PuTTY does, so servers that only offer
            // plain password login work too. Kept in memory for this tab's reconnects.
            var ask = new PromptDialog(session.Name, $"{user}@{target}", "Password", echo: false) { Owner = this };
            if (ask.ShowDialog() != true) return Task.CompletedTask;
            password = ask.Value;
        }

        var options = new SshConnectionOptions
        {
            Host = session.Host,
            Port = session.Port,
            Username = user,
            Password = password,
            PrivateKeyText = cred?.PrivateKey,
            PrivateKeyPassphrase = cred?.PrivateKeyPassphrase,
            AllowLegacyAlgorithms = session.AllowLegacyAlgorithms,
        };
        return OpenTab(options, session.Id, session.Name, mode);
    }

    private async Task OpenTab(SshConnectionOptions options, Guid? savedSessionId, string title, TabMode mode = TabMode.Terminal)
    {
        var tab = new TerminalTab(this, options, savedSessionId, title);
        tab.PropertyChanged += OnTabPropertyChanged;
        tab.View.Resized += (_, _) => { if (tab == SelectedTab) UpdateSize(); };
        TerminalHost.Children.Add(tab.View);
        _tabs.Add(tab);
        SelectTab(tab);
        try
        {
            await tab.StartAsync(mode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            MessageBox.Show(this,
                "The terminal needs the Microsoft Edge WebView2 Runtime, which is part of Windows 11.\n\n" + ex.Message,
                "ShellDeck", MessageBoxButton.OK, MessageBoxImage.Error);
            CloseTab(tab);
        }
        if (tab == SelectedTab) { UpdateSize(); tab.Focus(); }
    }

    private void DuplicateTab(TerminalTab tab) =>
        _ = OpenTab(tab.Options, tab.SavedSessionId, tab.Title, tab.Mode);

    /// <summary>Ctrl+Shift+F: between the terminal and the file browser.</summary>
    private void ToggleFiles()
    {
        if (SelectedTab is { } t) t.SetMode(t.Mode == TabMode.Files ? TabMode.Terminal : TabMode.Files);
    }

    private void TerminalModeClick(object sender, RoutedEventArgs e) => SelectedTab?.SetMode(TabMode.Terminal);
    private void FilesModeClick(object sender, RoutedEventArgs e) => SelectedTab?.SetMode(TabMode.Files);

    // ───────────── Selecting, closing, moving ─────────────

    private void SelectTab(TerminalTab? tab)
    {
        _selected = tab;
        foreach (var t in _tabs) t.IsSelected = t == tab;
        UpdateChrome();
        if (tab is null) return;
        tab.Focus();
        ScrollTabIntoView(tab);
    }

    private void CycleTab(int step)
    {
        if (_tabs.Count == 0) return;
        var i = SelectedTab is null ? 0 : _tabs.IndexOf(SelectedTab);
        SelectTab(_tabs[((i + step) % _tabs.Count + _tabs.Count) % _tabs.Count]);
    }

    /// <summary>Alt+1..8 go to that tab; Alt+9 goes to the last, as in browsers.</summary>
    private void GoToTab(int number)
    {
        if (_tabs.Count == 0) return;
        SelectTab(number == 9 ? _tabs[^1] : _tabs[Math.Min(number, _tabs.Count) - 1]);
    }

    private void CloseTab(TerminalTab tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        tab.PropertyChanged -= OnTabPropertyChanged;
        _tabs.RemoveAt(index);
        TerminalHost.Children.Remove(tab.View);
        if (tab.Files is not null) TerminalHost.Children.Remove(tab.Files);
        tab.Dispose();
        if (tab == SelectedTab)
            SelectTab(_tabs.Count == 0 ? null : _tabs[Math.Min(index, _tabs.Count - 1)]);
        UpdateConnectedSessions();
    }

    private void CloseTabs(IEnumerable<TerminalTab> tabs)
    {
        foreach (var t in tabs.ToList()) CloseTab(t);
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_closingConfirmed) return;
        var live = _tabs.Sum(t => t.OpenConnections);
        var transfers = _tabs.Sum(t => t.ActiveTransfers);
        if (live == 0 && transfers == 0) return;
        var text = transfers > 0
            ? $"{(transfers == 1 ? "A file transfer is" : $"{transfers} file transfers are")} still running. Close ShellDeck and stop {(transfers == 1 ? "it" : "them")}?"
            : live == 1 ? "Close ShellDeck and its open connection?" : $"Close ShellDeck and its {live} open connections?";
        if (MessageBox.Show(this, text, "ShellDeck", MessageBoxButton.OKCancel, transfers > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question) != MessageBoxResult.OK)
            e.Cancel = true;
        else
            _closingConfirmed = true;
    }

    private static TerminalTab? TabOf(object sender) => (sender as FrameworkElement)?.DataContext as TerminalTab;

    private void TabMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (TabOf(sender) is not { } tab) return;
        SelectTab(tab);
        _dragStart = e.GetPosition(TabStrip);
        _dragCandidate = tab;
    }

    private void TabMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate is null) return;
        var delta = e.GetPosition(TabStrip) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance) return;
        var tab = _dragCandidate;
        _dragCandidate = null;
        DragDrop.DoDragDrop((DependencyObject)sender, new DataObject(typeof(TerminalTab), tab), DragDropEffects.Move);
        tab.Focus();
    }

    private void TabMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
        if (e.ChangedButton == MouseButton.Middle && TabOf(sender) is { } tab)
        {
            CloseTab(tab);
            e.Handled = true;
        }
    }

    /// <summary>Moves the dragged tab as it passes over other tabs.</summary>
    private void TabDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        if (e.Data.GetData(typeof(TerminalTab)) is not TerminalTab dragged || TabOf(sender) is not { } target) return;
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
        if (dragged == target) return;
        _tabs.Move(_tabs.IndexOf(dragged), _tabs.IndexOf(target));
    }

    private void TabDrop(object sender, DragEventArgs e) => e.Handled = true;

    private void TabCloseClick(object sender, RoutedEventArgs e)
    {
        if (TabOf(sender) is { } tab) CloseTab(tab);
    }

    private void TabRightClick(object sender, MouseButtonEventArgs e)
    {
        if (TabOf(sender) is not { } tab) return;
        SelectTab(tab);
        var menu = new ContextMenu();
        MenuItem Item(string header, Action action, string? gesture = null, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "", IsEnabled = enabled };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
            return mi;
        }
        var index = _tabs.IndexOf(tab);
        Item(tab.Mode == TabMode.Files ? "Show terminal" : "Show files (SFTP)", ToggleFiles, "Ctrl+Shift+F");
        Item("Duplicate tab", () => DuplicateTab(tab), "Ctrl+Shift+D");
        Item("Reconnect", tab.Reconnect, enabled: tab.State != TabState.Connecting);
        Item("Disconnect", tab.Disconnect, enabled: tab.IsLive);
        Item("Rename tab…", () => RenameTab(tab));
        if (tab.SavedSessionId is { } sid && _store.FindSession(sid) is { } saved)
            Item("Edit saved session…", () => EditSession(saved));
        menu.Items.Add(new Separator());
        Item("Close", () => CloseTab(tab), "Ctrl+Shift+W");
        Item("Close other tabs", () => CloseTabs(_tabs.Where(t => t != tab)), enabled: _tabs.Count > 1);
        Item("Close tabs to the right", () => CloseTabs(_tabs.Skip(index + 1)), enabled: index < _tabs.Count - 1);
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void RenameTab(TerminalTab tab)
    {
        var dlg = new PromptDialog("Rename tab", "Leave empty to use the session's name.", "Tab name", echo: true, initial: tab.Title) { Owner = this };
        if (dlg.ShowDialog() == true) tab.Rename(dlg.Value);
        tab.Focus();
    }

    private void TabStripWheel(object sender, MouseWheelEventArgs e)
    {
        TabScroller.ScrollToHorizontalOffset(TabScroller.HorizontalOffset - e.Delta / 2.0);
        e.Handled = true;
    }

    private void ScrollTabIntoView(TerminalTab tab)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (TabStrip.ItemContainerGenerator.ContainerFromItem(tab) is FrameworkElement el) el.BringIntoView();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // ───────────── Window chrome for the selected tab ─────────────

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender == SelectedTab && e.PropertyName is nameof(TerminalTab.StatusText) or nameof(TerminalTab.Title) or nameof(TerminalTab.Mode) or nameof(TerminalTab.RunningScript))
            UpdateChrome();
    }

    private void UpdateChrome()
    {
        var tab = SelectedTab;
        NoTabs.Visibility = tab is null ? Visibility.Visible : Visibility.Collapsed;
        if (tab is null)
        {
            Title = AppTitle;
            TitleText.Text = _tabs.Count == 0 ? "No open connections" : "";
            StatusDot.Fill = Gray;
            StatusText.Text = "Ready";
            SizeText.Text = "";
            ReconnectButton.IsEnabled = DisconnectButton.IsEnabled = false;
            TerminalModeButton.IsEnabled = FilesModeButton.IsEnabled = false;
            TerminalModeButton.IsChecked = FilesModeButton.IsChecked = false;
            ScriptsIcon.ClearValue(TextBlock.ForegroundProperty);
            return;
        }

        Title = $"{tab.Title} — {AppTitle}";
        TitleText.Text = tab.Title == tab.Options.Display ? tab.Title : $"{tab.Title}  ·  {tab.Options.Display}";
        StatusText.Text = tab.StatusText;
        StatusDot.Fill = tab.State switch
        {
            TabState.Connected => Green,
            TabState.Connecting or TabState.Reconnecting => Amber,
            TabState.Failed => Red,
            _ => Gray,
        };
        if (tab.RunningScript is null) ScriptsIcon.ClearValue(TextBlock.ForegroundProperty);
        else ScriptsIcon.SetResourceReference(TextBlock.ForegroundProperty, "Sd.Warning");
        TerminalModeButton.IsEnabled = FilesModeButton.IsEnabled = true;
        TerminalModeButton.IsChecked = tab.Mode == TabMode.Terminal;
        FilesModeButton.IsChecked = tab.Mode == TabMode.Files;
        var shownState = tab.Mode == TabMode.Files ? tab.Files?.State ?? TabState.Starting : tab.State;
        StatusDot.Fill = shownState switch
        {
            TabState.Connected => Green,
            TabState.Connecting or TabState.Reconnecting => Amber,
            TabState.Failed => Red,
            _ => Gray,
        };
        ReconnectButton.IsEnabled = shownState is not (TabState.Connecting or TabState.Starting);
        DisconnectButton.IsEnabled = tab.IsLive;
        UpdateSize();
    }

    private void UpdateSize() =>
        SizeText.Text = SelectedTab switch
        {
            null => "",
            { Mode: TabMode.Files } t => t.Files?.Protocol ?? "",
            var t => $"{t.View.Columns}×{t.View.Rows}",
        };

    private void UpdateConnectedSessions()
    {
        var now = _tabs.Where(t => t.State == TabState.Connected && t.SavedSessionId is not null)
            .Select(t => t.SavedSessionId!.Value).ToHashSet();
        if (now.SetEquals(_connectedSessions)) return;
        _connectedSessions = now;
        RefreshTree();
    }

    // ───────────── ITabHost ─────────────

    void ITabHost.TabConnected(TerminalTab tab)
    {
        if (tab.SavedSessionId is { } id) _store.MarkConnected(id);
    }

    void ITabHost.TabStateChanged(TerminalTab tab)
    {
        if (tab == SelectedTab) UpdateChrome();
        UpdateConnectedSessions();
    }

    void ITabHost.TabCommand(TerminalTab tab, string command)
    {
        switch (command)
        {
            case "new-connection": ShowQuickConnect(); break;
            case "close-tab": CloseTab(tab); break;
            case "duplicate-tab": DuplicateTab(tab); break;
            case "toggle-files": ToggleFiles(); break;
            case "command-palette": OpenCommandPalette(); break;
            case "next-tab": CycleTab(+1); break;
            case "prev-tab": CycleTab(-1); break;
            case var c when c.StartsWith("tab-") && int.TryParse(c[4..], out var n): GoToTab(n); break;
        }
    }

    void ITabHost.AddView(TerminalTab tab, UIElement view) => TerminalHost.Children.Add(view);

    IReadOnlyList<Script> ITabHost.ScriptsToRun(TerminalTab tab) =>
        tab.SavedSessionId is { } id && _store.FindSession(id) is { } saved ? _store.ScriptsFor(saved) : [];

    // ───────────── Scripts ─────────────

    private void ScriptsClick(object sender, RoutedEventArgs e)
    {
        var tab = SelectedTab;
        var menu = new ContextMenu();
        MenuItem Item(string header, Action action, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
            return mi;
        }

        if (tab?.RunningScript is { } running)
        {
            Item($"Stop “{running}”", tab.StopScript);
            menu.Items.Add(new Separator());
        }
        var canRun = tab?.CanRunScript == true;
        var scripts = _store.Scripts.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (scripts.Count > 0)
        {
            menu.Items.Add(new MenuItem
            {
                Header = canRun ? "Run in this terminal" : tab is null ? "Open a connection to run a script" : "Connect the terminal to run a script",
                IsEnabled = false,
            });
            foreach (var script in scripts)
                Item("    " + script.Name.Replace("_", "__"), () => RunScript(tab!, script), canRun);
            menu.Items.Add(new Separator());
        }
        var palette = Item("Command palette…", OpenCommandPalette);
        palette.InputGestureText = "Ctrl+Shift+P";
        Item(scripts.Count == 0 ? "Write a script…" : "Manage scripts…", ManageScripts);
        menu.PlacementTarget = ScriptsButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OpenCommandPalette()
    {
        if (OwnedWindows.Count > 0) return;
        var tab = SelectedTab;
        var connected = _tabs.Where(t => t.CanRunScript).ToList();
        var scripts = _store.Scripts.ToList();
        var palette = new CommandPalette(scripts, tab?.CanRunScript == true, connected.Count);
        palette.PlaceOver(this);
        palette.ShowDialog();
        if (palette.Chosen is not { } item) { tab?.Focus(); return; }

        var targets = palette.AllTabs ? connected : tab is { CanRunScript: true } ? [tab] : [];
        switch (item.Action)
        {
            case PaletteAction.RunScript when item.Script is { } script:
                foreach (var t in targets) RunScript(t, script, focus: t == tab);
                break;
            case PaletteAction.SendCommand when item.Text is { } command:
                foreach (var t in targets)
                {
                    if (t.Mode != TabMode.Terminal) t.SetMode(TabMode.Terminal);
                    _ = t.SendCommandAsync(command);
                }
                UpdateChrome();
                tab?.Focus();
                break;
            case PaletteAction.SaveCommand when item.Text is { } command:
                SaveCommandAsScript(command);
                break;
            case PaletteAction.ManageScripts:
                ManageScripts();
                break;
        }
    }

    private void SaveCommandAsScript(string command)
    {
        var baseName = command.Length > 40 ? command[..40].TrimEnd() + "…" : command;
        var name = baseName;
        for (var i = 2; _store.Scripts.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)); i++) name = $"{baseName} {i}";
        var script = new Script { Name = name, Body = command };
        _store.SaveScript(script);
        StatusText.Text = $"Saved “{name}”. Rename or edit it under Scripts → Manage scripts.";
        SelectedTab?.Focus();
    }

    private void ManageScripts()
    {
        var tab = SelectedTab;
        var win = new ScriptsWindow(_store, canRun: tab?.CanRunScript == true) { Owner = this };
        win.ShowDialog();
        if (win.ScriptToRun is { } script && tab is not null) RunScript(tab, script);
        else tab?.Focus();
    }

    private void RunScript(TerminalTab tab, Script script, bool focus = true)
    {
        if (tab.Mode != TabMode.Terminal) tab.SetMode(TabMode.Terminal);
        UpdateChrome();
        if (focus) tab.Focus();
        _ = tab.RunScriptsAsync([script]);
    }

    /// <summary>Runs on SSH.NET's thread during connect; asks the user on the UI thread.</summary>
    public bool VerifyHostKey(HostKeyInfo key)
    {
        var status = _knownHosts.Check(key);
        if (status == HostKeyStatus.Trusted) return true;

        return Dispatcher.Invoke(() =>
        {
            // Two tabs to the same new host: the first answer counts for both.
            status = _knownHosts.Check(key);
            if (status == HostKeyStatus.Trusted) return true;

            string text;
            MessageBoxImage icon;
            if (status == HostKeyStatus.Changed)
            {
                text = $"WARNING: the host key for {key.HostId} has changed.\n\n" +
                       "This can mean someone is intercepting the connection, or that the server was reinstalled.\n\n" +
                       $"New key: {key.KeyType}\nSHA256:{key.FingerprintSha256}\n\n" +
                       "Connect anyway and replace the saved key? Choose No unless you know why the key changed.";
                icon = MessageBoxImage.Warning;
            }
            else
            {
                text = $"First connection to {key.HostId}.\n\n" +
                       $"Server key: {key.KeyType}\nSHA256:{key.FingerprintSha256}\n\n" +
                       "Trust this server and remember its key?";
                icon = MessageBoxImage.Question;
            }
            var answer = MessageBox.Show(this, text, "Verify server", MessageBoxButton.YesNo, icon,
                status == HostKeyStatus.Changed ? MessageBoxResult.No : MessageBoxResult.Yes);
            if (answer != MessageBoxResult.Yes) return false;
            _knownHosts.Trust(key);
            return true;
        });
    }

    public string? AskForSecret(AuthPrompt prompt) => Dispatcher.Invoke(() =>
    {
        var dlg = new PromptDialog(prompt.Target, prompt.Instruction, prompt.Request, prompt.IsEchoed) { Owner = this };
        return dlg.ShowDialog() == true ? dlg.Value : null;
    });
}
