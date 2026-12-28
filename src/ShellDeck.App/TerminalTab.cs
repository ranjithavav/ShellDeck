using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using ShellDeck.Core;
using ShellDeck.Ssh;

namespace ShellDeck.App;

public enum TabState { Starting, Connecting, Connected, Reconnecting, Disconnected, Failed }

public enum TabMode { Terminal, Files }

/// <summary>What a tab needs from the window that hosts it.</summary>
public interface ITabHost
{
    /// <summary>Called on a background thread during connect.</summary>
    bool VerifyHostKey(HostKeyInfo key);

    /// <summary>Called on a background thread when the server asks for a password or code.</summary>
    string? AskForSecret(AuthPrompt prompt);

    void TabConnected(TerminalTab tab);
    void TabStateChanged(TerminalTab tab);
    void TabCommand(TerminalTab tab, string command);

    /// <summary>Scripts to type in after the terminal connects (the saved session's).</summary>
    IReadOnlyList<Script> ScriptsToRun(TerminalTab tab);

    /// <summary>Puts a tab's view (the file browser, created on first use) into the window.</summary>
    void AddView(TerminalTab tab, UIElement view);
}

/// <summary>
/// One tab: a terminal and, when asked for, a file browser, each with its own SSH connection
/// and each started the first time it's shown. The terminal reconnects on Enter after a
/// session ends, and retries by itself when the network drops.
/// </summary>
public sealed class TerminalTab : INotifyPropertyChanged, IDisposable
{
    private static readonly int[] RetryDelaysSeconds = [2, 5, 10];

    private readonly ITabHost _host;
    private SshTerminalSession? _session;
    private CancellationTokenSource? _retryCts;
    private bool _userDisconnected;
    private bool _disposed;

    private string _title;
    private string? _customTitle;
    private TabState _terminalState = TabState.Starting;
    private string _terminalStatus = "Starting…";
    private bool _terminalStarted;
    private string _connectedStatus = "";
    private ScriptRunner? _runner;
    private CancellationTokenSource? _scriptCts;
    private string? _runningScript;
    private readonly List<byte> _recentOutput = []; // the last 1 KB the server printed, for scripts
    private bool _hasActivity;
    private bool _isSelected;

    public TerminalTab(ITabHost host, SshConnectionOptions options, Guid? savedSessionId, string title)
    {
        _host = host;
        Options = options;
        SavedSessionId = savedSessionId;
        _title = title;
        View = new TerminalView { Visibility = Visibility.Hidden };
        View.Input += OnInput;
        View.Resized += (c, r) => _session?.Resize(c, r);
        View.Command += c => _host.TabCommand(this, c);
    }

    public TerminalView View { get; }
    public SshConnectionOptions Options { get; private set; }
    public Guid? SavedSessionId { get; }

    public string Title => _customTitle ?? _title;
    public string ToolTip => Title == Options.Display ? Title : $"{Title}\n{Options.Display}";

    public TabMode Mode { get; private set; } = TabMode.Terminal;

    public FileBrowserView? Files { get; private set; }

    /// <summary>The terminal's state; the file browser's while the terminal hasn't been opened.</summary>
    public TabState State => _terminalStarted || Files is null ? _terminalState : Files.State;

    /// <summary>Status of the side being shown.</summary>
    public string StatusText => Mode == TabMode.Files ? Files?.StatusText ?? "" : _terminalStatus;

    private TabState TerminalState
    {
        get => _terminalState;
        set
        {
            if (_terminalState == value) return;
            _terminalState = value;
            RaiseState();
        }
    }

    private string TerminalStatus
    {
        set
        {
            _terminalStatus = value;
            OnPropertyChanged(nameof(StatusText));
        }
    }

