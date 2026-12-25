// Checks that ShellDeck's terminal page (xterm.js) draws text, in a hidden Microsoft Edge.
// Serves the page on 127.0.0.1 with ShellDeck's side of the conversation replaced by a few lines of script,
// which report what is really drawn. Exits with 1 if the text doesn't appear within 30 seconds.
const fs = require('fs');
const http = require('http');
const os = require('os');
const path = require('path');
const { spawn } = require('child_process');

const pages = path.join(__dirname, '..', 'src', 'ShellDeck.App', 'Terminal');
const edge = [process.env['ProgramFiles(x86)'], process.env.ProgramFiles]
  .map(p => path.join(p || '', 'Microsoft', 'Edge', 'Application', 'msedge.exe')).find(p => fs.existsSync(p));
if (!edge) { console.error('Microsoft Edge was not found, so the terminal page cannot be tested.'); process.exit(1); }

const before = `<script>
  window.chrome = window.chrome || {};
  chrome.webview = { ready: false, postMessage(m) { if (m.t === 'ready') this.ready = true; },
                     addEventListener(name, f) { this.send = data => f({ data }); } };
</script>`;
const after = `<script>
  chrome.webview.send({ t: 'out', d: btoa('\\x1b[31mterminal\\x1b[0m-works') });
  setInterval(() => {
    const row = document.querySelector('.xterm-rows > div');
    if (chrome.webview.ready && term.cols > 80 && row && row.textContent.trim() === 'terminal-works') fetch('/drawn');
  }, 200);
</script>`;

const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'shelldeck-edge-'));
let browser;
function finish(ok) {
  console.log(ok ? 'PASS  terminal page shows text' : 'FAIL  terminal page does not show text');
  const cleanUp = () => {
    try { fs.rmSync(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 }); } catch { }
    process.exit(ok ? 0 : 1);
  };
  browser.once('exit', cleanUp);
  if (!browser.kill()) cleanUp();
}

let done = false;
const server = http.createServer((req, res) => {
  if (req.url === '/drawn') { res.end(); if (!done) { done = true; finish(true); } return; }
  const file = path.join(pages, path.basename(req.url));
  if (!fs.existsSync(file) || !fs.statSync(file).isFile()) { res.statusCode = 404; return res.end(); }
  let body = fs.readFileSync(file);
  if (file.endsWith('.html')) body = body.toString().replace('<head>', () => '<head>' + before).replace('</body>', () => after + '</body>');
  const types = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css' };
  res.setHeader('Content-Type', types[path.extname(file)] || 'text/plain');
  res.end(body);
});
server.listen(0, '127.0.0.1', () => {
  browser = spawn(edge, ['--headless=new', '--disable-gpu', '--no-first-run', '--window-size=1000,600',
    '--user-data-dir=' + profile, `http://127.0.0.1:${server.address().port}/terminal.html`], { stdio: 'ignore' });
  browser.once('error', e => { console.error(e.message); process.exit(1); });
  setTimeout(() => { if (!done) { done = true; finish(false); } }, 30000);
});
