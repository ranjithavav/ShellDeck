using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShellDeck.Core;

public enum VaultProtection
{
    /// <summary>Encrypted for the current Windows user on this PC. No password needed.</summary>
    WindowsAccount,

    /// <summary>Encrypted with a master password. Works on any PC.</summary>
    MasterPassword,
}

public sealed class WrongPasswordException() : Exception("The master password is incorrect.");

public sealed class VaultUnreadableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Reads and writes the encrypted vault file.
/// The data is encrypted with AES-256-GCM using a random data key. That key is itself
/// encrypted either with Windows DPAPI (current user) or with a key derived from the
/// master password (PBKDF2-SHA256), so changing protection only re-wraps the data key.
/// </summary>
public static class VaultFile
{
    private const string Format = "shelldeck-vault";
    private const int Pbkdf2Iterations = 600_000;
    private static readonly byte[] DpapiEntropy = "ShellDeck.Vault.v1"u8.ToArray();
    private static readonly byte[] DataAad = "shelldeck-vault-data-v1"u8.ToArray();
    private static readonly byte[] KeyAad = "shelldeck-vault-key-v1"u8.ToArray();

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }, // still reads older numeric values
    };

    /// <summary>Header of the vault file; readable without decrypting anything.</summary>
    public sealed class Envelope
    {
        public string Format { get; set; } = VaultFile.Format;
        public int Version { get; set; } = 1;
        public VaultProtection Protection { get; set; }
        public string? Kdf { get; set; }
        public int? Iterations { get; set; }
        public string? Salt { get; set; }
        public string WrappedKey { get; set; } = "";
        public string Nonce { get; set; } = "";
        public string Data { get; set; } = "";
    }

    /// <summary>An unlocked vault: its data key and how that key is protected.</summary>
    public sealed class Unlocked
    {
        internal byte[] DataKey { get; }
        public VaultProtection Protection { get; private set; }

        // Master-password mode: the salt and the key derived from the password, computed once
        // (PBKDF2 is deliberately slow) and reused for every save.
        internal byte[]? Salt { get; private set; }
        internal byte[]? WrapKey { get; private set; }

        internal Unlocked(byte[] dataKey, VaultProtection protection, byte[]? salt, byte[]? wrapKey)
        {
            DataKey = dataKey;
            Protection = protection;
            Salt = salt;
            WrapKey = wrapKey;
        }

        /// <summary>A fresh vault key. Pass a password for master-password protection.</summary>
        public static Unlocked Create(string? masterPassword)
        {
            var key = new Unlocked(RandomNumberGenerator.GetBytes(32), VaultProtection.WindowsAccount, null, null);
            key.SetProtection(masterPassword);
            return key;
        }

        /// <summary>Switches protection; takes effect on the next save.</summary>
        public void SetProtection(string? masterPassword)
        {
            if (masterPassword is null)
            {
                Protection = VaultProtection.WindowsAccount;
                Salt = WrapKey = null;
                return;
            }
            Protection = VaultProtection.MasterPassword;
            Salt = RandomNumberGenerator.GetBytes(16);
            WrapKey = DeriveKey(masterPassword, Salt, Pbkdf2Iterations);
        }

        public bool CheckPassword(string password) =>
            Protection == VaultProtection.MasterPassword && Salt is not null && WrapKey is not null &&
            CryptographicOperations.FixedTimeEquals(DeriveKey(password, Salt, Pbkdf2Iterations), WrapKey);
    }

    /// <summary>Reads just the header, to know whether a master password is needed.</summary>
    public static Envelope ReadEnvelope(string path)
    {
        try
        {
            var env = JsonSerializer.Deserialize<Envelope>(File.ReadAllText(path), Json);
            if (env is null || env.Format != Format) throw new VaultUnreadableException("This file isn't a ShellDeck vault.");
            if (env.Version != 1) throw new VaultUnreadableException($"This vault was made by a newer ShellDeck (format {env.Version}).");
            return env;
        }
        catch (JsonException ex)
        {
            throw new VaultUnreadableException("The vault file is damaged and can't be read.", ex);
        }
    }

    /// <exception cref="WrongPasswordException">The master password is wrong.</exception>
    /// <exception cref="VaultUnreadableException">The file is damaged, or was protected by another Windows user or PC.</exception>
    public static (VaultData Data, Unlocked Key) Load(string path, string? masterPassword)
    {
        var env = ReadEnvelope(path);
        byte[] dataKey;
        byte[]? salt = null, wrapKey = null;
        if (env.Protection == VaultProtection.MasterPassword)
        {
            if (masterPassword is null) throw new WrongPasswordException();
            salt = Convert.FromBase64String(env.Salt!);
            var iterations = env.Iterations ?? Pbkdf2Iterations;
            if (iterations is < 100_000 or > 10_000_000 || salt.Length < 16)
                throw new VaultUnreadableException("The vault file's settings are invalid; it may have been tampered with.");
            wrapKey = DeriveKey(masterPassword, salt, iterations);
            try { dataKey = Open(wrapKey, Convert.FromBase64String(env.WrappedKey), KeyAad); }
            catch (AuthenticationTagMismatchException) { throw new WrongPasswordException(); }
        }
        else
        {
            try
            {
                dataKey = ProtectedData.Unprotect(Convert.FromBase64String(env.WrappedKey), DpapiEntropy, DataProtectionScope.CurrentUser);
            }
            catch (CryptographicException ex)
            {
                throw new VaultUnreadableException(
                    "This vault is locked to a different Windows user or PC. To move saved sessions between PCs, protect them with a master password first.", ex);
            }
        }

        byte[] plain;
        try
        {
            plain = Open(dataKey, Combine(Convert.FromBase64String(env.Nonce), Convert.FromBase64String(env.Data)), DataAad);
        }
        catch (AuthenticationTagMismatchException ex)
        {
            throw new VaultUnreadableException("The vault file is damaged or was changed outside ShellDeck.", ex);
        }

        var data = JsonSerializer.Deserialize<VaultData>(plain, Json) ?? new VaultData();
        CryptographicOperations.ZeroMemory(plain);
        if (env.Iterations is { } it && it != Pbkdf2Iterations) salt = wrapKey = null; // re-derive with current settings
        var key = new Unlocked(dataKey, env.Protection, salt, wrapKey);
        if (env.Protection == VaultProtection.MasterPassword && wrapKey is null) key.SetProtection(masterPassword);
        return (data, key);
    }

    /// <summary>Encrypts and writes atomically, keeping the previous file as .bak.</summary>
    public static void Save(string path, VaultData data, Unlocked key)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(data, Json);
        var sealedData = Seal(key.DataKey, plain, DataAad);
        CryptographicOperations.ZeroMemory(plain);

        var env = new Envelope
        {
            Protection = key.Protection,
            Nonce = Convert.ToBase64String(sealedData, 0, 12),
            Data = Convert.ToBase64String(sealedData, 12, sealedData.Length - 12),
        };
        if (key.Protection == VaultProtection.MasterPassword)
        {
            env.Kdf = "pbkdf2-sha256";
            env.Iterations = Pbkdf2Iterations;
            env.Salt = Convert.ToBase64String(key.Salt!);
            env.WrappedKey = Convert.ToBase64String(Seal(key.WrapKey!, key.DataKey, KeyAad));
        }
        else
        {
            env.WrappedKey = Convert.ToBase64String(
                ProtectedData.Protect(key.DataKey, DpapiEntropy, DataProtectionScope.CurrentUser));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(env, Json));
        if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
        else File.Move(temp, path);
    }

    private static byte[] DeriveKey(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);

    /// <summary>AES-256-GCM. Output: nonce(12) | ciphertext | tag(16).</summary>
    private static byte[] Seal(byte[] key, byte[] plain, byte[] aad)
    {
        var output = new byte[12 + plain.Length + 16];
        var nonce = output.AsSpan(0, 12);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plain, output.AsSpan(12, plain.Length), output.AsSpan(12 + plain.Length), aad);
        return output;
    }

    private static byte[] Open(byte[] key, byte[] sealedBytes, byte[] aad)
    {
        if (sealedBytes.Length < 28) throw new AuthenticationTagMismatchException();
        var plain = new byte[sealedBytes.Length - 28];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(sealedBytes.AsSpan(0, 12), sealedBytes.AsSpan(12, plain.Length), sealedBytes.AsSpan(sealedBytes.Length - 16), plain, aad);
        return plain;
    }

    private static byte[] Combine(byte[] a, byte[] b)
    {
        var r = new byte[a.Length + b.Length];
        a.CopyTo(r, 0);
        b.CopyTo(r, a.Length);
        return r;
    }
}
