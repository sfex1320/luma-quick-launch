// Actual formal-package WebView bridge. Read-only status and invalid requests only.
import { chromium, expect } from '@playwright/test';
import { spawn, execFileSync } from 'node:child_process';
import { mkdtemp, mkdir, readFile, writeFile, realpath, lstat, access } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { createHash } from 'node:crypto';
import path from 'node:path';
import net from 'node:net';
import assert from 'node:assert/strict';
import { assertExecutableIdle } from './assert-executable-idle.mjs';

const root = path.resolve(import.meta.dirname, '../..');
if (!process.env.LUMA_TEST_EXE || !process.env.LUMA_FORMAL_DLL_SHA256 || !process.env.LUMA_EVIDENCE_DIRECTORY) throw Error('Explicit isolated executable, formal DLL hash and evidence directory required');
const exe = await realpath(process.env.LUMA_TEST_EXE);
assert(!exe.toLowerCase().startsWith(path.join(root, 'APP').toLowerCase() + path.sep), 'Resident APP forbidden');
for (let part = path.resolve(process.env.LUMA_TEST_EXE);;) {
  assert(!(await lstat(part)).isSymbolicLink(), 'Reparse/symlink executable path forbidden');
  const parent = path.dirname(part); if (parent === part) break; part = parent;
}
const hash = bytes => createHash('sha256').update(bytes).digest('hex').toUpperCase();
const dll = path.join(path.dirname(exe), 'Luma.dll');
assert.match(process.env.LUMA_FORMAL_DLL_SHA256, /^[a-fA-F0-9]{64}$/);
assert.equal(hash(await readFile(dll)), process.env.LUMA_FORMAL_DLL_SHA256.toUpperCase());
const buildInfo = JSON.parse(await readFile(path.join(path.dirname(exe), 'build-info.json'), 'utf8'));
assert.equal(buildInfo.version, process.env.LUMA_TEST_VERSION ?? '0.8.0'); assert.equal(buildInfo.platform, 'win-x64');
assertExecutableIdle(exe);
const directory = path.resolve(process.env.LUMA_EVIDENCE_DIRECTORY); await mkdir(directory, { recursive: true });
const data = await mkdtemp(path.join(tmpdir(), 'luma-r48-desktop-bridge-'));
const state = JSON.parse(await readFile(path.join(root, 'docs/contracts/empty-state.json'), 'utf8'));
Object.assign(state.preferences, { edgeActivationMode: 'shortcut', historyEnabled: false, shortcuts: [] });
const stateBytes = JSON.stringify(state); await writeFile(path.join(data, 'state.json'), stateBytes);
const socket = net.createServer(); await new Promise(done => socket.listen(0, '127.0.0.1', done));
const port = socket.address().port; await new Promise(done => socket.close(done));
const env = { ...process.env, LUMA_DATA_DIRECTORY: data, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: `--remote-debugging-port=${port}` };
const evidence = { atUtc: new Date().toISOString(), exe, data, buildInfo, dllSha256: hash(await readFile(dll)), result: 'pending', checks: [], rendererErrors: [], scope: 'Read-only desktop.getStatus and strictly invalid mutations; no original-icon positioning or valid category saves' };
let host, browser, page;
const exit = child => new Promise((resolve, reject) => {
  if (child.exitCode !== null) return resolve(child.exitCode);
  const timer = setTimeout(() => reject(Error(`Owned process ${child.pid} did not exit`)), 15000);
  child.once('exit', code => { clearTimeout(timer); resolve(code); }); child.once('error', error => { clearTimeout(timer); reject(error); });
});
const rpc = (method, params = {}) => page.evaluate(([method, params]) => new Promise((resolve, reject) => {
  const id = crypto.randomUUID(), webview = window.chrome.webview;
  const timer = setTimeout(() => { webview.removeEventListener('message', callback); reject(Error(`Timeout ${method}`)); }, 15000);
  const callback = event => { const message = event.data; if (message.type !== 'response' || message.id !== id) return;
    clearTimeout(timer); webview.removeEventListener('message', callback); resolve(message); };
  webview.addEventListener('message', callback); webview.postMessage({ protocol: 1, type: 'request', id, method, params });
}), [method, params]);
const assertHidden = () => {
  const windows = JSON.parse(execFileSync('powershell.exe', ['-NoProfile', '-File', path.join(import.meta.dirname, 'Inspect-NativeWindow.ps1'), '-TargetProcessId', String(host.pid)], { encoding: 'utf8', windowsHide: true, timeout: 10000 }));
  assert(!windows.some(w => w.Visible && !['Luma Hotzone', 'Luma Activation Cue'].includes(w.Title) && w.RegionType !== 1), 'Own host stays hidden');
  assert(!windows.some(w => w.Title.startsWith('Luma Taskbar Entry')), 'Retired taskbar entry absent');
  return windows;
};
async function stop() {
  if (host && host.exitCode === null) {
    assert.equal(await exit(spawn(exe, ['--shutdown'], { env, windowsHide: true, stdio: 'ignore' })), 0);
    assert.equal(await exit(host), 0);
  }
}
try {
  host = spawn(exe, ['--startup'], { env, windowsHide: true, stdio: 'ignore' }); evidence.pid = host.pid;
  await expect.poll(async () => { try { return (await fetch(`http://127.0.0.1:${port}/json/version`)).ok; } catch { return false; } }, { timeout: 20000 }).toBe(true);
  browser = await chromium.connectOverCDP(`http://127.0.0.1:${port}`);
  await expect.poll(() => browser.contexts().flatMap(c => c.pages()).some(p => p.url().includes('view=dock'))).toBe(true);
  page = browser.contexts().flatMap(c => c.pages()).find(p => p.url().includes('view=dock'));
  page.on('pageerror', error => evidence.rendererErrors.push(error.message)); evidence.windows = assertHidden();
  const first = await rpc('desktop.getStatus'); assert.equal(first.ok, true); assert.equal(first.result.available, true, first.result.message);
  evidence.statusBefore = first.result;
  assert.equal(first.result.saveAccepted, false); assert.equal(first.result.revision, 0); assert.equal(first.result.restoreTime, null);
  assert(first.result.entries.length > 0); assert.equal(new Set(first.result.entries.map(e => e.id)).size, first.result.entries.length);
  assert(first.result.entries.every(e => typeof e.detectedCategory === 'string' && typeof e.overridden === 'boolean'));
  assert.equal(first.result.categoryCount, 6);
  assert.equal(first.result.selectionMode, 'fixed'); assert.equal(first.result.allowCrossScreen, false);
  assert.equal(first.result.populationCoverageVerified, false);
  assert(first.result.catalogProductCount > 0 && first.result.catalogProductCount <= 4096);
  assert(first.result.catalogBytes > 0 && first.result.catalogBytes <= 1048576);
  assert(first.result.entries.every(e => typeof e.purposeId === 'string' && typeof e.purposeName === 'string' && typeof e.recognitionSource === 'string'));
  const movable = first.result.entries.filter(e => !e.system);
  assert.equal(first.result.groups.length, Math.min(6, movable.length));
  assert.equal(new Set(first.result.groups.map(g => g.id)).size, first.result.groups.length);
  for (const group of first.result.groups) {
    assert.equal(typeof group.id, 'string'); assert(group.id.length > 0); assert.equal(typeof group.name, 'string');
    assert(Number.isInteger(group.count) && group.count > 0);
    assert.equal(movable.filter(e => e.groupId === group.id).length, group.count);
  }
  assert(first.result.entries.every(e => typeof e.groupId === 'string' && (e.system ? e.groupId === '' : first.result.groups.some(g => g.id === e.groupId))));
  evidence.checks.push('Actual formal host returns real desktop inventory with effective/detected categories');
  evidence.checks.push('Adaptive default six groups assign every non-system file/folder/app exactly once and contain no empty groups');
  const invalid = [
    ['desktop.getStatus', { extra: true }], ['desktop.organize', {}],
    ['desktop.organize', { disableAutoArrange: 'false' }], ['desktop.organize', { disableAutoArrange: false, extra: true }],
    ['desktop.restore', { extra: true }],
    ['desktop.saveCategories', { expectedRevision: -1, overrides: [] }],
    ['desktop.saveCategories', { expectedRevision: 0, overrides: [{ id: 'a', category: 'system' }] }],
    ['desktop.saveCategories', { expectedRevision: 0, overrides: [{ id: 'a\u0000', category: 'coding' }] }],
    ['desktop.saveCategories', { expectedRevision: 0, overrides: [{ id: 'a', category: 'coding' }, { id: 'a', category: 'design' }] }],
    ['desktop.saveCategories', { expectedRevision: 0, overrides: [], extra: true }],
    ['desktop.saveOptions', {}], ['desktop.saveOptions', null],
    ['desktop.saveOptions', { expectedRevision: 0 }], ['desktop.saveOptions', { categoryCount: 6 }],
    ['desktop.saveOptions', { expectedRevision: -1, categoryCount: 6 }],
    ['desktop.saveOptions', { expectedRevision: 1.5, categoryCount: 6 }],
    ['desktop.saveOptions', { expectedRevision: '0', categoryCount: 6 }],
    ['desktop.saveOptions', { expectedRevision: 0, categoryCount: 0 }],
    ['desktop.saveOptions', { expectedRevision: 0, categoryCount: 13 }],
    ['desktop.saveOptions', { expectedRevision: 0, categoryCount: 1.5 }],
    ['desktop.saveOptions', { expectedRevision: 0, categoryCount: '6' }],
    ['desktop.saveOptions', { expectedRevision: 0, categoryCount: 6, extra: true }],
    ['desktop.saveOptions', { expectedRevision: 0, categoryCount: 6, selectionMode: 'automatic' }],
    ['desktop.saveOptions', { expectedRevision: 0, categoryCount: 6, allowCrossScreen: true }],
    ['desktop.saveOptions', { expectedRevision: 0, categoryCount: 6, selectionMode: 'wrong', allowCrossScreen: true }],
    ['desktop.saveOptions', { expectedRevision: 0, categoryCount: 6, selectionMode: 'automatic', allowCrossScreen: 'true' }],
  ];
  for (const [method, params] of invalid) {
    const response = await rpc(method, params); assert.equal(response.ok, false); assert.equal(response.error.code, 'INVALID_REQUEST');
    evidence.checks.push(`${method}: rejected ${JSON.stringify(params)}`);
  }
  const after = await rpc('desktop.getStatus'); assert.equal(after.ok, true); assert.equal(after.result.available, true, after.result.message);
  evidence.statusAfter = after.result;
  assert.equal(after.result.revision, 0); assert.equal(after.result.restoreTime, null); assert.equal(after.result.lastResult, null);
  assert.equal(after.result.categoryCount, 6);
  assert.equal(await readFile(path.join(data, 'state.json'), 'utf8'), stateBytes);
  await assert.rejects(access(path.join(data, 'desktop-organizer.json')), error => error.code === 'ENOENT');
  evidence.checks.push('Invalid requests leave isolated state/categories/undo untouched'); assertHidden();
  const automatic = await rpc('desktop.saveOptions', { expectedRevision: 0, categoryCount: 6, selectionMode: 'automatic', allowCrossScreen: true });
  assert.equal(automatic.ok, true); assert.equal(automatic.result.saveAccepted, true);
  assert.equal(automatic.result.selectionMode, 'automatic'); assert.equal(automatic.result.allowCrossScreen, true);
  assert.equal(automatic.result.restoreTime, null); assert.equal(automatic.result.populationCoverageVerified, false);
  assert.equal(automatic.result.groups.reduce((sum,g) => sum+g.count,0), movable.length);
  const savedBytes = await readFile(path.join(data, 'desktop-organizer.json'));
  const stale = await rpc('desktop.saveOptions', { expectedRevision: 0, categoryCount: 3, selectionMode: 'fixed', allowCrossScreen: false });
  assert.equal(stale.result.saveAccepted, false); assert.equal(stale.result.selectionMode, 'automatic');
  assert.deepEqual(await readFile(path.join(data, 'desktop-organizer.json')), savedBytes);
  const legacy = await rpc('desktop.saveOptions', { expectedRevision: 1, categoryCount: 3 });
  assert.equal(legacy.result.saveAccepted, true); assert.equal(legacy.result.selectionMode, 'automatic'); assert.equal(legacy.result.allowCrossScreen, true);
  const fixed = await rpc('desktop.saveOptions', { expectedRevision: 2, categoryCount: 6, selectionMode: 'fixed', allowCrossScreen: false });
  assert.equal(fixed.result.saveAccepted, true); assert.equal(fixed.result.groups.length, Math.min(6, movable.length));
  assert.equal(await readFile(path.join(data, 'state.json'), 'utf8'), stateBytes);
  evidence.checks.push('Automatic/cross options save only isolated store, stale CAS rejects, legacy save retains both flags, fixed restores six groups');
  evidence.scope += '; valid option CAS saves in isolated store, no desktop coordinate writes';
  await stop(); evidence.exitCode = host.exitCode; assert.deepEqual(evidence.rendererErrors, []);
  assert.equal(hash(await readFile(dll)), evidence.dllSha256); evidence.checks.push('Renderer errors empty, own host exits 0, formal DLL bytes unchanged');
  evidence.result = 'passed';
} catch (error) { evidence.result = 'failed'; evidence.error = String(error.stack ?? error); process.exitCode = 1; }
finally {
  try { await stop(); } catch (error) { evidence.cleanupError = String(error); process.exitCode = 1; evidence.result = 'failed'; }
  await browser?.close(); evidence.endedAtUtc = new Date().toISOString();
  await writeFile(path.join(directory, 'desktop-organizer-smoke.json'), JSON.stringify(evidence, null, 2)); console.log(JSON.stringify(evidence, null, 2));
}
