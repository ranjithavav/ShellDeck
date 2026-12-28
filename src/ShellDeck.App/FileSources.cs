using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using ShellDeck.Ssh;

namespace ShellDeck.App;

public enum RowKind { Parent, Drive, Place, Folder, File }

/// <summary>One line in a file pane.</summary>
public sealed class FileRow
{
    private static Brush FolderBrush => Theme.Brush("Folder");
    private static Brush FileBrush => Theme.Brush("Text2");
    private static Brush LinkBrush => Theme.Brush("Link");

    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public required RowKind Kind { get; init; }
    public long? Size { get; init; }
    public DateTime? ModifiedUtc { get; init; }
    public string? Permissions { get; init; }
    public string? Owner { get; init; }
    public bool IsLink { get; init; }
    public bool IsHidden { get; init; }
    public string? Detail { get; init; }

    /// <summary>The server's entry, for remote rows.</summary>
    public RemoteEntry? Entry { get; init; }

    public bool IsFolderLike => Kind is RowKind.Parent or RowKind.Drive or RowKind.Place or RowKind.Folder;
    public bool IsSelectable => Kind is RowKind.Folder or RowKind.File;

    public string Glyph => Kind switch
    {
        RowKind.Parent => "",
        RowKind.Drive => "",
        RowKind.Place => "",
        RowKind.Folder => "\uE8B7",
        _ => IsLink ? "" : "",
    };

    public Brush GlyphBrush => IsLink ? LinkBrush : IsFolderLike ? FolderBrush : FileBrush;
    public double RowOpacity => IsHidden ? 0.6 : 1;
    public string SizeText => Kind == RowKind.File && Size is { } s ? Format.Size(s) : Detail ?? "";
    public string ModifiedText => ModifiedUtc is { } m ? m.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) : "";

    private static Brush Freeze(Brush b) { b.Freeze(); return b; }
}

/// <summary>What a pane shows: this PC or the server.</summary>
public interface IFileSource
{
    bool IsRemote { get; }
    string HomePath { get; }

    /// <summary>The folder to show for "This PC" on the local side; "/" on the server.</summary>
    string RootPath { get; }

    Task<List<FileRow>> ListAsync(string path, CancellationToken ct);
    string? Parent(string path);
    string Combine(string folder, string name);

    /// <summary>Turns typed text into a full path, or null if it can't be one.</summary>
    string? Resolve(string typed, string current);

    Task CreateFolderAsync(string path);
    Task RenameAsync(FileRow row, string newName);
    Task DeleteAsync(IReadOnlyList<FileRow> rows);

    /// <summary>The name shown for a path in the path box.</summary>
    string Display(string path);
}

public sealed class LocalFileSource : IFileSource
{
    public bool IsRemote => false;
    public string HomePath => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public string RootPath => "";

    public Task<List<FileRow>> ListAsync(string path, CancellationToken ct) => Task.Run(() =>
    {
        var rows = new List<FileRow>();
        if (path == "")
        {
            foreach (var (name, folder) in Places())
                rows.Add(new FileRow { Name = name, FullPath = folder, Kind = RowKind.Place });
            foreach (var d in DriveInfo.GetDrives())
            {
                string label;
                try { label = d.IsReady && d.VolumeLabel.Length > 0 ? $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})" : d.Name.TrimEnd('\\'); }
                catch (IOException) { label = d.Name.TrimEnd('\\'); }
                string? free = null;
                try { if (d.IsReady) free = $"{Format.Size(d.AvailableFreeSpace)} free"; } catch (IOException) { }
                rows.Add(new FileRow { Name = label, FullPath = d.Name, Kind = RowKind.Drive, Detail = free });
            }
            return rows;
        }

        var dir = new DirectoryInfo(path);
        if (!dir.Exists) throw new DirectoryNotFoundException($"{path} doesn't exist.");
        rows.Add(new FileRow { Name = "..", FullPath = Parent(path) ?? "", Kind = RowKind.Parent });
        foreach (var info in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }))
        {
            ct.ThrowIfCancellationRequested();
            var hidden = info.Attributes.HasFlag(FileAttributes.Hidden);
            if (hidden && info.Attributes.HasFlag(FileAttributes.System)) continue; // desktop.ini, $Recycle.Bin…
            rows.Add(new FileRow
            {
                Name = info.Name,
                FullPath = info.FullName,
                Kind = info is DirectoryInfo ? RowKind.Folder : RowKind.File,
                Size = info is FileInfo f ? f.Length : null,
                ModifiedUtc = info.LastWriteTimeUtc,
                IsLink = info.LinkTarget is not null,
                IsHidden = hidden,
            });
        }
        return rows;
    }, ct);

    private static IEnumerable<(string, string)> Places()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return ("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        yield return ("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        var downloads = Path.Combine(profile, "Downloads");
        if (Directory.Exists(downloads)) yield return ("Downloads", downloads);
        yield return (Path.GetFileName(profile), profile);
    }

    public string? Parent(string path)
    {
        if (path == "") return null;
        var parent = Path.GetDirectoryName(path.TrimEnd('\\'));
        return string.IsNullOrEmpty(parent) ? "" : parent; // a drive's parent is "This PC"
    }

    public string Combine(string folder, string name) => Path.Combine(folder, name);

    public string? Resolve(string typed, string current)
    {
        typed = Environment.ExpandEnvironmentVariables(typed.Trim().Trim('"'));
        if (typed is "" or "This PC") return "";
        try
        {
            var full = Path.IsPathRooted(typed) ? Path.GetFullPath(typed) : current == "" ? null : Path.GetFullPath(Path.Combine(current, typed));
            if (full is { Length: 2 } && full[1] == ':') full += "\\";
            return full;
        }
        catch (Exception) { return null; }
    }

    public Task CreateFolderAsync(string path) => Task.Run(() =>
    {
        if (Directory.Exists(path) || File.Exists(path)) throw new IOException($"{Path.GetFileName(path)} already exists.");
        Directory.CreateDirectory(path);
    });

    public Task RenameAsync(FileRow row, string newName) => Task.Run(() =>
    {
        var target = Path.Combine(Path.GetDirectoryName(row.FullPath)!, newName);
        if (Directory.Exists(target) || File.Exists(target)) throw new IOException($"{newName} already exists.");
        if (row.Kind == RowKind.Folder) Directory.Move(row.FullPath, target);
        else File.Move(row.FullPath, target);
    });

    public Task DeleteAsync(IReadOnlyList<FileRow> rows) => Task.Run(() => RecycleBin.Send(rows.Select(r => r.FullPath)));

    public string Display(string path) => path == "" ? "This PC" : path;
}

