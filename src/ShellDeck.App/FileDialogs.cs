using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShellDeck.Ssh;

namespace ShellDeck.App;

/// <summary>"big.bin already exists": overwrite, skip or cancel, optionally for the rest of the transfer.</summary>
public sealed class ConflictDialog : Window
{
    public ConflictDecision Decision { get; private set; } = new(ConflictAction.Cancel);

    public ConflictDialog(TransferConflict c)
    {
        var item = c.Item;
        var upload = item.Direction == TransferDirection.Upload;
        Title = "File already exists";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontSize = 13;

        var where = upload ? $"on the server in {RemoteFiles.Parent(item.Target)}" : $"in {System.IO.Path.GetDirectoryName(item.Target)}";
        var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
        panel.Children.Add(new TextBlock
        {
            Text = $"\"{RemoteFiles.NameOf(item.Target.Replace('\\', '/'))}\" already exists {where}.",
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10),
        });

        var grid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        void Row(int r, string label, long size, DateTime? time, bool newer)
        {
            grid.RowDefinitions.Add(new RowDefinition());
            var l = new TextBlock { Text = label, Foreground = Theme.Brush("Text2"), Margin = new Thickness(0, 2, 14, 2) };
            var when = time is { } t ? t.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : "unknown time";
            var v = new TextBlock { Text = $"{Format.Size(size)}, modified {when}{(newer ? "  (newer)" : "")}", Margin = new Thickness(0, 2, 0, 2) };
            Grid.SetRow(l, r); Grid.SetRow(v, r); Grid.SetColumn(v, 1);
            grid.Children.Add(l); grid.Children.Add(v);
        }
        // Servers keep whole seconds and Windows keeps fractions, so only a real difference counts.
        bool Newer(DateTime? a, DateTime? b) => a is { } x && b is { } y && (x - y).TotalSeconds > 2;
        var existingNewer = Newer(c.ExistingModifiedUtc, c.NewModifiedUtc);
        Row(0, "Already there:", c.ExistingSize, c.ExistingModifiedUtc, existingNewer);
        Row(1, upload ? "From this PC:" : "From the server:", c.NewSize, c.NewModifiedUtc, Newer(c.NewModifiedUtc, c.ExistingModifiedUtc));
        panel.Children.Add(grid);

        var all = new CheckBox { Content = "Do the same for other files in this transfer", Margin = new Thickness(0, 0, 0, 14) };
        panel.Children.Add(all);

        Button B(string text, ConflictAction action, bool isDefault = false, bool isCancel = false)
        {
            var b = new Button { Content = text, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0), IsDefault = isDefault, IsCancel = isCancel };
            b.Click += (_, _) => { Decision = new ConflictDecision(action, all.IsChecked == true && action != ConflictAction.Cancel); DialogResult = true; };
            return b;
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(B("Replace", ConflictAction.Overwrite, isDefault: !existingNewer));
        buttons.Children.Add(B("Skip", ConflictAction.Skip, isDefault: existingNewer));
        buttons.Children.Add(B("Cancel transfer", ConflictAction.Cancel, isCancel: true));
        panel.Children.Add(buttons);
        Content = panel;
    }
}

/// <summary>chmod with checkboxes, plus the octal number for those who think in 755.</summary>
public sealed class PermissionsDialog : Window
{
    private readonly CheckBox[] _boxes = new CheckBox[9];
    private readonly TextBox _octal = new() { Width = 60, Padding = new Thickness(4, 2, 4, 2), FontFamily = new FontFamily("Consolas") };
    private int _special;
    private bool _syncing;

    public int Mode { get; private set; }

    public PermissionsDialog(string what, int mode)
    {
        Title = "Permissions";
        Width = 360;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontSize = 13;
        _special = mode & 0xE00;

        var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
        panel.Children.Add(new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) });

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        for (var i = 0; i < 3; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
        for (var i = 0; i < 4; i++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });
        string[] cols = ["Read", "Write", "Execute"], rows = ["Owner", "Group", "Others"];
        for (var c = 0; c < 3; c++) Place(new TextBlock { Text = cols[c], Foreground = Theme.Brush("Text2") }, 0, c + 1);
        for (var r = 0; r < 3; r++)
        {
            Place(new TextBlock { Text = rows[r], Foreground = Theme.Brush("Text2"), VerticalAlignment = VerticalAlignment.Center }, r + 1, 0);
            for (var c = 0; c < 3; c++)
            {
                var bit = 8 - (r * 3 + c);
                var box = _boxes[r * 3 + c] = new CheckBox { IsChecked = (mode & (1 << bit)) != 0, VerticalAlignment = VerticalAlignment.Center };
                box.Checked += (_, _) => FromBoxes();
                box.Unchecked += (_, _) => FromBoxes();
                Place(box, r + 1, c + 1);
            }
        }
        void Place(UIElement e, int r, int c) { Grid.SetRow(e, r); Grid.SetColumn(e, c); grid.Children.Add(e); }
        panel.Children.Add(grid);

        var octalRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        octalRow.Children.Add(new TextBlock { Text = "Octal", Foreground = Theme.Brush("Text2"), VerticalAlignment = VerticalAlignment.Center, Width = 70 });
        octalRow.Children.Add(_octal);
        panel.Children.Add(octalRow);
        _octal.TextChanged += (_, _) => FromOctal();

        var ok = new Button { Content = "Apply", IsDefault = true, Padding = new Thickness(14, 4, 14, 4) };
        ok.Click += (_, _) => { Mode = Current(); DialogResult = true; };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        Content = panel;
        FromBoxes();
    }

    private int Current()
    {
        var m = _special;
        for (var i = 0; i < 9; i++) if (_boxes[i].IsChecked == true) m |= 1 << (8 - i);
        return m;
    }

    private void FromBoxes()
    {
        if (_syncing) return;
        _syncing = true;
        _octal.Text = Convert.ToString(Current(), 8).PadLeft(3, '0');
        _syncing = false;
    }

    private void FromOctal()
    {
        if (_syncing) return;
        var t = _octal.Text.Trim();
        if (t.Length is < 3 or > 4 || t.Any(ch => ch is < '0' or > '7')) return;
        var m = Convert.ToInt32(t, 8);
        _syncing = true;
        _special = m & 0xE00;
        for (var i = 0; i < 9; i++) _boxes[i].IsChecked = (m & (1 << (8 - i))) != 0;
        _syncing = false;
    }
}
