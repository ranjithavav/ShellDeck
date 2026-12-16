using System.Globalization;
using System.Text.RegularExpressions;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace ShellDeck.Ssh;

/// <summary>
/// Files for servers without SFTP: SCP moves the data, and ordinary shell commands
/// (ls, mkdir, mv, rm, chmod) do the browsing. Needs a POSIX shell on the server.
/// </summary>
internal sealed partial class ScpFileSystem : IRemoteFileSystem
{
    private readonly SshClient _ssh;
    private readonly SshConnectionOptions _options;
    private readonly Func<HostKeyInfo, bool> _verifyHostKey;
    private readonly Func<AuthPrompt, string?>? _prompt;
    private readonly SemaphoreSlim _scpLock = new(1, 1);
    private ScpClient? _scp;
    private int _lost;

    private ScpFileSystem(SshClient ssh, string home, SshConnectionOptions options,
        Func<HostKeyInfo, bool> verifyHostKey, Func<AuthPrompt, string?>? prompt)
    {
        _ssh = ssh;
        HomeDirectory = home;
        _options = options;
        _verifyHostKey = verifyHostKey;
        _prompt = prompt;
        ssh.ErrorOccurred += (_, e) => OnLost(e.Exception.Message);
    }

    public static async Task<IRemoteFileSystem> ConnectAsync(SshConnectionOptions options,
        Func<HostKeyInfo, bool> verifyHostKey, Func<AuthPrompt, string?>? prompt, CancellationToken ct)
    {
        var ssh = new SshClient(SshConnector.CreateConnectionInfo(options, prompt)) { KeepAliveInterval = options.KeepAliveInterval };
        await SshConnector.ConnectAsync(ssh, options, verifyHostKey, ct).ConfigureAwait(false);
        string home;
        try
        {
            using var cmd = ssh.CreateCommand("pwd");
            await cmd.ExecuteAsync(ct).ConfigureAwait(false);
            home = cmd.Result.Trim();
            if (!home.StartsWith('/')) home = "/";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ssh.Dispose();
            throw new SshConnectException($"Connected, but the server won't run commands, so SCP can't be used: {ex.Message}", ConnectFailure.Other, ex);
        }
        return new ScpFileSystem(ssh, home, options, verifyHostKey, prompt);
    }

    public string Protocol => "SCP";
    public string HomeDirectory { get; }
    public bool IsConnected => _lost == 0 && _ssh.IsConnected;
    public event Action<string>? ConnectionLost;

    private void OnLost(string reason)
    {
        if (Interlocked.Exchange(ref _lost, 1) == 0) ConnectionLost?.Invoke(reason);
    }

    // ───────────── Browsing with shell commands ─────────────

