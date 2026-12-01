// Real isolated EXE, native bridge, production WebView, and inert argument receiver.
// Never controls the physical pointer, opens user applications, or touches user state.
import { chromium, expect } from '@playwright/test';
import { spawn, execFileSync } from 'node:child_process';
import { mkdtemp, mkdir, writeFile, readFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import net from 'node:net';
import assert from 'node:assert/strict';
import { assertExecutableIdle } from './assert-executable-idle.mjs';

const root = path.resolve(import.meta.dirname, '../..');
if (!process.env.LUMA_TEST_EXE) throw new Error('Explicit isolated LUMA_TEST_EXE required');
const exe = path.resolve(process.env.LUMA_TEST_EXE);
if (exe.toLowerCase().startsWith(path.join(root, 'APP').toLowerCase() + path.sep)) throw new Error('Resident APP forbidden');
assertExecutableIdle(exe);
const evidenceDirectory = path.resolve(process.env.LUMA_EVIDENCE_DIRECTORY || path.join(root, 'docs/evidence/round28'));
await mkdir(evidenceDirectory, { recursive: true });
const data = await mkdtemp(path.join(tmpdir(), 'luma-actions-smoke-'));
const fixture = path.join(data, 'InertReceiver.exe'), received = path.join(data, 'received.txt');
execFileSync('powershell.exe', ['-NoProfile', '-File', path.join(import.meta.dirname, 'Build-ActionFixture.ps1'), '-OutputPath', fixture], { windowsHide: true, timeout: 30000 });
const folder = path.join(data, 'watched'); await mkdir(folder);
const files = ['first.txt', 'second.txt', 'cancelled.txt'].map(name => path.join(folder, name));
for (const file of files) await writeFile(file, 'isolated fixture');
const ref = itemId => ({ projectId: 'p', itemId });
const graph = (id, steps) => {
  const nodes = [{ id: 'start', kind: 'start' }, ...steps, { id: 'end', kind: 'end' }].map((node, index) => ({ x: index * 180, y: 0, ...node }));
  return { id, name: id, description: 'Real isolated native bridge fixture', color: 'mint', pinned: false, nodes,
    edges: nodes.slice(1).map((node, index) => ({ id: `e${index}`, source: nodes[index].id, target: node.id })) };
};
const open = (id, file) => ({ id, kind: 'openWith', app: ref('app'), files: [ref(file)] });
const state = JSON.parse(await readFile(path.join(root, 'docs/contracts/empty-state.json'), 'utf8'));
state.projects = [{ id: 'p', name: 'Fixture', description: '', color: 'mint', pinned: false, items: [
  { id: 'app', name: 'Inert receiver', path: fixture, kind: 'app' },
  { id: 'folder', name: 'Watched', path: folder, kind: 'folder' },
  ...files.map((file, i) => ({ id: `f${i}`, name: path.basename(file), path: file, kind: 'file' })),
] }];
state.preferences.historyEnabled = false;
state.preferences.edgeActivationMode = 'shortcut'; // No test hotzone may react to the user's pointer.
state.preferences.edgeCollapseMode = 'click';
state.preferences.collapseOnOutsideClick = false; // Unrelated action regression: user clicks must not hide this owned fixture.
state.preferences.hoverReopensClosing = false;
state.preferences.historySources = [ref('folder')];
state.actions = [graph('sequence', [open('first', 'f0'), { id: 'delay', kind: 'delay', delayMs: 800 }, open('second', 'f1')]),
  graph('cancel', [{ id: 'delay', kind: 'delay', delayMs: 1400 }, open('never', 'f2')])];
for (const [id, cancellation] of [['custom',false],['custom-cancel',true]]) {
 const privateRef = targetId => ({actionId:id,targetId});
 const step = (nodeId, fileId, beforeDelayMs=0) => ({id:nodeId,kind:'openWith',app:privateRef('app'),files:[privateRef(fileId)],beforeDelayMs});
 const custom = graph(id,cancellation?[step('never','f2',1400)]:[step('first','f0'),step('second','f1',800)]);
 custom.pinned=!cancellation;custom.customTargets=state.projects[0].items.filter(i=>['app','f0','f1','f2'].includes(i.id));
 state.actions.push(custom);
}
state.actions[0].edges.push({ id: 'direct', source: 'start', target: 'end' });
state.actions[0].nodes.reverse(); // Creation/storage order must not control the runtime summary.
await writeFile(path.join(data, 'state.json'), JSON.stringify(state));
const socket = net.createServer(); await new Promise(done => socket.listen(0, '127.0.0.1', done));
const port = socket.address().port; await new Promise(done => socket.close(done));
const env = { ...process.env, LUMA_DATA_DIRECTORY: data, LUMA_ACTION_FIXTURE_LOG: received,
  WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS: `--remote-debugging-port=${port}` };
const foreground = () => JSON.parse(execFileSync('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', `
Add-Type 'using System; using System.Runtime.InteropServices; public static class ForegroundReader { [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow(); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint p); }'
$window=[ForegroundReader]::GetForegroundWindow(); [uint32]$processId=0
[void][ForegroundReader]::GetWindowThreadProcessId($window,[ref]$processId)
@{window=$window.ToInt64();processId=$processId;processName=(Get-Process -Id $processId -ErrorAction SilentlyContinue).ProcessName} | ConvertTo-Json -Compress
`], { encoding: 'utf8', windowsHide: true, timeout: 10000 }));
const beforeForeground = foreground();
const host = spawn(exe, ['--startup'], { env, windowsHide: true, stdio: 'ignore' });
const evidence = { exe, data, hostPid: host.pid, startedAt: new Date().toISOString(), checks: [], rendererErrors: [], result: 'pending',
  beforeForeground, scope: 'Actual native EXE + inert app; no Adobe/Explorer/physical pointer acceptance' };
