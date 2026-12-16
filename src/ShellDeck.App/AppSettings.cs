using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShellDeck.App;

public enum AppTheme { System, Light, Dark }

/// <summary>
/// Preferences that aren't secret: kept as plain JSON next to the vault (settings.json),
/// so they apply before the vault is unlocked.
/// </summary>
public sealed class AppSettings
{
    public const string MatchApp = "Match app";

    public AppTheme Theme { get; set; } = AppTheme.System;

    /// <summary>A name from <see cref="TerminalThemes"/>, or <see cref="MatchApp"/>.</summary>
    public string TerminalTheme { get; set; } = "ShellDeck Dark";

    public string TerminalFont { get; set; } = "Cascadia Mono";
    public double TerminalFontSize { get; set; } = 14;

    /// <summary>
    /// Put saved sessions in the Start menu so Windows Search finds them, and in the taskbar jump list.
    /// Null means the default: on when installed normally, off in portable mode (which keeps your sessions off the PC).
    /// </summary>
    public bool? WindowsSearch { get; set; }

    /// <summary>Where the main window was when it last closed (normal size, even if it was maximised).</summary>
    public WindowPlacement? Window { get; set; }

    /// <summary>Width of the session sidebar.</summary>
    public double SidebarWidth { get; set; } = 270;

    [JsonIgnore]
    public bool WindowsSearchEnabled => WindowsSearch ?? !AppPaths.IsPortable;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string FilePath => Path.Combine(AppPaths.DataDir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new();
                s.TerminalFontSize = Math.Clamp(s.TerminalFontSize, 8, 32);
                if (string.IsNullOrWhiteSpace(s.TerminalFont)) s.TerminalFont = "Cascadia Mono";
                if (!double.IsFinite(s.SidebarWidth)) s.SidebarWidth = 270;
                s.SidebarWidth = Math.Clamp(s.SidebarWidth, 180, 800);
                return s;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A damaged settings file only loses preferences; start from the defaults.
        }
        return new AppSettings();
    }

    public void Save()
    {
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}

public sealed record WindowPlacement(double Left, double Top, double Width, double Height, bool Maximized);