    public async Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct = default)
    {
        var output = await LsAsync("-la", path, ct).ConfigureAwait(false);
        var list = new List<RemoteEntry>();
        foreach (var line in output.Split('\n'))
            if (ParseLsLine(line.TrimEnd('\r'), path) is { } e && e.Name is not ("." or ".."))
                list.Add(e);
        return list;
    }

    public async Task<RemoteEntry?> StatAsync(string path, CancellationToken ct = default)
    {
        string output;
        try { output = await LsAsync("-ladL", path, ct).ConfigureAwait(false); }
        catch (FileNotFoundException) { return null; }
        var e = ParseLsLine(output.Split('\n')[0].TrimEnd('\r'), RemoteFiles.Parent(path) ?? "/");
        return e is null ? null : e with { Name = RemoteFiles.NameOf(path), FullPath = path };
    }

    public Task CreateDirectoryAsync(string path, CancellationToken ct = default) =>
        RunAsync($"mkdir -- {Quote(path)}", path, ct);

    public Task DeleteAsync(RemoteEntry entry, CancellationToken ct = default) =>
        RunAsync(entry.IsDirectory ? $"rm -rf -- {Quote(entry.FullPath)}" : $"rm -f -- {Quote(entry.FullPath)}", entry.FullPath, ct);

    public Task RenameAsync(string from, string to, CancellationToken ct = default) =>
        // Every name goes through Quote(): the server's shell must never see raw file names.
        RunAsync($"if [ -e {Quote(to)} ] || [ -L {Quote(to)} ]; then echo {Quote(RemoteFiles.NameOf(to) + " already exists.")} >&2; exit 1; fi; " +
                 $"mv -- {Quote(from)} {Quote(to)}", from, ct);

    public Task SetPermissionsAsync(string path, int mode, CancellationToken ct = default) =>
        RunAsync($"chmod {Convert.ToString(mode & 0xFFF, 8)} -- {Quote(path)}", path, ct);

    public async Task SetLastWriteTimeAsync(string path, DateTime utc, CancellationToken ct = default)
    {
        // POSIX touch -t takes local time, so pin the time zone to UTC.
        var stamp = utc.ToString("yyyyMMddHHmm.ss", CultureInfo.InvariantCulture);
        try { await RunAsync($"TZ=UTC touch -m -t {stamp} -- {Quote(path)}", path, ct).ConfigureAwait(false); }
        catch (IOException) { /* best effort */ }
    }

    /// <summary>
    /// GNU ls can print exact times (seconds since 1970); other ls versions show only the
    /// minute, or only the day for older files. Try the exact form first and remember if it fails.
    /// </summary>
    private async Task<string> LsAsync(string flags, string path, CancellationToken ct)
    {
        if (_exactTimes != false)
        {
            try
            {
                var result = await RunAsync($"LC_ALL=C ls {flags} --time-style=+@%s -- {Quote(path)}", path, ct).ConfigureAwait(false);
                _exactTimes = true;
                return result;
            }
            catch (IOException ex) when (_exactTimes is null && ex is not FileNotFoundException)
            {
                _exactTimes = false;
            }
        }
        return await RunAsync($"LC_ALL=C ls {flags} -- {Quote(path)}", path, ct).ConfigureAwait(false);
    }

    private bool? _exactTimes;

    private async Task<string> RunAsync(string command, string path, CancellationToken ct)
    {
        using var cmd = _ssh.CreateCommand(command);
        await ExecuteAsync(cmd, ct).ConfigureAwait(false);
        if (cmd.ExitStatus == 0) return cmd.Result;
        // "mkdir: cannot create directory '/x': Permission denied" → "x: Permission denied"
        var err = cmd.Error.Trim().Split('\n')[0].Trim();
        var colon = err.LastIndexOf(": ", StringComparison.Ordinal);
        var reason = err.Length == 0 ? $"The command failed (exit {cmd.ExitStatus})." : colon > 0 ? err[(colon + 2)..] : err;
        var name = RemoteFiles.NameOf(path);
        if (reason.Contains("No such file", StringComparison.OrdinalIgnoreCase))
            throw new FileNotFoundException($"{name}: No such file or folder.");
        throw new IOException(reason.StartsWith(name, StringComparison.Ordinal) ? reason : $"{name}: {reason}");
    }

    private async Task ExecuteAsync(SshCommand cmd, CancellationToken ct)
    {
        try { await cmd.ExecuteAsync(ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is SshConnectionException or ObjectDisposedException or System.Net.Sockets.SocketException
                                   || (ex is SshException && !_ssh.IsConnected))
        {
            OnLost(ex.Message);
            throw new IOException("The connection was lost.", ex);
        }
    }

    /// <summary>Single-quotes for a POSIX shell. Paths are absolute, so none starts with "-".</summary>
    internal static string Quote(string s) => "'" + s.Replace("'", "'\\''") + "'";

    [GeneratedRegex(@"^([-dlcbps])([-rwxsStT]{9})\S*\s+\d+\s+(\S+)\s+(\S+)\s+(\d+|\d+,\s*\d+)\s+(@\d+|\w{3}\s+\d{1,2}\s+(?:\d{1,2}:\d{2}|\d{4}))\s(.*)$")]
    private static partial Regex LsLine();

    /// <summary>Parses one line of "ls -la" output (GNU, BSD or BusyBox).</summary>
    internal static RemoteEntry? ParseLsLine(string line, string folder)
    {
        var m = LsLine().Match(line);
        if (!m.Success) return null;
        var type = m.Groups[1].Value[0];
        var name = m.Groups[7].Value;
        if (type == 'l' && name.IndexOf(" -> ", StringComparison.Ordinal) is var arrow and > 0) name = name[..arrow];
        long.TryParse(m.Groups[5].Value, out var size);
        return new RemoteEntry(name, RemoteFiles.Combine(folder, name), type == 'd', type == 'l',
            type == 'd' ? 0 : size, ParseLsDate(m.Groups[6].Value), ParseMode(m.Groups[2].Value),
            m.Groups[3].Value, m.Groups[4].Value);
    }

    private static DateTime? ParseLsDate(string text)
    {
        if (text.StartsWith('@'))
            return long.TryParse(text[1..], out var epoch) ? DateTimeOffset.FromUnixTimeSeconds(epoch).UtcDateTime : null;
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var inv = CultureInfo.InvariantCulture;
        if (parts.Length != 3) return null;
        if (parts[2].Contains(':'))
        {
            // "Jan 5 13:45": this year, unless that is in the future (then last year).
            if (!DateTime.TryParseExact($"{parts[0]} {parts[1]} {DateTime.Now.Year} {parts[2]}", "MMM d yyyy H:mm", inv, DateTimeStyles.AssumeLocal, out var d))
                return null;
            if (d > DateTime.Now.AddDays(1)) d = d.AddYears(-1);
            return d.ToUniversalTime();
        }
        return DateTime.TryParseExact($"{parts[0]} {parts[1]} {parts[2]}", "MMM d yyyy", inv, DateTimeStyles.AssumeLocal, out var y)
            ? y.ToUniversalTime() : null;
    }

    private static int ParseMode(string p)
    {
        var mode = 0;
        for (var i = 0; i < 9; i++)
        {
            var c = p[i];
            if (c != '-' && c != 'S' && c != 'T') mode |= 1 << (8 - i);
        }
        if (p[2] is 's' or 'S') mode |= 0x800;
        if (p[5] is 's' or 'S') mode |= 0x400;
        if (p[8] is 't' or 'T') mode |= 0x200;
        return mode;
    }

    // ───────────── Transfers with SCP ─────────────

    public Task UploadAsync(Stream source, string remotePath, Action<long> progress, CancellationToken ct = default) =>
        TransferAsync(scp =>
        {
            void OnUploading(object? _, ScpUploadEventArgs e) => progress(e.Uploaded);
            scp.Uploading += OnUploading;
            try { scp.Upload(source, remotePath); }
            finally { scp.Uploading -= OnUploading; }
        }, remotePath, ct);

    public Task DownloadAsync(string remotePath, Stream target, Action<long> progress, CancellationToken ct = default) =>
        TransferAsync(scp =>
        {
            void OnDownloading(object? _, ScpDownloadEventArgs e) => progress(e.Downloaded);
            scp.Downloading += OnDownloading;
            try { scp.Download(remotePath, target); }
            finally { scp.Downloading -= OnDownloading; }
        }, remotePath, ct);

    /// <summary>
    /// SCP has no way to stop a transfer midway, so cancelling drops the SCP connection;
    /// the next transfer opens a new one.
    /// </summary>
    private async Task TransferAsync(Action<ScpClient> transfer, string path, CancellationToken ct)
    {
        await _scpLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_scp is not { IsConnected: true })
            {
                _scp?.Dispose();
                _scp = null;
                var scp = new ScpClient(SshConnector.CreateConnectionInfo(_options, _prompt), RemotePathTransformation.ShellQuote)
                {
                    KeepAliveInterval = _options.KeepAliveInterval,
                };
                await SshConnector.ConnectAsync(scp, _options, _verifyHostKey, ct).ConfigureAwait(false);
                _scp = scp;
            }

            var client = _scp;
            using (ct.Register(() => { try { client.Dispose(); } catch { } }))
            {
                try
                {
                    await Task.Run(() => transfer(client), CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception) when (ct.IsCancellationRequested)
                {
                    _scp = null;
                    throw new OperationCanceledException(ct);
                }
                catch (ScpException ex)
                {
                    var msg = ex.Message.TrimStart('\x01', '\x02').Trim();
                    if (msg.Contains("No such file", StringComparison.OrdinalIgnoreCase))
                        throw new FileNotFoundException($"{RemoteFiles.NameOf(path)}: No such file or folder.", ex);
                    throw new IOException(msg.Length == 0 ? "The SCP transfer failed." : msg, ex);
                }
                catch (Exception ex) when (ex is SshConnectionException or ObjectDisposedException or SshException)
                {
                    _scp?.Dispose();
                    _scp = null;
                    if (!_ssh.IsConnected) OnLost(ex.Message);
                    throw new IOException("The connection was lost during the transfer.", ex);
                }
            }
        }
        finally
        {
            _scpLock.Release();
        }
    }

    public void Dispose()
    {
        _lost = 1;
        var ssh = _ssh;
        var scp = _scp;
        _scp = null;
        _ = Task.Run(() =>
        {
            try { scp?.Dispose(); } catch { }
            try { if (ssh.IsConnected) ssh.Disconnect(); } catch { }
            try { ssh.Dispose(); } catch { }
        });
    }
}
