using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows;
using System.Windows.Shell;
using ShellDeck.Core;

namespace ShellDeck.App;

/// <summary>
/// Makes saved sessions findable from Windows: one Start menu shortcut per session (so typing a
/// session's name in Windows Search opens it) and the recently used ones in the taskbar jump list.
/// Shortcuts hold only the session's name, its host, and its id; never usernames or secrets.
/// </summary>
public static class SearchIntegration
{
    /// <summary>The Start menu folder ShellDeck owns. Everything in it is rewritten on each sync.</summary>
    public static string ShortcutFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "ShellDeck");

    private const string AppShortcutName = "ShellDeck";
    private const string Marker = "ShellDeck session shortcut";
    private static string _shortcutSignature = "", _jumpSignature = "";

    /// <summary>Brings the Start menu folder and jump list in line with the saved sessions.</summary>
    public static void Sync(SessionStore store, bool enabled)
    {
        var exe = AppPaths.LaunchPath;
        // A Store app's Start menu entry comes from its package; shortcuts it wrote itself would only land in
        // its private copy of AppData, where Windows Search never looks. It keeps the jump list.
        var shortcutsOn = enabled && !AppPaths.IsPackaged;
        var shortcuts = shortcutsOn
            ? exe + "\n" + string.Join("\n", store.Sessions.OrderBy(s => s.Id).Select(s => $"{s.Id}|{s.Name}|{s.Host}|{s.Port}"))
            : "off";
        if (shortcuts != _shortcutSignature)
        {
            _shortcutSignature = shortcuts;
            try
            {
                // Turned off: leave the folder alone here (it may be another ShellDeck copy's);
                // the settings window removes it when the user switches this off.
                if (shortcutsOn) WriteShortcuts(store, exe);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException)
            {
                // Search integration is a convenience: never stop the app over it.
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        var jump = enabled + "\n" + shortcuts + "\n" + string.Join("\n", store.Sessions.Select(s => s.LastConnectedAt));
        if (jump != _jumpSignature)
        {
            _jumpSignature = jump;
            UpdateJumpList(store, enabled, exe);
        }
    }

    private static void WriteShortcuts(SessionStore store, string exe)
    {
        Directory.CreateDirectory(ShortcutFolder);
        var wanted = new Dictionary<string, (string Args, string Description)>(StringComparer.OrdinalIgnoreCase)
        {
            [AppShortcutName] = ("", "SSH, SFTP and SCP client"),
        };
        foreach (var s in store.Sessions.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            var name = SafeFileName(s.Name);
            var unique = name;
            for (var i = 2; wanted.ContainsKey(unique); i++) unique = $"{name} ({i})";
            wanted[unique] = ($"--session {s.Id:D}", $"{Marker}: {s.Host}{(s.Port == 22 ? "" : ":" + s.Port)}");
        }

        foreach (var file in Directory.EnumerateFiles(ShortcutFolder, "*.lnk"))
            if (!wanted.ContainsKey(Path.GetFileNameWithoutExtension(file))) File.Delete(file);
        foreach (var (name, (args, description)) in wanted)
            CreateShortcut(Path.Combine(ShortcutFolder, name + ".lnk"), exe, args, description);
    }

    /// <summary>Deletes ShellDeck's Start menu folder (only the shortcuts in it, and the folder if that empties it).</summary>
    public static void RemoveShortcuts()
    {
        if (!Directory.Exists(ShortcutFolder)) return;
        foreach (var file in Directory.EnumerateFiles(ShortcutFolder, "*.lnk")) File.Delete(file);
        if (!Directory.EnumerateFileSystemEntries(ShortcutFolder).Any()) Directory.Delete(ShortcutFolder);
    }

    private static void UpdateJumpList(SessionStore store, bool enabled, string exe)
    {
        var list = new JumpList { ShowRecentCategory = false, ShowFrequentCategory = false };
        if (enabled)
        {
            foreach (var s in store.Sessions.Where(s => s.LastConnectedAt is not null)
                         .OrderByDescending(s => s.LastConnectedAt).Take(8))
            {
                list.JumpItems.Add(new JumpTask
                {
                    Title = s.Name,
                    Description = $"{s.Host}{(s.Port == 22 ? "" : ":" + s.Port)}",
                    ApplicationPath = exe,
                    Arguments = $"--session {s.Id:D}",
                    IconResourcePath = Environment.ProcessPath,
                    CustomCategory = "Recent sessions",
                });
            }
            list.JumpItems.Add(new JumpTask
            {
                Title = "Quick connect",
                Description = "Connect without saving a session",
                ApplicationPath = exe,
                Arguments = "--quick",
                IconResourcePath = Environment.ProcessPath,
            });
        }
        try { JumpList.SetJumpList(Application.Current, list); list.Apply(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    internal static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var c in name.Trim()) sb.Append(invalid.Contains(c) || char.IsControl(c) ? '_' : c);
        var s = sb.ToString().Trim(' ', '.');
        if (s.Length > 80) s = s[..80].TrimEnd(' ', '.');
        // Names Windows reserves for devices.
        var stem = s.Split('.')[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])))
            s = "_" + s;
        return s.Length == 0 ? "Session" : s;
    }

    // ───────────── .lnk files through the Windows shell ─────────────

    private static void CreateShortcut(string path, string target, string args, string description)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(target);
            link.SetArguments(args);
            link.SetDescription(description);
            link.SetWorkingDirectory(Path.GetDirectoryName(target) ?? "");
            link.SetIconLocation(target, 0);
            ((IPersistFile)link).Save(path, true);
        }
        finally { Marshal.FinalReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr fd, uint flags);
        void GetIDList(out IntPtr idl);
        void SetIDList(IntPtr idl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int cch, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string rel, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
