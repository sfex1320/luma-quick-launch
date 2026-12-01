// Actual isolated host + OS hotkey ownership. Never injects input or shows a panel.
import { chromium, expect } from '@playwright/test';
import { spawn, execFileSync } from 'node:child_process';
import { mkdtemp, mkdir, readFile, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import net from 'node:net';
import assert from 'node:assert/strict';
import { assertExecutableIdle } from './assert-executable-idle.mjs';

const root = path.resolve(import.meta.dirname, '../..');
if (!process.env.LUMA_TEST_EXE) throw Error('Explicit isolated executable required');
const exe = path.resolve(process.env.LUMA_TEST_EXE);
if (exe.toLowerCase().startsWith(path.join(root, 'APP').toLowerCase() + path.sep)) throw Error('Resident APP forbidden');
assertExecutableIdle(exe);
const directory = path.resolve(process.env.LUMA_EVIDENCE_DIRECTORY || path.join(root, 'docs/evidence/round42/shortcuts'));
await mkdir(directory, { recursive: true });
const data = await mkdtemp(path.join(tmpdir(), 'luma-shortcut-config-'));
const state = JSON.parse(await readFile(path.join(root, 'docs/contracts/empty-state.json'), 'utf8'));
Object.assign(state.preferences, { activationPlacement: 'top', shortcuts: [], historyEnabled: false });
await writeFile(path.join(data, 'state.json'), JSON.stringify(state));
const socket = net.createServer(); await new Promise(done => socket.listen(0, '127.0.0.1', done));
const port = socket.address().port; await new Promise(done => socket.close(done));
const env = { ...process.env, LUMA_DATA_DIRECTORY: data, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: `--remote-debugging-port=${port}` };
const evidence = { startedAt: new Date().toISOString(), exe, data, checks: [], rendererErrors: [], result: 'pending', scope: 'Actual save/status/OS ownership, no physical input or dock display acceptance' };
const wait = ms => new Promise(done => setTimeout(done, ms));
const probeCtrlU = () => JSON.parse(execFileSync('powershell.exe', ['-NoProfile', '-EncodedCommand', Buffer.from(`
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class LumaOwnedHotkeyProbe {
 [DllImport("user32.dll",SetLastError=true)] public static extern bool RegisterHotKey(IntPtr h,int id,uint m,uint k);
 [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h,int id);
}
'@
$registered=[LumaOwnedHotkeyProbe]::RegisterHotKey([IntPtr]::Zero,912,0x4002,0x55)
$errorCode=if($registered){0}else{[Runtime.InteropServices.Marshal]::GetLastWin32Error()}
try { @{registered=$registered;errorCode=$errorCode}|ConvertTo-Json -Compress }
finally {if($registered){[void][LumaOwnedHotkeyProbe]::UnregisterHotKey([IntPtr]::Zero,912)}}
`, 'utf16le').toString('base64')], { encoding: 'utf8', windowsHide: true, timeout: 10000 }));
let host, browser, page;
const assertHidden = () => {
 const windows = JSON.parse(execFileSync('powershell.exe', ['-NoProfile', '-File', path.join(root, 'native/tests/Inspect-NativeWindow.ps1'), '-TargetProcessId', String(host.pid)], { encoding: 'utf8', windowsHide: true, timeout: 10000 }));
 assert(!windows.some(w => w.Visible && !['Luma Hotzone', 'Luma Activation Cue'].includes(w.Title) && w.RegionType !== 1), 'No interactive own window may be displayed');
};
const rpc = (method, params = {}) => page.evaluate(([method, params]) => new Promise((resolve, reject) => {
 const id = crypto.randomUUID(), webview = window.chrome.webview;
 const timer = setTimeout(() => { webview.removeEventListener('message', callback); reject(Error(`Timeout ${method}`)); }, 15000);
 const callback = event => { const msg = event.data; if (msg.type !== 'response' || msg.id !== id) return;
  clearTimeout(timer); webview.removeEventListener('message', callback); msg.ok ? resolve(msg.result) : reject(Error(msg.error.message)); };
 webview.addEventListener('message', callback); webview.postMessage({ protocol: 1, type: 'request', id, method, params });
}), [method, params]);
async function start() {
 host = spawn(exe, ['--startup'], { env, windowsHide: true, stdio: 'ignore' });
 await expect.poll(async () => { try { return (await fetch(`http://127.0.0.1:${port}/json/version`)).ok; } catch { return false; } }, { timeout: 20000 }).toBe(true);
 browser = await chromium.connectOverCDP(`http://127.0.0.1:${port}`);
 await expect.poll(() => browser.contexts().flatMap(c => c.pages()).some(p => p.url().includes('view=dock'))).toBe(true);
 page = browser.contexts().flatMap(c => c.pages()).find(p => p.url().includes('view=dock'));
 page.on('pageerror', error => evidence.rendererErrors.push(error.message)); assertHidden();
}
async function stop() {
 const stopping = spawn(exe, ['--shutdown'], { env, windowsHide: true, stdio: 'ignore' });
 const code = await new Promise((done, reject) => { stopping.once('exit', done); stopping.once('error', reject); });
 assert.equal(code, 0); await expect.poll(() => host.exitCode, { timeout: 10000 }).toBe(0);
 await browser?.close(); browser = null;
}
try {
 evidence.initialOwnership = probeCtrlU();
 if (!evidence.initialOwnership.registered) throw Error(`Ctrl+U already occupied before fixture (error ${evidence.initialOwnership.errorCode}); no user binding overridden`);
 await start();
 assert.deepEqual((await rpc('shortcut.getStatus')).bindings, []); evidence.checks.push('Empty saved state contains no fabricated Ctrl+U binding');
 let saved = await rpc('app.getState'); saved.preferences.shortcuts = [{ id: 'ctrl-u-dock', code: 'KeyU', ctrl: true, alt: false, shift: false, scope: 'global', action: 'dock' }];
 saved = await rpc('app.saveState', { state: saved, expectedRevision: saved.revision });
 assert.deepEqual(saved.preferences.shortcuts, JSON.parse(await readFile(path.join(data, 'state.json'), 'utf8')).preferences.shortcuts);
 const status = (await rpc('shortcut.getStatus')).bindings.find(b => b.id === 'ctrl-u-dock'); assert.equal(status.registered, true);
 evidence.boundOwnership = probeCtrlU(); assert.equal(evidence.boundOwnership.registered, false); assert.equal(evidence.boundOwnership.errorCode, 1409);
 evidence.checks.push('Actual native save persists Ctrl+U; registered host owns the OS chord'); assertHidden();
 await stop(); await start();
 assert.equal((await rpc('shortcut.getStatus')).bindings.find(b => b.id === 'ctrl-u-dock').registered, true);
 evidence.checks.push('Restarted isolated host restores the saved global Ctrl+U registration');
 saved = await rpc('app.getState'); saved.preferences.shortcuts = [];
 await rpc('app.saveState', { state: saved, expectedRevision: saved.revision });
 assert.deepEqual((await rpc('shortcut.getStatus')).bindings, []); evidence.releasedOwnership = probeCtrlU(); assert.equal(evidence.releasedOwnership.registered, true);
 evidence.checks.push('Deleting binding unregisters Ctrl+U immediately and releases OS ownership');
 await stop(); await start(); assert.deepEqual((await rpc('app.getState')).preferences.shortcuts, []);
 assert.deepEqual((await rpc('shortcut.getStatus')).bindings, []); assertHidden();
 evidence.checks.push('Deleted binding stays deleted after another real restart');
 assert.deepEqual(evidence.rendererErrors, []); await stop(); evidence.checks.push('All isolated shutdowns exit 0 without showing an interactive window');
 evidence.result = 'passed';
} catch (error) { evidence.result = 'failed'; evidence.error = String(error.stack || error); process.exitCode = 1; }
finally {
 if (host && host.exitCode === null) { try { await stop(); } catch { host.kill(); } }
 await browser?.close(); evidence.endedAt = new Date().toISOString();
 await writeFile(path.join(directory, 'shortcut-config-smoke.json'), JSON.stringify(evidence, null, 2)); console.log(JSON.stringify(evidence, null, 2));
}
