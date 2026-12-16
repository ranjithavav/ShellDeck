using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace ShellDeck.Ssh;

public enum TransferDirection { Upload, Download }

public enum TransferState { Queued, Running, Done, Failed, Cancelled, Skipped }

public enum ConflictAction { Overwrite, Skip, Cancel }

/// <summary>The target already exists: what's there, and what would replace it.</summary>
public sealed record TransferConflict(TransferItem Item, long ExistingSize, DateTime? ExistingModifiedUtc,
    long NewSize, DateTime? NewModifiedUtc);

public sealed record ConflictDecision(ConflictAction Action, bool ApplyToAll = false);

/// <summary>One file or folder to copy. Properties change on background threads.</summary>
public sealed class TransferItem : INotifyPropertyChanged
{
    private long _transferred;
    private long _total;
    private TransferState _state = TransferState.Queued;
    private string? _error;
    private double _bytesPerSecond;

    internal TransferItem(TransferDirection direction, string source, string target, string displayName,
        bool isDirectory, long totalBytes, DateTime? sourceModifiedUtc)
    {
        Direction = direction;
        Source = source;
        Target = target;
        DisplayName = displayName;
        IsDirectory = isDirectory;
        _total = totalBytes;
        SourceModifiedUtc = sourceModifiedUtc;
    }

    public TransferDirection Direction { get; }

    /// <summary>Local path for uploads, remote path for downloads.</summary>
    public string Source { get; }

    /// <summary>Remote path for uploads, local path for downloads.</summary>
    public string Target { get; }

    /// <summary>Name, or path relative to the folder being copied, such as "site/css/main.css".</summary>
    public string DisplayName { get; }

    public bool IsDirectory { get; }
    public DateTime? SourceModifiedUtc { get; }

    public long TotalBytes { get => _total; internal set { if (Set(ref _total, value)) OnPropertyChanged(nameof(Percent)); } }

    public long TransferredBytes
    {
        get => _transferred;
        internal set { if (Set(ref _transferred, value)) OnPropertyChanged(nameof(Percent)); }
    }

    public double Percent => _total <= 0 ? (_state == TransferState.Done ? 100 : 0) : Math.Min(100, 100.0 * _transferred / _total);

    public TransferState State
    {
        get => _state;
        internal set
        {
            if (!Set(ref _state, value)) return;
            OnPropertyChanged(nameof(IsFinished));
            OnPropertyChanged(nameof(Percent));
            if (value != TransferState.Running) BytesPerSecond = 0;
        }
    }

    public bool IsFinished => _state is TransferState.Done or TransferState.Failed or TransferState.Cancelled or TransferState.Skipped;

    public string? Error { get => _error; internal set => Set(ref _error, value); }

    public double BytesPerSecond { get => _bytesPerSecond; internal set => Set(ref _bytesPerSecond, value); }

    internal CancellationTokenSource? Cts { get; set; }
    internal int Batch { get; init; }
    internal bool Overwrite { get; init; }

    /// <summary>Completes when the item reaches a final state.</summary>
    public Task WhenFinishedAsync()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PropertyChangedEventHandler? handler = null;
        handler = (_, e) =>
        {
            if (e.PropertyName != nameof(State) || !IsFinished) return;
            PropertyChanged -= handler;
            tcs.TrySetResult();
        };
        PropertyChanged += handler;
        if (IsFinished) { PropertyChanged -= handler; tcs.TrySetResult(); }
        return tcs.Task;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name!);
        return true;
    }

    internal TransferItem CloneForRetry() =>
        new(Direction, Source, Target, DisplayName, IsDirectory, IsDirectory ? 0 : _total, SourceModifiedUtc) { Batch = Batch, Overwrite = Overwrite };
}

/// <summary>
/// Copies files and folders between this PC and the server, one file at a time, in order.
/// Folders are expanded as they are reached, so large trees start copying straight away.
/// </summary>
public sealed class TransferQueue : IDisposable
{
    private const string PartSuffix = ".shelldeck-part";

