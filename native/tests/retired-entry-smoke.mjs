// Retired taskbar preference compatibility on an actual isolated release EXE.
// No physical input, user windows, Appx/certificates, or resident APP operations.
import { spawn, execFileSync } from 'node:child_process';
import { mkdtemp, readFile, writeFile, mkdir } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import path from 'node:path';
import assert from 'node:assert/strict';
import { assertExecutableIdle } from './assert-executable-idle.mjs';

const root=path.resolve(import.meta.dirname,'../..');
if(!process.env.LUMA_TEST_EXE)throw Error('Explicit isolated executable required');
const exe=path.resolve(process.env.LUMA_TEST_EXE);
if(exe.toLowerCase().startsWith(path.join(root,'APP').toLowerCase()+path.sep))throw Error('Resident APP forbidden');
assertExecutableIdle(exe);
const evidenceDirectory=path.resolve(process.env.LUMA_EVIDENCE_DIRECTORY??path.join(root,'docs/evidence/round45/retirement'));
await mkdir(evidenceDirectory,{recursive:true});
const wait=ms=>new Promise(resolve=>setTimeout(resolve,ms));
const inspect=pid=>JSON.parse(execFileSync('powershell.exe',['-NoProfile','-File',path.join(import.meta.dirname,'Inspect-NativeWindow.ps1'),'-TargetProcessId',String(pid)],{encoding:'utf8',windowsHide:true,timeout:10000}));
const monitorCount=Number(execFileSync('powershell.exe',['-NoProfile','-Command','Add-Type -AssemblyName System.Windows.Forms; [System.Windows.Forms.Screen]::AllScreens.Length'],{encoding:'utf8',windowsHide:true,timeout:10000}).trim());
assert(Number.isInteger(monitorCount)&&monitorCount>0,'Read actual monitor count');
const exit=child=>new Promise((resolve,reject)=>{
 if(child.exitCode!==null)return resolve(child.exitCode);
 const timer=setTimeout(()=>reject(Error(`Owned process ${child.pid} did not exit`)),15000);
 child.once('exit',code=>{clearTimeout(timer);resolve(code);});child.once('error',error=>{clearTimeout(timer);reject(error);});
});
const evidence={exe,monitorCount,atUtc:new Date().toISOString(),result:'pending',checks:[],cases:[]};
try{
 for(const placement of ['taskbar-left','taskbar-right','taskbar-both','top']){
  const data=await mkdtemp(path.join(tmpdir(),'luma-retired-entry-'));
  const state=JSON.parse(await readFile(path.join(root,'docs/contracts/empty-state.json'),'utf8'));
  Object.assign(state.preferences,{activationPlacement:placement,taskbarEntryName:'Legacy name',taskbarEntryIcon:'simple',edgeActivationMode:'shortcut',historyEnabled:false});
  const content=JSON.stringify(state);
  await writeFile(path.join(data,'state.json'),content);
  const env={...process.env,LUMA_DATA_DIRECTORY:data};
  const host=spawn(exe,['--startup'],{env,windowsHide:true,stdio:'ignore'});
  const item={placement,data,pid:host.pid,snapshots:[]};evidence.cases.push(item);
  try{
   const deadline=Date.now()+20000;
   do{
    assert.equal(host.exitCode,null,'Own host remains running');
    const windows=inspect(host.pid);item.snapshots.push(windows);
    assert(!windows.some(w=>w.Title.startsWith('Luma Taskbar Entry')),'Legacy preference must never create a taskbar capsule');
    const zones=windows.filter(w=>w.Title==='Luma Hotzone'&&w.Visible);
    const cues=windows.filter(w=>w.Title==='Luma Activation Cue'&&w.Visible);
    // Dual-screen startup can expose an owned HWND before SourceInitialized
    // installs its final styles. Hidden construction is not an active cue.
    if(zones.length===monitorCount&&cues.length===monitorCount&&cues.every(cue=>cue.InputTransparent&&cue.NoActivate&&zones.some(zone=>zone.Bounds.Top===cue.Bounds.Top&&Math.abs((zone.Bounds.Left+zone.Bounds.Right)-(cue.Bounds.Left+cue.Bounds.Right))<=2)))break;
    await wait(300);
   }while(Date.now()<deadline);
   const first=item.snapshots.at(-1);
   const zones=first.filter(w=>w.Title==='Luma Hotzone'&&w.Visible);
   const cues=first.filter(w=>w.Title==='Luma Activation Cue'&&w.Visible);
   assert(zones.length>0&&cues.length>0,'Top entry initialized with legacy preference');
   assert.equal(zones.length,monitorCount,'All monitor hotzones initialized');
   assert.equal(cues.length,monitorCount,'All monitor cues initialized before validation');
   assert(!first.some(w=>w.Visible&&!['Luma Hotzone','Luma Activation Cue'].includes(w.Title)&&w.RegionType!==1),'No interactive panel displayed');
   for(const cue of cues){
    assert(cue.NoActivate&&cue.InputTransparent,'Top cue cannot intercept input or activate');
    assert(zones.some(w=>w.Bounds.Top===cue.Bounds.Top&&Math.abs((w.Bounds.Left+w.Bounds.Right)-(cue.Bounds.Left+cue.Bounds.Right))<=2),'Cue aligned with actual monitor hotzone');
   }
   await wait(600);
   const stable=inspect(host.pid);item.snapshots.push(stable);
   assert(!stable.some(w=>w.Title.startsWith('Luma Taskbar Entry')),'No delayed taskbar entry created');
   const stableCues=stable.filter(w=>w.Title==='Luma Activation Cue'&&w.Visible);
   assert.equal(stableCues.length,monitorCount,'All monitor cues remain visible');
   assert(stableCues.every(cue=>cue.NoActivate&&cue.InputTransparent),'Ready cue styles remain nonactivating/input-transparent');
   evidence.checks.push(`${placement}: only normal top entry and hidden Dock; no taskbar capsule`);
  }finally{
   if(host.exitCode===null){const signal=spawn(exe,['--shutdown'],{env,windowsHide:true,stdio:'ignore'});assert.equal(await exit(signal),0);}
   item.exitCode=await exit(host);assert.equal(item.exitCode,0,'Own shutdown exits cleanly');
   assert.deepEqual(inspect(host.pid),[],'Own windows destroyed');
   assert.equal(await readFile(path.join(data,'state.json'),'utf8'),content,'Legacy preferences retained without state rewrite');
   evidence.checks.push(`${placement}: clean shutdown and original state bytes retained`);
  }
 }
 evidence.result='passed';
}catch(error){evidence.result='failed';evidence.error=String(error.stack??error);process.exitCode=1;}
await writeFile(path.join(evidenceDirectory,'retired-entry-smoke.json'),JSON.stringify(evidence,null,2));
console.log(JSON.stringify({result:evidence.result,checks:evidence.checks.length,cases:evidence.cases.length,error:evidence.error}));
