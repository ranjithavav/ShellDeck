using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShellDeck.Core;

namespace ShellDeck.App;

public enum PaletteAction { RunScript, SendCommand, SaveCommand, ManageScripts }

public sealed record PaletteItem(PaletteAction Action, string Title, string Detail, string Glyph, Script? Script = null, string? Text = null);

/// <summary>
/// Ctrl+Shift+P: type to find a saved script, or type a command. Enter runs it in this terminal,
/// Shift+Enter in every connected terminal. Built in code: a borderless box over the main window.
/// </summary>
public sealed class CommandPalette : Window
{
    private static readonly List<string> RecentCommands = []; // this run only: commands can hold secrets

    private readonly IReadOnlyList<Script> _scripts;
    private readonly bool _canRun;
    private readonly int _connectedTabs;
    private readonly TextBox _query = new() { FontSize = 15, Padding = new Thickness(8, 6, 8, 6), BorderThickness = new Thickness(0) };
    private readonly ListBox _list = new() { BorderThickness = new Thickness(0), MaxHeight = 330, Background = Brushes.Transparent };
    private readonly TextBlock _hint = new() { FontSize = 11.5, Margin = new Thickness(10, 6, 10, 8), TextWrapping = TextWrapping.Wrap };
    private bool _closing;

    public PaletteItem? Chosen { get; private set; }
    public bool AllTabs { get; private set; }

