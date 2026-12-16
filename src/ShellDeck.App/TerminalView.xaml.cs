using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;

namespace ShellDeck.App;

/// <summary>
/// An xterm.js terminal hosted in WebView2. Knows nothing about SSH: it raises
/// <see cref="Input"/> for keystrokes and accepts raw output bytes via <see cref="Write"/>.
/// </summary>
public partial class TerminalView : UserControl
{
    private const string VirtualHost = "https://shelldeck.local/";
    private static Task<CoreWebView2Environment>? _environment;

    private readonly object _outLock = new();
    private MemoryStream _pending = new();
    private bool _flushScheduled;
    private TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Bytes typed or pasted by the user, to send to the server.</summary>
    public event Action<byte[]>? Input;

    /// <summary>The terminal grid changed size (columns, rows).</summary>
    public event Action<uint, uint>? Resized;

    /// <summary>An app shortcut pressed while the terminal had focus, such as "new-connection".</summary>
    public event Action<string>? Command;

    public uint Columns { get; private set; } = 80;
    public uint Rows { get; private set; } = 24;

    public TerminalView()
    {
        InitializeComponent();
        Web.DefaultBackgroundColor = ToDrawing(Theme.Terminal.BackgroundColor);
        Theme.Changed += ApplyTheme;
    }

    /// <summary>Sends the current colours and font to the terminal page.</summary>
    private void ApplyTheme()
    {
        var t = Theme.Terminal;
        Web.DefaultBackgroundColor = ToDrawing(t.BackgroundColor);
        Post(new { t = "options", theme = t.Colors, dark = t.IsDark, font = Theme.Settings.TerminalFont, size = Theme.Settings.TerminalFontSize });
    }

