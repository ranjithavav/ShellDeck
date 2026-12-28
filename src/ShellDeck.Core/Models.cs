namespace ShellDeck.Core;

/// <summary>A saved connection target, shown in the sidebar.</summary>
public sealed class SavedSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>The name, so lists read it out (screen readers, list search) instead of the type name.</summary>
    public override string ToString() => Name;

    /// <summary>Folder path with "/" separators, such as "Production/Web". Empty for the top level.</summary>
    public string Folder { get; set; } = "";

    public string Host { get; set; } = "";
    public int Port { get; set; } = 22;

    /// <summary>Login details to use. When null, <see cref="Username"/> is used and the password is asked for.</summary>
    public Guid? CredentialId { get; set; }

    /// <summary>Username used when no credential is attached.</summary>
    public string? Username { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? LastConnectedAt { get; set; }

    /// <summary>Also offer outdated encryption, for old devices (see SshConnectionOptions.AllowLegacyAlgorithms).</summary>
    public bool AllowLegacyAlgorithms { get; set; }

    /// <summary>Scripts typed into the terminal, in this order, each time the session connects.</summary>
    public List<Guid> ScriptIds { get; set; } = [];

    public SavedSession Clone()
    {
        var copy = (SavedSession)MemberwiseClone();
        copy.ScriptIds = [.. ScriptIds];
        return copy;
    }
}

/// <summary>Reusable login details: a username plus a password, a private key, or both.</summary>
public sealed class Credential
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>The name, so lists read it out (screen readers, list search) instead of the type name.</summary>
    public override string ToString() => Name;
    public string Username { get; set; } = "";
    public string? Password { get; set; }

    /// <summary>The private key file's text (OpenSSH, PEM or PuTTY .ppk), kept inside the vault.</summary>
    public string? PrivateKey { get; set; }

    /// <summary>File name the key was imported from, for display.</summary>
    public string? PrivateKeyFileName { get; set; }

    /// <summary>Key type and fingerprint, for display, such as "ssh-ed25519 SHA256:abc…".</summary>
    public string? PrivateKeyDescription { get; set; }

    public string? PrivateKeyPassphrase { get; set; }

    public string Summary => (Password, PrivateKey) switch
    {
        (not null, not null) => $"{Username} · key and password",
        (_, not null) => $"{Username} · key",
        (not null, _) => $"{Username} · password",
        _ => $"{Username} · ask for password",
    };

    public Credential Clone() => (Credential)MemberwiseClone();
}

/// <summary>Commands to type into a terminal, with a few #! directives (see ShellDeck.Ssh.ScriptParser).</summary>
public sealed class Script
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";

    /// <summary>The name, so lists read it out (screen readers, list search) instead of the type name.</summary>
    public override string ToString() => Name;
    public string Body { get; set; } = "";

    public Script Clone() => (Script)MemberwiseClone();
}

/// <summary>Everything stored in the encrypted vault.</summary>
public sealed class VaultData
{
    public int Version { get; set; } = 1;
    public List<SavedSession> Sessions { get; set; } = [];
    public List<Credential> Credentials { get; set; } = [];
    public List<Script> Scripts { get; set; } = [];

    /// <summary>Folders the user created, kept even while empty.</summary>
    public List<string> Folders { get; set; } = [];
}
