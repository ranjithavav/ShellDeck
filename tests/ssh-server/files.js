// Test-only SFTP and SCP for the ShellDeck test server.
// Remote paths are virtual ("/home/test/..."), mapped into the sandbox folder SFTP_ROOT.
const fs = require('fs');
const path = require('path');
const { utils: { sftp: { OPEN_MODE, STATUS_CODE, flagsToString } } } = require('ssh2');

const ROOT = process.env.SFTP_ROOT;
const U = 'test';
const HOME = '/home/' + U;
fs.mkdirSync(path.join(ROOT, 'home', U), { recursive: true });
const perms = new Map(); // virtual path -> permission bits (Windows can't store them)

function norm(p) {
  if (!p || p === '.') p = HOME;
  if (!p.startsWith('/')) p = HOME + '/' + p;
  const parts = [];
  for (const s of p.split('/')) {
    if (!s || s === '.') continue;
    if (s === '..') parts.pop(); else parts.push(s);
  }
  return '/' + parts.join('/');
}
const real = v => path.join(ROOT, ...norm(v).split('/').filter(Boolean));

function attrsOf(v, st) {
  const type = st.isDirectory() ? 0o040000 : 0o100000;
  const perm = perms.get(norm(v)) ?? (st.isDirectory() ? 0o755 : 0o644);
  return { mode: type | perm, uid: 1000, gid: 1000, size: st.size,
           atime: Math.floor(st.atimeMs / 1000), mtime: Math.floor(st.mtimeMs / 1000) };
}
function longname(name, a) {
  const t = (a.mode & 0o040000) ? 'd' : '-';
  const p = [6, 3, 0].map(s => ((a.mode >> s) & 7)).map(x => (x & 4 ? 'r' : '-') + (x & 2 ? 'w' : '-') + (x & 1 ? 'x' : '-')).join('');
  return `${t}${p} 1 test test ${a.size} Jan  1 00:00 ${name}`;
}
function code(err) {
  if (!err) return STATUS_CODE.OK;
  if (err.code === 'ENOENT') return STATUS_CODE.NO_SUCH_FILE;
  if (err.code === 'EACCES' || err.code === 'EPERM') return STATUS_CODE.PERMISSION_DENIED;
  return STATUS_CODE.FAILURE;
}

module.exports.attachSftp = (sftp, log) => {
  sftp.on('end', () => sftp.end());
  const handles = new Map();
  let next = 0;
  const newHandle = h => { const b = Buffer.alloc(4); b.writeUInt32BE(++next); handles.set(next, h); return b; };
  const get = b => handles.get(b.readUInt32BE(0));
  const stat = (reqid, v) => { try { sftp.attrs(reqid, attrsOf(v, fs.statSync(real(v)))); } catch (e) { sftp.status(reqid, code(e)); } };

  sftp.on('REALPATH', (id, p) => sftp.name(id, [{ filename: norm(p), longname: norm(p), attrs: {} }]));
  sftp.on('STAT', stat);
  sftp.on('LSTAT', stat);
  sftp.on('FSTAT', (id, h) => { const x = get(h); x ? stat(id, x.path) : sftp.status(id, STATUS_CODE.FAILURE); });
  sftp.on('OPENDIR', (id, p) => {
    try {
      if (!fs.statSync(real(p)).isDirectory()) return sftp.status(id, STATUS_CODE.FAILURE);
      sftp.handle(id, newHandle({ dir: true, path: norm(p), done: false }));
    } catch (e) { sftp.status(id, code(e)); }
  });
  sftp.on('READDIR', (id, h) => {
    const x = get(h);
    if (!x || x.done) return sftp.status(id, STATUS_CODE.EOF);
    x.done = true;
    const names = ['.', '..', ...fs.readdirSync(real(x.path))].map(n => {
      const v = n === '.' || n === '..' ? x.path : x.path + '/' + n;
      const a = attrsOf(v, fs.statSync(real(v)));
      return { filename: n, longname: longname(n, a), attrs: a };
    });
    sftp.name(id, names);
  });
  sftp.on('OPEN', (id, p, flags, attrs) => {
    try {
      const fd = fs.openSync(real(p), flagsToString(flags));
      if (attrs && attrs.mode !== undefined) perms.set(norm(p), attrs.mode & 0o777);
      sftp.handle(id, newHandle({ fd, path: norm(p) }));
      log('sftp open', norm(p), flagsToString(flags));
    } catch (e) { sftp.status(id, code(e)); }
  });
  sftp.on('READ', (id, h, offset, len) => {
    const x = get(h);
    const buf = Buffer.alloc(len);
    const n = fs.readSync(x.fd, buf, 0, len, offset);
    n === 0 ? sftp.status(id, STATUS_CODE.EOF) : sftp.data(id, buf.subarray(0, n));
  });
  sftp.on('WRITE', (id, h, offset, data) => {
    fs.writeSync(get(h).fd, data, 0, data.length, offset);
    sftp.status(id, STATUS_CODE.OK);
  });
  sftp.on('CLOSE', (id, h) => {
    const n = h.readUInt32BE(0), x = handles.get(n);
    if (x && x.fd !== undefined) fs.closeSync(x.fd);
    handles.delete(n);
    sftp.status(id, STATUS_CODE.OK);
  });
  const run = (id, f) => { try { f(); sftp.status(id, STATUS_CODE.OK); } catch (e) { sftp.status(id, code(e)); } };
  sftp.on('MKDIR', (id, p) => run(id, () => { fs.mkdirSync(real(p)); log('sftp mkdir', norm(p)); }));
  sftp.on('RMDIR', (id, p) => run(id, () => fs.rmdirSync(real(p))));
  sftp.on('REMOVE', (id, p) => run(id, () => fs.unlinkSync(real(p))));
  sftp.on('RENAME', (id, a, b) => run(id, () => {
    if (fs.existsSync(real(b))) throw Object.assign(new Error('exists'), { code: 'EEXIST' });
    fs.renameSync(real(a), real(b));
  }));
  const setstat = (id, v, attrs) => run(id, () => {
    if (attrs.mode !== undefined) { perms.set(norm(v), attrs.mode & 0o777); log('sftp chmod', norm(v), (attrs.mode & 0o777).toString(8)); }
    if (attrs.size !== undefined) fs.truncateSync(real(v), attrs.size);
    if (attrs.mtime !== undefined) fs.utimesSync(real(v), attrs.atime ?? attrs.mtime, attrs.mtime);
  });
  sftp.on('SETSTAT', setstat);
  sftp.on('FSETSTAT', (id, h, attrs) => setstat(id, get(h).path, attrs));
};

