using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ShellDeck.Core;
using ShellDeck.Ssh;

namespace ShellDeck.App;

/// <summary>Lists and edits saved scripts. Asks before throwing away unsaved changes.</summary>
public partial class ScriptsWindow : Window
{
    private sealed record Row(Script Script, string Name, string Detail);

    private readonly SessionStore _store;
    private Script? _editing;
    private bool _dirty;
    private bool _loading;
    private bool _switching;

    /// <summary>Set when the user chose "Run in current tab".</summary>
    public Script? ScriptToRun { get; private set; }

    public ScriptsWindow(SessionStore store, bool canRun, Guid? select = null)
    {
        InitializeComponent();
        _store = store;
        RunButton.Visibility = canRun ? Visibility.Visible : Visibility.Collapsed;
        HelpText.Text = ScriptParser.Help;
        Refresh(select ?? store.Scripts.FirstOrDefault()?.Id);
        Closing += OnClosing;
    }

    private void Refresh(Guid? select)
    {
        var rows = _store.Scripts
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select(s => new Row(s, s.Name, Describe(s)))
            .ToList();
        _switching = true;
        List.ItemsSource = rows;
        List.SelectedItem = rows.FirstOrDefault(r => r.Script.Id == select);
        _switching = false;
        Show(List.SelectedItem is Row r ? r.Script : null);
    }

    private string Describe(Script s)
    {
        var lines = ScriptParser.Parse(s.Body).Steps.Count;
        var used = _store.CountSessionsRunning(s.Id);
        var steps = lines == 1 ? "1 step" : $"{lines} steps";
        return used switch { 0 => steps, 1 => $"{steps} · 1 session", _ => $"{steps} · {used} sessions" };
    }

    private void Show(Script? script)
    {
        _editing = script?.Clone();
        _loading = true;
        Editor.Visibility = script is null ? Visibility.Collapsed : Visibility.Visible;
        EmptyText.Visibility = script is null ? Visibility.Visible : Visibility.Collapsed;
        NameBox.Text = script?.Name ?? "";
        BodyBox.Text = script?.Body ?? "";
        _loading = false;
        SetDirty(false);
        ErrorText.Visibility = Visibility.Collapsed;
        DeleteButton.IsEnabled = DuplicateButton.IsEnabled = script is not null;
    }

    private void SetDirty(bool dirty)
    {
        _dirty = dirty;
        SaveButton.IsEnabled = dirty;
    }

    private void EditorChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loading) SetDirty(true);
    }

    /// <summary>Unsaved changes: save them, drop them, or stay. Returns false to stay.</summary>
    private bool ConfirmLeave()
    {
        if (!_dirty || _editing is null) return true;
        var answer = MessageBox.Show(this, $"Save changes to \"{NameBox.Text.Trim()}\"?", "Scripts",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer switch
        {
            MessageBoxResult.Yes => Save(),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    private void ListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_switching) return;
        if (!ConfirmLeave())
        {
            // Put the selection back on the script being edited.
            _switching = true;
            List.SelectedItem = e.RemovedItems.Count > 0 ? e.RemovedItems[0] : null;
            _switching = false;
            return;
        }
        Show((List.SelectedItem as Row)?.Script);
    }

    private void AddClick(object sender, RoutedEventArgs e)
    {
        if (!ConfirmLeave()) return;
        var script = new Script { Name = UniqueName("New script"), Body = "# Typed into the terminal after connecting, one line at a time.\n" };
        _store.SaveScript(script);
        Refresh(script.Id);
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void DuplicateClick(object sender, RoutedEventArgs e)
    {
        if (_editing is null || !ConfirmLeave()) return;
        var source = _store.FindScript(_editing.Id)!;
        var copy = new Script { Name = UniqueName(source.Name + " (copy)"), Body = source.Body };
        _store.SaveScript(copy);
        Refresh(copy.Id);
    }

    private string UniqueName(string name)
    {
        var candidate = name;
        for (var i = 2; _store.Scripts.Any(s => string.Equals(s.Name, candidate, StringComparison.OrdinalIgnoreCase)); i++)
            candidate = $"{name} {i}";
        return candidate;
    }

    private void DeleteClick(object sender, RoutedEventArgs e)
    {
        if (_editing is null) return;
        var used = _store.CountSessionsRunning(_editing.Id);
        var text = used == 0
            ? $"Delete the script \"{_editing.Name}\"?"
            : $"Delete the script \"{_editing.Name}\"? {(used == 1 ? "One session runs it" : $"{used} sessions run it")} after connecting; they'll stop running it.";
        if (MessageBox.Show(this, text, "Scripts", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        _store.DeleteScript(_editing.Id);
        SetDirty(false);
        Refresh(_store.Scripts.FirstOrDefault()?.Id);
    }

    private void SaveClick(object sender, RoutedEventArgs e) => Save();

    private bool Save()
    {
        if (_editing is null) return true;
        var name = NameBox.Text.Trim();
        if (name.Length == 0) return Fail("Give the script a name.");
        if (_store.Scripts.Any(s => s.Id != _editing.Id && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)))
            return Fail($"There's already a script named \"{name}\".");
        var (_, errors) = ScriptParser.Parse(BodyBox.Text);
        if (errors.Count > 0) return Fail(string.Join("\n", errors.Take(5)));

        _editing.Name = name;
        _editing.Body = BodyBox.Text;
        _store.SaveScript(_editing);
        SetDirty(false);
        ErrorText.Visibility = Visibility.Collapsed;
        var id = _editing.Id;
        Refresh(id);
        return true;
    }

    private bool Fail(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
        return false;
    }

    private void RunClick(object sender, RoutedEventArgs e)
    {
        if (_editing is null || (_dirty && !Save())) return;
        ScriptToRun = _store.FindScript(_editing.Id);
        Close();
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!ConfirmLeave()) e.Cancel = true;
    }
}