    private readonly Func<IRemoteFileSystem?> _fileSystem;
    private readonly Func<TransferConflict, Task<ConflictDecision>> _resolveConflict;
    private readonly Action<Action> _post;
    private readonly LinkedList<TransferItem> _pending = new();
    private readonly object _lock = new();
    private Task _worker = Task.CompletedTask;
    private bool _running;
    private int _batch;
    private ConflictAction? _conflictForAll;
    private int _conflictForAllBatch = -1;
    private bool _disposed;

    /// <param name="fileSystem">The current connection; may change after a reconnect.</param>
    /// <param name="resolveConflict">Asks what to do when the target exists.</param>
    /// <param name="post">Runs an action on the UI thread; <see cref="Items"/> is only changed there.</param>
    public TransferQueue(Func<IRemoteFileSystem?> fileSystem, Func<TransferConflict, Task<ConflictDecision>> resolveConflict,
        Action<Action>? post = null)
    {
        _fileSystem = fileSystem;
        _resolveConflict = resolveConflict;
        _post = post ?? (a => a());
    }

    /// <summary>Every transfer, newest last. Changed only through the post callback.</summary>
    public ObservableCollection<TransferItem> Items { get; } = [];

    /// <summary>Raised (through post) when a file or folder finishes copying, so its folder can be refreshed.</summary>
    public event Action<TransferItem>? ItemCompleted;

    /// <summary>Raised (through post) when nothing is left to do.</summary>
    public event Action? Idle;

    public bool IsBusy { get { lock (_lock) return _running; } }

    public int PendingCount { get { lock (_lock) return _pending.Count + (_running ? 1 : 0); } }

    // ───────────── Adding work ─────────────

    public IReadOnlyList<TransferItem> Upload(IEnumerable<string> localPaths, string remoteFolder)
    {
        var batch = Interlocked.Increment(ref _batch);
        var items = new List<TransferItem>();
        foreach (var path in localPaths)
        {
            var name = Path.GetFileName(path.TrimEnd('\\', '/'));
            var target = RemoteFiles.Combine(remoteFolder, name);
            if (Directory.Exists(path))
                items.Add(new TransferItem(TransferDirection.Upload, path, target, name, true, 0, null) { Batch = batch });
            else if (File.Exists(path))
            {
                var info = new FileInfo(path);
                items.Add(new TransferItem(TransferDirection.Upload, path, target, name, false, info.Length, info.LastWriteTimeUtc) { Batch = batch });
            }
        }
        Enqueue(items);
        return items;
    }

    /// <summary>Uploads one file to an exact path. With <paramref name="overwrite"/>, replaces it without asking.</summary>
    public TransferItem UploadFile(string localPath, string remotePath, bool overwrite)
    {
        var info = new FileInfo(localPath);
        var item = new TransferItem(TransferDirection.Upload, localPath, remotePath, RemoteFiles.NameOf(remotePath), false,
            info.Exists ? info.Length : 0, info.Exists ? info.LastWriteTimeUtc : null)
        { Batch = Interlocked.Increment(ref _batch), Overwrite = overwrite };
        Enqueue([item]);
        return item;
    }

    public IReadOnlyList<TransferItem> Download(IEnumerable<RemoteEntry> entries, string localFolder)
    {
        var batch = Interlocked.Increment(ref _batch);
        var items = entries.Select(e => new TransferItem(TransferDirection.Download, e.FullPath,
            Path.Combine(localFolder, SafeLocalName(e.Name)), e.Name, e.IsDirectory, e.IsDirectory ? 0 : e.Length,
            e.LastWriteTimeUtc) { Batch = batch }).ToList();
        Enqueue(items);
        return items;
    }

