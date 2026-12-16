using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShellDeck.Ssh;

namespace ShellDeck.App;

/// <summary>What ShellDeck was started to do, from its command line.</summary>
public sealed record LaunchRequest(Guid? SessionId, TabMode Mode, SshConnectionOptions? QuickConnect, bool ShowQuickConnect)
{
    public static readonly LaunchRequest None = new(null, TabMode.Terminal, null, false);

    public bool IsEmpty => SessionId is null && QuickConnect is null && !ShowQuickConnect;

    /// <summary>
    /// ShellDeck.exe --session &lt;id&gt; [--files]     open a saved session (Start menu and jump list shortcuts)
    /// ShellDeck.exe --quick                       show quick connect
    /// ShellDeck.exe user@host[:port] [-p port] [-i keyfile]   quick connect, pre-filled
    /// </summary>
    public static LaunchRequest Parse(string[] args)
    {
        Guid? session = null;
        var mode = TabMode.Terminal;
        var quick = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--session" when i + 1 < args.Length && Guid.TryParse(args[i + 1], out var id): session = id; i++; break;
                case "--files": mode = TabMode.Files; break;
                case "--quick": quick = true; break;
            }
        }
        if (session is not null) return new LaunchRequest(session, mode, null, false);
        var options = App.ParseArgs(args.Where(a => a is not ("--files" or "--quick")).ToArray());
        return new LaunchRequest(null, mode, options, quick || options is not null);
    }
}

/// <summary>
/// One ShellDeck window per data folder. A second start (from a Start menu shortcut, say) hands its
/// command line to the running copy over a named pipe that only the same Windows user can open, then exits.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const int MaxMessage = 32 * 1024;

    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();

    public bool IsFirst { get; }

    /// <summary>Raised on a thread-pool thread with the other copy's command line.</summary>
    public event Action<string[]>? ArgumentsReceived;

    public SingleInstance(string dataDir)
    {
        // Separate data folders (a portable copy and an installed one) are separate apps.
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataDir).ToUpperInvariant())))[..16];
        _pipeName = $"ShellDeck-{Environment.UserName}-{id}";
        _mutex = new Mutex(true, @"Local\ShellDeck-" + id, out var created);
        IsFirst = created;
    }

    /// <summary>Starts listening for other copies. Call in the first copy.</summary>
    public void Listen() => _ = Task.Run(ListenLoopAsync);

    private async Task ListenLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_cts.Token);
                var buffer = new byte[MaxMessage];
                var length = 0;
                int read;
                while (length < buffer.Length && (read = await server.ReadAsync(buffer.AsMemory(length), _cts.Token)) > 0)
                    length += read;
                var args = JsonSerializer.Deserialize<string[]>(buffer.AsSpan(0, length));
                if (args is not null) ArgumentsReceived?.Invoke(args);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception) { await Task.Delay(200); } // a bad message or broken pipe: keep listening
        }
    }

    /// <summary>Hands the command line to the running copy and lets it take the foreground. False if it couldn't.</summary>
    public bool SendToFirst(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(3000);
            if (GetNamedPipeServerProcessId(client.SafePipeHandle.DangerousGetHandle(), out var pid))
                AllowSetForegroundWindow(pid);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(args);
            if (bytes.Length > MaxMessage) return false;
            client.Write(bytes);
            return true;
        }
        catch (Exception) { return false; }
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (IsFirst) _mutex.ReleaseMutex();
        _mutex.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
