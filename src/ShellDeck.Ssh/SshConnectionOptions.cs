namespace ShellDeck.Ssh;

/// <summary>Everything needed to open one SSH connection.</summary>
public sealed class SshConnectionOptions
{
    public required string Host { get; init; }
    public int Port { get; init; } = 22;
    public required string Username { get; init; }

    /// <summary>Password, also used to answer keyboard-interactive prompts.</summary>
    public string? Password { get; init; }

    /// <summary>Path to a private key: OpenSSH, PEM (PKCS#1/PKCS#8) or PuTTY .ppk.</summary>
    public string? PrivateKeyPath { get; init; }

    /// <summary>Private key file contents, used instead of <see cref="PrivateKeyPath"/> for keys kept in the vault.</summary>
    public string? PrivateKeyText { get; init; }

    public bool HasPrivateKey => !string.IsNullOrEmpty(PrivateKeyPath) || !string.IsNullOrEmpty(PrivateKeyText);

    /// <summary>Passphrase for an encrypted private key.</summary>
    public string? PrivateKeyPassphrase { get; init; }

    /// <summary>
    /// Also offer outdated algorithms (1024-bit and SHA-1 key exchange, CBC and 3DES ciphers, SHA-1 RSA
    /// host keys) for old devices. Off by default, like OpenSSH.
    /// </summary>
    public bool AllowLegacyAlgorithms { get; init; }

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Keep-alive packets also detect a silently dropped network within about this long.</summary>
    public TimeSpan KeepAliveInterval { get; init; } = TimeSpan.FromSeconds(15);

    public string Display => Port == 22 ? $"{Username}@{Host}" : $"{Username}@{Host}:{Port}";
}
