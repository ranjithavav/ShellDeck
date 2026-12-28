using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace ShellDeck.App;

/// <summary>What is dragged between panes.</summary>
public sealed record FileDragData(FilePane Source, IReadOnlyList<FileRow> Rows);

/// <summary>One side of the file browser: a folder listing on this PC or on the server.</summary>
public partial class FilePane : UserControl
{
    private IFileSource _source = null!;
    private List<FileRow> _rows = [];
    private string _sortBy = "Name";
    private bool _sortDescending;
    private CancellationTokenSource? _loadCts;
    private Point _dragStart;
    private FileRow? _pressedRow;
    private ListViewItem? _deferredSelect;

    public FilePane()
    {
        InitializeComponent();
        List.AddHandler(GridViewColumnHeader.ClickEvent, new RoutedEventHandler(HeaderClick));
    }

    public IFileSource Source => _source;

    /// <summary>The folder shown, or "" for "This PC".</summary>
    public string CurrentPath { get; private set; } = "";

    /// <summary>A folder is showing (not just a message such as "Connecting…").</summary>
    public bool HasListing { get; private set; }

    /// <summary>Copy the selection to the other side. The target is null for "the other pane's folder".</summary>
    public event Action<FilePane, IReadOnlyList<FileRow>, string?>? TransferRequested;

    /// <summary>Files dragged in from Windows Explorer, and the folder they were dropped on.</summary>
    public event Action<string[], string>? ExplorerDrop;

    public event Action<FilePane, FileRow>? OpenFileRequested;

    /// <summary>Lets the browser add its own items (permissions, open with…) to the right-click menu.</summary>
    public Action<ContextMenu, IReadOnlyList<FileRow>>? AddMenuItems { get; set; }

    /// <summary>False while transfers aren't possible (say, not connected).</summary>
    public Func<bool> CanTransfer { get; set; } = () => true;

    public IReadOnlyList<FileRow> SelectedRows => List.SelectedItems.Cast<FileRow>().Where(r => r.IsSelectable).ToList();

    public void Initialize(IFileSource source, string header, string headerGlyph)
    {
        _source = source;
        HeaderText.Text = header;
        HeaderGlyph.Text = headerGlyph;
        TransferGlyph.Text = source.IsRemote ? "" : "";
        TransferLabel.Text = source.IsRemote ? "Download" : "Upload";
        TransferButton.ToolTip = source.IsRemote ? "Download the selection to the folder on the left" : "Upload the selection to the folder on the right";

        GridViewColumn Column(string title, string key, double width, DataTemplate? template = null, string? path = null, bool right = false)
        {
            var col = new GridViewColumn { Width = width, Header = new GridViewColumnHeader { Content = title, Tag = key, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(6, 2, 6, 2) } };
            if (template is not null) col.CellTemplate = template;
            else
            {
                var text = new FrameworkElementFactory(typeof(TextBlock));
                text.SetBinding(TextBlock.TextProperty, new Binding(path));
                text.SetResourceReference(TextBlock.ForegroundProperty, "Sd.Text2");
                if (right) text.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Right);
                col.CellTemplate = new DataTemplate { VisualTree = text };
            }
            Columns.Columns.Add(col);
            return col;
        }

