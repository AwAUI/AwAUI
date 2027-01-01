const { pathToFileURL } = require('node:url');
const { tmpdir } = require('node:os');
const { spawn, execFileSync } = require('node:child_process');
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const [, , server, expected, manifest] = process.argv;
assert.match(expected, /^\d+\.\d+\.\d+$/);
const readJson = file => JSON.parse(fs.readFileSync(file, 'utf8'));
if (manifest) assert.equal(readJson(manifest).version, expected, 'Unexpected VSIX version');
const { libraries } = readJson(path.join(server, 'awaui-lsp.deps.json'));
for (const name of ['awaui-lsp', 'AwAUI.Markup.Compiler']) {
  const entries = Object.keys(libraries).filter(key => key.startsWith(name + '/'));
  // NuGet keeps prerelease labels; VS Code and AssemblyVersion use the numeric base.
  assert.deepEqual(entries.map(key => key.split('/')[1].split(/[-+]/)[0]), [expected], name);
}
// #355: without an AwAUI.UI reference Roslyn diagnostics are disabled, so an
// empty diagnostic list on a standalone file cannot prove injection works.
const root = fs.realpathSync(fs.mkdtempSync(path.join(tmpdir(), 'awaui-inject-')));
process.on('exit', () => fs.rmSync(root, { recursive: true, force: true }));
const refs = path.join(root, 'refs');
fs.mkdirSync(refs);
for (const file of fs.readdirSync(server).filter(name => /^AwAUI\..*\.dll$/.test(name)))
  fs.copyFileSync(path.join(server, file), path.join(refs, file));
fs.writeFileSync(path.join(root, 'Demo.csproj'), `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup><Reference Include="refs/*.dll" /></ItemGroup>
</Project>`);
execFileSync('dotnet', ['restore', '--source', refs], { cwd: root, stdio: 'inherit' });
fs.writeFileSync(path.join(root, 'MainViewModel.cs'),
  'namespace Demo; public sealed class MainViewModel { public bool Shell => true; }');
const source = `@namespace Example
@using Demo
@inject MainViewModel VM
@code {
    bool Bound => VM.Shell;
}
<div>@Bound</div>`;
const file = path.join(root, 'Test.awaui');
fs.writeFileSync(file, source);
const injectUri = pathToFileURL(file).href;

const lspDll = path.resolve(server, 'awaui-lsp.dll');
const proc = spawn('dotnet', [lspDll], { stdio: ['pipe', 'pipe', 'pipe'] });
proc.stderr.on('data', (d) => process.stderr.write(d));
proc.on('exit', code => {
  if (pending.size || !finished) {
    console.error(`awaui-lsp exited before smoke test completion (${code})`);
    process.exitCode = 1;
  }
});
let finished = false;
let buf = Buffer.alloc(0);
let nextId = 1;
let resolveDiagnostics;
const pending = new Map();
proc.stdout.on('data', (chunk) => {
  buf = Buffer.concat([buf, chunk]);
  while (true) {
    const i = buf.indexOf('\r\n\r\n');
    if (i < 0) return;
    const m = /Content-Length:\s*(\d+)/i.exec(buf.subarray(0, i).toString('ascii'));
    if (!m) { buf = buf.subarray(i + 4); continue; }
    const len = parseInt(m[1], 10);
    if (buf.length < i + 4 + len) return;
    const msg = JSON.parse(buf.subarray(i + 4, i + 4 + len).toString('utf8'));
    buf = buf.subarray(i + 4 + len);
    if (msg.method === 'textDocument/publishDiagnostics' && msg.params.uri === injectUri)
      resolveDiagnostics(msg.params.diagnostics);
    if (msg.id && pending.has(msg.id)) {
      const { resolve, reject } = pending.get(msg.id);
      pending.delete(msg.id);
      if (msg.error) reject(new Error(JSON.stringify(msg.error)));
      else resolve(msg.result);
    }
  }
});
function send(method, params, id) {
  const body = Buffer.from(JSON.stringify({ jsonrpc: '2.0', id, method, params }));
  proc.stdin.write(Buffer.concat([Buffer.from(`Content-Length: ${body.length}\r\n\r\n`), body]));
}
function diagnose(text, version) {
  return new Promise((resolve, reject) => {
    resolveDiagnostics = resolve;
    const textDocument = { uri: injectUri, version };
    if (version === 1)
      send('textDocument/didOpen', { textDocument: { ...textDocument, languageId: 'awaui', text } });
    else
      send('textDocument/didChange', { textDocument, contentChanges: [{ text }] });
    setTimeout(() => reject(new Error(`Missing diagnostics for edit ${version}`)), 30000).unref();
  });
}
const req = (method, params) => {
  const id = nextId++;
  send(method, params, id);
  return new Promise((resolve, reject) => {
    pending.set(id, { resolve, reject });
    setTimeout(() => reject(new Error(`Timeout waiting for ${method}`)), 15000).unref();
  });
};
(async () => {
  try {
    const init = await req('initialize', { processId: process.pid, rootUri: pathToFileURL(root).href });
    assert.equal(init.serverInfo?.version, `${expected}.0`, 'Unexpected running LSP assembly version');
    if (!init?.capabilities?.semanticTokensProvider) throw new Error('Missing semanticTokensProvider');
    assert.deepEqual(await diagnose(source, 1), [], 'Unexpected @inject diagnostics');
    const broken = await diagnose(source.replace('MainViewModel VM', 'MainViewModel Other'), 2);
    assert.ok(broken.some(d => d.code === 'CS0103' && d.message.includes('VM')),
      `Expected a missing VM diagnostic, received ${JSON.stringify(broken)}`);
    assert.deepEqual(await diagnose(source, 3), [], 'Stale @inject diagnostics after edit');
    const hr = await req('awaui/hotReload/start', {});
    if (!hr?.running || !hr?.startupHookPath || !fs.existsSync(hr.startupHookPath)) {
      throw new Error('Invalid hotReload/start result: ' + JSON.stringify(hr));
    }
    await req('shutdown', null);
    finished = true;
    console.log('awaui-lsp smoke test passed:', { server: init.serverInfo, port: hr.port });
  } finally {
    proc.kill();
  }
})().catch((err) => { console.error(err); process.exit(1); });
