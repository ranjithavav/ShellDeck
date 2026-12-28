using System.IO;
using System.Runtime.InteropServices;

namespace ShellDeck.App;

/// <summary>
/// Where ShellDeck keeps its files. If a folder named "data" exists next to the .exe,
/// the app runs in portable mode and keeps everything there; otherwise it uses %APPDATA%.
/// </summary>
public static class AppPaths
{
    public static string DataDir { get; } = ResolveDataDir();

    public static string KnownHostsFile => Path.Combine(DataDir, "known_hosts");

    /// <summary>Encrypted saved sessions and credentials.</summary>
    public static string VaultFile => Path.Combine(DataDir, "shelldeck.vault");

    /// <summary>WebView2's browser cache. Always local to this PC, even in portable mode.</summary>
    public static string WebViewDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShellDeck", "WebView2");

    public static bool IsPortable { get; private set; }

    /// <summary>
    /// Installed from the Microsoft Store (an MSIX package): the program folder is read-only, and files the app
    /// writes under %APPDATA% go to the package's own private copy, which Windows removes on uninstall.
    /// </summary>
    public static bool IsPackaged { get; } = DetectPackage();

    /// <summary>
    /// What a jump list entry should start. A Store app can't be started from its program folder directly;
    /// its "shelldeck" command (an app execution alias in the package manifest) starts it properly.
    /// </summary>
    public static string LaunchPath => IsPackaged
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "shelldeck.exe")
        : Environment.ProcessPath ?? "";

    /// <summary>
    /// The data folder as Explorer sees it. For a Store app, Windows keeps what it writes under %APPDATA% in
    /// %LOCALAPPDATA%\Packages\(package)\LocalCache\Roaming instead.
    /// </summary>
    public static string DataDirOnDisk
    {
        get
        {
            if (!IsPackaged) return DataDir;
            var length = 0;
            GetCurrentPackageFamilyName(ref length, null);
            var name = new char[length];
            if (GetCurrentPackageFamilyName(ref length, name) != 0) return DataDir;
            var real = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Packages", new string(name, 0, length - 1), "LocalCache", "Roaming", Path.GetFileName(DataDir));
            return Directory.Exists(real) ? real : DataDir;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int length, char[]? name);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFamilyName(ref int length, char[]? name);

    private static bool DetectPackage()
    {
        const int NoPackage = 15700; // APPMODEL_ERROR_NO_PACKAGE
        try
        {
            var length = 0;
            return GetCurrentPackageFullName(ref length, null) != NoPackage;
        }
        catch (EntryPointNotFoundException) { return false; }
    }

    private static string ResolveDataDir()
    {
        var portable = Path.Combine(AppContext.BaseDirectory, "data");
        if (!DetectPackage() && Directory.Exists(portable))
        {
            IsPortable = true;
            return portable;
        }
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShellDeck");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
