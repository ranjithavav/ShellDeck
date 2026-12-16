using System.Security.Cryptography;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Security;

namespace ShellDeck.Ssh;

public enum KeyCheckResult { Ok, NeedsPassphrase, WrongPassphrase, NotAKey }

/// <summary>Type and fingerprint of a private key, as shown by "ssh-keygen -l".</summary>
public sealed record KeyDetails(string Algorithm, string FingerprintSha256, string PublicKeyLine)
{
    public string Description => $"{Algorithm} SHA256:{FingerprintSha256}";
}

/// <summary>Checks private keys before they are saved to a credential.</summary>
public static class SshKeyInspector
{
    internal static PrivateKeyFile Load(string keyText, string? passphrase)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(keyText));
        return new PrivateKeyFile(stream, passphrase);
    }

    /// <summary>Tries to read a key and returns its details, or why it can't be read.</summary>
    public static KeyCheckResult Inspect(string keyText, string? passphrase, out KeyDetails? details)
    {
        details = null;
        if (string.IsNullOrWhiteSpace(keyText)) return KeyCheckResult.NotAKey;
        try
        {
            using var key = Load(keyText, string.IsNullOrEmpty(passphrase) ? null : passphrase);
            var algo = (KeyHostAlgorithm)key.HostKeyAlgorithms.First();
            var blob = algo.Data;
            var fingerprint = Convert.ToBase64String(SHA256.HashData(blob)).TrimEnd('=');
            details = new KeyDetails(algo.Name, fingerprint, $"{algo.Name} {Convert.ToBase64String(blob)}");
            return KeyCheckResult.Ok;
        }
        catch (SshPassPhraseNullOrEmptyException)
        {
            return KeyCheckResult.NeedsPassphrase;
        }
        catch (Exception) when (!string.IsNullOrEmpty(passphrase) && LooksLikeKey(keyText))
        {
            return KeyCheckResult.WrongPassphrase;
        }
        catch (Exception)
        {
            return KeyCheckResult.NotAKey;
        }
    }

    private static bool LooksLikeKey(string text) =>
        text.Contains("PRIVATE KEY-----") || text.StartsWith("PuTTY-User-Key-File-", StringComparison.Ordinal);
}
