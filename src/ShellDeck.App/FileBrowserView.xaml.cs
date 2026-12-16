using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ShellDeck.Ssh;

namespace ShellDeck.App;

/// <summary>
/// Two-pane file browser for one tab: this PC on the left, the server on the right,
/// and the transfer queue below. Has its own SSH connection, separate from the terminal.
/// </summary>
public partial class FileBrowserView : UserControl, IDisposable
{
    /// <summary>Remembered across tabs for this run, so each new browser starts where the last one was.</summary>
    private static string? s_lastLocalFolder;

    /// <summary>Program and script types that Windows would run rather than open: these go to Notepad.</summary>
    private static readonly HashSet<string> RunnableExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".msi", ".msp",
        ".scr", ".pif", ".lnk", ".hta", ".cpl", ".jar", ".reg", ".url", ".appref-ms", ".application", ".msc", ".scf",
    };

    private readonly ITabHost _host;
    private readonly SshConnectionOptions _options;
    private readonly DispatcherTimer _summaryTimer;
    private readonly DispatcherTimer _refreshTimer;
    private readonly HashSet<FilePane> _panesToRefresh = [];
    private readonly List<RemoteEdit> _edits = [];
    private IRemoteFileSystem? _fs;
    private bool _started;
    private bool _disposed;
    private bool _userDisconnected;
    private string? _remoteFolder;
    private TabState _state = TabState.Starting;
    private string _statusText = "";

    public FileBrowserView(ITabHost host, SshConnectionOptions options)
    {
        InitializeComponent();
        _host = host;
        _options = options;

        LocalPane.Initialize(new LocalFileSource(), "This PC", "");
        RemotePane.Initialize(new RemoteFileSource(() => _fs), options.Display, "");
        LocalPane.CanTransfer = RemotePane.CanTransfer = () => _fs is { IsConnected: true };
        LocalPane.TransferRequested += OnTransferRequested;
        RemotePane.TransferRequested += OnTransferRequested;
        RemotePane.ExplorerDrop += (paths, folder) => Upload(paths, folder);
        LocalPane.OpenFileRequested += (_, row) => OpenLocal(row.FullPath);
        RemotePane.OpenFileRequested += (pane, row) => _ = OpenRemoteAsync(row);
        RemotePane.AddMenuItems = AddRemoteMenuItems;

        Queue = new TransferQueue(() => _fs, ResolveConflictAsync, a => Dispatcher.BeginInvoke(a));
        Queue.ItemCompleted += OnItemCompleted;
        Queue.Items.CollectionChanged += OnTransfersChanged;
        TransfersList.ItemsSource = Queue.Items;

        _summaryTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => UpdateSummary(), Dispatcher);
        _refreshTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (_, _) => RefreshChangedPanes(), Dispatcher);
    }

    public TransferQueue Queue { get; }

    public TabState State => _state;
    public string StatusText => _statusText;
    public string? Protocol => _fs?.Protocol;
    public bool IsLive => _state is TabState.Connected or TabState.Connecting;
    public int ActiveTransfers => Queue.PendingCount;

    /// <summary>Raised when <see cref="State"/> or <see cref="StatusText"/> change.</summary>
    public event Action? StateChanged;

    private void SetState(TabState state, string status)
    {
        _state = state;
        _statusText = status;
        StateChanged?.Invoke();
    }

    // ───────────── Connection ─────────────

    /// <summary>Connects the first time the browser is shown.</summary>
    public void EnsureStarted()
    {
        if (_started) return;
        _started = true;
        var start = s_lastLocalFolder is { } last && Directory.Exists(last) ? last : new LocalFileSource().HomePath;
        _ = LocalPane.NavigateAsync(start, quiet: true);
        _ = ConnectAsync();
    }

    public void Reconnect()
    {
        if (_state == TabState.Connecting || _disposed) return;
        _fs?.Dispose();
        _fs = null;
        _ = ConnectAsync();
    }

    public void Disconnect()
    {
        if (_fs is null) return;
        _userDisconnected = true;
        RememberFolders();
        Queue.CancelAll();
        _fs.Dispose();
        _fs = null;
        RemotePane.ShowMessageOnly("Disconnected.");
        ShowBanner("Disconnected from the server.", "Reconnect");
        SetState(TabState.Disconnected, "Disconnected");
        LocalPane.UpdateTransferButton();
    }

    private async Task ConnectAsync()
    {
        _userDisconnected = false;
        HideBanner();
        SetState(TabState.Connecting, $"Connecting to {_options.Display} for files…");
        RemotePane.ShowMessageOnly($"Connecting to {_options.Display}…");
        try
        {
            var fs = await Task.Run(() => RemoteFiles.ConnectAsync(_options, FileProtocol.Auto, _host.VerifyHostKey, _host.AskForSecret));
            if (_disposed || _userDisconnected) { fs.Dispose(); return; }
            fs.ConnectionLost += reason => Dispatcher.BeginInvoke(() => OnConnectionLost(fs, reason));
            _fs = fs;
            SetState(TabState.Connected, $"Files: connected to {_options.Display} over {fs.Protocol}");
            RemotePane.SetHeader($"{_options.Display}  ·  {fs.Protocol}");

            var folder = _remoteFolder ?? fs.HomeDirectory;
            if (await RemotePane.NavigateAsync(folder, quiet: true) is not null && folder != fs.HomeDirectory)
                await RemotePane.NavigateAsync(fs.HomeDirectory, quiet: true);
            LocalPane.UpdateTransferButton();
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            RemotePane.ShowMessageOnly("Not connected.");
            ShowBanner(ex.Message, "Try again");
            SetState(TabState.Failed, "Files: couldn't connect");
        }
    }

    private void OnConnectionLost(IRemoteFileSystem fs, string reason)
    {
        if (fs != _fs || _disposed) return;
        _fs = null;
        RememberFolders();
        fs.Dispose();
        RemotePane.ShowMessageOnly("Connection lost.");
        ShowBanner($"Connection lost: {reason}" + (Queue.Items.Any(i => !i.IsFinished) ? " Unfinished transfers can be retried after reconnecting." : ""), "Reconnect");
        SetState(TabState.Disconnected, "Files: connection lost");
        LocalPane.UpdateTransferButton();
    }

    private void ShowBanner(string text, string button)
    {
        BannerText.Text = text;
        BannerButton.Content = button;
        Banner.Visibility = Visibility.Visible;
    }

    private void HideBanner() => Banner.Visibility = Visibility.Collapsed;

    private void BannerButtonClick(object sender, RoutedEventArgs e) => Reconnect();

    // ───────────── Transfers ─────────────

    private void OnTransferRequested(FilePane from, IReadOnlyList<FileRow> rows, string? target)
    {
        RememberFolders();
        if (from == LocalPane) Upload(rows.Select(r => r.FullPath), target ?? RemotePane.CurrentPath);
        else Download(rows, target ?? LocalPane.CurrentPath);
    }

    private void Upload(IEnumerable<string> localPaths, string remoteFolder)
    {
        if (_fs is not { IsConnected: true }) return;
        Queue.Upload(localPaths, remoteFolder);
    }

    private void Download(IReadOnlyList<FileRow> rows, string localFolder)
    {
        if (_fs is not { IsConnected: true }) return;
        if (localFolder == "")
        {
            MessageBox.Show(Window.GetWindow(this), "Open a folder on the left first, then download into it.", "ShellDeck",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        Queue.Download(rows.Where(r => r.Entry is not null).Select(r => r.Entry!), localFolder);
    }

    private Task<ConflictDecision> ResolveConflictAsync(TransferConflict conflict) =>
        Dispatcher.InvokeAsync(() =>
        {
            var dlg = new ConflictDialog(conflict) { Owner = Window.GetWindow(this) };
            return dlg.ShowDialog() == true ? dlg.Decision : new ConflictDecision(ConflictAction.Cancel);
        }).Task;

    /// <summary>Refreshes a pane showing the folder something was just copied into (batched).</summary>
    private void OnItemCompleted(TransferItem item)
    {
        var (pane, folder) = item.Direction == TransferDirection.Upload
            ? (RemotePane, RemoteFiles.Parent(item.Target))
            : (LocalPane, Path.GetDirectoryName(item.Target));
        if (folder is null || !SamePath(folder, pane.CurrentPath, pane.Source.IsRemote)) return;
        _panesToRefresh.Add(pane);
        if (!_refreshTimer.IsEnabled) _refreshTimer.Start();
    }

    private static bool SamePath(string a, string b, bool remote) =>
        remote ? a == b : string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private void RefreshChangedPanes()
    {
        _refreshTimer.Stop();
        foreach (var p in _panesToRefresh) _ = p.RefreshAsync();
        _panesToRefresh.Clear();
    }

    private void OnTransfersChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // This runs before the list itself hears of the change: anything that lays the list out
        // (scrolling) must wait, or WPF finds the list out of step with its items and throws.
        var added = e.Action == NotifyCollectionChangedAction.Add && e.NewItems is { Count: > 0 } n ? n[^1] : null;
        Dispatcher.BeginInvoke(() =>
        {
            NoTransfers.Visibility = Queue.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (added is not null && Queue.Items.Contains(added)) TransfersList.ScrollIntoView(added);
            if (!_summaryTimer.IsEnabled) _summaryTimer.Start();
            UpdateSummary();
        }, DispatcherPriority.Background);
    }

    private void UpdateSummary()
    {
        var items = Queue.Items;
        int waiting = 0, running = 0, done = 0, failed = 0;
        double speed = 0;
        foreach (var i in items)
        {
            if (i.IsDirectory && i.State == TransferState.Done) continue;
            switch (i.State)
            {
                case TransferState.Queued: waiting++; break;
                case TransferState.Running: running++; speed += i.BytesPerSecond; break;
                case TransferState.Done: done++; break;
                case TransferState.Failed: failed++; break;
            }
        }
        var parts = new List<string>();
        if (running + waiting > 0) parts.Add($"{running + waiting} to go");
        if (speed > 0) parts.Add(Format.Speed(speed));
        if (done > 0) parts.Add($"{done} done");
        if (failed > 0) parts.Add($"{failed} failed");
        SummaryText.Text = string.Join("  ·  ", parts);
        RetryButton.IsEnabled = items.Any(i => i.State is TransferState.Failed or TransferState.Cancelled);
        ClearButton.IsEnabled = items.Any(i => i.IsFinished);
        CancelAllButton.IsEnabled = running + waiting > 0;
        if (running + waiting == 0) _summaryTimer.Stop();
        StateChanged?.Invoke(); // the window's close check counts active transfers
    }

    private void RetryClick(object sender, RoutedEventArgs e) => Queue.RetryFailed();
    private void ClearClick(object sender, RoutedEventArgs e) { Queue.ClearFinished(); UpdateSummary(); }
    private void CancelAllClick(object sender, RoutedEventArgs e) => Queue.CancelAll();

    private void CancelItemClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TransferItem item) Queue.Cancel(item);
    }

    // ───────────── Opening files ─────────────

    private void OpenLocal(string path)
    {
        if (RunnableExtensions.Contains(Path.GetExtension(path)))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""));
            return;
        }
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(Window.GetWindow(this), $"Couldn't open {Path.GetFileName(path)}.\n\n{ex.Message}", "ShellDeck", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    /// <summary>
    /// Downloads a server file to a private temp folder and opens it. When the file is saved,
    /// the changes go back to the server, the way WinSCP's "edit" works.
    /// </summary>
    private async Task OpenRemoteAsync(FileRow row)
    {
        if (row.Entry is not { } entry || _fs is not { IsConnected: true }) return;
        var existing = _edits.FirstOrDefault(e => e.RemotePath == entry.FullPath && File.Exists(e.LocalPath));
        string local;
        if (existing is not null) local = existing.LocalPath;
        else
        {
            var dir = Path.Combine(Path.GetTempPath(), "ShellDeck", "edit", Guid.NewGuid().ToString("N")[..10]);
            Directory.CreateDirectory(dir);
            var item = Queue.Download([entry], dir)[0];
            await item.WhenFinishedAsync();
            if (item.State != TransferState.Done || _disposed) return;
            local = item.Target;
            _edits.Add(new RemoteEdit(this, local, entry.FullPath));
        }

        // Programs and scripts open as text: running something from a server on this PC is rarely what's meant.
        // Windows' own list of dangerous types (AssocIsDangerous) backs up ShellDeck's list.
        var ext = Path.GetExtension(local);
        var runnable = ext.Length == 0 || RunnableExtensions.Contains(ext) || AssocIsDangerous(ext);
        MarkAsFromInternet(local);
        try
        {
            if (runnable) Process.Start(new ProcessStartInfo("notepad.exe", $"\"{local}\""));
            else Process.Start(new ProcessStartInfo(local) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{local}\"")); // no app for this file type
        }
    }

    /// <summary>
    /// Tags a file the way browsers tag downloads ("Mark of the Web"), so Office opens it in Protected
    /// View and Windows warns before running anything in it.
    /// </summary>
    private static void MarkAsFromInternet(string path)
    {
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }

    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool AssocIsDangerous(string extension);

    /// <summary>Removes edit copies left behind by a crash (older than a day, so another running copy's are safe).</summary>
    public static void CleanUpOldEdits()
    {
        try
        {
            var root = Path.Combine(Path.GetTempPath(), "ShellDeck", "edit");
            if (!Directory.Exists(root)) return;
            foreach (var dir in Directory.EnumerateDirectories(root))
                if (Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow.AddDays(-1))
                    try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Watches one downloaded copy and uploads it whenever it's saved.</summary>
    private sealed class RemoteEdit : IDisposable
    {
        private readonly FileBrowserView _owner;
        private readonly FileSystemWatcher _watcher;
        private readonly DispatcherTimer _debounce;
        private DateTime _lastUploaded;

        public RemoteEdit(FileBrowserView owner, string localPath, string remotePath)
        {
            _owner = owner;
            LocalPath = localPath;
            RemotePath = remotePath;
            _lastUploaded = File.GetLastWriteTimeUtc(localPath);
            // Editors often save by writing a temp file and renaming it, so watch the folder.
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(localPath)!)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            _debounce = new DispatcherTimer(TimeSpan.FromMilliseconds(800), DispatcherPriority.Background, (_, _) => Upload(), owner.Dispatcher);
            _debounce.Stop();
            _watcher.Changed += OnChange;
            _watcher.Created += OnChange;
            _watcher.Renamed += OnChange;
        }

        public string LocalPath { get; }
        public string RemotePath { get; }

        private void OnChange(object sender, FileSystemEventArgs e)
        {
            if (!string.Equals(e.FullPath, LocalPath, StringComparison.OrdinalIgnoreCase)) return;
            _owner.Dispatcher.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); });
        }

        private void Upload()
        {
            _debounce.Stop();
            if (!File.Exists(LocalPath)) return;
            var written = File.GetLastWriteTimeUtc(LocalPath);
            if (written == _lastUploaded) return;
            if (_owner._fs is not { IsConnected: true })
            {
                _owner.ShowBanner($"Couldn't save {Path.GetFileName(LocalPath)} back to the server: not connected. Reconnect, then save it again.", "Reconnect");
                return;
            }
            _lastUploaded = written;
            _owner.Queue.UploadFile(LocalPath, RemotePath, overwrite: true);
        }

        public void Dispose()
        {
            _watcher.Dispose();
            _debounce.Stop();
        }
    }

    // ───────────── Server-only menu items ─────────────

    private void AddRemoteMenuItems(ContextMenu menu, IReadOnlyList<FileRow> rows)
    {
        var mi = new MenuItem { Header = "Permissions…", IsEnabled = _fs is { IsConnected: true } };
        mi.Click += (_, _) => _ = EditPermissionsAsync(rows);
        menu.Items.Add(mi);
    }

    private async Task EditPermissionsAsync(IReadOnlyList<FileRow> rows)
    {
        var first = rows[0].Entry!;
        var what = rows.Count == 1 ? first.Name : $"{rows.Count} items";
        var dlg = new PermissionsDialog(what, first.Permissions) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true || _fs is not { IsConnected: true } fs) return;
        try
        {
            foreach (var r in rows) await fs.SetPermissionsAsync(r.FullPath, dlg.Mode);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), $"Couldn't change permissions.\n\n{ex.Message}", "ShellDeck", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        await RemotePane.RefreshAsync();
    }

    // ───────────── Lifetime ─────────────

    public void RememberFolders()
    {
        if (LocalPane.CurrentPath != "") s_lastLocalFolder = LocalPane.CurrentPath;
        if (RemotePane.HasListing) _remoteFolder = RemotePane.CurrentPath;
    }

    public void FocusBrowser() => RemotePane.FocusList();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RememberFolders();
        _summaryTimer.Stop();
        _refreshTimer.Stop();
        Queue.Dispose();
        foreach (var e in _edits)
        {
            e.Dispose();
            try { Directory.Delete(Path.GetDirectoryName(e.LocalPath)!, recursive: true); } catch { /* still open in an editor */ }
        }
        _fs?.Dispose();
        _fs = null;
    }
}
