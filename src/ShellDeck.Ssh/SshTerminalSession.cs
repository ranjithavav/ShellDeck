using Renci.SshNet;
using Renci.SshNet.Common;

namespace ShellDeck.Ssh;

/// <summary>An interactive SSH shell: raw bytes in, raw bytes out, plus terminal resizing.</summary>
public sealed class SshTerminalSession : IDisposable
{
    private SshClient? _client;
    private ShellStream? _shell;
    private CancellationTokenSource? _readCts;
    private int _closed;

    /// <summary>Raised on a background thread with bytes the server sent.</summary>
    public event Action<byte[]>? DataReceived;

    /// <summary>Raised once when the shell ends. The argument is an error message, or null for a normal exit.</summary>
    public event Action<string?>? Closed;

    public bool IsConnected => _client?.IsConnected == true && _shell is not null && _closed == 0;

    /// <summary>Connects, authenticates and opens an xterm-256color shell.</summary>
    /// <param name="verifyHostKey">Called on a background thread; return true to trust the key.</param>
    /// <param name="prompt">Called on a background thread when the server asks for a password or code; return null to cancel.</param>
    /// <exception cref="SshConnectException">Connection or authentication failed; Message is user-readable.</exception>
    public async Task ConnectAsync(SshConnectionOptions options, Func<HostKeyInfo, bool> verifyHostKey,
        Func<AuthPrompt, string?>? prompt, uint columns, uint rows, CancellationToken cancellationToken = default)
    {
        var client = new SshClient(SshConnector.CreateConnectionInfo(options, prompt)) { KeepAliveInterval = options.KeepAliveInterval };
        await SshConnector.ConnectAsync(client, options, verifyHostKey, cancellationToken).ConfigureAwait(false);

        ShellStream shell;
        try
        {
            var modes = new Dictionary<TerminalModes, uint> { [TerminalModes.ECHO] = 1 };
            shell = client.CreateShellStream("xterm-256color", columns, rows, 0, 0, 64 * 1024, modes);
        }
        catch (Exception ex)
        {
            client.Dispose();
            throw new SshConnectException($"Connected, but the server refused to open a shell: {ex.Message}", ConnectFailure.Other, ex);
        }

        _client = client;
        _shell = shell;
        client.ErrorOccurred += (_, e) => OnClosed(e.Exception.Message);
        shell.Closed += (_, _) => _ = Task.Run(EndOfStreamAsync);
        _readCts = new CancellationTokenSource();
        _ = Task.Run(() => ReadLoopAsync(shell, _readCts.Token));
    }

    public void Send(byte[] data)
    {
        var shell = _shell;
        if (shell is null || _closed != 0) return;
        try
        {
            shell.Write(data, 0, data.Length);
            shell.Flush();
        }
        catch (Exception ex)
        {
            OnClosed(ex.Message);
        }
    }

    public void Resize(uint columns, uint rows)
    {
        if (_shell is null || _closed != 0 || columns == 0 || rows == 0) return;
        try { _shell.ChangeWindowSize(columns, rows, 0, 0); }
        catch { /* the channel may already be closing */ }
    }

    public void Disconnect() => OnClosed(null);

    private async Task ReadLoopAsync(ShellStream shell, CancellationToken ct)
    {
        var buffer = new byte[32 * 1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var n = await shell.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (n == 0) break;
                DataReceived?.Invoke(buffer.AsSpan(0, n).ToArray());
            }
            if (!ct.IsCancellationRequested) await EndOfStreamAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) { OnClosed(null); }
        catch (ObjectDisposedException) { OnClosed(null); }
        catch (Exception ex) { OnClosed(ex.Message); }
    }

    /// <summary>
    /// The shell's output ended. That's a normal logout if the SSH connection is still up,
    /// or a dropped connection if it isn't. SSH.NET may need a moment to notice the socket closed.
    /// </summary>
    private async Task EndOfStreamAsync()
    {
        if (_closed != 0) return;
        await Task.Delay(250).ConfigureAwait(false);
        OnClosed(_client?.IsConnected == true ? null : "The server closed the connection.");
    }

    private void OnClosed(string? error)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        _readCts?.Cancel();
        Closed?.Invoke(error);

        // Clean up on another thread: this may be running on SSH.NET's receive thread
        // (ErrorOccurred), and disposing the client waits for that thread to finish.
        var shell = _shell;
        var client = _client;
        _ = Task.Run(() =>
        {
            try { shell?.Dispose(); } catch { }
            try { if (client?.IsConnected == true) client.Disconnect(); } catch { }
            try { client?.Dispose(); } catch { }
        });
    }

    public void Dispose() => OnClosed(null);
}

/// <summary>A question the server asks during login, such as "Password:" or "Verification code:".</summary>
public sealed record AuthPrompt(string Target, string Instruction, string Request, bool IsEchoed);

/// <summary>Why a connection attempt failed. Only <see cref="Network"/> is worth retrying automatically.</summary>
public enum ConnectFailure { Network, HostNotFound, Authentication, HostKeyRejected, PrivateKey, NoSftp, Other }

public sealed class SshConnectException(string message, ConnectFailure kind, Exception? inner = null) : Exception(message, inner)
{
    public ConnectFailure Kind { get; } = kind;
}