    private static System.Drawing.Color ToDrawing(System.Windows.Media.Color c) => System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B);

    /// <summary>Closes the browser instance behind this terminal.</summary>
    public void Dispose()
    {
        Theme.Changed -= ApplyTheme;
        _ready.TrySetCanceled();
        Web.Dispose();
    }

    /// <summary>
    /// The terminal page is local and never goes online, so switch off the browser engine's own background
    /// traffic: SmartScreen look-ups, component and field-trial downloads, sync, crash/usage pings.
    /// </summary>
    private static CoreWebView2EnvironmentOptions PrivateOptions() => new(
        additionalBrowserArguments: string.Join(' ',
            "--disable-background-networking",
            "--disable-component-update",
            "--disable-domain-reliability",
            "--disable-sync",
            "--disable-breakpad",
            "--no-pings",
            "--metrics-recording-only",
            // The page is served from inside ShellDeck and never needs the internet: send anything else the
            // engine tries to fetch to a closed local port, so it goes nowhere.
            "--proxy-server=http://127.0.0.1:9",
            "--proxy-bypass-list=<-loopback>",
            "--disable-features=msSmartScreenProtection,OptimizationHints,AutofillServerCommunication,SpareRendererForSitePerProcess,msEdgeTranslate"))
    {
        AreBrowserExtensionsEnabled = false,
        IsCustomCrashReportingEnabled = true,   // engine crash dumps stay on this PC instead of going to Microsoft
        AllowSingleSignOnUsingOSPrimaryAccount = false,
    };

    /// <summary>Starts WebView2 and loads the terminal page; completes when xterm.js is ready.</summary>
    public async Task InitializeAsync()
    {
        _environment ??= CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewDataDir, PrivateOptions());
        await Web.EnsureCoreWebView2Async(await _environment);

        var core = Web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = System.Diagnostics.Debugger.IsAttached;

        core.AddWebResourceRequestedFilter(VirtualHost + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += ServeEmbeddedFile;
        // The page is ShellDeck's own and shows only terminal text: it may read the clipboard (for paste)
        // and nothing else, and it can't go anywhere or open windows (such as a link a server printed).
        core.PermissionRequested += (_, e) =>
        {
            e.State = e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead && IsOwnPage(e.Uri)
                ? CoreWebView2PermissionState.Allow
                : CoreWebView2PermissionState.Deny;
        };
        core.NavigationStarting += (_, e) => { if (!IsOwnPage(e.Uri)) e.Cancel = true; };
        core.FrameNavigationStarting += (_, e) => { if (!IsOwnPage(e.Uri)) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.Settings.IsReputationCheckingRequired = false; // no SmartScreen look-ups of our own local page
        core.WebMessageReceived += OnWebMessage;
        core.Navigate(VirtualHost + "terminal.html");
        await _ready.Task;
        ApplyTheme();
    }

    /// <summary>Queues server output. Safe to call from any thread; output is batched per UI frame.</summary>
    public void Write(byte[] data)
    {
        lock (_outLock)
        {
            _pending.Write(data);
            if (_flushScheduled) return;
            _flushScheduled = true;
        }
        Dispatcher.BeginInvoke(Flush);
    }

    /// <summary>Writes local text (status messages), which may contain ANSI escapes.</summary>
    public void WriteText(string text) => Post(new { t = "text", d = text });

    public void Reset() => Post(new { t = "reset" });

    public void FocusTerminal()
    {
        Web.Focus();
        Post(new { t = "focus" });
    }

    private void Flush()
    {
        byte[] chunk;
        lock (_outLock)
        {
            chunk = _pending.ToArray();
            _pending = new MemoryStream();
            _flushScheduled = false;
        }
        if (chunk.Length > 0) Post(new { t = "out", d = Convert.ToBase64String(chunk) });
    }

    private void Post(object message)
    {
        if (Web.CoreWebView2 is null) return;
        Web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message));
    }

    private static bool IsOwnPage(string uri) => uri.StartsWith(VirtualHost, StringComparison.OrdinalIgnoreCase);

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsOwnPage(e.Source)) return;
        using var doc = JsonDocument.Parse(e.WebMessageAsJson);
        var m = doc.RootElement;
        switch (m.GetProperty("t").GetString())
        {
            case "data":
                Input?.Invoke(Encoding.UTF8.GetBytes(m.GetProperty("d").GetString() ?? ""));
                break;
            case "bin":
                Input?.Invoke(Encoding.Latin1.GetBytes(m.GetProperty("d").GetString() ?? ""));
                break;
            case "resize":
                Columns = m.GetProperty("cols").GetUInt32();
                Rows = m.GetProperty("rows").GetUInt32();
                Resized?.Invoke(Columns, Rows);
                break;
            case "cmd":
                Command?.Invoke(m.GetProperty("c").GetString() ?? "");
                break;
            case "paste-confirm":
                ConfirmPaste(m.GetProperty("d").GetString() ?? "");
                break;
            case "ready":
                Columns = m.GetProperty("cols").GetUInt32();
                Rows = m.GetProperty("rows").GetUInt32();
                _ready.TrySetResult();
                break;
        }
    }

    /// <summary>
    /// Text with line breaks runs each line the moment it's pasted (unless the program asked for
    /// "bracketed paste"), so a copied web snippet could hide extra commands. Show it first.
    /// </summary>
    private void ConfirmPaste(string text)
    {
        var lines = text.TrimEnd('\r', '\n').Split('\n');
        var preview = string.Join("\n", lines.Take(8).Select(l => l.TrimEnd('\r') is var t && t.Length > 100 ? t[..100] + "…" : l.TrimEnd('\r')));
        if (lines.Length > 8) preview += $"\n… and {lines.Length - 8} more lines";
        var answer = System.Windows.MessageBox.Show(System.Windows.Window.GetWindow(this),
            $"Paste {lines.Length} lines? Each line runs as a command as soon as it's pasted.\n\n{preview}",
            "Paste", System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.Cancel);
        if (answer == System.Windows.MessageBoxResult.OK) Post(new { t = "paste", d = text });
        FocusTerminal();
    }

    private void ServeEmbeddedFile(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var name = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
        var stream = typeof(TerminalView).Assembly.GetManifestResourceStream("Terminal/" + name);
        var env = Web.CoreWebView2.Environment;
        if (stream is null)
        {
            e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
            return;
        }
        var type = Path.GetExtension(name) switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            _ => "application/octet-stream",
        };
        e.Response = env.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}");
    }
}