    private void RaiseState()
    {
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(StatusText));
        _host.TabStateChanged(this);
    }

    /// <summary>Connections that would drop if the tab closed.</summary>
    public int OpenConnections => (_terminalState == TabState.Connected ? 1 : 0) + (Files?.State == TabState.Connected ? 1 : 0);

    public int ActiveTransfers => Files?.ActiveTransfers ?? 0;

    /// <summary>The script being typed in now, if any.</summary>
    public string? RunningScript { get => _runningScript; private set => Set(ref _runningScript, value); }

    public bool CanRunScript => _session is { IsConnected: true };

    /// <summary>Output arrived while the tab wasn't selected.</summary>
    public bool HasActivity { get => _hasActivity; private set => Set(ref _hasActivity, value); }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!Set(ref _isSelected, value)) return;
            UpdateVisibility();
            if (value && Mode == TabMode.Terminal) HasActivity = false;
        }
    }

    /// <summary>The side being shown is connected or connecting.</summary>
    public bool IsLive => Mode == TabMode.Files
        ? Files?.IsLive == true
        : _terminalState is TabState.Connected or TabState.Connecting or TabState.Reconnecting;

    private void UpdateVisibility()
    {
        View.Visibility = _isSelected && Mode == TabMode.Terminal ? Visibility.Visible : Visibility.Hidden;
        if (Files is not null) Files.Visibility = _isSelected && Mode == TabMode.Files ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Switches between the terminal and the file browser, starting either on first use.</summary>
    public void SetMode(TabMode mode)
    {
        if (mode == TabMode.Files)
        {
            if (Files is null)
            {
                Files = new FileBrowserView(_host, Options) { Visibility = Visibility.Collapsed };
                Files.StateChanged += RaiseState;
                _host.AddView(this, Files);
            }
            Files.EnsureStarted();
        }
        else
        {
            Files?.RememberFolders();
            if (!_terminalStarted) _ = StartTerminalAsync();
        }
        if (Mode != mode)
        {
            Mode = mode;
            if (mode == TabMode.Terminal) HasActivity = false;
            OnPropertyChanged(nameof(Mode));
        }
        UpdateVisibility();
        RaiseState();
        Focus();
    }

    public void Rename(string? title)
    {
        _customTitle = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(ToolTip));
    }

    /// <summary>Opens the tab on the given side.</summary>
    public async Task StartAsync(TabMode mode = TabMode.Terminal)
    {
        if (mode == TabMode.Files) SetMode(TabMode.Files);
        else await StartTerminalAsync(throwOnError: true);
    }

    private async Task StartTerminalAsync(bool throwOnError = false)
    {
        if (_terminalStarted) return;
        _terminalStarted = true;
        RaiseState();
        try
        {
            await View.InitializeAsync();
        }
        catch (Exception ex) when (!throwOnError && ex is not OperationCanceledException)
        {
            TerminalState = TabState.Failed;
            TerminalStatus = "The terminal needs the Microsoft Edge WebView2 Runtime: " + ex.Message;
            return;
        }
        await ConnectAsync(isRetry: false);
    }

    /// <summary>Reconnects the side being shown.</summary>
    public void Reconnect()
    {
        if (Mode == TabMode.Files) { Files?.Reconnect(); return; }
        if (!_terminalStarted) { _ = StartTerminalAsync(); return; }
        if (_terminalState is TabState.Connecting || _disposed) return;
        CancelRetry();
        _session?.Dispose();
        _ = ConnectAsync(isRetry: false);
    }

    /// <summary>Disconnects the side being shown.</summary>
    public void Disconnect()
    {
        if (Mode == TabMode.Files) { Files?.Disconnect(); return; }
        CancelRetry();
        _userDisconnected = true;
        if (_session is not null) _session.Disconnect();
        else if (_terminalState == TabState.Reconnecting) EndWithMessage(TabState.Disconnected, "Disconnected.", "Stopped reconnecting.");
    }

    public void Focus()
    {
        if (Mode == TabMode.Files) Files?.FocusBrowser();
        else View.FocusTerminal();
    }

    private async Task ConnectAsync(bool isRetry, int attempt = 0)
    {
        _userDisconnected = false;
        TerminalState = isRetry ? TabState.Reconnecting : TabState.Connecting;
        TerminalStatus = $"Connecting to {Options.Display}…";
        if (!isRetry) View.Reset();
        View.WriteText($"\x1b[90mConnecting to {Options.Display}…\x1b[0m\r\n");

        var session = new SshTerminalSession();
        lock (_recentOutput) _recentOutput.Clear();
        session.DataReceived += OnData;
        session.Closed += error => View.Dispatcher.BeginInvoke(() => OnSessionClosed(session, error));

        try
        {
            await Task.Run(() => session.ConnectAsync(Options, _host.VerifyHostKey, _host.AskForSecret, View.Columns, View.Rows));
            if (_disposed || _userDisconnected)
            {
                session.Dispose();
                if (!_disposed) EndWithMessage(TabState.Disconnected, "Disconnected", "Disconnected. Press Enter to reconnect.");
                return;
            }
            _session = session;
            TerminalState = TabState.Connected;
            TerminalStatus = _connectedStatus = $"Connected to {Options.Display}{(Options.HasPrivateKey ? " with key" : "")}";
            _host.TabConnected(this);
            if (_host.ScriptsToRun(this) is { Count: > 0 } scripts) _ = RunScriptsAsync(scripts);
        }
        catch (Exception ex)
        {
            session.Dispose();
            if (_disposed) return;
            var kind = (ex as SshConnectException)?.Kind ?? ConnectFailure.Other;
            View.WriteText($"\x1b[91m{ex.Message}\x1b[0m\r\n");
            if (isRetry && kind == ConnectFailure.Network && !_userDisconnected && attempt + 1 < RetryDelaysSeconds.Length)
                _ = RetryAfterDelayAsync(attempt + 1);
            else
                EndWithMessage(TabState.Failed, "Connection failed", "Press Enter to try again.");
        }
    }

    private void OnSessionClosed(SshTerminalSession session, string? error)
    {
        if (!ReferenceEquals(session, _session) || _disposed) return;
        _session = null;
        StopScript();

        if (_userDisconnected)
            EndWithMessage(TabState.Disconnected, "Disconnected", "Disconnected. Press Enter to reconnect.");
        else if (error is null)
            EndWithMessage(TabState.Disconnected, "Session ended", "Session ended. Press Enter to reconnect.");
        else
        {
            View.WriteText($"\r\n\x1b[93mConnection lost: {error}\x1b[0m\r\n");
            _ = RetryAfterDelayAsync(0);
        }
    }

    /// <summary>Waits, then reconnects. Enter retries at once; Esc stops.</summary>
    private async Task RetryAfterDelayAsync(int attempt)
    {
        CancelRetry();
        var cts = _retryCts = new CancellationTokenSource();
        var delay = RetryDelaysSeconds[attempt];
        TerminalState = TabState.Reconnecting;
        TerminalStatus = $"Reconnecting in {delay}s (attempt {attempt + 1} of {RetryDelaysSeconds.Length})";
        View.WriteText($"\x1b[90mReconnecting in {delay}s, attempt {attempt + 1} of {RetryDelaysSeconds.Length}. Press Enter to retry now, Esc to stop.\x1b[0m\r\n");
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(delay), cts.Token);
        }
        catch (TaskCanceledException)
        {
            return; // Enter (retry now) or Esc (stop) took over
        }
        if (_retryCts == cts) _retryCts = null;
        await ConnectAsync(isRetry: true, attempt);
    }

    private void CancelRetry()
    {
        _retryCts?.Cancel();
        _retryCts = null;
    }

    private void EndWithMessage(TabState state, string status, string message)
    {
        TerminalState = state;
        TerminalStatus = status;
        View.WriteText($"\r\n\x1b[90m{message}\x1b[0m\r\n");
    }

    private void OnData(byte[] data)
    {
        _runner?.OnOutput(data);
        lock (_recentOutput)
        {
            _recentOutput.AddRange(data);
            if (_recentOutput.Count > 1024) _recentOutput.RemoveRange(0, _recentOutput.Count - 1024);
        }
        View.Write(data);
        if (!_isSelected && !_hasActivity)
            View.Dispatcher.BeginInvoke(() => { if (!_isSelected) HasActivity = true; });
    }

    // ───────────── Scripts ─────────────

    /// <summary>Types one command (from the command palette) once the shell is ready for it.</summary>
    public Task SendCommandAsync(string command) =>
        RunAsync([(command, (IReadOnlyList<ScriptStep>)[new SendLineStep(1, command)])], announce: false);

    /// <summary>Types the scripts into the terminal, one after another. Stops at the first problem.</summary>
    public Task RunScriptsAsync(IReadOnlyList<Script> scripts) =>
        RunAsync(scripts.Select(s => (s.Name, Parse(s.Body))).ToList(), announce: true);

    private static IReadOnlyList<ScriptStep> Parse(string body)
    {
        var (steps, errors) = ScriptParser.Parse(body);
        return errors.Count > 0 ? [new ParseErrorStep(errors[0])] : steps;
    }

    /// <summary>Stands in for a script that doesn't parse, so it stops with the reason when its turn comes.</summary>
    private sealed record ParseErrorStep(ScriptError Error) : ScriptStep(Error.Line);

    private async Task RunAsync(IReadOnlyList<(string Name, IReadOnlyList<ScriptStep> Steps)> scripts, bool announce)
    {
        StopScript();
        if (_session is not { IsConnected: true } session || scripts.Count == 0) return;
        var cts = _scriptCts = new CancellationTokenSource();
        string recent;
        lock (_recentOutput) recent = System.Text.Encoding.UTF8.GetString([.. _recentOutput]);
        var runner = _runner = new ScriptRunner(session.Send, Options.Password, recent);
        var progress = new Progress<ScriptProgress>(p =>
        {
            if (_scriptCts == cts)
                TerminalStatus = $"Running script “{p.ScriptName}”: line {p.Line} (step {p.Step} of {p.StepCount}) · Stop in Scripts";
        });
        var current = "";
        try
        {
            foreach (var (name, steps) in scripts)
            {
                current = name;
                RunningScript = name;
                if (steps is [ParseErrorStep bad]) throw new ScriptException(bad.Error.ToString());
                await runner.RunAsync(name, steps, progress, cts.Token);
            }
            if (_scriptCts == cts && announce)
                FlashStatus(scripts.Count == 1 ? $"Script “{current}” finished" : $"{scripts.Count} scripts finished");
        }
        catch (OperationCanceledException)
        {
            if (_session is not null && !_disposed) FlashStatus($"Script “{current}” stopped");
        }
        catch (ScriptException ex)
        {
            if (_disposed) return;
            View.WriteText($"\r\n\x1b[93mScript “{current}” stopped. {ex.Message}\x1b[0m\r\n");
            FlashStatus($"Script “{current}” stopped: {ex.Message}", seconds: 15);
        }
        finally
        {
            if (_scriptCts == cts)
            {
                _scriptCts = null;
                _runner = null;
                RunningScript = null;
            }
            cts.Dispose();
        }
    }

    public void StopScript()
    {
        var cts = _scriptCts;
        _scriptCts = null;
        _runner = null;
        RunningScript = null;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Shows a message in the status bar for a while, then the connection status again.</summary>
    private async void FlashStatus(string text, int seconds = 5)
    {
        TerminalStatus = text;
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        if (_terminalStatus == text && _session is { IsConnected: true }) TerminalStatus = _connectedStatus;
    }

    private void OnInput(byte[] data)
    {
        if (_session is { IsConnected: true } s)
        {
            s.Send(data);
            return;
        }

        var enter = Array.IndexOf(data, (byte)'\r') >= 0;
        if (_terminalState == TabState.Reconnecting && _retryCts is not null)
        {
            if (enter) { CancelRetry(); _ = ConnectAsync(isRetry: true, 0); }
            else if (data is [0x1b]) { CancelRetry(); EndWithMessage(TabState.Disconnected, "Stopped reconnecting", "Stopped reconnecting. Press Enter to try again."); }
            return;
        }
        if (enter && _terminalState is TabState.Disconnected or TabState.Failed) Reconnect();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopScript();
        CancelRetry();
        _session?.Dispose();
        _session = null;
        View.Dispose();
        Files?.Dispose();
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
}