    public CommandPalette(IReadOnlyList<Script> scripts, bool canRun, int connectedTabs)
    {
        _scripts = scripts;
        _canRun = canRun;
        _connectedTabs = connectedTabs;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.Height;
        Width = 580;
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "Sd.Dialog");
        SetResourceReference(BorderBrushProperty, "Sd.ControlLine");
        BorderThickness = new Thickness(1);
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "Sd.Text3");

        var placeholder = new TextBlock
        {
            Text = "Run a saved script, or type a command…",
            IsHitTestVisible = false, FontSize = 15, Margin = new Thickness(12, 7, 0, 0),
        };
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "Sd.Text3");
        var queryGrid = new Grid { Margin = new Thickness(6, 6, 6, 4) };
        queryGrid.Children.Add(_query);
        queryGrid.Children.Add(placeholder);
        _query.TextChanged += (_, _) =>
        {
            placeholder.Visibility = _query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Refresh();
        };

        _list.ItemTemplate = BuildTemplate();
        _list.MouseDoubleClick += (_, _) => Choose(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);

        var line = new Border { Height = 1 };
        line.SetResourceReference(Border.BackgroundProperty, "Sd.Line");
        var panel = new StackPanel();
        panel.Children.Add(queryGrid);
        panel.Children.Add(line);
        panel.Children.Add(_list);
        panel.Children.Add(_hint);
        Content = panel;

        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => { if (!_closing) Close(); };
        Closing += (_, _) => _closing = true;
        Loaded += (_, _) => { _query.Focus(); Refresh(); };
    }

    private static DataTemplate BuildTemplate()
    {
        var root = new FrameworkElementFactory(typeof(DockPanel));
        root.SetValue(MarginProperty, new Thickness(4, 3, 4, 3));
        var glyph = new FrameworkElementFactory(typeof(TextBlock));
        glyph.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(PaletteItem.Glyph)));
        glyph.SetValue(TextBlock.FontFamilyProperty, Application.Current.Resources["Icons"]);
        glyph.SetValue(TextBlock.WidthProperty, 26.0);
        glyph.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "Sd.Text2");
        root.AppendChild(glyph);
        var texts = new FrameworkElementFactory(typeof(StackPanel));
        var title = new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(PaletteItem.Title)));
        title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        texts.AppendChild(title);
        var detail = new FrameworkElementFactory(typeof(TextBlock));
        detail.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(PaletteItem.Detail)));
        detail.SetValue(TextBlock.FontSizeProperty, 11.5);
        detail.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        detail.SetResourceReference(TextBlock.ForegroundProperty, "Sd.Text3");
        texts.AppendChild(detail);
        root.AppendChild(texts);
        return new DataTemplate { VisualTree = root };
    }

    private void Refresh()
    {
        var q = _query.Text.Trim();
        var items = new List<PaletteItem>();
        var runNote = _canRun ? "" : " · connect the terminal first";

        foreach (var s in _scripts
                     .Select(s => (s, score: Score(s, q)))
                     .Where(x => x.score > 0)
                     .OrderByDescending(x => x.score).ThenBy(x => x.s.Name, StringComparer.OrdinalIgnoreCase)
                     .Select(x => x.s))
        {
            items.Add(new PaletteItem(PaletteAction.RunScript, s.Name, FirstCommand(s) + runNote, "", s));
        }

        if (q.Length > 0)
        {
            items.Add(new PaletteItem(PaletteAction.SendCommand, $"Send “{q}”", "Type this command once" + runNote, "", Text: q));
            items.Add(new PaletteItem(PaletteAction.SaveCommand, $"Save “{q}” as a script", "Keep it for later; find it here or under Scripts", "", Text: q));
        }
        else
        {
            foreach (var c in RecentCommands)
                items.Add(new PaletteItem(PaletteAction.SendCommand, c, "Sent recently" + runNote, "", Text: c));
        }
        items.Add(new PaletteItem(PaletteAction.ManageScripts, "Manage scripts…", "Write, edit and delete saved scripts", ""));

        _list.ItemsSource = items;
        _list.SelectedIndex = 0;
        _hint.Text = _connectedTabs > 1
            ? $"Enter: run in this terminal · Shift+Enter: run in all {_connectedTabs} connected terminals · Esc: close"
            : "Enter: run in this terminal · Esc: close";
    }

    /// <summary>Name matches first, then matches inside the commands. 0 = no match.</summary>
    private static int Score(Script s, string q)
    {
        if (q.Length == 0) return 1;
        if (s.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)) return 4;
        if (s.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) return 3;
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.All(w => s.Name.Contains(w, StringComparison.OrdinalIgnoreCase))) return 2;
        return s.Body.Contains(q, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    private static string FirstCommand(Script s)
    {
        var lines = s.Body.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        return lines.Count switch
        {
            0 => "Empty",
            1 => lines[0],
            _ => $"{lines[0]}  (+{lines.Count - 1} more)",
        };
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); e.Handled = true; break;
            case Key.Down: Move(+1); e.Handled = true; break;
            case Key.Up: Move(-1); e.Handled = true; break;
            case Key.Enter: Choose(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); e.Handled = true; break;
        }
    }

    private void Move(int by)
    {
        var n = _list.Items.Count;
        if (n == 0) return;
        _list.SelectedIndex = (_list.SelectedIndex + by + n) % n;
        _list.ScrollIntoView(_list.SelectedItem);
    }

    private void Choose(bool allTabs)
    {
        if (_list.SelectedItem is not PaletteItem item) return;
        var runs = item.Action is PaletteAction.RunScript or PaletteAction.SendCommand;
        if (runs && !_canRun && !(allTabs && _connectedTabs > 0)) return;
        if (item is { Action: PaletteAction.SendCommand, Text: { } text })
        {
            RecentCommands.Remove(text);
            RecentCommands.Insert(0, text);
            if (RecentCommands.Count > 10) RecentCommands.RemoveAt(10);
        }
        Chosen = item;
        AllTabs = allTabs && runs;
        _closing = true;
        Close();
    }

    /// <summary>Places the palette near the top of the owner, like a search box.</summary>
    public void PlaceOver(Window owner)
    {
        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.Manual;
        var w = Math.Min(Width, owner.ActualWidth - 40);
        Width = w;
        Left = owner.Left + (owner.ActualWidth - w) / 2;
        Top = owner.Top + 70;
    }
}
