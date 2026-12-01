// Real EXE and real Windows file clipboard. Isolated files/state; never moves the physical pointer.
import { chromium, expect } from '@playwright/test';
import { spawn, execFileSync } from 'node:child_process';
import { mkdtemp, mkdir, writeFile, readFile, access, unlink } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import net from 'node:net';
import assert from 'node:assert/strict';
import { assertExecutableIdle } from './assert-executable-idle.mjs';
const root = path.resolve(import.meta.dirname, '../..');
if (!process.env.LUMA_TEST_EXE) throw new Error('Use an isolated final EXE');
const exe = path.resolve(process.env.LUMA_TEST_EXE);
assertExecutableIdle(exe);
const allowActiveForeground=process.argv.includes('--allow-active-foreground');
execFileSync('powershell.exe', ['-NoProfile', '-File', path.join(root, 'scripts/assert-delivery-window.ps1'), ...(allowActiveForeground?['-AllowActiveForeground']:[])], { windowsHide: true });
const data = await mkdtemp(path.join(tmpdir(), 'luma-round26-'));
const source = path.join(data, 'source'), target = path.join(data, 'target');
await mkdir(source); await mkdir(target);
const crossTarget = await mkdtemp(path.join(root, 'releases', 'round26-cross-copy-'));
const state = JSON.parse(await readFile(path.join(root, 'docs/contracts/empty-state.json'), 'utf8'));
// These file/history checks must open their own temporary windows. Only the
// dedicated Explorer tabs smoke may target its explicitly owned tab host.
Object.assign(state.preferences, { folderOpenContainer: 'window', folderRepeat: 'new' });
state.projects = [{ id: 'p', name: '测试项目', description: '', color: 'mint', pinned: true, items: [
  { id: 'source', name: '来源', path: source, kind: 'folder' }, { id: 'target', name: '目标', path: target, kind: 'folder' },
  { id: 'crossTarget', name: '跨盘复制目标', path: crossTarget, kind: 'folder' },
  { id: 'copy', name: 'copy.txt', path: path.join(source, 'copy.txt'), kind: 'file' }, { id: 'move', name: 'move.txt', path: path.join(source, 'move.txt'), kind: 'file' },
] }];
state.preferences.historySources = [{ projectId: 'p', itemId: 'target' }];
await writeFile(path.join(data, 'state.json'), JSON.stringify(state));
for (const name of ['copy', 'move']) await writeFile(path.join(source, `${name}.txt`), name);
const socket = net.createServer(); await new Promise(done => socket.listen(0, '127.0.0.1', done)); const port = socket.address().port; await new Promise(done => socket.close(done));
const env = { ...process.env, LUMA_DATA_DIRECTORY: data, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: `--remote-debugging-port=${port}` };
const host = spawn(exe, ['--startup'], { env, windowsHide: true, stdio: 'ignore' });
const guard = spawn('powershell.exe', ['-NoProfile', '-STA', '-File', path.join(import.meta.dirname, 'ClipboardGuard.ps1')], { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'] });
let guardOutput = ''; guard.stdout.on('data', chunk => { guardOutput += chunk; });
let guardError = ''; guard.stderr.on('data', chunk => { guardError += chunk; });
let browser, ownedSequence;
const evidence = { exe, data, checks: [], result: 'pending' };
const sequence = () => execFileSync('powershell.exe', ['-NoProfile', '-STA', '-File', path.join(import.meta.dirname, 'ClipboardGuard.ps1'), '-Mode', 'sequence'], { encoding: 'utf8', windowsHide: true }).trim();
try {
  await expect.poll(() => guardOutput, { timeout: 10000 }).toContain('ready');
  await expect.poll(async () => { try { return (await fetch(`http://127.0.0.1:${port}/json/version`)).ok; } catch { return false; } }, { timeout: 20000 }).toBe(true);
  browser = await chromium.connectOverCDP(`http://127.0.0.1:${port}`);
  await expect.poll(() => browser.contexts().flatMap(c => c.pages()).some(p => p.url().includes('view=dock'))).toBe(true);
  const page = browser.contexts().flatMap(c => c.pages()).find(p => p.url().includes('view=dock'));
  await page.evaluate(() => {
    window.__rpc = (method, params) => new Promise((resolve, reject) => {
      const id = crypto.randomUUID();
      const timeout = setTimeout(() => reject(new Error(`Timeout: ${method}`)), 30000);
      const callback = event => { const msg = event.data; if (msg.type !== 'response' || msg.id !== id) return; clearTimeout(timeout); window.chrome.webview.removeEventListener('message', callback); msg.ok ? resolve(msg.result) : reject(new Error(msg.error.message)); };
      window.chrome.webview.addEventListener('message', callback); window.chrome.webview.postMessage({ protocol: 1, type: 'request', id, method, params });
    });
  });
  const rpc = (method, params = {}) => page.evaluate(([m, p]) => window.__rpc(m, p), [method, params]);
  for (const operation of ['copy', 'move']) {
    await rpc('clipboard.write', { operation, source: { type: 'saved', projectId: 'p', itemId: operation } });
    ownedSequence = sequence();
    const prepared = await rpc('clipboard.prepare');
    assert.equal(prepared.operation, operation); assert.deepEqual(prepared.names, [`${operation}.txt`]);
    const listing = await rpc('folder.list', { projectId: 'p', itemId: 'target' });
    const result = await rpc('folder.paste', { token: prepared.token, targetProject: 'p', targetItem: 'target', targetFolderId: listing.folderId });
    ownedSequence = sequence();
    assert.equal(result.completed, true, JSON.stringify(result));
    assert.equal(await readFile(path.join(target, `${operation}.txt`), 'utf8'), operation);
    if (operation === 'copy') await access(path.join(source, 'copy.txt')); else await assert.rejects(access(path.join(source, 'move.txt')));
    evidence.checks.push(`Windows clipboard ${operation} roundtrip and actual disk result`);
  }
  await expect.poll(async () => (await rpc('history.list')).entries.length).toBe(2);
  evidence.checks.push('Two clipboard-created files appear in real watched history');
  for (let i = 0; i < 11; i++) await writeFile(path.join(target, `edited-${i}.txt`), 'history cap');
  await expect.poll(async () => (await rpc('history.list')).entries.length).toBe(10);
  const history = await rpc('history.list');
  await rpc('history.remove', { id: history.entries[0].id });
  assert.equal((await rpc('history.list')).entries.length, 9);
  await rpc('history.clear'); assert.equal((await rpc('history.list')).entries.length, 0);
  evidence.checks.push('Real watcher caps at 10 entries; remove and clear update persisted history');
  const sourceListing = await rpc('folder.list', { projectId: 'p', itemId: 'source' });
  const imported = await rpc('folder.resolveReference', { projectId: 'p', itemId: 'source', entryId: sourceListing.entries[0].id });
  assert.equal(imported[0].path, path.join(source, 'copy.txt'));
  evidence.checks.push('Directory capability resolves reference without copying');
  const searched = await rpc('search.query', { query: 'copy.txt', scope: 'shortcuts' });
  const row = searched.results.find(r => r.title === 'copy.txt'); assert(row);
  await rpc('clipboard.write', { operation: 'copy', source: { type: 'search', resultId: row.id } });
  ownedSequence = sequence();
  assert.deepEqual((await rpc('clipboard.prepare')).names, ['copy.txt']);
  await assert.rejects(rpc('clipboard.write', { operation: 'copy', source: { type: 'search', resultId: 'guessed' } }));
  evidence.checks.push('Real search result clipboard action validates opaque capability');
  assert.notEqual(path.parse(source).root.toLowerCase(), path.parse(crossTarget).root.toLowerCase(), 'Cross-volume fixture requires different drives');
  await writeFile(path.join(source, 'copy.txt:Zone.Identifier'), '[ZoneTransfer]\r\nZoneId=3\r\n');
  await rpc('clipboard.write', { operation: 'copy', source: { type: 'saved', projectId: 'p', itemId: 'copy' } });
  ownedSequence = sequence();
  const crossTicket = await rpc('clipboard.prepare');
  const crossListing = await rpc('folder.list', { projectId: 'p', itemId: 'crossTarget' });
  const crossCopy = await rpc('folder.paste', { token: crossTicket.token, targetProject: 'p', targetItem: 'crossTarget', targetFolderId: crossListing.folderId });
  assert.equal(crossCopy.completed, true, JSON.stringify(crossCopy));
  assert.equal(await readFile(path.join(crossTarget, 'copy.txt'), 'utf8'), 'copy');
  assert.equal(await readFile(path.join(crossTarget, 'copy.txt:Zone.Identifier'), 'utf8'), '[ZoneTransfer]\r\nZoneId=3\r\n');
  await access(path.join(source, 'copy.txt'));
  evidence.crossCopy = { sourceDrive: path.parse(source).root, targetDrive: path.parse(crossTarget).root, target: crossTarget };
  evidence.checks.push('Real Windows clipboard cross-volume C-to-G copy preserves bytes, source, and Zone.Identifier');
  await rpc('history.clear');
  await rpc('shell.openItem', { projectId: 'p', itemId: 'source' });
  await expect.poll(async () => (await rpc('history.list')).entries.some(e => e.name === 'source' && e.kind === 'folder' && e.lastOpened)).toBe(true);
  evidence.checks.push('Unwatched saved folder open is recorded with lastOpened');
  const location = await rpc('shell.openLocation', { source: { type: 'saved', projectId: 'p', itemId: 'copy' } });
  assert.equal(location.accepted, true);
  await assert.rejects(rpc('shell.openLocation', { source: { type: 'folder', projectId: 'p', itemId: 'source', entryId: 'guessed' } }));
  await assert.rejects(rpc('shell.openLocation', { source: { type: 'saved', projectId: 'p', itemId: 'copy', path: 'C:\\Windows' } }));
  evidence.checks.push('Containing-directory open accepts saved IDs and rejects forged tokens or JSON paths');
  await writeFile(path.join(source, 'activity.txt'), 'one');
  let from = await rpc('folder.list', { projectId: 'p', itemId: 'source' });
  let to = await rpc('folder.list', { projectId: 'p', itemId: 'target' });
  let moved = await rpc('folder.move', { sourceProject: 'p', sourceItem: 'source', sourceEntryIds: [from.entries.find(e => e.name === 'activity.txt').id], targetProject: 'p', targetItem: 'target', targetFolderId: to.folderId });
  assert.equal(moved.completed, true);
  await new Promise(done => setTimeout(done, 900));
  let activity = (await rpc('history.list')).entries.find(e => e.name === 'activity.txt');
  assert.equal(activity.change, 'moved');
  await access(path.join(target, 'activity.txt')); await assert.rejects(access(path.join(source, 'activity.txt')));
  evidence.checks.push('Cross-directory same-volume real move and post-debounce history preserve moved');
  await writeFile(path.join(target, 'activity.txt'), 'two');
  await expect.poll(async () => (await rpc('history.list')).entries.find(e => e.name === 'activity.txt')?.change).toBe('modified');
  await unlink(path.join(target, 'activity.txt'));
  await expect.poll(async () => (await rpc('history.list')).entries.find(e => e.name === 'activity.txt')?.change).toBe('deleted');
  activity = (await rpc('history.list')).entries.find(e => e.name === 'activity.txt');
  await assert.rejects(rpc('history.open', { id: activity.id, target: 'file' }));
  assert.equal((await rpc('history.open', { id: activity.id, target: 'folder' })).accepted, true);
  evidence.checks.push('Save/delete changes persist; deleted file refuses launch and its containing directory opens');
  await mkdir(path.join(source, '层1', '层2', '层3'), { recursive: true });
  const show = async () => { const signal = spawn(exe, ['--show-dock'], { env, windowsHide: true, stdio: 'ignore' }); await new Promise(done => signal.once('exit', done)); await expect(page.locator('.dock')).toBeVisible(); };
  await show();
  await page.locator('.dock-project').press('ArrowDown');
  await page.locator('.group-column .stack-item[data-item-id="source"]').press('ArrowRight');
  for (const name of ['层1', '层2', '层3']) await page.locator(`.directory-row .stack-item[title="${name}"]`).press('ArrowRight');
  await expect(page.locator('.folder-cascade .folder-column')).toHaveCount(4);
  evidence.checks.push('Real EXE renders four directory levels using fresh native capabilities');
  await page.getByRole('button', { name: '收起面板', exact: true }).click();
  await expect(page.locator('.dock')).toHaveCount(0);
  await show();
  await expect(page.locator('.history-strip')).toBeVisible();
  await expect(page.locator('.stack-panel')).toHaveCount(0);
  await page.locator('.dock-project').press('ArrowDown');
  await expect(page.locator('.folder-cascade .folder-column')).toHaveCount(4);
  evidence.checks.push('Real collapse/reveal defaults to history; explicit entry restores its four-level trail');
  evidence.result = 'passed';
} catch (error) { evidence.result = 'failed'; evidence.error = String(error); process.exitCode = 1; }
finally {
  // Close only Explorer windows inside this run's unique temporary directory.
  execFileSync('powershell.exe', ['-NoProfile', '-Command', `$base='${data.replaceAll("'", "''")}\\'; $shell=New-Object -ComObject Shell.Application; foreach($window in @($shell.Windows())) { try { $uri=[uri]$window.LocationURL; if($uri.IsFile -and $uri.LocalPath.StartsWith($base,[StringComparison]::OrdinalIgnoreCase)) { $window.Quit() } } catch {} }`], { windowsHide: true });
  guard.stdin.end(`${ownedSequence ?? ''}\n`);
  await Promise.race([new Promise(done => guard.once('exit', done)), new Promise(done => setTimeout(done, 5000))]);
  evidence.clipboard = guardOutput.trim().split(/\r?\n/).at(-1); if (guardError) evidence.clipboardError = guardError;
  if (host.exitCode === null) { const shutdown = spawn(exe, ['--shutdown'], { env, windowsHide: true, stdio: 'ignore' }); await new Promise(done => shutdown.once('exit', done)); await Promise.race([new Promise(done => host.once('exit', done)), new Promise(done => setTimeout(done, 3000))]); if (host.exitCode === null) host.kill(); }
  await browser?.close().catch(() => {});
  await writeFile(path.join(data, 'result.json'), JSON.stringify(evidence, null, 2)); console.log(JSON.stringify(evidence, null, 2));
}
