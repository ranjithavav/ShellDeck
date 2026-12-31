using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace ShellDeck.App;

/// <summary>
/// Light and dark looks. Standard controls follow WPF's Fluent theme; ShellDeck's own colours are
/// brushes in the application resources ("Sd.Text", "Sd.Panel", …), replaced on each change, so
/// everything that refers to them with DynamicResource / SetResourceReference updates at once.
/// </summary>
public static class Theme
{
    // name → (light, dark)
    private static readonly Dictionary<string, (string Light, string Dark)> Palette = new()
    {
        ["Window"] = ("#F3F3F3", "#202020"),      // main window background
        ["Dialog"] = ("#FAFAFA", "#262626"),      // dialog background
        ["Panel"] = ("#F7F7F7", "#272727"),       // sidebar, pane headers
        ["Strip"] = ("#E8E8E8", "#1C1C1C"),       // tab strip
        ["Line"] = ("#E2E2E2", "#363636"),        // separators, splitters
        ["ControlLine"] = ("#C8C8C8", "#4A4A4A"), // outlines of toolbar buttons
        ["Surface"] = ("#FFFFFF", "#1E1E1E"),     // lists and boxes
        ["Help"] = ("#F0F0F0", "#2E2E2E"),        // hint boxes
        ["Text"] = ("#333333", "#E4E4E4"),
        ["Text2"] = ("#5A5A5A", "#B4B4B4"),       // labels, secondary text
        ["Text3"] = ("#8A8A8A", "#8C8C8C"),       // hints, placeholders
        ["Hover"] = ("#14000000", "#1FFFFFFF"),
        ["HoverStrong"] = ("#22000000", "#33FFFFFF"),
        ["Folder"] = ("#B07A1E", "#E0AE4C"),
        ["Link"] = ("#185FA5", "#7CB7F2"),
        ["Error"] = ("#B42318", "#FF8A80"),
        ["Success"] = ("#1D7E5E", "#5CCB9A"),
        ["Warning"] = ("#B85C00", "#F0A23B"),
        ["BannerBack"] = ("#FCEBEB", "#3B2323"),
        ["BannerLine"] = ("#F0C8C8", "#5C3030"),
        ["BannerText"] = ("#8A1F1F", "#FFC2BC"),
        ["Track"] = ("#E8E8E8", "#3A3A3A"),
        ["Progress"] = ("#1D9E75", "#36B98D"),
    };

    private static AppSettings _settings = new();
    private static bool _listening;

    /// <summary>The look in effect now (System resolved to light or dark).</summary>
    public static bool IsDark { get; private set; }

    public static TerminalTheme Terminal { get; private set; } = TerminalThemes.Default;
    public static AppSettings Settings => _settings;

    /// <summary>Raised after the theme or terminal settings change.</summary>
    public static event Action? Changed;

    /// <summary>The brush in effect now. For long-lived elements prefer SetResourceReference("Sd." + name).</summary>
    public static Brush Brush(string name) => (Brush)Application.Current.Resources["Sd." + name];

    /// <summary>Creates the brushes. Call once at startup, before any window is created.</summary>
    public static void Initialize(Application app, AppSettings settings) => Apply(settings);

    private static void Set(string name, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        Application.Current.Resources["Sd." + name] = brush;
    }

    public static void Apply(AppSettings settings)
    {
        _settings = settings;
        var app = Application.Current;
        IsDark = settings.Theme switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            _ => SystemUsesDark(),
        };
        var mode = IsDark ? ThemeMode.Dark : ThemeMode.Light;
        if (app.ThemeMode != mode) app.ThemeMode = mode;

        foreach (var (name, (light, dark)) in Palette)
            Set(name, (Color)ColorConverter.ConvertFromString(IsDark ? dark : light));

        Terminal = TerminalThemes.Resolve(settings.TerminalTheme, IsDark);
        Set("TermBack", Terminal.BackgroundColor);
        Set("TermFore", Terminal.ForegroundColor);

        if (settings.Theme == AppTheme.System && !_listening)
        {
            _listening = true;
            SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        }
        Changed?.Invoke();
    }

    private static void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General || _settings.Theme != AppTheme.System) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (SystemUsesDark() != IsDark) Apply(_settings);
        });
    }

    /// <summary>Windows' "Choose your app mode" setting.</summary>
    public static bool SystemUsesDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch (Exception) { return false; }
    }
}
