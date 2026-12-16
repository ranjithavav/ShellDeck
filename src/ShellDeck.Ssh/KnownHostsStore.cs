namespace ShellDeck.Ssh;

public enum HostKeyStatus { Trusted, Unknown, Changed }

/// <summary>Host key presented by a server during connection.</summary>
public sealed record HostKeyInfo(string Host, int Port, string KeyType, byte[] Key, string FingerprintSha256)
{
    public string HostId => Port == 22 ? Host.ToLowerInvariant() : $"[{Host.ToLowerInvariant()}]:{Port}";
}

/// <summary>
/// Remembers server host keys, one per line: "hostId keyType base64Key"
/// (same layout as OpenSSH's known_hosts, without hashing).
/// </summary>
public sealed class KnownHostsStore
{
    private readonly string _path;
    private readonly object _lock = new();

    public KnownHostsStore(string path) => _path = path;

    public HostKeyStatus Check(HostKeyInfo info)
    {
        var key = Convert.ToBase64String(info.Key);
        var sawHost = false;
        foreach (var (host, type, stored) in ReadEntries())
        {
            if (host != info.HostId) continue;
            sawHost = true;
            if (type == info.KeyType && stored == key) return HostKeyStatus.Trusted;
        }
        return sawHost ? HostKeyStatus.Changed : HostKeyStatus.Unknown;
    }

    /// <summary>Stores the key, replacing any previous key of the same host.</summary>
    public void Trust(HostKeyInfo info)
    {
        lock (_lock)
        {
            var lines = ReadEntries()
                .Where(e => e.Host != info.HostId)
                .Select(e => $"{e.Host} {e.Type} {e.Key}")
                .Append($"{info.HostId} {info.KeyType} {Convert.ToBase64String(info.Key)}");
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllLines(_path, lines);
        }
    }

    private List<(string Host, string Type, string Key)> ReadEntries()
    {
        lock (_lock)
        {
            if (!File.Exists(_path)) return [];
            return File.ReadAllLines(_path)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith('#'))
                .Select(l => l.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries))
                .Where(p => p.Length == 3)
                .Select(p => (p[0], p[1], p[2]))
                .ToList();
        }
    }
}
