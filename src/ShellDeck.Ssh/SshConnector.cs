using System.Net.Sockets;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace ShellDeck.Ssh;

/// <summary>Connecting and logging in, shared by the terminal and the file browser.</summary>
internal static class SshConnector
{
    /// <summary>What OpenSSH no longer offers by default; only used when a session allows legacy algorithms.</summary>
    internal static readonly string[] LegacyKeyExchange = ["diffie-hellman-group1-sha1", "diffie-hellman-group14-sha1", "diffie-hellman-group-exchange-sha1"];
    internal static readonly string[] LegacyCiphers = ["3des-cbc", "aes128-cbc", "aes192-cbc", "aes256-cbc"];
    internal static readonly string[] LegacyHostKeys = ["ssh-rsa", "ssh-rsa-cert-v01@openssh.com"];

    public static ConnectionInfo CreateConnectionInfo(SshConnectionOptions options, Func<AuthPrompt, string?>? prompt)
    {
        var info = new ConnectionInfo(options.Host, options.Port, options.Username, BuildAuthMethods(options, prompt).ToArray())
        {
            Timeout = options.ConnectTimeout,
        };
        if (!options.AllowLegacyAlgorithms)
        {
            foreach (var name in LegacyKeyExchange) info.KeyExchangeAlgorithms.Remove(name);
            foreach (var name in LegacyCiphers) info.Encryptions.Remove(name);
            foreach (var name in LegacyHostKeys) info.HostKeyAlgorithms.Remove(name);
        }
        return info;
    }

    /// <summary>Connects <paramref name="client"/>, checking the host key. Disposes the client if that fails.</summary>
    /// <exception cref="SshConnectException">Message is user-readable.</exception>
    public static async Task ConnectAsync(BaseClient client, SshConnectionOptions options,
        Func<HostKeyInfo, bool> verifyHostKey, CancellationToken cancellationToken)
    {
        var hostKeyRejected = false;
        client.HostKeyReceived += (_, e) =>
        {
            var info = new HostKeyInfo(options.Host, options.Port, e.HostKeyName, e.HostKey, e.FingerPrintSHA256);
            e.CanTrust = verifyHostKey(info);
            hostKeyRejected = !e.CanTrust;
        };

        try
        {
            await client.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            client.Dispose();
            if (hostKeyRejected)
                throw new SshConnectException("Connection cancelled: the server's host key wasn't trusted.", ConnectFailure.HostKeyRejected, ex);
            if (ex is SshConnectException sce) throw sce;
            throw new SshConnectException(Describe(ex, options), Classify(ex), ex);
        }
    }

    private static IEnumerable<AuthenticationMethod> BuildAuthMethods(SshConnectionOptions o, Func<AuthPrompt, string?>? prompt)
    {
        if (o.HasPrivateKey)
        {
            PrivateKeyFile key;
            try
            {
                var phrase = string.IsNullOrEmpty(o.PrivateKeyPassphrase) ? null : o.PrivateKeyPassphrase;
                key = !string.IsNullOrEmpty(o.PrivateKeyText)
                    ? SshKeyInspector.Load(o.PrivateKeyText, phrase)
                    : new PrivateKeyFile(o.PrivateKeyPath!, phrase);
            }
            catch (SshPassPhraseNullOrEmptyException ex)
            {
                throw new SshConnectException("This private key is protected. Enter its passphrase.", ConnectFailure.PrivateKey, ex);
            }
            catch (FileNotFoundException ex)
            {
                throw new SshConnectException($"Private key file not found: {o.PrivateKeyPath}", ConnectFailure.PrivateKey, ex);
            }
            catch (Exception ex)
            {
                throw new SshConnectException(string.IsNullOrEmpty(o.PrivateKeyPassphrase)
                    ? "Couldn't read the private key. Use an OpenSSH, PEM or PuTTY .ppk key file."
                    : "Couldn't unlock the private key. Check the passphrase.", ConnectFailure.PrivateKey, ex);
            }
            yield return new PrivateKeyAuthenticationMethod(o.Username, key);
        }

        if (!string.IsNullOrEmpty(o.Password))
            yield return new PasswordAuthenticationMethod(o.Username, o.Password);

        // Keyboard-interactive covers servers that only offer it, password prompts when no
        // password was saved, and one-time codes asked for after a key (two-factor).
        var kbd = new KeyboardInteractiveAuthenticationMethod(o.Username);
        var passwordUsed = false;
        kbd.AuthenticationPrompt += (_, e) =>
        {
            foreach (var p in e.Prompts)
            {
                var looksLikePassword = p.Request.Contains("password", StringComparison.OrdinalIgnoreCase);
                if (looksLikePassword && !string.IsNullOrEmpty(o.Password) && !passwordUsed)
                {
                    p.Response = o.Password;
                    passwordUsed = true;
                }
                else
                {
                    p.Response = prompt?.Invoke(new AuthPrompt(o.Display, e.Instruction, p.Request.Trim(), p.IsEchoed)) ?? "";
                }
            }
        };
        yield return kbd;
    }

    internal static string Describe(Exception ex, SshConnectionOptions o) => ex switch
    {
        SshAuthenticationException => $"Authentication failed for {o.Username}@{o.Host}. Check the username, password or key.",
        SshConnectionException when !o.AllowLegacyAlgorithms && LooksLikeNoCommonAlgorithm(ex) =>
            $"{o.Host} only offers outdated encryption that ShellDeck turns off by default. If it's an old device you trust, " +
            "edit the session and tick \"Allow older encryption\".",
        SshOperationTimeoutException or TimeoutException => $"Timed out connecting to {o.Host}:{o.Port}.",
        SocketException se when se.SocketErrorCode == SocketError.ConnectionRefused => $"{o.Host}:{o.Port} refused the connection. Is an SSH server running there?",
        SocketException se when se.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData => $"Couldn't find host \"{o.Host}\".",
        SocketException se => $"Network error connecting to {o.Host}:{o.Port}: {se.Message}",
        _ => $"Couldn't connect to {o.Host}:{o.Port}: {ex.Message}",
    };

    private static bool LooksLikeNoCommonAlgorithm(Exception ex) =>
        ex.Message.Contains("matching", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("negotiat", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("not supported", StringComparison.OrdinalIgnoreCase);

    internal static ConnectFailure Classify(Exception ex) => ex switch
    {
        SshAuthenticationException => ConnectFailure.Authentication,
        SocketException se when se.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData => ConnectFailure.HostNotFound,
        SocketException or SshOperationTimeoutException or TimeoutException or SshConnectionException or IOException => ConnectFailure.Network,
        _ => ConnectFailure.Other,
    };
}
