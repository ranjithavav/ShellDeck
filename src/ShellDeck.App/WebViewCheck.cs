using System.Diagnostics;
using System.Windows;
using Microsoft.Web.WebView2.Core;

namespace ShellDeck.App;

/// <summary>The terminal needs the WebView2 runtime. It's part of Windows 11 and most Windows 10 PCs, but not all.</summary>
public static class WebViewCheck
{
    private const string DownloadPage = "https://developer.microsoft.com/microsoft-edge/webview2/";

    /// <summary>The installed runtime's version, or null if there is none.</summary>
    public static string? RuntimeVersion()
    {
        try { return CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException) { return null; }
    }

    public static void WarnIfMissing()
    {
        if (RuntimeVersion() is not null) return;
        var answer = MessageBox.Show(
            "Terminals need the Microsoft Edge WebView2 Runtime, which isn't installed on this PC. " +
            "File transfers still work without it.\n\nOpen Microsoft's download page? (Choose the \"Evergreen Bootstrapper\".)",
            "ShellDeck", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo(DownloadPage) { UseShellExecute = true });
    }
}
