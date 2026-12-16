using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace ShellDeck.App;

/// <summary>
/// Catches errors nothing else handled: writes the details to a log in the data folder and tells the user,
/// instead of the app vanishing. The log holds the error and where it happened, never passwords or keys.
/// </summary>
public static class CrashReporter
{
    public static string LogDir => Path.Combine(AppPaths.DataDir, "logs");

    private static int _showing;

    public static void Install(Application app)
    {
        app.DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = true;
            Report(e.Exception, canContinue: true);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) Write(ex); // the process ends after this; just keep the log
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write(e.Exception); // a background task failed with nobody waiting: log it, don't interrupt
            e.SetObserved();
        };
    }

    private static void Report(Exception ex, bool canContinue)
    {
        var log = Write(ex);
        // One message at a time: an error inside a repeating timer would otherwise stack them up.
        if (Interlocked.Exchange(ref _showing, 1) == 1) return;
        try
        {
            var where = log is null ? "" : $"\n\nDetails were saved to:\n{log}";
            var answer = MessageBox.Show(
                $"Something went wrong in ShellDeck:\n\n{ex.GetBaseException().Message}{where}\n\n" +
                "Keep ShellDeck running? Choose No to close it.",
                "ShellDeck", MessageBoxButton.YesNo, MessageBoxImage.Error, MessageBoxResult.Yes);
            if (answer == MessageBoxResult.No || !canContinue) Environment.Exit(1);
        }
        finally { Interlocked.Exchange(ref _showing, 0); }
    }

    /// <summary>Appends to today's log. Returns its path, or null if it couldn't be written.</summary>
    internal static string? Write(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            var path = Path.Combine(LogDir, $"crash-{DateTime.Now:yyyy-MM-dd}.txt");
            var text = new StringBuilder()
                .AppendLine($"── {DateTime.Now:yyyy-MM-dd HH:mm:ss} ─ ShellDeck {AboutWindow.Version} on {Environment.OSVersion} ({System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription})")
                .AppendLine(ex.ToString())
                .AppendLine();
            File.AppendAllText(path, text.ToString());
            DeleteOldLogs();
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void DeleteOldLogs()
    {
        foreach (var f in new DirectoryInfo(LogDir).GetFiles("crash-*.txt"))
            if (f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-30))
                try { f.Delete(); } catch (IOException) { }
    }
}