public sealed class RemoteFileSource(Func<IRemoteFileSystem?> fileSystem) : IFileSource
{
    private IRemoteFileSystem Fs => fileSystem() is { IsConnected: true } fs ? fs : throw new IOException("Not connected.");

    public bool IsRemote => true;
    public string HomePath => fileSystem()?.HomeDirectory ?? "/";
    public string RootPath => "/";

    public async Task<List<FileRow>> ListAsync(string path, CancellationToken ct)
    {
        var entries = await Fs.ListAsync(path, ct);
        var rows = new List<FileRow>(entries.Count + 1);
        if (path != "/") rows.Add(new FileRow { Name = "..", FullPath = RemoteFiles.Parent(path) ?? "/", Kind = RowKind.Parent });
        foreach (var e in entries) rows.Add(ToRow(e));
        return rows;
    }

    public static FileRow ToRow(RemoteEntry e) => new()
    {
        Name = e.Name,
        FullPath = e.FullPath,
        Kind = e.IsDirectory ? RowKind.Folder : RowKind.File,
        Size = e.IsDirectory ? null : e.Length,
        ModifiedUtc = e.LastWriteTimeUtc,
        Permissions = (e.IsDirectory ? "d" : e.IsSymbolicLink ? "l" : "-") + e.PermissionText,
        Owner = e.Owner is null ? null : e.Group is null || e.Group == e.Owner ? e.Owner : $"{e.Owner}:{e.Group}",
        IsLink = e.IsSymbolicLink,
        IsHidden = e.Name.StartsWith('.'),
        Entry = e,
    };

    public string? Parent(string path) => RemoteFiles.Parent(path);
    public string Combine(string folder, string name) => RemoteFiles.Combine(folder, name);

    public string? Resolve(string typed, string current)
    {
        typed = typed.Trim();
        if (typed == "") return null;
        if (typed == "~" || typed.StartsWith("~/")) typed = HomePath + typed[1..];
        return RemoteFiles.Normalize(typed, current);
    }

    public Task CreateFolderAsync(string path) => Fs.CreateDirectoryAsync(path);

    public Task RenameAsync(FileRow row, string newName) =>
        Fs.RenameAsync(row.FullPath, RemoteFiles.Combine(RemoteFiles.Parent(row.FullPath) ?? "/", newName));

    public async Task DeleteAsync(IReadOnlyList<FileRow> rows)
    {
        foreach (var r in rows)
            if (r.Entry is { } e) await Fs.DeleteAsync(e);
    }

    public Task SetPermissionsAsync(string path, int mode) => Fs.SetPermissionsAsync(path, mode);

    public string Display(string path) => path;
}

public static class Format
{
    public static string Size(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        string[] units = ["KB", "MB", "GB", "TB"];
        double v = bytes;
        var i = -1;
        do { v /= 1024; i++; } while (v >= 1024 && i < units.Length - 1);
        return v < 10 ? $"{v:0.0} {units[i]}" : $"{v:0} {units[i]}";
    }

    public static string Speed(double bytesPerSecond) => bytesPerSecond <= 0 ? "" : Size((long)bytesPerSecond) + "/s";
}

/// <summary>Deletes local files to the Recycle Bin, so a slip can be undone.</summary>
internal static class RecycleBin
{
    public static void Send(IEnumerable<string> paths)
    {
        var from = string.Join('\0', paths) + "\0\0";
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = from,
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
        };
        var result = SHFileOperation(ref op);
        if (result != 0) throw new IOException($"Couldn't move to the Recycle Bin (error {result}).");
        if (op.fAnyOperationsAborted) throw new IOException("Moving to the Recycle Bin was cancelled.");
    }

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
}
