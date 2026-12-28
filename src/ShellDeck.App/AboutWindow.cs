using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShellDeck.App;

/// <summary>Version, where data is kept, and the licenses of the software ShellDeck is built on.</summary>
public sealed class AboutWindow : Window
{
    /// <summary>The version from the project file, such as "1.0.0".</summary>
    public static string Version { get; } = ReadVersion();

    /// <summary>From the project file's Company and Copyright, which also show in the .exe's Properties → Details.</summary>
    public static string Developer { get; } =
        typeof(AboutWindow).Assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company ?? "";
    public static string Copyright { get; } =
        typeof(AboutWindow).Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "";

    private static string ReadVersion()
    {
        var v = typeof(AboutWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        var plus = v.IndexOf('+'); // drop the build's source hash
        return plus > 0 ? v[..plus] : v;
    }

    public AboutWindow()
    {
        Title = "About ShellDeck";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "Sd.Dialog");

        var webView = WebViewCheck.RuntimeVersion() ?? "not installed";
        var mode = AppPaths.IsPackaged ? "Microsoft Store" : AppPaths.IsPortable ? "portable mode" : "installed";
        var details =
            $"ShellDeck {Version}, developed by {Developer}\n" +
            $"Data folder ({mode}): {AppPaths.DataDirOnDisk}\n" +
            $"WebView2 runtime: {webView}\n" +
            $"{RuntimeInformation.FrameworkDescription}, {RuntimeInformation.OSDescription}";

        var header = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        header.Children.Add(new Image { Source = LoadIcon(64), Width = 56, Height = 56, Margin = new Thickness(0, 0, 14, 0) });
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock { Text = "ShellDeck", FontSize = 22, FontWeight = FontWeights.SemiBold });
        names.Children.Add(Muted($"Version {Version} · SSH, SFTP and SCP client"));
        names.Children.Add(new TextBlock { Text = $"Developed by {Developer}", Margin = new Thickness(0, 4, 0, 0) });
        names.Children.Add(Muted(Copyright));
        header.Children.Add(names);

        var info = new TextBox
        {
            Text = details,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Padding = new Thickness(6, 4, 6, 4),
            Margin = new Thickness(0, 10, 0, 0),
        };

        var notices = Button("Third-party notices", () => new NoticesWindow { Owner = this }.ShowDialog());
        var folder = Button("Open data folder", () => Process.Start("explorer.exe", AppPaths.DataDirOnDisk));
        var copy = Button("Copy details", () => Clipboard.SetText(details));
        var close = Button("Close", Close);
        close.IsCancel = close.IsDefault = true;
        folder.Margin = copy.Margin = notices.Margin = new Thickness(0, 0, 8, 0);

        var buttons = new DockPanel { Margin = new Thickness(0, 16, 0, 0), LastChildFill = false };
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(notices);
        buttons.Children.Add(folder);
        buttons.Children.Add(copy);
        buttons.Children.Add(close);

        var panel = new StackPanel { Margin = new Thickness(20, 18, 20, 16) };
        panel.Children.Add(header);
        panel.Children.Add(new TextBlock
        {
            Text = "Built on SSH.NET, BouncyCastle, xterm.js, Microsoft WebView2 and .NET. " +
                   "Saved sessions and credentials stay on this PC, encrypted; ShellDeck sends nothing anywhere except to the servers you connect to.",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(info);
        panel.Children.Add(buttons);
        Content = panel;
    }

    private static TextBlock Muted(string text) => new() { Text = text, Foreground = Theme.Brush("Text2") };

    private static Button Button(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4) };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>The app icon at the closest size to <paramref name="size"/> pixels.</summary>
    internal static ImageSource? LoadIcon(int size)
    {
        try
        {
            var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/ShellDeck.ico"))?.Stream;
            if (stream is null) return null;
            var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            return decoder.Frames.OrderBy(f => Math.Abs(f.PixelWidth - size)).First();
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException)
        {
            return null;
        }
    }
}

/// <summary>Shows THIRD-PARTY-NOTICES.txt, which is built into the .exe.</summary>
public sealed class NoticesWindow : Window
{
    public NoticesWindow()
    {
        Title = "Third-party notices";
        Width = 720;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        SetResourceReference(BackgroundProperty, "Sd.Dialog");

        string text;
        using (var s = typeof(NoticesWindow).Assembly.GetManifestResourceStream("THIRD-PARTY-NOTICES.txt"))
            text = s is null ? "The notices are missing from this build." : new StreamReader(s).ReadToEnd();

        Content = new TextBox
        {
            Text = text,
            IsReadOnly = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 8, 10, 8),
        };
        System.Windows.Automation.AutomationProperties.SetName((TextBox)Content, "Third-party notices");
    }
}