// SCP: "scp [-r] [-p] [-d] -t <path>" (receive) or "scp [-r] [-p] -f <path>" (send).
module.exports.handleScp = (command, stream, log) => {
  const args = tokens(command);
  const target = norm(args[args.length - 1]);
  const recursive = args.includes('-r');
  log('scp', args.includes('-t') ? 'receive' : 'send', target, recursive ? '(recursive)' : '');
  let buf = Buffer.alloc(0), waiters = [];
  stream.on('data', d => { buf = Buffer.concat([buf, d]); pump(); });
  const pump = () => { while (waiters.length && waiters[0].ready()) waiters.shift().resolve(); };
  const need = n => new Promise(resolve => { waiters.push({ ready: () => buf.length >= n, resolve }); pump(); })
    .then(() => { const r = buf.subarray(0, n); buf = buf.subarray(n); return r; });
  const line = async () => { const b = []; for (;;) { const c = (await need(1))[0]; if (c === 10) return Buffer.from(b).toString('utf8'); b.push(c); } };
  const ok = () => stream.write(Buffer.from([0]));
  const done = (codeNum = 0) => { stream.exit(codeNum); stream.end(); };

  if (args.includes('-t')) (async () => {
    const st = fs.existsSync(real(target)) && fs.statSync(real(target));
    let dir = st && st.isDirectory() ? target : null;
    const stack = [];
    ok();
    for (;;) {
      if (buf.length === 0 && stream.readableEnded) break;
      const l = await Promise.race([line(), new Promise(r => stream.once('end', () => r(null)))]);
      if (l === null) break;
      const t = l[0];
      if (t === 'T') { ok(); continue; }
      if (t === 'E') { dir = stack.pop(); ok(); continue; }
      const [, mode, size, name] = l.match(/^[CD](\d+) (\d+) (.*)$/);
      const dest = dir ? dir + '/' + name : target;
      if (t === 'D') {
        fs.mkdirSync(real(dest), { recursive: true });
        perms.set(dest, parseInt(mode, 8)); stack.push(dir); dir = dest; ok(); continue;
      }
      ok();
      const data = await need(+size); await need(1);
      fs.writeFileSync(real(dest), data);
      perms.set(dest, parseInt(mode, 8));
      ok();
    }
    done();
  })().catch(e => { log('scp error', e.message); done(1); });
  else (async () => {
    const send = async (v, name) => {
      const st = fs.statSync(real(v));
      if (st.isDirectory()) {
        stream.write(`D0755 0 ${name}\n`); await need(1);
        for (const n of fs.readdirSync(real(v))) await send(v + '/' + n, n);
        stream.write('E\n'); await need(1);
      } else {
        const data = fs.readFileSync(real(v));
        stream.write(`C0644 ${data.length} ${name}\n`); await need(1);
        stream.write(data); ok(); await need(1);
      }
    };
    await need(1);
    if (!fs.existsSync(real(target))) { stream.write(Buffer.from('\x01scp: ' + target + ': No such file or directory\n')); return done(1); }
    await send(target, target.split('/').pop());
    done();
  })().catch(e => { log('scp error', e.message); done(1); });
};

