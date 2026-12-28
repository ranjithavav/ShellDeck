using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ShellDeck.Ssh;

/// <summary>One thing a script does.</summary>
public abstract record ScriptStep(int Line);

/// <summary>Types a line and presses Enter.</summary>
public sealed record SendLineStep(int Line, string Text) : ScriptStep(Line);

/// <summary>#!wait 2 — pauses.</summary>
public sealed record WaitStep(int Line, TimeSpan Delay) : ScriptStep(Line);

/// <summary>#!expect text — waits until the server prints the text.</summary>
public sealed record ExpectStep(int Line, string Text, TimeSpan Timeout) : ScriptStep(Line);

/// <summary>#!password — types the session's saved password and presses Enter, without showing it.</summary>
public sealed record PasswordStep(int Line) : ScriptStep(Line);

/// <summary>#!key ctrl+c — presses a key.</summary>
public sealed record KeyStep(int Line, string Name, byte[] Bytes) : ScriptStep(Line);

public sealed record ScriptError(int Line, string Message)
{
    public override string ToString() => $"Line {Line}: {Message}";
}

/// <summary>
/// Reads scripts. Every line is typed into the terminal followed by Enter, except:
/// blank lines and "# comments" (skipped), and these directives:
/// <code>
/// #!wait 2          pause for 2 seconds
/// #!expect text     wait until the server prints "text" (for prompts)
/// #!timeout 60      how long later #!expect lines wait (default 30 seconds)
/// #!password        type the session's saved password, then Enter
/// #!key ctrl+c      press a key: ctrl+a…ctrl+z, enter, tab, esc, up, down, left, right
/// </code>
/// </summary>
public static class ScriptParser
{
    public static readonly TimeSpan DefaultExpectTimeout = TimeSpan.FromSeconds(30);

    public const string Help =
        "Each line is typed into the terminal, followed by Enter. Lines starting with # are notes and are skipped.\n" +
        "#!wait 2  pause 2 seconds\n" +
        "#!expect text  wait until the server prints the text, such as a prompt\n" +
        "#!timeout 60  how long #!expect waits (default 30 s)\n" +
        "#!password  type the session's saved password (right after an #!expect for the prompt)\n" +
        "#!key ctrl+c  press a key (ctrl+a…z, enter, tab, esc, arrows)";