    private void Enqueue(List<TransferItem> items, LinkedListNode<TransferItem>? after = null)
    {
        if (items.Count == 0 || _disposed) return;
        _post(() => { foreach (var i in items) Items.Add(i); });
        lock (_lock)
        {
            foreach (var item in items)
                after = after is null ? _pending.AddLast(item) : _pending.AddAfter(after, item);
            if (_running) return;
            _running = true;
            _worker = Task.Run(ProcessAsync);
        }
    }

    /// <summary>Children of a folder go right after the folder, ahead of later work.</summary>
    private void EnqueueChildren(TransferItem parent, List<TransferItem> children)
    {
        if (children.Count == 0) return;
        _post(() =>
        {
            var at = Items.IndexOf(parent);
            for (var i = 0; i < children.Count; i++)
                if (at < 0) Items.Add(children[i]); else Items.Insert(at + 1 + i, children[i]);
        });
        lock (_lock)
        {
            LinkedListNode<TransferItem>? node = null;
            foreach (var c in children)
                node = node is null ? _pending.AddFirst(c) : _pending.AddAfter(node, c);
        }
    }

    // ───────────── Control ─────────────

    public void Cancel(TransferItem item)
    {
        lock (_lock)
        {
            if (item.State == TransferState.Queued && _pending.Remove(item))
            {
                item.State = TransferState.Cancelled;
                return;
            }
        }
        item.Cts?.Cancel();
    }

    public void CancelAll()
    {
        List<TransferItem> queued;
        lock (_lock)
        {
            queued = [.. _pending];
            _pending.Clear();
        }
        foreach (var i in queued) i.State = TransferState.Cancelled;
        foreach (var i in Items.ToList()) if (i.State == TransferState.Running) i.Cts?.Cancel();
    }

    /// <summary>Queues failed and cancelled transfers again.</summary>
    public void RetryFailed()
    {
        var again = Items.Where(i => i.State is TransferState.Failed or TransferState.Cancelled).ToList();
        if (again.Count == 0) return;
        foreach (var i in again) Items.Remove(i);
        Enqueue(again.Select(i => i.CloneForRetry()).ToList());
    }

    public void ClearFinished()
    {
        foreach (var i in Items.Where(i => i.IsFinished).ToList()) Items.Remove(i);
    }

    public Task WhenIdleAsync()
    {
        lock (_lock) return _worker;
    }

    public void Dispose()
    {
        _disposed = true;
        CancelAll();
    }

    // ───────────── Work ─────────────

    private async Task ProcessAsync()
    {
        while (true)
        {
            TransferItem item;
            lock (_lock)
            {
                if (_pending.First is null || _disposed)
                {
                    _running = false;
                    _conflictForAll = null;
                    _post(() => Idle?.Invoke());
                    return;
                }
                item = _pending.First.Value;
                _pending.RemoveFirst();
            }

            item.Cts = new CancellationTokenSource();
            item.State = TransferState.Running;
            try
            {
                var fs = _fileSystem();
                if (fs is not { IsConnected: true }) throw new IOException("Not connected. Reconnect, then retry.");
                var result = item.IsDirectory
                    ? await CopyFolderAsync(fs, item, item.Cts.Token).ConfigureAwait(false)
                    : item.Direction == TransferDirection.Upload
                        ? await UploadFileAsync(fs, item, item.Cts.Token).ConfigureAwait(false)
                        : await DownloadFileAsync(fs, item, item.Cts.Token).ConfigureAwait(false);
                item.State = result;
                if (result == TransferState.Done) _post(() => ItemCompleted?.Invoke(item));
            }
            catch (OperationCanceledException)
            {
                item.State = TransferState.Cancelled;
            }
            catch (Exception ex)
            {
                item.Error = ex.Message;
                item.State = TransferState.Failed;
            }
            finally
            {
                item.Cts.Dispose();
                item.Cts = null;
            }
        }
    }

