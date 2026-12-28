using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;

namespace ShellDeck.Ssh;

/// <summary>Files over SFTP, the normal case on almost every server.</summary>
internal sealed class SftpFileSystem : IRemoteFileSystem
{
    private readonly SftpClient _client;
    private int _lost;

    private SftpFileSystem(SftpClient client)
    {
        _client = client;
        HomeDirectory = client.WorkingDirectory;
        client.ErrorOccurred += (_, e) => OnLost(e.Exception.Message);
    }

    public static async Task<IRemoteFileSystem> ConnectAsync(SshConnectionOptions options,
        Func<HostKeyInfo, bool> verifyHostKey, Func<AuthPrompt, string?>? prompt, CancellationToken ct)
    {
        var client = new SftpClient(SshConnector.CreateConnectionInfo(options, prompt))
        {
            KeepAliveInterval = options.KeepAliveInterval,
            OperationTimeout = TimeSpan.FromSeconds(60),
        };
        try
        {
            await SshConnector.ConnectAsync(client, options, verifyHostKey, ct).ConfigureAwait(false);
        }
        catch (SshConnectException ex) when (ex.InnerException is SshException { Message: var m }
                                             && m.Contains("subsystem", StringComparison.OrdinalIgnoreCase))
        {
            throw new SshConnectException($"{options.Host} doesn't offer SFTP.", ConnectFailure.NoSftp, ex);
        }
        return new SftpFileSystem(client);
    }

    public string Protocol => "SFTP";
    public string HomeDirectory { get; }
    public bool IsConnected => _lost == 0 && _client.IsConnected;
    public event Action<string>? ConnectionLost;

    private void OnLost(string reason)
    {
        if (Interlocked.Exchange(ref _lost, 1) == 0) ConnectionLost?.Invoke(reason);
    }

    public async Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct = default)
    {
        var list = new List<RemoteEntry>();
        await foreach (var f in Wrap(_client.ListDirectoryAsync(path, ct), ct).ConfigureAwait(false))
            if (f.Name is not ("." or "..")) list.Add(ToEntry(f.Name, f.FullName, f.Attributes));
        return list;
    }

    private async IAsyncEnumerable<ISftpFile> Wrap(IAsyncEnumerable<ISftpFile> source,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var e = source.GetAsyncEnumerator(ct);
        try
        {
            while (true)
            {
                bool more;
                try { more = await e.MoveNextAsync().ConfigureAwait(false); }
                catch (Exception ex) when (ex is not OperationCanceledException) { throw Friendly(ex, path: null); }
                if (!more) yield break;
                yield return e.Current;
            }
        }
        finally { await e.DisposeAsync().ConfigureAwait(false); }
    }

    public Task<RemoteEntry?> StatAsync(string path, CancellationToken ct = default) => Run(() =>
    {
        try
        {
            var a = _client.GetAttributes(path);
            return (RemoteEntry?)ToEntry(RemoteFiles.NameOf(path), path, a);
        }
        catch (SftpPathNotFoundException) { return null; }
    }, path);

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) =>
        Run(() => _client.CreateDirectoryAsync(path, ct), path);

    public async Task DeleteAsync(RemoteEntry entry, CancellationToken ct = default)
    {
        if (!entry.IsDirectory)
        {
            await Run(() => _client.DeleteFileAsync(entry.FullPath, ct), entry.FullPath).ConfigureAwait(false);
            return;
        }
        foreach (var child in await ListAsync(entry.FullPath, ct).ConfigureAwait(false))
            await DeleteAsync(child, ct).ConfigureAwait(false);
        await Run(() => _client.DeleteDirectoryAsync(entry.FullPath, ct), entry.FullPath).ConfigureAwait(false);
    }

    public async Task RenameAsync(string from, string to, CancellationToken ct = default)
    {
        if (await StatAsync(to, ct).ConfigureAwait(false) is not null)
            throw new IOException($"{RemoteFiles.NameOf(to)} already exists.");
        await Run(() => _client.RenameFileAsync(from, to, ct), from).ConfigureAwait(false);
    }

    public Task SetPermissionsAsync(string path, int mode, CancellationToken ct = default) => Run(() =>
    {
        // SSH.NET takes the octal digits written as a decimal number: 0o755 → 755.
        _client.ChangePermissions(path, short.Parse(Convert.ToString(mode & 0xFFF, 8)));
        return true;
    }, path);

    public Task UploadAsync(Stream source, string remotePath, Action<long> progress, CancellationToken ct = default) =>
        Run(() => _client.UploadFileAsync(source, remotePath, canOverride: true,
            new SyncProgress<UploadFileProgressReport>(r => progress((long)r.TotalBytesUploaded)), ct), remotePath);

    public Task DownloadAsync(string remotePath, Stream target, Action<long> progress, CancellationToken ct = default) =>
        Run(() => _client.DownloadFileAsync(remotePath, target,
            new SyncProgress<DownloadFileProgressReport>(r => progress((long)r.TotalBytesDownloaded)), ct), remotePath);

    public Task SetLastWriteTimeAsync(string path, DateTime utc, CancellationToken ct = default) => Run(() =>
    {
        try { _client.SetLastWriteTimeUtc(path, utc); } catch (SshException) { /* best effort */ }
        return true;
    }, path);

    public void Dispose()
    {
        _lost = 1;
        var c = _client;
        _ = Task.Run(() =>
        {
            try { if (c.IsConnected) c.Disconnect(); } catch { }
            try { c.Dispose(); } catch { }
        });
    }

    private static RemoteEntry ToEntry(string name, string fullPath, SftpFileAttributes a) => new(
        name, fullPath, a.IsDirectory, a.IsSymbolicLink, a.Size, a.LastWriteTimeUtc,
        ModeOf(a), a.UserId.ToString(), a.GroupId.ToString());

    private static int ModeOf(SftpFileAttributes a)
    {
        bool[] bits = [a.OwnerCanRead, a.OwnerCanWrite, a.OwnerCanExecute, a.GroupCanRead, a.GroupCanWrite,
                       a.GroupCanExecute, a.OthersCanRead, a.OthersCanWrite, a.OthersCanExecute];
        var mode = 0;
        for (var i = 0; i < 9; i++) if (bits[i]) mode |= 1 << (8 - i);
        return mode;
    }

    // ───────────── Errors ─────────────

    private async Task Run(Func<Task> action, string path)
    {
        try { await action().ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw Friendly(ex, path); }
    }

    private async Task<T> Run<T>(Func<T> action, string path)
    {
        try { return await Task.Run(action).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw Friendly(ex, path); }
    }

    /// <summary>Turns SSH.NET exceptions into IOExceptions with a message a user can act on.</summary>
    private Exception Friendly(Exception ex, string? path)
    {
        var what = path is null ? "" : RemoteFiles.NameOf(path) is { Length: > 0 } n ? $"{n}: " : $"{path}: ";
        switch (ex)
        {
            case SftpPermissionDeniedException:
                return new IOException($"{what}Permission denied.", ex);
            case SftpPathNotFoundException:
                return new FileNotFoundException($"{what}No such file or folder.", ex);
            case SshConnectionException or ObjectDisposedException or System.Net.Sockets.SocketException:
                OnLost(ex.Message);
                return new IOException("The connection was lost.", ex);
            case SshException when !_client.IsConnected:
                OnLost(ex.Message);
                return new IOException("The connection was lost.", ex);
            case SshException:
                return new IOException($"{what}{ex.Message}", ex);
            default:
                return ex;
        }
    }

    /// <summary>Reports on the calling thread instead of posting to a SynchronizationContext.</summary>
    private sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