    private static readonly Dictionary<string, byte[]> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["enter"] = "\r"u8.ToArray(),
        ["tab"] = "\t"u8.ToArray(),
        ["esc"] = [0x1b],
        ["escape"] = [0x1b],
        ["space"] = " "u8.ToArray(),
        ["backspace"] = [0x7f],
        ["up"] = "\x1b[A"u8.ToArray(),
        ["down"] = "\x1b[B"u8.ToArray(),
        ["right"] = "\x1b[C"u8.ToArray(),
        ["left"] = "\x1b[D"u8.ToArray(),
    };

    public static (IReadOnlyList<ScriptStep> Steps, IReadOnlyList<ScriptError> Errors) Parse(string body)
    {
        var steps = new List<ScriptStep>();
        var errors = new List<ScriptError>();
        var timeout = DefaultExpectTimeout;
        var lines = body.Replace("\r\n", "\n").Split('\n');

        for (var i = 0; i < lines.Length; i++)
        {
            var n = i + 1;
            var raw = lines[i].TrimEnd('\r');
            var trimmed = raw.Trim();
            if (trimmed.Length == 0) continue;
            if (!trimmed.StartsWith("#!"))
            {
                if (trimmed.StartsWith('#')) continue; // a note
                steps.Add(new SendLineStep(n, raw.TrimEnd()));
                continue;
            }

            var directive = trimmed[2..].Trim();
            var space = directive.IndexOf(' ');
            var name = (space < 0 ? directive : directive[..space]).ToLowerInvariant();
            var arg = space < 0 ? "" : directive[(space + 1)..].Trim();
            switch (name)
            {
                case "wait":
                    if (Seconds(arg) is { } wait && wait <= 3600) steps.Add(new WaitStep(n, TimeSpan.FromSeconds(wait)));
                    else errors.Add(new(n, "#!wait needs a number of seconds, such as #!wait 2"));
                    break;
                case "timeout":
                    if (Seconds(arg) is { } t && t > 0 && t <= 3600) timeout = TimeSpan.FromSeconds(t);
                    else errors.Add(new(n, "#!timeout needs a number of seconds, such as #!timeout 60"));
                    break;
                case "expect":
                    if (arg.Length > 0) steps.Add(new ExpectStep(n, Unquote(arg), timeout));
                    else errors.Add(new(n, "#!expect needs the text to wait for, such as #!expect password:"));
                    break;
                case "password":
                    // Typing a password blind could put it on the command line (and in the shell history)
                    // if the prompt never came; waiting for the prompt first makes that impossible.
                    if (arg.Length > 0) errors.Add(new(n, "#!password takes nothing after it"));
                    else if (steps.LastOrDefault() is not ExpectStep)
                        errors.Add(new(n, "Put an #!expect line for the password prompt right before #!password, such as #!expect password:"));
                    else steps.Add(new PasswordStep(n));
                    break;
                case "key":
                    if (Key(arg) is { } bytes) steps.Add(new KeyStep(n, arg.ToLowerInvariant(), bytes));
                    else errors.Add(new(n, $"Unknown key \"{arg}\". Use ctrl+a…ctrl+z, enter, tab, esc, up, down, left or right."));
                    break;
                default:
                    errors.Add(new(n, $"Unknown directive #!{name}. Use #!wait, #!expect, #!timeout, #!password or #!key."));
                    break;
            }
        }
        return (steps, errors);
    }

    private static double? Seconds(string s) =>
        double.TryParse(s.TrimEnd('s'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : null;

    /// <summary>Allows "#!expect "$ "" for text with spaces at the ends.</summary>
    private static string Unquote(string s) => s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s[1..^1] : s;

    private static byte[]? Key(string name)
    {
        name = name.Trim();
        if (NamedKeys.TryGetValue(name, out var b)) return b;
        if (name.Length == 6 && name.StartsWith("ctrl+", StringComparison.OrdinalIgnoreCase) && char.IsAsciiLetter(name[5]))
            return [(byte)(char.ToLowerInvariant(name[5]) - 'a' + 1)];
        return null;
    }
}

/// <summary>Where a running script is.</summary>
public sealed record ScriptProgress(string ScriptName, int Step, int StepCount, int Line);

public sealed class ScriptException(string message) : Exception(message);

/// <summary>
/// Types a script into a terminal. Before each line it waits for the previous command to
/// finish: the output goes quiet and its last line looks like a shell prompt (ends in $, #, >
/// or %). Without a prompt it goes ahead after a longer quiet spell, and never waits more than
/// <see cref="MaxQuietWait"/>: the shell keeps lines typed ahead until it's ready for them.
/// Thread-safe: output arrives on any thread.
/// </summary>
public sealed partial class ScriptRunner
{
    /// <summary>No output for this long counts as "the previous command is done".</summary>
    public static TimeSpan QuietTime { get; set; } = TimeSpan.FromMilliseconds(350);

    /// <summary>Quiet for this long goes ahead even without a prompt (unusual prompts, silent commands).</summary>
    public static TimeSpan QuietWithoutPrompt { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Don't wait longer than this: a busy command gets the next line typed ahead.</summary>
    public static TimeSpan MaxQuietWait { get; set; } = TimeSpan.FromSeconds(8);

    private const int MaxSeen = 64 * 1024;

    private readonly Action<byte[]> _send;
    private readonly string? _password;
    private readonly object _lock = new();
    private readonly Decoder _decoder = Encoding.UTF8.GetDecoder();
    private readonly StringBuilder _seen = new();
    private string _tail = "";
    private long _lastActivity = Now; // the later of the last output and the last keystrokes
    private bool _outputSinceSend;
    private TaskCompletionSource _signal = NewSignal();

    /// <param name="send">Sends bytes to the server, as if typed.</param>
    /// <param name="password">The session's password, for #!password; null if none is saved.</param>
    /// <param name="recentOutput">What the server printed before the runner started, such as the login banner and prompt.</param>
    public ScriptRunner(Action<byte[]> send, string? password, string? recentOutput = null)
    {
        _send = send;
        _password = password;
        if (!string.IsNullOrEmpty(recentOutput))
        {
            _tail = Plain(recentOutput) is var t && t.Length > 256 ? t[^256..] : t;
            _outputSinceSend = true;
        }
    }

    /// <summary>Milliseconds on a precise clock (Environment.TickCount64 only moves every ~16 ms on Windows).</summary>
    private static long Now => System.Diagnostics.Stopwatch.GetTimestamp() * 1000 / System.Diagnostics.Stopwatch.Frequency;

    /// <summary>Feed everything the server prints.</summary>
    public void OnOutput(ReadOnlySpan<byte> data)
    {
        lock (_lock)
        {
            var chars = new char[_decoder.GetCharCount(data, flush: false)];
            _decoder.GetChars(data, chars, flush: false);
            var plain = Plain(new string(chars));
            _seen.Append(plain);
            _tail = (_tail + plain) is var t && t.Length > 256 ? t[^256..] : t;
            if (_seen.Length > MaxSeen) _seen.Remove(0, _seen.Length - MaxSeen);
            _lastActivity = Now;
            _outputSinceSend = true;
            var s = _signal;
            _signal = NewSignal();
            s.TrySetResult();
        }
    }

    /// <summary>Runs the steps. Throws <see cref="ScriptException"/> (with the line number) if a step can't finish.</summary>
    public async Task RunAsync(string scriptName, IReadOnlyList<ScriptStep> steps, IProgress<ScriptProgress>? progress, CancellationToken ct)
    {
        for (var i = 0; i < steps.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var step = steps[i];
            progress?.Report(new ScriptProgress(scriptName, i + 1, steps.Count, step.Line));
            switch (step)
            {
                case SendLineStep s:
                    await WaitForQuietAsync(ct).ConfigureAwait(false);
                    Send(Encoding.UTF8.GetBytes(s.Text + "\r"));
                    break;
                case PasswordStep p:
                    if (_password is null)
                        throw new ScriptException($"Line {p.Line}: #!password needs a saved password, and this session has none.");
                    await WaitForQuietAsync(ct).ConfigureAwait(false);
                    Send(Encoding.UTF8.GetBytes(_password + "\r"));
                    break;
                case KeyStep k:
                    await WaitForQuietAsync(ct).ConfigureAwait(false);
                    Send(k.Bytes);
                    break;
                case WaitStep w:
                    await Task.Delay(w.Delay, ct).ConfigureAwait(false);
                    break;
                case ExpectStep e:
                    await ExpectAsync(e, ct).ConfigureAwait(false);
                    break;
            }
        }
    }

    private void Send(byte[] bytes)
    {
        // #!expect looks only at what the server prints after this.
        lock (_lock)
        {
            _seen.Clear();
            _lastActivity = Now;
            _outputSinceSend = false;
        }
        _send(bytes);
    }

    private async Task WaitForQuietAsync(CancellationToken ct)
    {
        var start = Now;
        var quiet = (long)QuietTime.TotalMilliseconds;
        var longQuiet = (long)QuietWithoutPrompt.TotalMilliseconds;
        var max = (long)MaxQuietWait.TotalMilliseconds;
        while (true)
        {
            long idle;
            bool prompt;
            lock (_lock)
            {
                idle = Now - _lastActivity;
                // The prompt still on screen when we typed doesn't count: wait for a new one.
                prompt = _outputSinceSend && LooksLikePrompt(_tail);
            }
            var waited = Now - start;
            if ((idle >= quiet && prompt) || idle >= longQuiet || waited >= max) return;
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(Math.Min(quiet - idle, max - waited), 20, 100)), ct).ConfigureAwait(false);
        }
    }

    private async Task ExpectAsync(ExpectStep e, CancellationToken ct)
    {
        var deadline = Now + (long)e.Timeout.TotalMilliseconds;
        while (true)
        {
            Task signal;
            lock (_lock)
            {
                var text = _seen.ToString();
                var at = text.IndexOf(e.Text, StringComparison.Ordinal);
                if (at >= 0)
                {
                    _seen.Remove(0, at + e.Text.Length); // a later #!expect needs a new match
                    return;
                }
                signal = _signal.Task;
            }
            var left = deadline - Now;
            if (left <= 0)
                throw new ScriptException($"Line {e.Line}: \"{e.Text}\" didn't appear within {e.Timeout.TotalSeconds:0} seconds.");
            await Task.WhenAny(signal, Task.Delay(TimeSpan.FromMilliseconds(left), ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
    }

    /// <summary>"user@host:~$ ", "root@host:/# ", "mysql> ", "% ".</summary>
    internal static bool LooksLikePrompt(string tail)
    {
        var line = tail.TrimEnd(' ', '\t');
        var nl = line.LastIndexOf('\n');
        if (nl >= 0) line = line[(nl + 1)..];
        return line.Length > 0 && line[^1] is '$' or '#' or '>' or '%';
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [GeneratedRegex(@"\x1b\[[0-9;?<=>]*[ -/]*[@-~]|\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)|\x1b[@-Z\\-_]|\r")]
    private static partial Regex Escapes();

    /// <summary>Terminal output without colours and cursor movement, for matching.</summary>
    internal static string Plain(string s) => Escapes().Replace(s, "");
}
