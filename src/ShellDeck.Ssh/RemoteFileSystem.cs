namespace ShellDeck.Ssh;

public enum FileProtocol
{
    /// <summary>SFTP, falling back to SCP when the server has no SFTP subsystem.</summary>
    Auto,
    Sftp,
    Scp,
}

/// <summary>A file or folder on the server.</summary>
public sealed record RemoteEntry(
    string Name,
    string FullPath,
    bool IsDirectory,
    bool IsSymbolicLink,
    long Length,
    DateTime? LastWriteTimeUtc,
    int Permissions,
    string? Owner = null,
    string? Group = null)
{
    /// <summary>Permissions as "rwxr-xr-x".</summary>
    public string PermissionText => FormatPermissions(Permissions);

    public static string FormatPermissions(int mode)
    {
        Span<char> c = stackalloc char[9];
        const string letters = "rwx";
        for (var i = 0; i < 9; i++)
            c[i] = (mode & (1 << (8 - i))) != 0 ? letters[i % 3] : '-';
        return new string(c);
    }
}

/// <summary>
/// The server's files, over SFTP or SCP. Paths are absolute POSIX paths.
/// Methods may be called from any thread, one at a time per instance for transfers.
/// </summary>
public interface IRemoteFileSystem : IDisposable
{
    /// <summary>"SFTP" or "SCP".</summary>
    string Protocol { get; }

    /// <summary>The folder the server put us in at login, usually the user's home.</summary>
    string HomeDirectory { get; }

    bool IsConnected { get; }

    /// <summary>Raised once if the connection drops. The argument is a user-readable reason.</summary>
    event Action<string>? ConnectionLost;

    /// <summary>Lists a folder, without "." and "..".</summary>
    Task<IReadOnlyList<RemoteEntry>> ListAsync(string path, CancellationToken ct = default);

    /// <summary>Returns null if nothing exists at the path. Follows symbolic links.</summary>
    Task<RemoteEntry?> StatAsync(string path, CancellationToken ct = default);

    Task CreateDirectoryAsync(string path, CancellationToken ct = default);

    /// <summary>Deletes a file, or a folder with everything in it.</summary>
    Task DeleteAsync(RemoteEntry entry, CancellationToken ct = default);

    /// <summary>Renames or moves. Fails if the target exists.</summary>
    Task RenameAsync(string from, string to, CancellationToken ct = default);

    Task SetPermissionsAsync(string path, int mode, CancellationToken ct = default);

    Task UploadAsync(Stream source, string remotePath, Action<long> progress, CancellationToken ct = default);

    Task DownloadAsync(string remotePath, Stream target, Action<long> progress, CancellationToken ct = default);

    /// <summary>Best effort: keeps the local file's modification time on the server.</summary>
    Task SetLastWriteTimeAsync(string path, DateTime utc, CancellationToken ct = default);
}

public static class RemoteFiles
{
    /// <summary>Connects for file access.</summary>
    /// <exception cref="SshConnectException">Message is user-readable.</exception>
    public static async Task<IRemoteFileSystem> ConnectAsync(SshConnectionOptions options, FileProtocol protocol,
        Func<HostKeyInfo, bool> verifyHostKey, Func<AuthPrompt, string?>? prompt, CancellationToken ct = default)
    {
        if (protocol == FileProtocol.Scp)
            return await ScpFileSystem.ConnectAsync(options, verifyHostKey, prompt, ct).ConfigureAwait(false);

        // Answers typed into a login prompt are reused if SFTP is missing and we connect again for SCP.
        var answers = new Dictionary<string, string>();
        string? Remembering(AuthPrompt p)
        {
            lock (answers)
                if (answers.TryGetValue(p.Request, out var known)) return known;
            var answer = prompt?.Invoke(p);
            if (answer is not null) lock (answers) answers[p.Request] = answer;
            return answer;
        }

        try
        {
            return await SftpFileSystem.ConnectAsync(options, verifyHostKey, Remembering, ct).ConfigureAwait(false);
        }
        catch (SshConnectException ex) when (protocol == FileProtocol.Auto && ex.Kind == ConnectFailure.NoSftp)
        {
            return await ScpFileSystem.ConnectAsync(options, verifyHostKey, Remembering, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Joins a folder and a name with "/".</summary>
    public static string Combine(string folder, string name) =>
        folder.EndsWith('/') ? folder + name : folder + "/" + name;

    /// <summary>The parent folder, or null at "/".</summary>
    public static string? Parent(string path)
    {
        if (path is "/" or "") return null;
        var trimmed = path.TrimEnd('/');
        var i = trimmed.LastIndexOf('/');
        return i <= 0 ? "/" : trimmed[..i];
    }

    public static string NameOf(string path)
    {
        var trimmed = path.TrimEnd('/');
        return trimmed[(trimmed.LastIndexOf('/') + 1)..];
    }

    /// <summary>Normalizes "a/./b/../c" and duplicate slashes. Relative paths are taken from <paramref name="current"/>.</summary>
    public static string Normalize(string path, string current = "/")
    {
        if (!path.StartsWith('/')) path = Combine(current, path);
        var parts = new List<string>();
        foreach (var s in path.Split('/'))
        {
            if (s is "" or ".") continue;
            if (s == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else parts.Add(s);
        }
        return "/" + string.Join('/', parts);
    }
}
