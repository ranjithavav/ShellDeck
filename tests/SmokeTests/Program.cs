// Checks the parts of ShellDeck that its packages provide: SSH logins, the shell, SFTP, SCP and the vault.
// Run through tools\test.ps1. Starts tests/ssh-server itself; exits with 1 if anything fails.
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ShellDeck.Core;
using ShellDeck.Ssh;

var serverJs = Path.GetFullPath(args[0]);
var temp = Directory.CreateTempSubdirectory("shelldeck-tests-").FullName;
var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)); // new for every run
var failed = 0;

void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(ok || detail == "" ? "" : ": " + detail)}");
    if (!ok) failed++;
}

async Task Test(string name, Func<Task<(bool, string)>> body)
{
    try
    {
        var (ok, detail) = await body().WaitAsync(TimeSpan.FromSeconds(30));
        Check(name, ok, detail);
    }
    catch (Exception ex) { Check(name, false, ex.GetType().Name + ": " + ex.Message); }
}

(Process Process, int Port, string Key) StartServer(string name, bool sftp)
{
    var root = Directory.CreateDirectory(Path.Combine(temp, name)).FullName;
    var key = Path.Combine(temp, name + ".key");
    var psi = new ProcessStartInfo("node") { RedirectStandardOutput = true, UseShellExecute = false };
    psi.ArgumentList.Add(serverJs);
    psi.ArgumentList.Add(key);
    psi.Environment["SFTP_ROOT"] = root;
    psi.Environment["TEST_PASSWORD"] = password;
    if (!sftp) psi.Environment["NO_SFTP"] = "1";
    var p = Process.Start(psi)!;
    var line = p.StandardOutput.ReadLine();
    if (line?.StartsWith("READY ") != true) throw new InvalidOperationException("The test SSH server didn't start.");
    return (p, int.Parse(line[6..]), key);
}

SshConnectionOptions Login(int port, string? pw = null, string? key = null) =>
    new() { Host = "127.0.0.1", Port = port, Username = "test", Password = pw, PrivateKeyPath = key };

async Task<ConnectFailure?> TryConnect(SshConnectionOptions o, bool trust = true)
{
    using var s = new SshTerminalSession();
    try { await s.ConnectAsync(o, _ => trust, null, 80, 24); return null; }
    catch (SshConnectException ex) { return ex.Kind; }
}

async Task<(bool, string)> Shell(SshConnectionOptions o)
{
    using var s = new SshTerminalSession();
    var output = new StringBuilder();
    var closed = new TaskCompletionSource<string?>();
    s.DataReceived += d => { lock (output) output.Append(Encoding.UTF8.GetString(d)); };
    s.Closed += e => closed.TrySetResult(e);
    await s.ConnectAsync(o, _ => true, null, 100, 30);
    s.Send("size\rhéllo ✓\rexit\r"u8.ToArray());
    var error = await closed.Task;
    lock (output)
    {
        var text = output.ToString();
        return (text.Contains("size=100x30") && text.Contains("ran:héllo ✓") && error is null, $"{error} {text}");
    }
}

async Task<(bool, string)> Files(SshConnectionOptions o, FileProtocol protocol, string expected)
{
    using var fs = await RemoteFiles.ConnectAsync(o, protocol, _ => true, null);
    if (fs.Protocol != expected) return (false, "used " + fs.Protocol);
    var data = RandomNumberGenerator.GetBytes(300_000);
    var folder = fs.HomeDirectory + "/it's a folder";
    var file = folder + "/dätä 1.bin";
    await fs.CreateDirectoryAsync(folder);
    await fs.UploadAsync(new MemoryStream(data), file, _ => { });
    var listed = await fs.ListAsync(folder);
    var back = new MemoryStream();
    await fs.DownloadAsync(file, back, _ => { });
    await fs.RenameAsync(file, folder + "/b.bin");
    var renamed = await fs.StatAsync(folder + "/b.bin");
    await fs.DeleteAsync((await fs.StatAsync(folder))!);
    var gone = await fs.StatAsync(folder) is null;
    return (listed.Count == 1 && listed[0].Length == data.Length && back.ToArray().SequenceEqual(data) && renamed is not null && gone,
        $"listed {listed.Count}, downloaded {back.Length} of {data.Length}, renamed {renamed is not null}, deleted {gone}");
}

(bool, string) Vault(string? master)
{
    var path = Path.Combine(temp, $"vault-{master is null}.vault");
    var store = SessionStore.Create(path, master);
    store.SaveCredential(new Credential { Name = "cred", Username = "test", Password = "vault-secret-value" });
    store.SaveSession(new SavedSession { Name = "web", Host = "example.test", Port = 22 });
    var again = SessionStore.Open(path, master);
    var refused = master is null;
    if (!refused) try { SessionStore.Open(path, "wrong"); } catch (WrongPasswordException) { refused = true; }
    return (again.Sessions.Single().Name == "web" && again.Credentials.Single().Password == "vault-secret-value"
            && !File.ReadAllText(path).Contains("vault-secret-value") && refused, "");
}

var servers = new List<Process>();
try
{
    var a = StartServer("sftp", sftp: true); servers.Add(a.Process);
    var b = StartServer("scp", sftp: false); servers.Add(b.Process);

    await Test("password login, shell, terminal size, UTF-8", () => Shell(Login(a.Port, password)));
    await Test("private key login", () => Shell(Login(a.Port, key: a.Key)));
    await Test("wrong password is refused", async () => (await TryConnect(Login(a.Port, "wrong")) is ConnectFailure.Authentication, ""));
    await Test("wrong key is refused", async () => (await TryConnect(Login(a.Port, key: b.Key)) is ConnectFailure.Authentication, ""));
    await Test("untrusted server key stops the connection", async () =>
        (await TryConnect(Login(a.Port, password), trust: false) is ConnectFailure.HostKeyRejected, ""));
    await Test("SFTP: upload, list, download, rename, delete", () => Files(Login(a.Port, password), FileProtocol.Sftp, "SFTP"));
    await Test("SCP: upload, list, download, rename, delete", () => Files(Login(b.Port, password), FileProtocol.Scp, "SCP"));
    await Test("server without SFTP falls back to SCP", () => Files(Login(b.Port, password), FileProtocol.Auto, "SCP"));
    await Test("vault with Windows account protection", () => Task.Run(() => Vault(null)));
    await Test("vault with a master password", () => Task.Run(() => Vault("master-password-for-test")));
}
finally
{
    foreach (var p in servers) { p.Kill(); p.WaitForExit(); }
    try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
}
Console.WriteLine(failed == 0 ? "All tests passed." : $"{failed} failed.");
return failed == 0 ? 0 : 1;
