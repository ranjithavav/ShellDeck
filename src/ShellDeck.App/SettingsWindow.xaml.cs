using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;

namespace ShellDeck.App;

/// <summary>Theme, terminal look and Windows Search. Changes show at once; Cancel puts them back.</summary>
public partial class SettingsWindow : Window
{
    private readonly AppSettings _original;
    private readonly AppSettings _edit;
    private bool _loading = true;
    private bool _saved;

    public SettingsWindow()
    {
        InitializeComponent();
        _original = Theme.Settings;
        _edit = _original.Clone();

        (_edit.Theme switch { AppTheme.Light => LightTheme, AppTheme.Dark => DarkTheme, _ => SystemTheme }).IsChecked = true;
        TerminalThemeBox.ItemsSource = TerminalThemes.All.Select(t => t.Name).Prepend(AppSettings.MatchApp).ToList();
        TerminalThemeBox.SelectedItem = _edit.TerminalTheme;
        if (TerminalThemeBox.SelectedItem is null) TerminalThemeBox.SelectedIndex = 1;
        FontBox.ItemsSource = GetTerminalFonts();
        FontBox.Text = _edit.TerminalFont;
        SizeBox.ItemsSource = new[] { 10, 11, 12, 13, 14, 15, 16, 18, 20, 24 };
        SizeBox.Text = _edit.TerminalFontSize.ToString(CultureInfo.CurrentCulture);

        SearchBox.IsChecked = _edit.WindowsSearchEnabled;
        if (AppPaths.IsPackaged)
        {
            SearchBox.Content = "Show recent sessions in the taskbar";
            SearchHelp.Text = "Lists recently used sessions when you right-click ShellDeck in the taskbar, so you can open one directly.";
        }
        else SearchHelp.Text =
            "Adds a Start menu shortcut for each saved session, so typing its name in Windows Search opens it, " +
            "and lists recent sessions when you right-click ShellDeck in the taskbar. The shortcuts show the " +
            "session name and host only; logins stay in the encrypted vault." +
            (AppPaths.IsPortable ? " Off by default in portable mode, so your session names stay off this PC." : "");

        _loading = false;
        UpdatePreview();
        Closed += (_, _) => { if (!_saved) Theme.Apply(_original); };
    }

    private void ThemeChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _edit.Theme = DarkTheme.IsChecked == true ? AppTheme.Dark : LightTheme.IsChecked == true ? AppTheme.Light : AppTheme.System;
        Theme.Apply(_edit);
        UpdatePreview();
    }

    private void TerminalChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        // An editable ComboBox reports the new selection before its Text catches up.
        Dispatcher.BeginInvoke(() =>
        {
            _edit.TerminalTheme = TerminalThemeBox.SelectedItem as string ?? _edit.TerminalTheme;
            var font = (FontBox.SelectedItem as string ?? FontBox.Text).Trim();
            if (font.Length > 0 && font.Length < 64) _edit.TerminalFont = font;
            var sizeText = SizeBox.SelectedItem?.ToString() ?? SizeBox.Text;
            if (double.TryParse(sizeText, NumberStyles.Float, CultureInfo.CurrentCulture, out var size))
                _edit.TerminalFontSize = Math.Clamp(size, 8, 32);
            Theme.Apply(_edit);
            UpdatePreview();
        });
    }

    /// <summary>A few lines of a pretend session in the chosen colours.</summary>
    private void UpdatePreview()
    {
        var t = TerminalThemes.Resolve(_edit.TerminalTheme, Theme.IsDark);
        Brush B(string key) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(t.Colors[key]));
        Preview.Background = B("background");
        PreviewText.Foreground = B("foreground");
        PreviewText.FontFamily = new FontFamily($"{_edit.TerminalFont}, Cascadia Mono, Consolas");
        PreviewText.FontSize = _edit.TerminalFontSize;
        PreviewText.Inlines.Clear();
        void Add(string text, string? color = null)
        {
            var run = new Run(text);
            if (color is not null) run.Foreground = B(color); // otherwise inherit the default text colour
            PreviewText.Inlines.Add(run);
        }
        Add("deploy@web-01", "green"); Add(":"); Add("~/app", "blue"); Add("$ git status\n");
        Add("modified: ", "red"); Add("src/main.go   "); Add("new file: ", "green"); Add("README.md\n");
        Add("warning", "yellow"); Add(": 2 hooks skipped  "); Add("info", "cyan"); Add(" ok  "); Add("done", "magenta");
    }

    private void OkClick(object sender, RoutedEventArgs e)
    {
        var searchOn = SearchBox.IsChecked == true;
        var wasOn = _original.WindowsSearchEnabled;
        // Keep "default" (null) unless the user actually changed it.
        _edit.WindowsSearch = searchOn == (_edit.WindowsSearch ?? !AppPaths.IsPortable) && _edit.WindowsSearch is null ? null : searchOn;
        try { _edit.Save(); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"Couldn't save settings: {ex.Message}", "Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _saved = true;
        Theme.Apply(_edit);
        if (wasOn && !searchOn)
        {
            try { SearchIntegration.RemoveShortcuts(); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
        }
        DialogResult = true;
    }

    private static List<string> GetTerminalFonts()
    {
        var enUs = XmlLanguage.GetLanguage("en-US");
        var fonts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var family in Fonts.SystemFontFamilies)
        {
            var name = family.FamilyNames.TryGetValue(enUs, out var en) ? en : family.Source;
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith('@')) continue;
            if (IsFixedWidth(family)) fonts.Add(name);
        }

        if (fonts.Count == 0)
            return ["Cascadia Mono", "Cascadia Code", "Consolas", "Lucida Console", "Courier New"];

        return [.. fonts.OrderBy(f => f, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>True when a font's regular face covers printable ASCII at a single fixed advance width.</summary>
    private static bool IsFixedWidth(FontFamily family)
    {
        var typeface = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        if (!typeface.TryGetGlyphTypeface(out var glyph) || glyph.Symbol)
            return false;

        double? expected = null;
        for (var ch = 0x20; ch <= 0x7E; ch++)
        {
            if (!glyph.CharacterToGlyphMap.TryGetValue(ch, out var index) ||
                !glyph.AdvanceWidths.TryGetValue(index, out var width) ||
                width <= 0)
                return false;

            if (expected is null)
                expected = width;
            else if (Math.Abs(width - expected.Value) > 0.001)
                return false;
        }
        return expected is > 0;
    }
}
