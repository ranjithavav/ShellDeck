using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ShellDeck.App;

/// <summary>Asks for the master password (unlock) or for a new one (with confirmation).</summary>
public sealed class MasterPasswordDialog : Window
{
    public const int MinimumLength = 8;

    private readonly PasswordBox _first = new() { Padding = new Thickness(4, 3, 4, 3) };
    private readonly PasswordBox _confirm = new() { Padding = new Thickness(4, 3, 4, 3) };
    private readonly TextBlock _error = new() { Foreground = Theme.Brush("Error"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    private readonly bool _isNew;
    private readonly Func<string, string?>? _validate;

    public string? Password { get; private set; }

    /// <summary>Asks for an existing password. <paramref name="validate"/> returns an error message, or null to accept.</summary>
    public static MasterPasswordDialog ForUnlock(string title, string message, Func<string, string?> validate) =>
        new(title, message, isNew: false, validate, cancelText: "Cancel");

    /// <summary>Asks for a new password twice.</summary>
    public static MasterPasswordDialog ForNew(string title, string message, string cancelText = "Cancel") =>
        new(title, message, isNew: true, null, cancelText);

    private MasterPasswordDialog(string title, string message, bool isNew, Func<string, string?>? validate, string cancelText)
    {
        _isNew = isNew;
        _validate = validate;
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "Sd.Dialog");

        var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        panel.Children.Add(Label(isNew ? $"New master password (at least {MinimumLength} characters)" : "Master password"));
        panel.Children.Add(_first);
        if (isNew)
        {
            panel.Children.Add(Label("Type it again"));
            panel.Children.Add(_confirm);
            panel.Children.Add(new TextBlock
            {
                Text = "There's no way to recover a forgotten master password. Your saved sessions would be lost.",
                Foreground = Theme.Brush("Text2"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0),
            });
        }
        panel.Children.Add(_error);

        var ok = new Button { Content = isNew ? "Set password" : "Unlock", IsDefault = true, Padding = new Thickness(14, 4, 14, 4) };
        ok.Click += (_, _) => Accept();
        var cancel = new Button { Content = cancelText, IsCancel = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0) };
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0), Children = { cancel, ok },
        });
        Content = panel;
        Loaded += (_, _) => _first.Focus();
        _first.PasswordChanged += (_, _) => _error.Visibility = Visibility.Collapsed;
    }

    private static TextBlock Label(string text) =>
        new() { Text = text, Foreground = Theme.Brush("Text2"), Margin = new Thickness(0, 6, 0, 3) };

    private void Accept()
    {
        var pw = _first.Password;
        string? error;
        if (_isNew)
        {
            error = pw.Length < MinimumLength ? $"Use at least {MinimumLength} characters."
                : pw != _confirm.Password ? "The two passwords don't match."
                : null;
        }
        else
        {
            Cursor = System.Windows.Input.Cursors.Wait;
            error = pw.Length == 0 ? "Enter the master password." : _validate?.Invoke(pw);
            Cursor = null;
        }

        if (error is not null)
        {
            _error.Text = error;
            _error.Visibility = Visibility.Visible;
            _first.SelectAll();
            _first.Focus();
            return;
        }
        Password = pw;
        DialogResult = true;
    }
}