// Minimal shell for the commands ShellDeck's SCP mode sends (ls, mkdir, rm, mv, chmod, touch, pwd).
function tokens(cmd) {
  const out = []; let cur = null, i = 0;
  while (i < cmd.length) {
    const c = cmd[i];
    if (c === "'") { const j = cmd.indexOf("'", i + 1); cur = (cur ?? '') + cmd.slice(i + 1, j); i = j + 1; continue; }
    if (c === '\\') { cur = (cur ?? '') + cmd[i + 1]; i += 2; continue; }
    if (c === '"') { const j = cmd.indexOf('"', i + 1); cur = (cur ?? '') + cmd.slice(i + 1, j); i = j + 1; continue; }
    if (c === ' ' || c === ';') { if (cur !== null) out.push(cur); cur = null; if (c === ';') out.push(';'); i++; continue; }
    cur = (cur ?? '') + c; i++;
  }
  if (cur !== null) out.push(cur);
  return out;
}
const MON = ['Jan','Feb','Mar','Apr','May','Jun','Jul','Aug','Sep','Oct','Nov','Dec'];
function lsLine(name, v, epoch) {
  const st = fs.statSync(real(v)); const a = attrsOf(v, st);
  const d = st.mtime, now = new Date();
  const when = epoch ? '@' + Math.floor(st.mtimeMs / 1000) : d.getFullYear() === now.getFullYear()
    ? `${MON[d.getMonth()]} ${String(d.getDate()).padStart(2)} ${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`
    : `${MON[d.getMonth()]} ${String(d.getDate()).padStart(2)}  ${d.getFullYear()}`;
  return longname(name, a).replace(/ Jan  1 00:00 .*$/, ` ${when} ${name}`);
}
module.exports.handleExec = (command, stream, log) => {
  log('exec', command);
  let t = tokens(command);
  let out = '', err = '', code = 0;
  const fail = (m, c = 1) => { err += m + '\n'; code = c; };
  try {
    if (t[0] === 'if') { // if [ -e 'x' ] || [ -L 'x' ]; then echo "..." >&2; exit 1; fi; mv 'a' 'b'
      const target = t[3];
      if (fs.existsSync(real(target))) { fail(`${target.split('/').pop()} already exists.`); t = []; }
      else t = t.slice(t.indexOf('fi') + 2);
    }
    while (t[0] && t[0].includes('=')) t.shift(); // LC_ALL=C, TZ=UTC
    const [cmd, ...args] = t;
    const dd = args.indexOf('--'); // everything after -- is a name, even if it starts with -
    const opts = dd < 0 ? args : args.slice(0, dd);
    const paths = opts.filter(a => !a.startsWith('-') || a === '-').concat(dd < 0 ? [] : args.slice(dd + 1));
    const flags = opts.filter(a => a.startsWith('-')).join('');
    const missing = p => fail(`${cmd}: cannot access '${p}': No such file or directory`, 2);
    switch (cmd) {
      case undefined: break;
      case 'pwd': out = HOME + '\n'; break;
      case 'ls': {
        const p = norm(paths[0]);
        if (!fs.existsSync(real(p))) { missing(p); break; }
        const ep = flags.includes('--time-style=+@%s');
        if (flags.includes('d') || !fs.statSync(real(p)).isDirectory()) { out = lsLine(p, p, ep) + '\n'; break; }
        out = 'total 8\n' + ['.', '..', ...fs.readdirSync(real(p))].map(n => lsLine(n, n === '.' || n === '..' ? p : p + '/' + n, ep)).join('\n') + '\n';
        break;
      }
      case 'mkdir': {
        const p = norm(paths[0]);
        if (fs.existsSync(real(p))) fail(`mkdir: cannot create directory '${p}': File exists`);
        else fs.mkdirSync(real(p));
        break;
      }
      case 'rm': fs.rmSync(real(paths[0]), { recursive: flags.includes('r'), force: true }); break;
      case 'mv': fs.renameSync(real(paths[0]), real(paths[1])); break;
      case 'chmod': perms.set(norm(paths[1]), parseInt(paths[0], 8)); break;
      case 'touch': {
        const stamp = args[args.indexOf('-t') + 1], p = norm(args[args.length - 1]);
        const m = stamp.match(/^(\d{4})(\d\d)(\d\d)(\d\d)(\d\d)\.(\d\d)$/);
        const d = Date.UTC(+m[1], +m[2] - 1, +m[3], +m[4], +m[5], +m[6]) / 1000;
        fs.utimesSync(real(p), d, d);
        break;
      }
      default: fail(`sh: ${cmd}: command not found`, 127);
    }
  } catch (e) { fail(`${t[0]}: ${e.code === 'ENOENT' ? 'No such file or directory' : e.message}`); }
  if (out) stream.write(out);
  if (err) stream.stderr.write(err);
  stream.exit(code); stream.end();
};
