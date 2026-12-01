// Opt-in real Explorer test. Uses a separate EXE/configuration and temporary folders.
// Does not move the pointer, type into address bars, or navigate user Explorer windows.
import {chromium,expect} from '@playwright/test';
import {spawn,execFileSync} from 'node:child_process';
import {mkdtemp,mkdir,readFile,writeFile,access} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import path from 'node:path';
import net from 'node:net';
import assert from 'node:assert/strict';
import {assertExecutableIdle} from './assert-executable-idle.mjs';
const root=path.resolve(import.meta.dirname,'../..');
if(!process.env.LUMA_TEST_EXE)throw Error('Explicit isolated LUMA_TEST_EXE required');
const exe=path.resolve(process.env.LUMA_TEST_EXE);
if(exe.toLowerCase().startsWith(path.join(root,'APP').toLowerCase()+path.sep))throw Error('Resident APP forbidden');
assertExecutableIdle(exe);
const evidenceDirectory=path.resolve(process.env.LUMA_EVIDENCE_DIRECTORY||path.join(root,'docs/evidence/round34'));
await mkdir(evidenceDirectory,{recursive:true});
// This opt-in is permitted only after the human explicitly approves testing now.
const allowActiveForeground=process.argv.includes('--allow-active-foreground');
const switchAfterNavigation=process.argv.includes('--switch-after-navigation');
const backgroundOnly=process.argv.includes('--background-only');
const coldMultipleHosts=process.argv.includes('--cold-multiple-hosts');
if(coldMultipleHosts&&switchAfterNavigation)throw Error('Run the cold multiple-host scenario separately from minimization');
if(backgroundOnly&&!switchAfterNavigation)throw Error('Background-only requires the owned background test');
if(switchAfterNavigation&&!backgroundOnly)throw Error('Owned minimization requires --background-only; run the four policies separately');
if(switchAfterNavigation&&!allowActiveForeground)throw Error('Owned foreground test requires explicit foreground opt-in');
const preflight=()=>{try{return execFileSync('powershell.exe',['-NoProfile','-File',path.join(root,'scripts/assert-delivery-window.ps1'),...(allowActiveForeground?['-AllowActiveForeground']:[])],{windowsHide:true,encoding:'utf8'});}catch(error){const blocked=Error('Foreground protection rejected the visible Explorer test');blocked.guard=error.stdout;throw blocked;}};
try{preflight();}catch(error){const result={atUtc:new Date().toISOString(),result:'blocked',reason:error.message,guard:error.guard};await writeFile(path.join(evidenceDirectory,'explorer-tabs-preflight.json'),JSON.stringify(result,null,2));console.log(JSON.stringify(result,null,2));process.exit(2);}
const inspect=(args=[])=>JSON.parse(execFileSync('powershell.exe',['-NoProfile','-File',path.join(import.meta.dirname,'Inspect-ExplorerTabs.ps1'),...args],{encoding:'utf8',windowsHide:true,timeout:10000}));
const data=await mkdtemp(path.join(tmpdir(),'luma-explorer-tabs-'));
const folders=['momo智能画布','尺寸对稿',...(coldMultipleHosts?['冷启动新标签']:switchAfterNavigation?['Background validation']:[])].map(n=>path.join(data,n));for(const f of folders)await mkdir(f);
const state=JSON.parse(await readFile(path.join(root,'docs/contracts/empty-state.json'),'utf8'));
Object.assign(state.preferences,{edgeActivationMode:'shortcut',historyEnabled:false,folderOpenContainer:'window',folderRepeat:'new',tabFallback:'error'});
state.projects=[{id:'folders',name:'Isolated Explorer',description:'',color:'mint',pinned:false,items:folders.map((p,i)=>({id:`f${i}`,name:path.basename(p),path:p,kind:'folder'}))}];
const actionNodes=[{id:'start',kind:'start'},{id:'b',kind:'openFolder',target:{projectId:'folders',itemId:'f1'}},{id:'delay',kind:'delay',delayMs:200},{id:'a',kind:'openFolder',target:{projectId:'folders',itemId:'f0'}},{id:'end',kind:'end'}].map((n,i)=>({...n,x:i*180,y:0}));
state.actions=[{id:'folder-action',name:'Isolated folder action',description:'',color:'mint',pinned:false,nodes:actionNodes,edges:actionNodes.slice(1).map((n,i)=>({id:`e${i}`,source:actionNodes[i].id,target:n.id}))}];
await writeFile(path.join(data,'state.json'),JSON.stringify(state));
const before=inspect(),known=new Set(before.map(r=>r.window));
const server=net.createServer();await new Promise(r=>server.listen(0,'127.0.0.1',r));const port=server.address().port;await new Promise(r=>server.close(r));
const env={...process.env,LUMA_DATA_DIRECTORY:data,WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS:`--remote-debugging-port=${port}`};
let host=spawn(exe,['--startup'],{env,windowsHide:true,stdio:'ignore'});
const evidence={atUtc:new Date().toISOString(),exe,data,allowActiveForeground,before,checks:[],result:'pending',rendererErrors:[]};
let browser,ownedWindow,focusTask;
try{
 await expect.poll(async()=>{try{return(await fetch(`http://127.0.0.1:${port}/json/version`)).ok;}catch{return false;}},{timeout:20000}).toBe(true);
 browser=await chromium.connectOverCDP(`http://127.0.0.1:${port}`);
 await expect.poll(()=>browser.contexts().flatMap(c=>c.pages()).some(p=>p.url().includes('view=dock'))).toBe(true);
 let page=browser.contexts().flatMap(c=>c.pages()).find(p=>p.url().includes('view=dock'));
 const installRpc=async()=>{page.on('pageerror',e=>evidence.rendererErrors.push(String(e)));await page.evaluate(()=>{window.__rpc=(method,params)=>new Promise((resolve,reject)=>{const id=crypto.randomUUID(),timer=setTimeout(()=>reject(Error(`Timeout ${method}`)),15000);const cb=e=>{if(e.data.type!=='response'||e.data.id!==id)return;clearTimeout(timer);window.chrome.webview.removeEventListener('message',cb);e.data.ok?resolve(e.data.result):reject(Error(JSON.stringify(e.data.error)));};window.chrome.webview.addEventListener('message',cb);window.chrome.webview.postMessage({protocol:1,type:'request',id,method,params});});});};
 await installRpc();
 const rpc=(m,p={})=>page.evaluate(([m,p])=>window.__rpc(m,p),[m,p]);
 // Recheck immediately before the first foreground-changing request.
 preflight();
 evidence.first=await rpc('shell.openItem',{projectId:'folders',itemId:'f0'});
 await expect.poll(()=>{const found=inspect().find(r=>!known.has(r.window)&&r.path.toLowerCase()===folders[0].toLowerCase());ownedWindow=found?.window;return !!found;},{timeout:7000}).toBe(true);
 assert(ownedWindow&&!known.has(ownedWindow));evidence.ownedWindow=ownedWindow;
 evidence.checks.push('Created an independent Explorer with temporary folder A; existing user HWNDs excluded');
 let backgroundWindow;
 let coldWindow;
 if(coldMultipleHosts){
  const existing=new Set(inspect().map(r=>r.window));
  evidence.coldSeed=await rpc('shell.openItem',{projectId:'folders',itemId:'f1'});
  assert.equal(evidence.coldSeed.verified,true);
  coldWindow=inspect().find(r=>!existing.has(r.window)&&r.path.toLowerCase()===folders[1].toLowerCase())?.window;
  assert(coldWindow&&!known.has(coldWindow));evidence.coldWindow=coldWindow;
 }
 if(switchAfterNavigation){
  const existing=new Set(inspect().map(r=>r.window));
  const result=await rpc('shell.openItem',{projectId:'folders',itemId:'f2'});assert.equal(result.verified,true);
  backgroundWindow=inspect().find(r=>!existing.has(r.window)&&r.path.toLowerCase()===folders[2].toLowerCase())?.window;
  assert(backgroundWindow&&!known.has(backgroundWindow));evidence.backgroundWindow=backgroundWindow;
 }
 let saved=await rpc('app.getState');saved.preferences.folderOpenContainer='tab';saved.preferences.folderRepeat='reuse';
 if(coldMultipleHosts)saved.preferences.tabFallback='window';
 await rpc('app.saveState',{state:saved,expectedRevision:saved.revision});
 if(coldMultipleHosts){
  preflight();
  if(!process.env.LUMA_EXPLORER_PROBE)throw Error('Explicit independently built LUMA_EXPLORER_PROBE required');
  evidence.coldFocus=JSON.parse(execFileSync('powershell.exe',['-NoProfile','-File',path.join(import.meta.dirname,'Focus-OwnedExplorer.ps1'),'-WindowHandle',String(coldWindow),'-OwnedRoot',data],{encoding:'utf8',windowsHide:true,timeout:10000}));
  await browser.close();browser=undefined;
  const stopped=spawn(exe,['--shutdown'],{env,windowsHide:true,stdio:'ignore'});await new Promise(r=>stopped.once('exit',r));
  await expect.poll(()=>host.exitCode,{timeout:10000}).not.toBe(null);assert.equal(host.exitCode,0);evidence.seedHostExit=host.exitCode;
  const prior=inspect();evidence.coldBefore=prior;
  assert(prior.some(r=>r.window===ownedWindow&&r.path.toLowerCase()===folders[0].toLowerCase()));
  assert(prior.some(r=>r.window===coldWindow&&r.path.toLowerCase()===folders[1].toLowerCase()));
  assert.notEqual(ownedWindow,coldWindow);
  const output=path.join(evidenceDirectory,'cold-probe.json');
  execFileSync(process.env.LUMA_EXPLORER_PROBE,[data,String(ownedWindow),String(coldWindow),folders[2],output],{encoding:'utf8',windowsHide:true,timeout:20000,env});
  evidence.coldProbe=JSON.parse(await readFile(output,'utf8'));
  assert.equal(evidence.coldProbe.result.Verified,true);assert.equal(evidence.coldProbe.result.OpeningResult,'newTab');
  assert.equal(evidence.coldProbe.recent,0);assert.equal(evidence.coldProbe.DistinctHostCount,2);
  assert.equal(evidence.coldProbe.selected,coldWindow);assert.equal(evidence.coldProbe.CreateWindowCalls,0);
  const afterCold=inspect();evidence.coldAfter=afterCold;
  assert.deepEqual([...new Set(afterCold.map(r=>r.window))].sort(),[...new Set(prior.map(r=>r.window))].sort());
  const coldRows=afterCold.filter(r=>r.window===coldWindow);assert.equal(coldRows.length,2);
  assert(coldRows.some(r=>r.path.toLowerCase()===folders[1].toLowerCase()));
  assert(coldRows.some(r=>r.path.toLowerCase()===folders[2].toLowerCase()));
  assert.equal(coldRows[0].tabs.find(t=>t.selected)?.name,path.basename(folders[2]));
  evidence.checks.push('Formal DLL cold service with two owned Explorer hosts, actual Z-order selection and non-Explorer probe foreground creates a verified tab; recent=0, window fallback enabled, no new window');
 }
 if(!coldMultipleHosts){
 // A background CDP-driven host has no real click's foreground privilege.
 // The human-approved harness focuses only its just-created temporary host.
 if(allowActiveForeground)evidence.focus=JSON.parse(execFileSync('powershell.exe',['-NoProfile','-File',path.join(import.meta.dirname,'Focus-OwnedExplorer.ps1'),'-WindowHandle',String(ownedWindow),'-OwnedRoot',data],{encoding:'utf8',windowsHide:true,timeout:10000}));
 // Explorer may open a new window behind an existing host. Explicitly select
 // the exact temporary A tab before B so this test never targets a user host.
 evidence.anchor=await rpc('shell.openItem',{projectId:'folders',itemId:'f0'});
 assert.equal(evidence.anchor.verified,true);assert.equal(evidence.anchor.openingResult,'reused');
 const inputSample=()=>JSON.parse(execFileSync('powershell.exe',['-NoProfile','-File',path.join(import.meta.dirname,'Read-NativeInput.ps1')],{encoding:'utf8',windowsHide:true,timeout:10000}));
 evidence.inputBeforeSecond=inputSample();
 if(switchAfterNavigation){
  const helper=spawn('powershell.exe',['-NoProfile','-File',path.join(import.meta.dirname,'Focus-OwnedExplorerAfterNavigation.ps1'),'-WindowHandle',String(backgroundWindow),'-NavigatingWindow',String(ownedWindow),'-OwnedRoot',data],{windowsHide:true});
  let output='',errors='';helper.stdout.on('data',b=>output+=b);helper.stderr.on('data',b=>errors+=b);
  focusTask=new Promise(resolve=>helper.once('exit',code=>resolve({code,output,errors})));
  await expect.poll(async()=>{try{await access(path.join(data,'focus-ready'));return true;}catch{return false;}},{timeout:10000}).toBe(true);
 }
 evidence.second=await rpc('shell.openItem',{projectId:'folders',itemId:'f1'});
 evidence.inputAfterSecond=inputSample();
 evidence.pointerMovedDuringSecond=evidence.inputBeforeSecond.sampled&&evidence.inputAfterSecond.sampled&&evidence.inputBeforeSecond.tick!==evidence.inputAfterSecond.tick&&(evidence.inputBeforeSecond.x!==evidence.inputAfterSecond.x||evidence.inputBeforeSecond.y!==evidence.inputAfterSecond.y);
 assert.equal(evidence.second.verified,true);assert.equal(evidence.second.openingResult,'newTab');
 if(focusTask){
  const focus=await focusTask;evidence.backgroundFocus=focus;assert.equal(focus.code,0,focus.errors);
  evidence.backgroundFocus=JSON.parse(focus.output);assert.notEqual(evidence.inputAfterSecond.foreground,ownedWindow);
  assert.equal(evidence.inputAfterSecond.foreground,evidence.backgroundFocus.after);
  const log=await readFile(path.join(data,'logs',`host-${new Date().toLocaleDateString('sv-SE').replaceAll('-','')}.log`),'utf8');
  const lines=log.split(/\r?\n/),committed=lines.find(l=>l.includes(`stage=navigation-committed hwnd=0x${ownedWindow.toString(16).toUpperCase()} `)),verified=lines.find(l=>l.includes('新标签已核验'));
  assert(committed&&verified);evidence.navigationLog={committed,verified};
  const localTime=new Date(evidence.backgroundFocus.atUtc).toLocaleTimeString('en-GB',{hour12:false})+'.'+new Date(evidence.backgroundFocus.atUtc).getMilliseconds().toString().padStart(3,'0');
  assert(localTime<verified.slice(0,12),'Owned foreground must switch before verification completes');
  evidence.checks.push('After committed navigation, minimizing the owned window still verifies B and never steals foreground back');
 }
 if(process.argv.includes('--require-pointer-movement'))assert(evidence.pointerMovedDuringSecond,'The approved movement scenario requires actual pointer/input changes; no physical input is injected by the test');
 let rows=inspect().filter(r=>r.window===ownedWindow);assert.equal(rows.length,2);assert(rows.some(r=>r.path.toLowerCase()===folders[1].toLowerCase()));
 // Minimized WinUI windows may virtualize the tab controls out of UIA. The
 // retained-browser verification and exact Shell paths remain available.
 if(!backgroundOnly){assert.equal(rows[0].tabs.length,2);assert.equal(rows[0].tabs.find(t=>t.selected)?.name,'尺寸对稿');}
 evidence.checks.push('Created and selected folder B tab, navigated beyond Home, verified exact Shell path with A preserved');
 if(!backgroundOnly){
 for(const i of [0,1]){const opened=await rpc('shell.openItem',{projectId:'folders',itemId:`f${i}`});assert.equal(opened.verified,true);assert.equal(opened.openingResult,'reused');rows=inspect().filter(r=>r.window===ownedWindow);assert.equal(rows.length,2);assert.equal(rows[0].tabs.length,2);assert.equal(rows[0].tabs.find(t=>t.selected)?.name,path.basename(folders[i]));}
 evidence.checks.push('Reopening A and B switches to the exact existing tab with no extra tab or window');
 const action=await rpc('action.run',{id:'folder-action'});
 await expect.poll(async()=>(await rpc('action.getRun',{runId:action.runId})).status,{timeout:10000}).not.toBe('running');
 evidence.action=await rpc('action.getRun',{runId:action.runId});assert.equal(evidence.action.status,'completed');
 assert(evidence.action.nodes.filter(n=>['a','b'].includes(n.nodeId)).every(n=>n.status==='completed'&&n.verified));
 rows=inspect().filter(r=>r.window===ownedWindow);assert.equal(rows.length,2);assert.equal(rows[0].tabs.length,2);assert.equal(rows[0].tabs.find(t=>t.selected)?.name,'momo智能画布');
 evidence.checks.push('A saved action reuses B, waits, then selects A; both folder steps actually verified without duplicate tabs');
 if(process.argv.includes('--all-policies')){
  const policy=async(container,repeat)=>{const current=await rpc('app.getState');Object.assign(current.preferences,{folderOpenContainer:container,folderRepeat:repeat});await rpc('app.saveState',{state:current,expectedRevision:current.revision});};
  await policy('tab','new');
  evidence.duplicateTab=await rpc('shell.openItem',{projectId:'folders',itemId:'f1'});
  assert.equal(evidence.duplicateTab.verified,true);assert.equal(evidence.duplicateTab.openingResult,'newTab');
  rows=inspect().filter(r=>r.window===ownedWindow);assert.equal(rows.length,3);assert.equal(rows[0].tabs.length,3);
  assert.equal(rows.filter(r=>r.path.toLowerCase()===folders[1].toLowerCase()).length,2);
  evidence.checks.push('Tab + new creates a distinct second B tab in the owned host and verifies its requested folder');
  await policy('window','reuse');
  evidence.windowReuse=await rpc('shell.openItem',{projectId:'folders',itemId:'f0'});
  assert.equal(evidence.windowReuse.verified,true);assert.equal(evidence.windowReuse.openingResult,'reused');
  rows=inspect().filter(r=>r.window===ownedWindow);assert.equal(rows.length,3);assert.equal(rows[0].tabs.find(t=>t.selected)?.name,path.basename(folders[0]));
  evidence.checks.push('Window + reuse still selects exact existing A without a duplicate window');
  const knownBeforeNewWindow=new Set(inspect().map(r=>r.window));
  await policy('window','new');
  evidence.freshWindow=await rpc('shell.openItem',{projectId:'folders',itemId:'f1'});
  assert.equal(evidence.freshWindow.verified,true);assert.equal(evidence.freshWindow.openingResult,'newWindow');
  const fresh=inspect().filter(r=>!knownBeforeNewWindow.has(r.window)&&r.path.toLowerCase()===folders[1].toLowerCase());
  assert.equal(fresh.length,1);assert.equal(fresh[0].tabs.length,1);assert.equal(fresh[0].tabs.find(t=>t.selected)?.name,path.basename(folders[1]));
  evidence.checks.push('Window + new opens requested B directly in its own verified one-tab window');
 }
 }
 }
 evidence.after=inspect();const signature=rows=>JSON.stringify(rows.filter(r=>known.has(r.window)).map(r=>({window:r.window,path:r.path,tabs:r.tabs})));
 assert.equal(signature(evidence.after),signature(before));evidence.checks.push('Existing user Explorer paths and selected tab identities unchanged');
 assert.equal(evidence.rendererErrors.length,0);evidence.result='passed';
}catch(error){evidence.error=String(error);evidence.result=error.guard||(/ACCESS_DENIED/.test(evidence.error)&&/输入 \/ 前台已改变|输入或前台已改变/.test(evidence.error))?'blocked':'failed';evidence.guard=error.guard;process.exitCode=evidence.result==='blocked'?2:1;}
finally{
 if(focusTask)await focusTask;
 if(ownedWindow&&!known.has(ownedWindow)){try{
  const owned=new Set(inspect().filter(r=>!known.has(r.window)&&r.path.toLowerCase().startsWith(data.toLowerCase()+path.sep)).map(r=>r.window));
  evidence.closedOwned=[];
  for(const window of owned){if(inspect().some(r=>r.window===window))evidence.closedOwned.push(inspect(['-CloseWindow',String(window),'-OwnedRoot',data]));}
 }catch(error){evidence.closeError=String(error);process.exitCode=1;}}
 if(browser)await browser.close();
 if(host.exitCode===null){const stop=spawn(exe,['--shutdown'],{env,windowsHide:true,stdio:'ignore'});await new Promise(r=>stop.once('exit',r));}
 await Promise.race([new Promise(r=>host.exitCode!==null?r():host.once('exit',r)),new Promise(r=>setTimeout(r,5000))]);if(host.exitCode===null)host.kill();evidence.hostExit=host.exitCode;
 try{
  assert.equal(evidence.hostExit,0,'The isolated host must exit normally');
  evidence.cleanupAfter=inspect();
  assert(!evidence.cleanupAfter.some(r=>!known.has(r.window)&&r.path.toLowerCase().startsWith(data.toLowerCase()+path.sep)),'Owned temporary Explorer windows remain');
  const signature=rows=>JSON.stringify(rows.filter(r=>known.has(r.window)).map(r=>({window:r.window,path:r.path,tabs:r.tabs})));
  assert.equal(signature(evidence.cleanupAfter),signature(before));
 }catch(error){evidence.cleanupError=String(error);evidence.result='failed';process.exitCode=1;}
 await writeFile(path.join(evidenceDirectory,'explorer-tabs.json'),JSON.stringify(evidence,null,2));console.log(JSON.stringify({result:evidence.result,checks:evidence.checks,error:evidence.error,hostExit:evidence.hostExit,closeError:evidence.closeError},null,2));
}