        Column("Name", "Name", source.IsRemote ? 220 : 250, (DataTemplate)Resources["NameCell"]);
        Column("Size", "Size", 80, path: nameof(FileRow.SizeText), right: true);
        Column("Modified", "Modified", 130, path: nameof(FileRow.ModifiedText));
        if (source.IsRemote)
        {
            Column("Permissions", "Permissions", 95, path: nameof(FileRow.Permissions));
            Column("Owner", "Owner", 80, path: nameof(FileRow.Owner));
        }
    }

    public void SetHeader(string text) => HeaderText.Text = text;

    // ───────────── Loading ─────────────

    /// <summary>Shows a folder. On failure, stays where it was and returns the error.</summary>
    public async Task<Exception?> NavigateAsync(string path, string? select = null, bool quiet = false)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        var finished = false;
        _ = Task.Delay(300, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) Dispatcher.BeginInvoke(() => { if (_loadCts == cts && !finished) SetMessage("Loading…"); });
        }, TaskScheduler.Default);
        try
        {
            var rows = await _source.ListAsync(path, cts.Token);
            if (cts.IsCancellationRequested) return null;
            var keep = select is null ? SelectedRows.Select(r => r.Name).ToHashSet() : [select];
            var samePlace = path == CurrentPath;
            var offset = samePlace ? ScrollOffset() : 0;
            CurrentPath = path;
            HasListing = true;
            PathBox.Text = _source.Display(path);
            _rows = rows;
            ApplySort();
            SetMessage(rows.Count(r => r.IsSelectable) == 0 && path != _source.RootPath ? "This folder is empty." : null);
            if (path == "" && !_source.IsRemote) SetMessage(null);

            List.SelectedItems.Clear();
            foreach (var r in List.Items.Cast<FileRow>().Where(r => keep.Contains(r.Name) && r.Kind != RowKind.Parent))
                List.SelectedItems.Add(r);
            if (samePlace) RestoreScroll(offset);
            else if (List.SelectedItem is { } sel) List.ScrollIntoView(sel);
            else if (List.Items.Count > 0) List.ScrollIntoView(List.Items[0]);
            UpdateTransferButton();
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            if (_loadCts != cts) return null;
            PathBox.Text = _source.Display(CurrentPath);
            if (!HasListing) SetMessage(ex.Message);
            else if (!quiet) MessageBox.Show(Window.GetWindow(this), $"Couldn't open {_source.Display(path)}.\n\n{ex.Message}", "ShellDeck", MessageBoxButton.OK, MessageBoxImage.Warning);
            return ex;
        }
        finally
        {
            finished = true;
            if (_loadCts == cts && Message.Text == "Loading…") SetMessage(null);
        }
    }

    public Task RefreshAsync(bool quiet = true) => NavigateAsync(CurrentPath, quiet: quiet);

    /// <summary>Clears the listing, for when the connection goes away.</summary>
    public void ShowMessageOnly(string message)
    {
        _loadCts?.Cancel();
        _rows = [];
        List.ItemsSource = null;
        HasListing = false;
        SetMessage(message);
        UpdateTransferButton();
    }

    private void SetMessage(string? text)
    {
        Message.Text = text ?? "";
        Message.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private double ScrollOffset() => FindScrollViewer(List)?.VerticalOffset ?? 0;

    private void RestoreScroll(double offset) =>
        Dispatcher.BeginInvoke(() => FindScrollViewer(List)?.ScrollToVerticalOffset(offset), System.Windows.Threading.DispatcherPriority.Loaded);

    private static ScrollViewer? FindScrollViewer(DependencyObject d)
    {
        if (d is ScrollViewer sv) return sv;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindScrollViewer(VisualTreeHelper.GetChild(d, i)) is { } found) return found;
        return null;
    }

    // ───────────── Sorting ─────────────

    private void HeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Tag: string key }) return;
        if (_sortBy == key) _sortDescending = !_sortDescending;
        else { _sortBy = key; _sortDescending = key is "Size" or "Modified"; }
        var selected = SelectedRows;
        ApplySort();
        foreach (var r in selected) List.SelectedItems.Add(r);
    }

    private void ApplySort()
    {
        IEnumerable<FileRow> items = _rows.Where(r => r.Kind != RowKind.Parent);
        var cmp = StringComparer.OrdinalIgnoreCase;
        IOrderedEnumerable<FileRow> sorted = items.OrderBy(r => r.IsFolderLike ? 0 : 1);
        sorted = (_sortBy, _sortDescending) switch
        {
            ("Size", false) => sorted.ThenBy(r => r.Size ?? -1),
            ("Size", true) => sorted.ThenByDescending(r => r.Size ?? -1),
            ("Modified", false) => sorted.ThenBy(r => r.ModifiedUtc ?? DateTime.MinValue),
            ("Modified", true) => sorted.ThenByDescending(r => r.ModifiedUtc ?? DateTime.MinValue),
            ("Permissions", false) => sorted.ThenBy(r => r.Permissions, cmp),
            ("Permissions", true) => sorted.ThenByDescending(r => r.Permissions, cmp),
            ("Owner", false) => sorted.ThenBy(r => r.Owner, cmp),
            ("Owner", true) => sorted.ThenByDescending(r => r.Owner, cmp),
            (_, true) => sorted.ThenByDescending(r => r.Name, cmp),
            _ => _source.RootPath == "" && CurrentPath == "" ? sorted.ThenBy(r => r.Kind) : sorted.ThenBy(r => r.Name, cmp),
        };
        var list = _rows.Where(r => r.Kind == RowKind.Parent).Concat(sorted).ToList();
        List.ItemsSource = list;

        foreach (var col in Columns.Columns)
            if (col.Header is GridViewColumnHeader { Tag: string key } h)
                h.Content = ((string)h.Content).TrimEnd(' ', '▲', '▼') + (key == _sortBy ? (_sortDescending ? "  ▼" : "  ▲") : "");
    }

    // ───────────── Toolbar ─────────────

    private void UpClick(object sender, RoutedEventArgs e) => GoUp();
    private void HomeClick(object sender, RoutedEventArgs e) => _ = NavigateAsync(_source.HomePath);
    private void RefreshClick(object sender, RoutedEventArgs e) => _ = RefreshAsync(quiet: false);
    private void NewFolderClick(object sender, RoutedEventArgs e) => _ = NewFolderAsync();
    private void TransferClick(object sender, RoutedEventArgs e) => RequestTransfer(SelectedRows);

    private void GoUp()
    {
        if (_source.Parent(CurrentPath) is { } parent)
            _ = NavigateAsync(parent, select: CurrentPath == "" ? null : NameOf(CurrentPath));
    }

    private string NameOf(string path) => _source.IsRemote ? Ssh.RemoteFiles.NameOf(path) : Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path;

    private void PathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (_source.Resolve(PathBox.Text, CurrentPath) is { } path) _ = NavigateAsync(path, quiet: false);
            List.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            PathBox.Text = _source.Display(CurrentPath);
            List.Focus();
            e.Handled = true;
        }
    }

    private void PathGotFocus(object sender, KeyboardFocusChangedEventArgs e) => PathBox.SelectAll();

    private void ListSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateTransferButton();

    public void UpdateTransferButton() =>
        TransferButton.IsEnabled = SelectedRows.Count > 0 && CanTransfer();

    private void RequestTransfer(IReadOnlyList<FileRow> rows)
    {
        if (rows.Count > 0 && CanTransfer()) TransferRequested?.Invoke(this, rows, null);
    }

    // ───────────── Opening, keys ─────────────

    private void ListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (ItemUnder(e.OriginalSource) is { DataContext: FileRow row }) Activate(row);
    }

    private void Activate(FileRow row)
    {
        if (row.Kind == RowKind.Parent) GoUp();
        else if (row.IsFolderLike) _ = NavigateAsync(row.FullPath);
        else if (row.IsLink && _source.IsRemote) _ = OpenLinkAsync(row);
        else OpenFileRequested?.Invoke(this, row);
    }

    /// <summary>A link on the server may point at a folder or a file: try the folder first.</summary>
    private async Task OpenLinkAsync(FileRow row)
    {
        if (await NavigateAsync(row.FullPath, quiet: true) is not null)
            OpenFileRequested?.Invoke(this, row);
    }

    private void ListKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        switch (e.Key)
        {
            case Key.Enter when mods == ModifierKeys.None:
                if (List.SelectedItem is FileRow row) Activate(row);
                break;
            case Key.Back:
                GoUp();
                break;
            case Key.F5:
                _ = RefreshAsync(quiet: false);
                break;
            case Key.F2 when SelectedRows is [var one]:
                _ = RenameAsync(one);
                break;
            case Key.Delete when SelectedRows.Count > 0:
                _ = DeleteAsync(SelectedRows);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // ───────────── File operations ─────────────

    private Window? Owner => Window.GetWindow(this);

    private async Task NewFolderAsync()
    {
        if (CurrentPath == "" && !_source.IsRemote) return;
        var dlg = new PromptDialog("New folder", $"In {_source.Display(CurrentPath)}", "Folder name", echo: true) { Owner = Owner };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.Value)) return;
        var name = dlg.Value.Trim();
        if (!ValidName(name)) return;
        try
        {
            await _source.CreateFolderAsync(_source.Combine(CurrentPath, name));
            await NavigateAsync(CurrentPath, select: name);
        }
        catch (Exception ex) { Fail("Couldn't create the folder.", ex); }
    }

    private async Task RenameAsync(FileRow row)
    {
        var dlg = new PromptDialog("Rename", "", "New name", echo: true, initial: row.Name) { Owner = Owner };
        if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(dlg.Value) || dlg.Value.Trim() == row.Name) return;
        var name = dlg.Value.Trim();
        if (!ValidName(name)) return;
        try
        {
            await _source.RenameAsync(row, name);
            await NavigateAsync(CurrentPath, select: name);
        }
        catch (Exception ex) { Fail($"Couldn't rename {row.Name}.", ex); }
    }

    private bool ValidName(string name)
    {
        var bad = _source.IsRemote ? name.Contains('/') || name is "." or ".." : name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0;
        if (bad) MessageBox.Show(Owner, $"\"{name}\" can't be used as a name.", "ShellDeck", MessageBoxButton.OK, MessageBoxImage.Warning);
        return !bad;
    }

    private async Task DeleteAsync(IReadOnlyList<FileRow> rows)
    {
        var what = rows is [var one] ? $"\"{one.Name}\"" : $"these {rows.Count} items";
        var folders = rows.Any(r => r.Kind == RowKind.Folder);
        string text = _source.IsRemote
            ? $"Delete {what} from the server{(folders ? ", including everything inside" : "")}?\n\nThis can't be undone."
            : $"Move {what} to the Recycle Bin?";
        if (MessageBox.Show(Owner, text, "Delete", MessageBoxButton.OKCancel, _source.IsRemote ? MessageBoxImage.Warning : MessageBoxImage.Question,
                MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
        try
        {
            Cursor = Cursors.Wait;
            await _source.DeleteAsync(rows);
        }
        catch (Exception ex) { Fail("Couldn't delete everything.", ex); }
        finally { Cursor = null; }
        await RefreshAsync();
    }

    private void Fail(string what, Exception ex) =>
        MessageBox.Show(Owner, $"{what}\n\n{ex.Message}", "ShellDeck", MessageBoxButton.OK, MessageBoxImage.Warning);

    // ───────────── Right-click menu ─────────────

    private void ListContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = List.ContextMenu!;
        menu.Items.Clear();
        var onItem = ItemUnder(e.OriginalSource) is not null;
        if (!onItem) List.SelectedItems.Clear();
        var rows = SelectedRows;

        MenuItem Item(string header, Action action, string? gesture = null, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "", IsEnabled = enabled };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
            return mi;
        }

        if (rows.Count > 0)
        {
            if (rows is [var only])
                Item(only.Kind == RowKind.Folder ? "Open" : _source.IsRemote ? "Open (edit and save back)" : "Open", () => Activate(only), "Enter").FontWeight = FontWeights.SemiBold;
            Item(_source.IsRemote ? "Download" : "Upload", () => RequestTransfer(rows), enabled: CanTransfer());
            menu.Items.Add(new Separator());
            Item("Rename…", () => _ = RenameAsync(rows[0]), "F2", enabled: rows.Count == 1);
            Item(_source.IsRemote ? "Delete…" : "Delete (Recycle Bin)…", () => _ = DeleteAsync(rows), "Del");
            AddMenuItems?.Invoke(menu, rows);
            Item("Copy path", () => Clipboard.SetText(string.Join(Environment.NewLine, rows.Select(r => r.FullPath))));
            if (!_source.IsRemote)
                Item("Show in Explorer", () => Process.Start("explorer.exe", $"/select,\"{rows[0].FullPath}\""));
            menu.Items.Add(new Separator());
        }
        else if (List.SelectedItem is FileRow { IsFolderLike: true } place && onItem)
        {
            Item("Open", () => Activate(place), "Enter").FontWeight = FontWeights.SemiBold;
            menu.Items.Add(new Separator());
        }

        Item("New folder…", () => _ = NewFolderAsync(), enabled: CurrentPath != "" || _source.IsRemote);
        Item("Refresh", () => _ = RefreshAsync(quiet: false), "F5");
        if (!_source.IsRemote && CurrentPath != "")
            Item("Open this folder in Explorer", () => Process.Start("explorer.exe", $"\"{CurrentPath}\""));
        if (_source.IsRemote)
            Item("Copy this folder's path", () => Clipboard.SetText(CurrentPath));
    }

    // ───────────── Drag and drop ─────────────

    private static ListViewItem? ItemUnder(object source)
    {
        var d = source as DependencyObject;
        while (d is not null and not ListViewItem)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as ListViewItem;
    }

    private void ListMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(List);
        var item = ItemUnder(e.OriginalSource);
        _pressedRow = item?.DataContext as FileRow;
        _deferredSelect = null;

        // Pressing on an item that's part of a multi-selection would select just that one,
        // which makes dragging several files impossible. Wait for the button to come up instead.
        if (item is { IsSelected: true } && List.SelectedItems.Count > 1 && e.ClickCount == 1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            _deferredSelect = item;
            item.Focus();
            e.Handled = true;
            List.PreviewMouseLeftButtonUp += ListMouseUpOnce;
        }
    }

    private void ListMouseUpOnce(object sender, MouseButtonEventArgs e)
    {
        List.PreviewMouseLeftButtonUp -= ListMouseUpOnce;
        if (_deferredSelect is { } item)
        {
            List.SelectedItems.Clear();
            item.IsSelected = true;
        }
        _deferredSelect = null;
    }

    private void ListMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _pressedRow is null) return;
        var delta = e.GetPosition(List) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _pressedRow = null;
        _deferredSelect = null;
        List.PreviewMouseLeftButtonUp -= ListMouseUpOnce;

        var rows = SelectedRows;
        if (rows.Count == 0) return;
        var data = new DataObject();
        data.SetData(typeof(FileDragData), new FileDragData(this, rows));
        if (!_source.IsRemote)
            data.SetData(DataFormats.FileDrop, rows.Select(r => r.FullPath).ToArray()); // also drops into Explorer
        DragDrop.DoDragDrop(List, data, DragDropEffects.Copy);
    }

    /// <summary>A folder row under the mouse, or this pane's folder.</summary>
    private string? DropTarget(DragEventArgs e)
    {
        if (ItemUnder(e.OriginalSource) is { DataContext: FileRow { Kind: RowKind.Folder or RowKind.Drive or RowKind.Place } row }) return row.FullPath;
        return CurrentPath == "" && !_source.IsRemote ? null : CurrentPath;
    }

    private void ListDragOver(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        var target = DropTarget(e);
        if (target is not null && CanTransfer())
        {
            if (e.Data.GetData(typeof(FileDragData)) is FileDragData d)
            {
                if (d.Source != this) e.Effects = DragDropEffects.Copy;
            }
            else if (_source.IsRemote && e.Data.GetDataPresent(DataFormats.FileDrop))
                e.Effects = DragDropEffects.Copy;
        }
        e.Handled = true;
    }

    private void ListDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (DropTarget(e) is not { } target || !CanTransfer()) return;
        if (e.Data.GetData(typeof(FileDragData)) is FileDragData d)
        {
            if (d.Source != this) d.Source.TransferRequested?.Invoke(d.Source, d.Rows, target);
        }
        else if (_source.IsRemote && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            ExplorerDrop?.Invoke(paths, target);
    }

    public void FocusList()
    {
        if (List.SelectedItem is { } sel && List.ItemContainerGenerator.ContainerFromItem(sel) is ListViewItem li) li.Focus();
        else List.Focus();
    }
}