    private async Task<TransferState> CopyFolderAsync(IRemoteFileSystem fs, TransferItem item, CancellationToken ct)
    {
        var children = new List<TransferItem>();
        if (item.Direction == TransferDirection.Upload)
        {
            var existing = await fs.StatAsync(item.Target, ct).ConfigureAwait(false);
            if (existing is { IsDirectory: false })
                throw new IOException($"A file named {RemoteFiles.NameOf(item.Target)} is already there.");
            if (existing is null) await fs.CreateDirectoryAsync(item.Target, ct).ConfigureAwait(false);

            var dir = new DirectoryInfo(item.Source);
            foreach (var child in dir.EnumerateFileSystemInfos().OrderBy(c => c is DirectoryInfo ? 1 : 0).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
            {
                var target = RemoteFiles.Combine(item.Target, child.Name);
                var display = item.DisplayName + "/" + child.Name;
                if (child is DirectoryInfo d)
                {
                    // Don't follow junctions and folder links: they can loop.
                    if (!d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        children.Add(new TransferItem(TransferDirection.Upload, d.FullName, target, display, true, 0, null) { Batch = item.Batch });
                }
                else if (child is FileInfo f)
                    children.Add(new TransferItem(TransferDirection.Upload, f.FullName, target, display, false, f.Length, f.LastWriteTimeUtc) { Batch = item.Batch });
            }
        }
        else
        {
            if (File.Exists(item.Target))
                throw new IOException($"A file named {Path.GetFileName(item.Target)} is already there.");
            Directory.CreateDirectory(item.Target);

            var entries = await fs.ListAsync(item.Source, ct).ConfigureAwait(false);
            foreach (var e in entries.OrderBy(e => e.IsDirectory ? 1 : 0).ThenBy(e => e.Name, StringComparer.Ordinal))
                children.Add(new TransferItem(TransferDirection.Download, e.FullPath, Path.Combine(item.Target, SafeLocalName(e.Name)),
                    item.DisplayName + "/" + e.Name, e.IsDirectory, e.IsDirectory ? 0 : e.Length, e.LastWriteTimeUtc) { Batch = item.Batch });
        }
        EnqueueChildren(item, children);
        return TransferState.Done;
    }

    private async Task<TransferState> UploadFileAsync(IRemoteFileSystem fs, TransferItem item, CancellationToken ct)
    {
        await using var source = new FileStream(item.Source, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 64 * 1024, useAsync: false);
        item.TotalBytes = source.Length;

        var existing = await fs.StatAsync(item.Target, ct).ConfigureAwait(false);
        if (existing is { IsDirectory: true })
            throw new IOException($"A folder named {RemoteFiles.NameOf(item.Target)} is already there.");
        if (existing is not null &&
            await ResolveAsync(item, existing.Length, existing.LastWriteTimeUtc, source.Length, item.SourceModifiedUtc).ConfigureAwait(false) is { } skip)
            return skip;

        var meter = new Meter(item);
        try
        {
            await fs.UploadAsync(source, item.Target, meter.Report, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Don't leave a half-written file behind. If nothing was written and the file was
            // already there (say, opening it was refused), it's the original: leave it alone.
            if (existing is null || meter.Started || ex is OperationCanceledException)
            try { await fs.DeleteAsync(new RemoteEntry(item.DisplayName, item.Target, false, false, 0, null, 0), CancellationToken.None).ConfigureAwait(false); }
            catch { }
            throw;
        }
        meter.Finish(source.Length);
        if (item.SourceModifiedUtc is { } mtime)
            await fs.SetLastWriteTimeAsync(item.Target, mtime, CancellationToken.None).ConfigureAwait(false);
        return TransferState.Done;
    }

    private async Task<TransferState> DownloadFileAsync(IRemoteFileSystem fs, TransferItem item, CancellationToken ct)
    {
        if (Directory.Exists(item.Target))
            throw new IOException($"A folder named {Path.GetFileName(item.Target)} is already there.");
        if (File.Exists(item.Target))
        {
            var local = new FileInfo(item.Target);
            if (await ResolveAsync(item, local.Length, local.LastWriteTimeUtc, item.TotalBytes, item.SourceModifiedUtc).ConfigureAwait(false) is { } skip)
                return skip;
        }

        // Write next to the target, then swap it in, so an interrupted download never
        // replaces a good file with half of one.
        var part = item.Target + PartSuffix;
        var meter = new Meter(item);
        try
        {
            await using (var target = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: false))
                await fs.DownloadAsync(item.Source, target, meter.Report, ct).ConfigureAwait(false);
            File.Move(part, item.Target, overwrite: true);
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
        meter.Finish(new FileInfo(item.Target).Length);
        if (item.SourceModifiedUtc is { } mtime)
            try { File.SetLastWriteTimeUtc(item.Target, mtime); } catch { }
        return TransferState.Done;
    }

    /// <summary>Returns null to go ahead and overwrite, or the state to finish with.</summary>
    private async Task<TransferState?> ResolveAsync(TransferItem item, long existingSize, DateTime? existingTime, long newSize, DateTime? newTime)
    {
        ConflictAction action;
        if (item.Overwrite)
            action = ConflictAction.Overwrite;
        else if (_conflictForAll is { } all && _conflictForAllBatch == item.Batch)
            action = all;
        else
        {
            var decision = await _resolveConflict(new TransferConflict(item, existingSize, existingTime, newSize, newTime)).ConfigureAwait(false);
            action = decision.Action;
            if (decision.ApplyToAll)
            {
                _conflictForAll = action;
                _conflictForAllBatch = item.Batch;
            }
        }

        switch (action)
        {
            case ConflictAction.Overwrite:
                return null;
            case ConflictAction.Skip:
                return TransferState.Skipped;
            default:
                // Cancel stops the rest of this batch too.
                lock (_lock)
                    foreach (var p in _pending.Where(p => p.Batch == item.Batch).ToList())
                    {
                        _pending.Remove(p);
                        p.State = TransferState.Cancelled;
                    }
                return TransferState.Cancelled;
        }
    }

    /// <summary>Windows can't store some names that are fine on Linux. Replace those characters.</summary>
    /// <summary>
    /// A server's file name made safe for Windows: no path separators, ":" (alternate streams),
    /// device names such as CON or NUL, or invisible direction marks that can disguise an
    /// extension ("photo\u202Egpj.exe" shows as "photoexe.jpg").
    /// </summary>
    public static string SafeLocalName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var chars = name
            .Where(c => !IsDirectionMark(c))
            .Select(c => Array.IndexOf(bad, c) >= 0 || char.IsControl(c) ? '_' : c).ToArray();
        var safe = new string(chars).TrimEnd('.', ' ');
        if (safe.Length == 0) return "_";
        var stem = safe.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && (char.IsDigit(stem[3]) || stem[3] is '¹' or '²' or '³')))
            safe = "_" + safe;
        return safe;
    }

    private static bool IsDirectionMark(char c) => c is '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    /// <summary>Updates progress and speed at most ten times a second.</summary>
    private sealed class Meter(TransferItem item)
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _lastBytes;
        private long _lastTicks;

        public bool Started { get; private set; }

        public void Report(long bytes)
        {
            if (bytes > 0) Started = true;
            var now = _clock.ElapsedMilliseconds;
            if (now - _lastTicks < 100) return;
            var rate = (bytes - _lastBytes) * 1000.0 / Math.Max(1, now - _lastTicks);
            item.BytesPerSecond = item.BytesPerSecond == 0 ? rate : item.BytesPerSecond * 0.7 + rate * 0.3;
            item.TransferredBytes = bytes;
            _lastBytes = bytes;
            _lastTicks = now;
        }

        public void Finish(long total)
        {
            item.TotalBytes = total;
            item.TransferredBytes = total;
        }
    }
}
