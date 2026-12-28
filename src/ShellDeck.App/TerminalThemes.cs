using System.Windows.Media;

namespace ShellDeck.App;

/// <summary>A terminal colour scheme, in the shape xterm.js expects.</summary>
public sealed record TerminalTheme(string Name, bool IsDark, IReadOnlyDictionary<string, string> Colors)
{
    public string Background => Colors["background"];
    public string Foreground => Colors["foreground"];

    public Color BackgroundColor => (Color)ColorConverter.ConvertFromString(Background);
    public Color ForegroundColor => (Color)ColorConverter.ConvertFromString(Foreground);

    public override string ToString() => Name;
}

public static class TerminalThemes
{
    private static TerminalTheme Make(string name, bool dark, string bg, string fg, string cursor, string selection, string ansi)
    {
        string[] keys = ["black", "red", "green", "yellow", "blue", "magenta", "cyan", "white",
                         "brightBlack", "brightRed", "brightGreen", "brightYellow", "brightBlue", "brightMagenta", "brightCyan", "brightWhite"];
        var values = ansi.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (values.Length != 16) throw new ArgumentException($"{name}: 16 colours needed");
        var colors = new Dictionary<string, string>
        {
            ["background"] = bg, ["foreground"] = fg, ["cursor"] = cursor, ["cursorAccent"] = bg, ["selectionBackground"] = selection,
        };
        for (var i = 0; i < 16; i++) colors[keys[i]] = values[i];
        return new TerminalTheme(name, dark, colors);
    }

    public static IReadOnlyList<TerminalTheme> All { get; } =
    [
        Make("ShellDeck Dark", true, "#1b1b1b", "#d6d6d6", "#d6d6d6", "#3d5a80",
            "#1b1b1b #e06c6c #5dcaa5 #e5c07b #7aa2d6 #c678dd #56b6c2 #d6d6d6 #6b6b6b #ff8080 #7ee0bd #f0d090 #9cbcf0 #d89cf0 #7fd3dd #ffffff"),
        Make("ShellDeck Light", false, "#fbfbfb", "#2b2b2b", "#2b2b2b", "#b9d4f1",
            "#2b2b2b #c0392b #1e8449 #9a6700 #1f5fa8 #8e44ad #117a8b #a0a0a0 #6b6b6b #e74c3c #229954 #b7950b #2e86de #a569bd #138d9e #7a7a7a"),
        Make("Classic", true, "#000000", "#bbbbbb", "#bbbbbb", "#44475a",
            "#000000 #bb0000 #00bb00 #bbbb00 #0000bb #bb00bb #00bbbb #bbbbbb #555555 #ff5555 #55ff55 #ffff55 #5555ff #ff55ff #55ffff #ffffff"),
        Make("Solarized Dark", true, "#002b36", "#839496", "#93a1a1", "#073642",
            "#073642 #dc322f #859900 #b58900 #268bd2 #d33682 #2aa198 #eee8d5 #586e75 #cb4b16 #93a1a1 #657b83 #839496 #6c71c4 #93a1a1 #fdf6e3"),
        Make("Solarized Light", false, "#fdf6e3", "#657b83", "#586e75", "#eee8d5",
            "#073642 #dc322f #859900 #b58900 #268bd2 #d33682 #2aa198 #93a1a1 #586e75 #cb4b16 #586e75 #657b83 #839496 #6c71c4 #2aa198 #002b36"),
        Make("Dracula", true, "#282a36", "#f8f8f2", "#f8f8f2", "#44475a",
            "#21222c #ff5555 #50fa7b #f1fa8c #bd93f9 #ff79c6 #8be9fd #f8f8f2 #6272a4 #ff6e6e #69ff94 #ffffa5 #d6acff #ff92df #a4ffff #ffffff"),
        Make("Nord", true, "#2e3440", "#d8dee9", "#d8dee9", "#434c5e",
            "#3b4252 #bf616a #a3be8c #ebcb8b #81a1c1 #b48ead #88c0d0 #e5e9f0 #4c566a #bf616a #a3be8c #ebcb8b #81a1c1 #b48ead #8fbcbb #eceff4"),
        Make("Gruvbox Dark", true, "#282828", "#ebdbb2", "#ebdbb2", "#504945",
            "#282828 #cc241d #98971a #d79921 #458588 #b16286 #689d6a #a89984 #928374 #fb4934 #b8bb26 #fabd2f #83a598 #d3869b #8ec07c #ebdbb2"),
    ];

    public static TerminalTheme Default => All[0];

    /// <summary>The scheme to use: a named one, or for "Match app" the dark or light ShellDeck scheme.</summary>
    public static TerminalTheme Resolve(string? name, bool appIsDark) =>
        name == AppSettings.MatchApp
            ? All[appIsDark ? 0 : 1]
            : All.FirstOrDefault(t => t.Name == name) ?? Default;
}
