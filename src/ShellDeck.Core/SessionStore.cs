namespace ShellDeck.Core;

/// <summary>
/// The saved sessions, folders and credentials, kept in an encrypted vault file.
/// Every change is written to disk straight away.
/// </summary>
public sealed class SessionStore
{
    private readonly string _path;
    private readonly VaultData _data;
    private readonly VaultFile.Unlocked _key;

    /// <summary>Raised after any change is saved.</summary>
    public event Action? Changed;

    private SessionStore(string path, VaultData data, VaultFile.Unlocked key)
    {
        _path = path;
        _data = data;
        _key = key;
    }

    public static bool Exists(string path) => File.Exists(path);

    /// <summary>True if opening the vault needs the master password.</summary>
    public static bool NeedsPassword(string path) =>
        VaultFile.ReadEnvelope(path).Protection == VaultProtection.MasterPassword;

    /// <summary>Creates a new, empty vault. Pass a password to protect it with a master password.</summary>
    public static SessionStore Create(string path, string? masterPassword)
    {
        var store = new SessionStore(path, new VaultData(), VaultFile.Unlocked.Create(masterPassword));
        store.Save();
        return store;
    }

    /// <inheritdoc cref="VaultFile.Load"/>
    public static SessionStore Open(string path, string? masterPassword)
    {
        var (data, key) = VaultFile.Load(path, masterPassword);
        return new SessionStore(path, data, key);
    }

    public string FilePath => _path;
    public VaultProtection Protection => _key.Protection;
    public IReadOnlyList<SavedSession> Sessions => _data.Sessions;
    public IReadOnlyList<Credential> Credentials => _data.Credentials;
    public IReadOnlyList<Script> Scripts => _data.Scripts;

    /// <summary>Every folder path, including parents of nested folders, sorted.</summary>
    public IReadOnlyList<string> Folders => _data.Folders
        .Concat(_data.Sessions.Select(s => s.Folder))
        .Where(f => f.Length > 0)
        .SelectMany(ExpandParents)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.OrdinalIgnoreCase)
        .ToList();

    public SavedSession? FindSession(Guid id) => _data.Sessions.FirstOrDefault(s => s.Id == id);
    public Credential? FindCredential(Guid? id) => id is null ? null : _data.Credentials.FirstOrDefault(c => c.Id == id);

    // Sessions

    /// <summary>Adds a session, or replaces the one with the same Id.</summary>
    public void SaveSession(SavedSession session)
    {
        session.Folder = NormalizeFolder(session.Folder);
        var i = _data.Sessions.FindIndex(s => s.Id == session.Id);
        if (i >= 0) _data.Sessions[i] = session;
        else _data.Sessions.Add(session);
        Commit();
    }

    public void DeleteSession(Guid id)
    {
        _data.Sessions.RemoveAll(s => s.Id == id);
        Commit();
    }

    public void MarkConnected(Guid id)
    {
        if (FindSession(id) is { } s)
        {
            s.LastConnectedAt = DateTimeOffset.Now;
            Commit();
        }
    }

    // Folders

    public void AddFolder(string path)
    {
        path = NormalizeFolder(path);
        if (path.Length == 0 || Folders.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        _data.Folders.Add(path);
        Commit();
    }

    /// <summary>Renames or moves a folder, together with its subfolders and sessions.</summary>
    public void RenameFolder(string oldPath, string newPath)
    {
        oldPath = NormalizeFolder(oldPath);
        newPath = NormalizeFolder(newPath);
        if (oldPath.Length == 0 || newPath.Length == 0) return;
        string Move(string f) => IsSameOrInside(f, oldPath) ? newPath + f[oldPath.Length..] : f;
        _data.Folders = _data.Folders.Select(Move).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var s in _data.Sessions) s.Folder = Move(s.Folder);
        Commit();
    }

    /// <summary>Deletes a folder. Its sessions and subfolders move up to the parent folder.</summary>
    public void DeleteFolder(string path)
    {
        path = NormalizeFolder(path);
        var parent = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
        string Lift(string f) => IsSameOrInside(f, path)
            ? NormalizeFolder(parent + "/" + f[path.Length..].TrimStart('/'))
            : f;
        _data.Folders = _data.Folders.Where(f => !f.Equals(path, StringComparison.OrdinalIgnoreCase))
            .Select(Lift).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var s in _data.Sessions) s.Folder = Lift(s.Folder);
        Commit();
    }

    // Credentials

    public void SaveCredential(Credential credential)
    {
        var i = _data.Credentials.FindIndex(c => c.Id == credential.Id);
        if (i >= 0) _data.Credentials[i] = credential;
        else _data.Credentials.Add(credential);
        Commit();
    }

    /// <summary>Deletes a credential. Sessions using it keep its username and will ask for a password.</summary>
    public void DeleteCredential(Guid id)
    {
        var cred = FindCredential(id);
        foreach (var s in _data.Sessions.Where(s => s.CredentialId == id))
        {
            s.CredentialId = null;
            s.Username ??= cred?.Username;
        }
        _data.Credentials.RemoveAll(c => c.Id == id);
        Commit();
    }

    public int CountSessionsUsing(Guid credentialId) => _data.Sessions.Count(s => s.CredentialId == credentialId);

    // Scripts

    public Script? FindScript(Guid id) => _data.Scripts.FirstOrDefault(s => s.Id == id);

    public void SaveScript(Script script)
    {
        var i = _data.Scripts.FindIndex(s => s.Id == script.Id);
        if (i >= 0) _data.Scripts[i] = script;
        else _data.Scripts.Add(script);
        Commit();
    }

    /// <summary>Deletes a script and detaches it from every session.</summary>
    public void DeleteScript(Guid id)
    {
        foreach (var s in _data.Sessions) s.ScriptIds.Remove(id);
        _data.Scripts.RemoveAll(s => s.Id == id);
        Commit();
    }

    public int CountSessionsRunning(Guid scriptId) => _data.Sessions.Count(s => s.ScriptIds.Contains(scriptId));

    /// <summary>The scripts a session runs after connecting, in order, skipping any since deleted.</summary>
    public IReadOnlyList<Script> ScriptsFor(SavedSession session) =>
        session.ScriptIds.Select(FindScript).OfType<Script>().ToList();

    // Protection

    public bool CheckMasterPassword(string password) => _key.CheckPassword(password);

    /// <summary>Protects the vault with a master password, or with the Windows account when null.</summary>
    public void SetMasterPassword(string? password)
    {
        _key.SetProtection(password);
        Commit();
        // Saving keeps the previous file as .bak. Save once more so the backup is under the new
        // protection too, and an old (perhaps leaked) password can't open it.
        Save();
    }

    // Helpers

    public static string NormalizeFolder(string? path) =>
        string.Join('/', (path ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static bool IsSameOrInside(string folder, string root) =>
        folder.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        folder.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> ExpandParents(string path)
    {
        var parts = path.Split('/');
        for (var i = 1; i <= parts.Length; i++) yield return string.Join('/', parts[..i]);
    }

    private void Commit()
    {
        Save();
        Changed?.Invoke();
    }

    private void Save() => VaultFile.Save(_path, _data, _key);
}
