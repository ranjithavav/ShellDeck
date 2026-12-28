// Test-only SSH server for ShellDeck: 127.0.0.1, a random port, fresh keys on every start.
// Usage: SFTP_ROOT=<empty folder> TEST_PASSWORD=<password> [NO_SFTP=1] node server.js <client key output file>
// Prints "READY <port>" once it accepts connections. User "test"; the password, or the key it writes.
const fs = require('fs');
const { Server, utils } = require('ssh2');
const { attachSftp, handleScp, handleExec } = require('./files');

const hostKey = utils.generateKeyPairSync('ed25519');
const clientKey = utils.generateKeyPairSync('ed25519');
fs.writeFileSync(process.argv[2], clientKey.private);
const allowed = utils.parseKey(clientKey.public);
const quiet = () => {};

const server = new Server({ hostKeys: [hostKey.private] }, client => {
  client.on('authentication', ctx => {
    if (ctx.username !== 'test') return ctx.reject();
    if (ctx.method === 'password') return ctx.password === process.env.TEST_PASSWORD ? ctx.accept() : ctx.reject();
    if (ctx.method === 'publickey') {
      if (ctx.key.algo !== allowed.type || !ctx.key.data.equals(allowed.getPublicSSH())) return ctx.reject();
      if (!ctx.signature) return ctx.accept(); // key offered: ask for the signature
      return allowed.verify(ctx.blob, ctx.signature, ctx.hashAlgo) === true ? ctx.accept() : ctx.reject();
    }
    ctx.reject(['publickey', 'password']);
  });
  client.on('session', accept => {
    const session = accept();
    let size = {};
    session.on('pty', (acc, rej, info) => { size = info; acc && acc(); });
    session.on('window-change', (acc, rej, info) => { size = info; acc && acc(); });
    session.on('sftp', (acc, reject) => process.env.NO_SFTP ? reject && reject() : attachSftp(acc(), quiet));
    session.on('exec', (acc, rej, info) =>
      (info.command.startsWith('scp ') ? handleScp : handleExec)(info.command, acc(), quiet));
    session.on('shell', acc => {
      const s = acc();
      s.write('$ ');
      let line = '';
      s.on('data', d => {
        for (const ch of d.toString('utf8')) {
          if (ch !== '\r') { line += ch; s.write(ch); continue; }
          s.write('\r\n');
          if (line === 'exit') { s.exit(0); s.end(); return; }
          s.write((line === 'size' ? `size=${size.cols}x${size.rows}` : `ran:${line}`) + '\r\n$ ');
          line = '';
        }
      });
    });
  });
  client.on('error', () => {});
});
server.listen(0, '127.0.0.1', () => console.log('READY ' + server.address().port));
