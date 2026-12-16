using System.IO;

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

    private static string ResolveDataDir()
    {
        var portable = Path.Combine(AppContext.BaseDirectory, "data");
        if (Directory.Exists(portable))
        {
            IsPortable = true;
            return portable;
        }
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShellDeck");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
