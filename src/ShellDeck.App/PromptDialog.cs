using System.Windows;
using System.Windows.Controls;

namespace ShellDeck.App;

/// <summary>Small modal that asks for one value, such as a password or a one-time code.</summary>
public sealed class PromptDialog : Window
{
    private readonly PasswordBox _secret = new() { Padding = new Thickness(4, 3, 4, 3) };
    private readonly TextBox _plain = new() { Padding = new Thickness(4, 3, 4, 3) };
    private readonly bool _echo;

    public string? Value { get; private set; }

    public PromptDialog(string title, string message, string request, bool echo, string? initial = null)
    {
        _echo = echo;
        if (initial is not null) { _plain.Text = initial; _plain.SelectAll(); }
        Title = title;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontSize = 13;

        var ok = new Button { Content = "OK", IsDefault = true, Padding = new Thickness(14, 4, 14, 4) };
        ok.Click += (_, _) => { Value = _echo ? _plain.Text : _secret.Password; DialogResult = true; };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0) };

        var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
        if (!string.IsNullOrWhiteSpace(message))
            panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        panel.Children.Add(new TextBlock { Text = request, Foreground = Theme.Brush("Text2"), Margin = new Thickness(0, 0, 0, 3) });
        panel.Children.Add(echo ? _plain : _secret);
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
            Children = { cancel, ok },
        });
        Content = panel;
        Loaded += (_, _) => { if (echo) _plain.Focus(); else _secret.Focus(); };
    }
}
