// Real final EXE, background bridge and disk IO only. No clipboard, Shell launch, or input automation.
import { chromium, expect } from '@playwright/test';
import { spawn } from 'node:child_process';
import { access, copyFile, mkdir, mkdtemp, readFile, unlink, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import net from 'node:net';
import assert from 'node:assert/strict';
import { assertExecutableIdle } from './assert-executable-idle.mjs';

const root = path.resolve(import.meta.dirname, '../..');
const verification = path.join(root, 'releases', 'build-bc13ca509c894091b942ebbce93903a3', 'verification');
const expectedExe = path.join(verification, 'luma-quick-launch-0.4.9-win-x64', 'Luma.exe');
if (!process.env.LUMA_TEST_EXE || path.resolve(process.env.LUMA_TEST_EXE).toLowerCase() !== expectedExe.toLowerCase())
  throw new Error('LUMA_TEST_EXE must name the exact isolated 0.4.9 verification EXE');
const exe = expectedExe;
await access(exe);
assertExecutableIdle(exe);

const data = await mkdtemp(path.join(tmpdir(), 'luma-round26-bg-'));
const source = path.join(data, 'source');
const target = await mkdtemp(path.join(root, 'releases', 'round26-background-fixture-'));
const evidencePath = path.join(verification, 'twentysixth-background-smoke.json');
const hostLogPath = path.join(verification, 'twentysixth-background-host.log');
const evidence = { exe, sourceDrive: path.parse(source).root, targetDrive: path.parse(target).root, checks: [], result: 'pending' };
if (evidence.sourceDrive.toLowerCase() === evidence.targetDrive.toLowerCase()) throw new Error('This check requires distinct C and G volumes');
await mkdir(source);
await mkdir(path.join(source, 'tree', 'nested'), { recursive: true });
await mkdir(path.join(target, 'moved'));
await mkdir(path.join(target, 'level1', 'level2', 'level3', 'level4'), { recursive: true });
await writeFile(path.join(source, 'cross.txt'), 'cross-volume bytes');
await writeFile(path.join(source, 'tree', 'nested', 'child.txt'), 'nested cross-volume bytes');
await writeFile(path.join(source, 'tree', 'nested', 'child.txt:Zone.Identifier'), '[ZoneTransfer]\r\nZoneId=3\r\n');
await writeFile(path.join(target, 'same.txt'), 'same-volume move bytes');
const state = JSON.parse(await readFile(path.join(root, 'docs', 'contracts', 'empty-state.json'), 'utf8'));
state.projects = [{ id: 'p', name: '后台检查', description: '', color: 'mint', pinned: true, items: [
  { id: 'crossFile', name: 'cross.txt', path: path.join(source, 'cross.txt'), kind: 'file' },
  { id: 'crossTree', name: 'tree', path: path.join(source, 'tree'), kind: 'folder' },
  { id: 'target', name: 'G target', path: target, kind: 'folder' },
] }];
state.preferences.historySources = [{ projectId: 'p', itemId: 'target' }];
await writeFile(path.join(data, 'state.json'), JSON.stringify(state));

const socket = net.createServer();
await new Promise(resolve => socket.listen(0, '127.0.0.1', resolve));
const port = socket.address().port;
await new Promise(resolve => socket.close(resolve));
const env = { ...process.env, LUMA_DATA_DIRECTORY: data, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: `--remote-debugging-port=${port}` };
const host = spawn(exe, ['--startup'], { env, windowsHide: true, stdio: 'ignore' });
let browser;
try {
  await expect.poll(async () => { try { return (await fetch(`http://127.0.0.1:${port}/json/version`)).ok; } catch { return false; } }, { timeout: 20000 }).toBe(true);
  browser = await chromium.connectOverCDP(`http://127.0.0.1:${port}`);
  await expect.poll(() => browser.contexts().flatMap(context => context.pages()).some(page => page.url().includes('view=dock'))).toBe(true);
  const page = browser.contexts().flatMap(context => context.pages()).find(page => page.url().includes('view=dock'));
  await page.evaluate(() => {
    window.__backgroundRpc = (method, params) => new Promise((resolve, reject) => {
      const id = crypto.randomUUID();
      const timeout = setTimeout(() => reject(new Error(`Timeout: ${method}`)), 30000);
      const callback = event => {
        const message = event.data;
        if (message.type !== 'response' || message.id !== id) return;
        clearTimeout(timeout); window.chrome.webview.removeEventListener('message', callback);
        message.ok ? resolve(message.result) : reject(new Error(message.error.message));
      };
      window.chrome.webview.addEventListener('message', callback);
      window.chrome.webview.postMessage({ protocol: 1, type: 'request', id, method, params });
    });
  });
  const rpc = (method, params = {}) => page.evaluate(([name, args]) => window.__backgroundRpc(name, args), [method, params]);
  const targetListing = () => rpc('folder.list', { projectId: 'p', itemId: 'target' });
  for (const [item, name] of [['crossFile', 'cross.txt'], ['crossTree', 'tree']]) {
    const listing = await targetListing();
    const result = await rpc('folder.transfer', { operation: 'copy', targetProject: 'p', targetItem: 'target', targetFolderId: listing.folderId,
      sourceProject: 'p', sourceItem: item });
    assert.equal(result.completed, true, JSON.stringify(result));
    await access(path.join(target, name));
  }
  assert.equal(await readFile(path.join(target, 'cross.txt'), 'utf8'), 'cross-volume bytes');
  assert.equal(await readFile(path.join(target, 'tree', 'nested', 'child.txt'), 'utf8'), 'nested cross-volume bytes');
  assert.equal(await readFile(path.join(target, 'tree', 'nested', 'child.txt:Zone.Identifier'), 'utf8'), '[ZoneTransfer]\r\nZoneId=3\r\n');
  assert.equal(await readFile(path.join(source, 'cross.txt'), 'utf8'), 'cross-volume bytes');
  assert.equal(await readFile(path.join(source, 'tree', 'nested', 'child.txt'), 'utf8'), 'nested cross-volume bytes');
  evidence.checks.push('Real C-to-G saved-ID copy preserves file, nested folder, named stream, and C source');

  let listing = await targetListing();
  const sourceId = listing.entries.find(entry => entry.name === 'same.txt')?.id;
  const destinationId = listing.entries.find(entry => entry.name === 'moved')?.id;
  assert(sourceId && destinationId);
  const moved = await rpc('folder.move', { sourceProject: 'p', sourceItem: 'target', sourceEntryIds: [sourceId],
    targetProject: 'p', targetItem: 'target', targetFolderId: destinationId });
  assert.equal(moved.completed, true, JSON.stringify(moved));
  assert.equal(await readFile(path.join(target, 'moved', 'same.txt'), 'utf8'), 'same-volume move bytes');
  await assert.rejects(access(path.join(target, 'same.txt')));
  evidence.checks.push('Real same-volume move uses bound source and destination tokens');

  listing = await targetListing();
  let currentId = listing.entries.find(entry => entry.name === 'level1')?.id;
  assert(currentId);
  for (let level = 1; level <= 4; level++) {
    const next = await rpc('folder.list', { projectId: 'p', itemId: 'target', folderId: currentId });
    assert.equal(next.name, `level${level}`);
    if (level < 4) currentId = next.entries.find(entry => entry.name === `level${level + 1}`)?.id;
    if (level < 4) assert(currentId);
  }
  evidence.checks.push('Real folder.list resolves four nested levels with fresh native capabilities');

  await expect.poll(async () => (await rpc('history.list')).entries.some(entry => entry.name === 'cross.txt')).toBe(true);
  let activity = (await rpc('history.list')).entries.find(entry => entry.name === 'cross.txt');
  assert(activity && activity.kind === 'file');
  assert.equal(Object.hasOwn(activity, 'fullPath'), false);
  assert.equal(Object.hasOwn(activity, 'path'), false);
  await new Promise(resolve => setTimeout(resolve, 2200)); // Native-commit watcher suppression expires before external save.
  await writeFile(path.join(target, 'cross.txt'), 'saved bytes');
  await expect.poll(async () => (await rpc('history.list')).entries.find(entry => entry.name === 'cross.txt')?.change).toBe('modified');
  await unlink(path.join(target, 'cross.txt'));
  await expect.poll(async () => (await rpc('history.list')).entries.find(entry => entry.name === 'cross.txt')?.change).toBe('deleted');
  activity = (await rpc('history.list')).entries.find(entry => entry.name === 'cross.txt');
  assert(activity && activity.kind === 'file');
  assert.equal(Object.hasOwn(activity, 'fullPath'), false);
  evidence.checks.push('Real watched save and delete create a tombstone without exposing paths');
  evidence.result = 'passed';
} catch (error) {
  evidence.result = 'failed'; evidence.error = String(error); process.exitCode = 1;
} finally {
  if (host.exitCode === null) {
    const shutdown = spawn(exe, ['--shutdown'], { env, windowsHide: true, stdio: 'ignore' });
    await new Promise(resolve => shutdown.once('exit', resolve));
    await Promise.race([new Promise(resolve => host.once('exit', resolve)), new Promise(resolve => setTimeout(resolve, 3000))]);
    if (host.exitCode === null) host.kill();
  }
  await browser?.close().catch(() => {});
  const hostLog = path.join(data, 'logs', `host-${new Date().toISOString().slice(0, 10).replaceAll('-', '')}.log`);
  try { await copyFile(hostLog, hostLogPath); evidence.hostLog = hostLogPath; } catch { evidence.hostLog = 'unavailable'; }
  // Keep isolated fixtures for inspection. Automatic review may block recursive cleanup,
  // and WebView2 can keep its lockfile briefly after the host exits.
  evidence.retainedFixtures = { data, target };
  await writeFile(evidencePath, JSON.stringify(evidence, null, 2));
  console.log(JSON.stringify(evidence, null, 2));
}
