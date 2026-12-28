using System.IO;
using System.Windows;
using ShellDeck.Core;
using ShellDeck.Ssh;

namespace ShellDeck.App;

public partial class App : Application
{
    private SingleInstance? _instance;
    private readonly List<string[]> _pendingLaunches = [];
    private MainWindow? _main;

    private void OnStartup(object sender, StartupEventArgs e)
    {
        // Dialogs shown before the main window must not end the app when they close.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        CrashReporter.Install(this);

        // Already running with this data folder: hand over the command line (open this session, …) and leave.
        _instance = new SingleInstance(AppPaths.DataDir);
        if (!_instance.IsFirst && _instance.SendToFirst(e.Args))
        {
            Shutdown();
            return;
        }
        _instance.ArgumentsReceived += OnArgumentsFromAnotherCopy;
        _instance.Listen();
        Exit += (_, _) => _instance.Dispose();

        Theme.Initialize(this, AppSettings.Load());
        _ = Task.Run(FileBrowserView.CleanUpOldEdits);

        var store = OpenStore();
        if (store is null)
        {
            Shutdown();
            return;
        }

        WebViewCheck.WarnIfMissing();

        var main = new MainWindow(store, LaunchRequest.Parse(e.Args));
        MainWindow = main;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        main.Show();
        lock (_pendingLaunches)
        {
            _main = main;
            foreach (var args in _pendingLaunches) main.HandleLaunch(LaunchRequest.Parse(args), activate: true);
            _pendingLaunches.Clear();
        }
    }

    /// <summary>Another copy was started (a Start menu shortcut, say): do what it was asked to here.</summary>
    private void OnArgumentsFromAnotherCopy(string[] args)
    {
        Dispatcher.BeginInvoke(() =>
        {
            lock (_pendingLaunches)
            {
                // Still unlocking the vault: act once the main window is up.
                if (_main is null) { _pendingLaunches.Add(args); return; }
            }
            _main.HandleLaunch(LaunchRequest.Parse(args), activate: true);
        });
    }

    /// <summary>Opens the vault, creating it or asking for the master password as needed. Null means quit.</summary>
    private static SessionStore? OpenStore()
    {
        var path = AppPaths.VaultFile;
        try
        {
            if (!SessionStore.Exists(path)) return CreateStore(path);

            if (!SessionStore.NeedsPassword(path)) return SessionStore.Open(path, null);

            SessionStore? opened = null;
            var dlg = MasterPasswordDialog.ForUnlock("Unlock ShellDeck",
                "Your saved sessions are protected with a master password.",
                pw =>
                {
                    try { opened = SessionStore.Open(path, pw); return null; }
                    catch (WrongPasswordException) { return "That password is incorrect."; }
                });
            return dlg.ShowDialog() == true ? opened : null;
        }
        catch (VaultUnreadableException ex)
        {
            var keep = $"{path}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}";
            var answer = MessageBox.Show(
                $"{ex.Message}\n\nStart with no saved sessions? The current file will be kept as:\n{keep}",
                "ShellDeck", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return null;
            File.Move(path, keep);
            return CreateStore(path);
        }
    }

    private static SessionStore CreateStore(string path)
    {
        string? password = null;
        if (AppPaths.IsPortable)
        {
            // A portable copy moves between PCs, where Windows-account protection can't be opened.
            var dlg = MasterPasswordDialog.ForNew("Protect your sessions",
                "ShellDeck is running in portable mode. Set a master password so your saved sessions open on any PC. " +
                "If you skip this, they'll only open for your Windows account on this PC.",
                cancelText: "Skip");
            if (dlg.ShowDialog() == true) password = dlg.Password;
        }
        return SessionStore.Create(path, password);
    }

    /// <summary>
    /// Pre-fills the quick connect dialog from the command line:
    /// ShellDeck.exe user@host[:port] [-p port] [-i keyfile]
    /// </summary>
    internal static SshConnectionOptions? ParseArgs(string[] args)
    {
        string? target = null, key = null;
        int? port = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-i" when i + 1 < args.Length: key = args[++i]; break;
                case "-p" when i + 1 < args.Length && int.TryParse(args[i + 1], out var p): port = p; i++; break;
                default: if (!args[i].StartsWith('-')) target = args[i]; break;
            }
        }
        if (target is null) return null;

        var user = Environment.UserName;
        var at = target.LastIndexOf('@');
        if (at > 0) { user = target[..at]; target = target[(at + 1)..]; }
        var colon = target.LastIndexOf(':');
        if (colon > 0 && int.TryParse(target[(colon + 1)..], out var p2)) { port ??= p2; target = target[..colon]; }

        return new SshConnectionOptions { Host = target, Port = port ?? 22, Username = user, PrivateKeyPath = key };
    }
}