const wait = ms => new Promise(done => setTimeout(done, ms));
const inspectWindows = () => JSON.parse(execFileSync('powershell.exe', ['-NoProfile', '-File', path.join(import.meta.dirname, 'Inspect-NativeWindow.ps1'),
  '-TargetProcessId', String(host.pid)], { encoding: 'utf8', windowsHide: true, timeout: 10000 }));
const assertHidden = snapshot => assert(!snapshot.some(w => w.Visible && !['Luma Hotzone','Luma Activation Cue'].includes(w.Title) && w.RegionType !== 1), 'Test must never show a native panel');
let browser;
const lines = async () => { try { return (await readFile(received, 'utf8')).trim().split(/\r?\n/).filter(Boolean); } catch { return []; } };
try {
  await expect.poll(async () => { try { return (await fetch(`http://127.0.0.1:${port}/json/version`)).ok; } catch { return false; } }, { timeout: 20000 }).toBe(true);
  browser = await chromium.connectOverCDP(`http://127.0.0.1:${port}`);
  await expect.poll(() => browser.contexts().flatMap(c => c.pages()).some(p => p.url().includes('view=dock'))).toBe(true);
  const page = browser.contexts().flatMap(c => c.pages()).find(p => p.url().includes('view=dock'));
  evidence.startupWindows = inspectWindows(); assertHidden(evidence.startupWindows);
  const cues=evidence.startupWindows.filter(w=>w.Title==='Luma Activation Cue'&&w.Visible);
  assert(cues.length>0,'Actual activation cue initialized');
  for(const cue of cues){
    assert(cue.InputTransparent&&cue.NoActivate,'Cue must neither intercept input nor activate');
    const zone=evidence.startupWindows.find(w=>w.Title==='Luma Hotzone'&&w.Bounds.Top===cue.Bounds.Top&&Math.abs((w.Bounds.Left+w.Bounds.Right)-(cue.Bounds.Left+cue.Bounds.Right))<=2);
    assert(zone,'Cue must align with its physical hotspot');
    assert(Math.abs((cue.Bounds.Right-cue.Bounds.Left)-116*(zone.Bounds.Right-zone.Bounds.Left)/state.preferences.width)<=2,'Cue must track the monitor scale');
  }
  evidence.checks.push('Real per-monitor cue HWNDs are input-transparent/non-activating and aligned at the actual physical monitor scale');
  evidence.startupForeground = foreground(); assert.notEqual(evidence.startupForeground.processId, host.pid);
  const secondStartup = spawn(exe, ['--startup'], { env, windowsHide: true, stdio: 'ignore' });
  const secondExit = await Promise.race([new Promise((done, reject) => { secondStartup.once('exit', done); secondStartup.once('error', reject); }), wait(10000).then(() => 'timeout')]);
  if (secondExit === 'timeout') secondStartup.kill();
  assert.equal(secondExit, 0); assert.equal(host.exitCode, null); assertHidden(inspectWindows());
  evidence.checks.push('Repeated --startup exits without activating or replacing the isolated resident host');
  page.on('pageerror', error => evidence.rendererErrors.push(String(error)));
  async function installRpc() {
    await page.evaluate(() => {
      window.__actionEvents = [];
      window.chrome.webview.addEventListener('message', e => { if (e.data.event === 'action.changed') window.__actionEvents.push(e.data.data); });
      window.__rpc = (method, params, requestId) => new Promise((resolve, reject) => {
        const id = requestId ?? crypto.randomUUID();
        const timeout = setTimeout(() => { window.chrome.webview.removeEventListener('message', callback); reject(new Error(`Timeout: ${method}`)); }, 30000);
        const callback = event => { const msg = event.data; if (msg.type !== 'response' || msg.id !== id) return;
          clearTimeout(timeout); window.chrome.webview.removeEventListener('message', callback);
          msg.ok ? resolve(msg.result) : reject(new Error(`${msg.error.code}: ${msg.error.message}`)); };
        window.chrome.webview.addEventListener('message', callback);
        window.chrome.webview.postMessage({ protocol: 1, type: 'request', id, method, params });
      });
    });
  }
  await installRpc();
  const rpc = (method, params = {}, id) => page.evaluate(([m, p, i]) => window.__rpc(m, p, i), [method, params, id]);
  const finish = async run => { await expect.poll(async () => (await rpc('action.getRun', { runId: run.runId })).status, { timeout: 15000 }).not.toBe('running'); return rpc('action.getRun', { runId: run.runId }); };
  const current = await rpc('app.getState'); assert.equal(current.schemaVersion, 1);
  await rpc('app.saveState', { state: current, expectedRevision: current.revision });
  await wait(250); assert.deepEqual(await lines(), []);
  evidence.checks.push('Saving the graph performs no application execution');
  const capabilities = await rpc('action.getCapabilities'); assert(capabilities.apps.some(a => a.itemId === 'app' && a.openWith));assert(capabilities.apps.some(a=>a.actionId==='custom'&&a.targetId==='app'&&a.openWith));
  const sequence = await rpc('action.run', { id: 'sequence' }, 'same-sequence');
  await assert.rejects(rpc('action.run', { id: 'cancel' }));
  const completed = await finish(sequence); assert.equal(completed.status, 'completed');
  assert.deepEqual(completed.nodes.map(n=>n.nodeId),['start','first','delay','second','end']);
  evidence.checks.push('Actual native run summary follows graph edges with the end last despite reversed stored node order');
  await expect.poll(async () => (await lines()).length).toBe(2);
  const output = await lines(); assert.equal(output[0].split('|')[1], files[0]); assert.equal(output[1].split('|')[1], files[1]);
  const deltaMs = Number(BigInt(output[1].split('|')[0]) - BigInt(output[0].split('|')[0])) / 10000;
  assert(deltaMs >= 700, `Actual app argument receipt delay: ${deltaMs}`);
  assert(completed.nodes.filter(n => ['first', 'second'].includes(n.nodeId)).every(n => !n.verified));
  evidence.sequence = { run: completed, received: output, deltaMs };
  assert.equal((await rpc('action.run', { id: 'sequence' }, 'same-sequence')).runId, sequence.runId);
  evidence.checks.push('Real file arguments arrive in order after delay; accepted-only status, single-run admission and same-request dedup verified');
  const cancellation = await rpc('action.run', { id: 'cancel' });
  await expect.poll(async () => (await rpc('action.getRun', { runId: cancellation.runId })).nodes.find(n => n.nodeId === 'delay').status).toBe('running');
  await rpc('action.cancel', { runId: cancellation.runId }); assert.equal((await finish(cancellation)).status, 'cancelled');
  await wait(1650); assert.equal((await lines()).length, 2);
  evidence.checks.push('Cancellation during delay prevents the later real application launch');
  await writeFile(path.join(folder, 'history-off.txt'), 'must not collect'); await wait(900);
  assert.equal((await rpc('history.list')).entries.length, 0);
  evidence.checks.push('Disabled history does not collect real filesystem writes or action opens');
  const modified = await rpc('app.getState'); modified.preferences.historyEnabled = true;
  await rpc('app.saveState', { state: modified, expectedRevision: modified.revision });
  await writeFile(path.join(folder, 'history-on.txt'), 'collect');
  await expect.poll(async () => (await rpc('history.list')).entries.some(e => e.name === 'history-on.txt'), { timeout: 6000 }).toBe(true);
  const disabled = await rpc('app.getState'); disabled.preferences.historyEnabled = false;
  await rpc('app.saveState', { state: disabled, expectedRevision: disabled.revision });
  const preservedHistory = await rpc('history.list');
  const persistedHistory = await readFile(path.join(data, 'edit-history.json'), 'utf8');
  await writeFile(path.join(folder, 'history-after-off.txt'), 'stop'); await wait(900);
  assert.deepEqual(await rpc('history.list'), preservedHistory);
  assert.equal(await readFile(path.join(data, 'edit-history.json'), 'utf8'), persistedHistory);
  evidence.checks.push('Live history enable collects watcher events; disabling stops recording and preserves existing entries/file bytes');
  const customCompleted=await finish(await rpc('action.run',{id:'custom'}));assert.equal(customCompleted.status,'completed');
  await expect.poll(async()=>(await lines()).length).toBe(4);const customOutput=(await lines()).slice(2);
  assert.deepEqual(customOutput.map(line=>line.split('|')[1]),files.slice(0,2));
  const customDeltaMs=Number(BigInt(customOutput[1].split('|')[0])-BigInt(customOutput[0].split('|')[0]))/10000;assert(customDeltaMs>=700);
  const customState=await rpc('app.getState');assert.equal(customState.projects.length,1);assert.equal(customState.projects[0].items.length,5);
  evidence.customTargets={run:customCompleted,received:customOutput,deltaMs:customDeltaMs};evidence.checks.push('Private app/files capabilities and real argument delivery work without public launcher additions; per-step delay measured');
  const customCancelled=await rpc('action.run',{id:'custom-cancel'});await expect.poll(async()=>(await rpc('action.getRun',{runId:customCancelled.runId})).nodes.find(n=>n.nodeId==='never').message).toContain('执行前等待');
  await rpc('action.cancel',{runId:customCancelled.runId});assert.equal((await finish(customCancelled)).status,'cancelled');await wait(1650);assert.equal((await lines()).length,4);
  evidence.checks.push('Cancellation during the private step delay prevents actual app/file delivery');
  // Render the production settings route inside the already hidden WebView. No native window-open request.
  const settingsUrl = new URL(page.url()); settingsUrl.searchParams.set('view', 'settings'); settingsUrl.searchParams.set('section', 'actions');
  await page.goto(settingsUrl.toString());
  await page.getByRole('button',{name:'编辑动作 sequence',exact:true}).evaluate(e=>e.click());
  await page.getByRole('button',{name:'进阶',exact:true}).evaluate(e=>e.click());
  await expect(page.locator('.react-flow')).toBeAttached({ timeout: 15000 });
  // An attached React Flow root precedes ResizeObserver node measurement in an occluded WebView.
  // Read real offscreen geometry only; never synthesize dimensions, observer notifications, nodes or edges.
  const expectedNodeIds = state.actions[0].nodes.map(node => node.id).sort();
  const editorReadiness = evidence.editorReadiness = { timeoutPerStageMs: 10000, stages: [] };
  const readEditorReadiness = () => page.evaluate(() => {
    const nodes = [...document.querySelectorAll('.react-flow__node')].map(node => {
      const rect = node.getBoundingClientRect(), style = getComputedStyle(node);
      return { id: node.dataset.id, width: rect.width, height: rect.height,
        offsetWidth: node.offsetWidth, offsetHeight: node.offsetHeight,
        visibility: style.visibility, display: style.display, inlineStyle: node.getAttribute('style') };
    });
    return { at: performance.now(), visibility: document.visibilityState, documentHidden: document.hidden,
      focused: document.hasFocus(), nodes,
      edges: [...document.querySelectorAll('.react-flow__edge')].map(edge => ({ id: edge.dataset.id,
        path: edge.querySelector('.react-flow__edge-path')?.getAttribute('d') ?? '' })) };
  });
  const waitForEditorStage = async (name, ready) => {
    const stage = { name, startedAt: new Date().toISOString(), outcome: 'pending', last: null };
    editorReadiness.stages.push(stage);
    try {
      await expect.poll(async () => { stage.last = await readEditorReadiness(); return ready(stage.last); },
        { timeout: editorReadiness.timeoutPerStageMs, intervals: [100, 250, 500], message: `Hidden editor readiness: ${name}` }).toBe(true);
      stage.outcome = 'ready';
    } catch (error) {
      stage.outcome = 'timeout';
      stage.error = String(error);
      throw error;
    } finally { stage.finishedAt = new Date().toISOString(); }
  };
  const hasExpectedNodes = snapshot => JSON.stringify(snapshot.nodes.map(node => node.id).sort()) === JSON.stringify(expectedNodeIds);
  await waitForEditorStage('actual-nonzero-node-geometry', snapshot => hasExpectedNodes(snapshot) &&
    snapshot.nodes.every(node => node.width > 0 && node.height > 0 && node.offsetWidth > 0 && node.offsetHeight > 0));
  await waitForEditorStage('react-flow-node-measurement-visible', snapshot => hasExpectedNodes(snapshot) &&
    snapshot.nodes.every(node => node.visibility === 'visible' && node.display !== 'none'));
  await waitForEditorStage('direct-edge-real-svg-path', snapshot => {
    const edge = snapshot.edges.find(edge => edge.id === 'direct');
    return !!edge && /^M\s*[-\d.]/.test(edge.path) && !/NaN|Infinity/.test(edge.path);
  });
  editorReadiness.windows = inspectWindows(); assertHidden(editorReadiness.windows);
  const direct = page.locator('.react-flow__edge[data-id="direct"]');
  await direct.evaluate(e=>e.dispatchEvent(new MouseEvent('click',{bubbles:true})));
  await expect(direct).toHaveClass(/selected/);
  await page.locator('.action-canvas').evaluate(e=>e.dispatchEvent(new KeyboardEvent('keydown',{key:'Delete',code:'Delete',bubbles:true})));
  await expect(direct).toHaveCount(0);
  await page.getByRole('button',{name:'撤销',exact:true}).evaluate(e=>e.click());await expect(direct).toHaveCount(1);
  await direct.evaluate(e=>e.dispatchEvent(new MouseEvent('click',{bubbles:true})));
  await expect(direct).toHaveClass(/selected/);
  await page.locator('.action-canvas').evaluate(e=>e.dispatchEvent(new KeyboardEvent('keydown',{key:'Delete',code:'Delete',bubbles:true})));
  await page.getByRole('button',{name:'保存动作',exact:true}).evaluate(e=>e.click());
  await expect.poll(async()=>JSON.parse(await readFile(path.join(data,'state.json'),'utf8')).actions[0].edges.some(e=>e.id==='direct')).toBe(false);
  evidence.checks.push('Actual production WebView connection selection/Delete/undo/save persists through the real native state store (DOM keyboard event, no physical input)');
  // Hidden HWNDs do not paint a capturable screenshot. Inspect the real DOM without exposing it.
  for (let index = 0; index < 3; index++) {
    await page.getByLabel('动作名称').fill(`Production native save ${index}`);
    await page.getByRole('button', { name: '保存动作', exact: true }).evaluate(button => button.click());
    await expect.poll(async () => JSON.parse(await readFile(path.join(data, 'state.json'), 'utf8')).actions[0].name).toBe(`Production native save ${index}`);
  }
  evidence.productionEditor = await page.evaluate(() => ({ url: location.href, title: document.title,
    nodes: document.querySelectorAll('.react-flow__node').length, text: document.body.innerText.slice(-5000) }));
  evidence.finalWindows = inspectWindows(); assertHidden(evidence.finalWindows);
  evidence.finalForeground = foreground(); assert.notEqual(evidence.finalForeground.processId, host.pid);
  evidence.checks.push('Bundled lazy React Flow editor mounts in actual hidden production WebView without opening a native settings window');
  await page.getByRole('button',{name:'打开与唤出',exact:true}).evaluate(e=>e.click());
  await expect(page.getByRole('checkbox',{name:'收回期间允许悬停重新展开',exact:true})).not.toBeChecked();
  await page.getByRole('checkbox',{name:'收回期间允许悬停重新展开',exact:true}).evaluate(e=>e.click());
  await expect.poll(async()=>JSON.parse(await readFile(path.join(data,'state.json'),'utf8')).preferences.hoverReopensClosing).toBe(true);
  await page.goto(settingsUrl.toString().replace('section=actions','section=opening'));
  await expect(page.getByRole('checkbox',{name:'收回期间允许悬停重新展开',exact:true})).toBeChecked();
  await expect(page.getByLabel('收起方式',{exact:true})).toHaveValue('click');
  evidence.checks.push('New collapse and hover-reversal preferences survive native save and production page reload');
  await page.getByRole('checkbox',{name:'鼠标未悬停时隐藏激活线',exact:true}).evaluate(e=>e.click());
  await expect.poll(async()=>JSON.parse(await readFile(path.join(data,'state.json'),'utf8')).preferences.hideActivationLineWhenIdle).toBe(true);
  await page.reload();await expect(page.getByRole('checkbox',{name:'鼠标未悬停时隐藏激活线',exact:true})).toBeChecked();
  evidence.checks.push('Idle-line preference saves and reloads through the real published EXE; hidden native hotzone remains initialized');
  await page.goto(settingsUrl.toString());
  await page.getByRole('button',{name:/^编辑动作 Production native save 2$/}).evaluate(e=>e.click());
  await page.getByRole('button',{name:'进阶',exact:true}).evaluate(e=>e.click());
  const boxes=await Promise.all(['已保存动作','新建动作','从模板创建'].map(name=>page.getByRole(name==='已保存动作'?'combobox':'button',{name,exact:true}).boundingBox()));
  evidence.productionPickerBoxes=boxes;
  evidence.productionPickerStyle=await page.locator('.action-picker-row').evaluate(e=>({rect:e.getBoundingClientRect().toJSON(),style:window.getComputedStyle(e).cssText,dpr:devicePixelRatio,viewport:{width:innerWidth,height:innerHeight}}));
  const controlMinimums=await Promise.all(['已保存动作','新建动作','从模板创建'].map(name=>page.getByRole(name==='已保存动作'?'combobox':'button',{name,exact:true}).evaluate(e=>getComputedStyle(e).minHeight)));
  assert.deepEqual(controlMinimums,['40px','40px','40px']);
  assert(boxes.every(b=>b&&b.height>=39.99&&Math.abs(b.y-boxes[0].y)<1&&Math.abs(b.height-boxes[0].height)<1),'Production control alignment');
  await page.getByRole('button',{name:'从模板创建',exact:true}).evaluate(e=>e.click());
  assert.deepEqual(await Promise.all(['已保存动作','新建动作','从模板创建'].map(name=>page.getByRole(name==='已保存动作'?'combobox':'button',{name,exact:true}).boundingBox())),boxes);
  await page.getByRole('menuitem').first().evaluate(e=>e.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true})));
  await expect(page.getByRole('button',{name:'从模板创建',exact:true})).toBeFocused();
  await expect(page.getByRole('button',{name:'拖动已保存动作到顶部面板',exact:true})).toBeEnabled();
  evidence.checks.push('Production action controls have CSS min-height 40px (fractional-scale geometry within 0.01px), same-row/equal-height; template popover preserves boxes and Escape restores focus; saved-action handle present');
  await page.goto(settingsUrl.toString().replace('section=actions','section=overview'));await installRpc();
  const actionGroup=page.getByRole('group',{name:'动作区',exact:true});
  await expect(page.getByRole('separator',{name:'动作分隔线',exact:true})).toBeVisible();
  await actionGroup.getByRole('button',{name:'运行动作 custom',exact:true}).evaluate(e=>e.click());
  await expect.poll(async()=>(await lines()).length).toBe(6);
  await expect.poll(()=>page.evaluate(()=>window.__actionEvents.at(-1)?.status)).toBe('completed');
  assert.deepEqual((await lines()).slice(4).map(line=>line.split('|')[1]),files.slice(0,2));
  assert.equal(await page.evaluate(()=>window.__actionEvents.at(-1)?.actionId),'custom');
  assertHidden(inspectWindows());evidence.checks.push('Actual production top action button DOM click reaches native runner and delivers both real inert app/file operations; native panel stays hidden');
  await page.goto(settingsUrl.toString());
  await page.getByRole('button',{name:/^编辑动作 Production native save 2$/}).evaluate(e=>e.click());
  await page.getByRole('button',{name:'进阶',exact:true}).evaluate(e=>e.click());
  await page.evaluate(()=>{const original=HTMLAnchorElement.prototype.click;HTMLAnchorElement.prototype.click=function(){if(this.download.startsWith('luma-action-')){window.__nativeActionExport={url:this.href,name:this.download};return;}original.call(this);};});
  await page.getByRole('button',{name:'导出此动作',exact:true}).evaluate(e=>e.click());
  const actualExport=await page.evaluate(async()=>({name:window.__nativeActionExport.name,config:await fetch(window.__nativeActionExport.url).then(r=>r.json())}));
  assert.equal(actualExport.config.format,'luma-action');assert(actualExport.config.action.customTargets.some(t=>t.path===fixture));assert.equal(actualExport.config.action.customTargets.length,3);
  evidence.productionExport=actualExport;evidence.checks.push('Actual bundled renderer generates a self-contained single action export (download intercepted inside isolated WebView)');
  assertHidden(inspectWindows());
  evidence.result = 'passed';
} catch (error) { evidence.result = 'failed'; evidence.error = String(error); evidence.stack = error.stack; process.exitCode = 1; }
finally {
  // The exact executable was proved idle before launch; only this run owns its shutdown event.
  if (host.exitCode === null) {
    const shutdown = spawn(exe, ['--shutdown'], { env, windowsHide: true, stdio: 'ignore' });
    await Promise.race([new Promise(done => shutdown.once('exit', done)), wait(5000)]);
    await Promise.race([new Promise(done => host.once('exit', done)), wait(5000)]);
    if (host.exitCode === null) host.kill();
    evidence.shutdownExitCode = host.exitCode;
    if (host.exitCode !== 0) {
      evidence.result = 'failed'; evidence.shutdownError = 'Isolated host did not shut down gracefully'; process.exitCode = 1;
    }
  }
  await browser?.close().catch(() => {});
  evidence.finishedAt = new Date().toISOString();
  await writeFile(path.join(evidenceDirectory, 'task4-actions-features.json'), JSON.stringify(evidence, null, 2));
  console.log(JSON.stringify(evidence, null, 2));
}
