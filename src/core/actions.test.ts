import { describe, it, expect } from 'vitest';
import { StateSchema } from '../contracts';
import { initialState } from '../data';
import { actionErrors, makeAction, appendNode, removeAction, workspaceExport, workspaceImport, newerRun, orderedRunNodes } from './actions';
import { removeReference, ungroupProject, mergeProjects, reorderProject } from './groups';
import { reconcile } from './workspaceSync';
import type { ActionRun } from '../contracts';
const action = {id:'a',name:'工作区',description:'',color:'mint',pinned:true,nodes:[{id:'s',kind:'start',x:0,y:0},{id:'e',kind:'end',x:200,y:0}],edges:[{id:'se',source:'s',target:'e'}]};
const parse = (a: unknown) => StateSchema.safeParse({...initialState,actions:[a]});
describe('saved action contract', () => {
 it('imports and exports inert legacy entry preferences without changing their values', () => {
  const png='data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg==';
  for(const activationPlacement of ['taskbar-left','taskbar-right','taskbar-both'] as const){
   const state={...initialState,preferences:{...initialState.preferences,activationPlacement,taskbarEntryName:'旧入口',taskbarEntryIcon:'custom' as const,taskbarEntryCustomIcon:png}};
   const original=JSON.stringify(state);
   const exported=workspaceExport(state);
   expect(exported).toMatchObject({format:'luma-workspace',minimumVersion:'0.7.2'});
   expect(workspaceImport(JSON.stringify(exported))).toEqual(state);
   expect(JSON.stringify(state)).toBe(original);
   for(const invalid of ['https://example.com/icon.png',png.slice(0,-8),'data:image/png;base64,'+'A'.repeat(32768)]){
    expect(()=>workspaceImport({...exported,state:{...state,preferences:{...state.preferences,taskbarEntryCustomIcon:invalid}}})).toThrow();
   }
  }
 });
 it('preserves workflows, button binding and opening preferences', () => {
  const value = StateSchema.parse({...initialState,actions:[action],projects:initialState.projects.map(p=>({...p,workflowId:'a'})),preferences:{...initialState.preferences,historyEnabled:false,folderOpenContainer:'tab',folderRepeat:'new',appRepeat:'new',tabFallback:'error',edgeActivationMode:'click',hoverDelayMs:350}});
  expect((value as any).actions?.[0].name).toBe('工作区'); expect((value.projects[0] as any).workflowId).toBe('a'); expect((value.preferences as any).historyEnabled).toBe(false);
 });
 it('rejects cycles, disconnected nodes and wrong kind fields', () => {
  expect(parse({...action,edges:[...action.edges,{id:'es',source:'e',target:'s'}]}).success).toBe(false);
  expect(parse({...action,nodes:[...action.nodes,{id:'x',kind:'end',x:0,y:0}]}).success).toBe(false);
  expect(parse({...action,nodes:[{...action.nodes[0],delayMs:100},action.nodes[1]]}).success).toBe(false);
 });
 it('rejects unknown/null fields, missing references and invalid ranges', () => {
  for(const node of [{id:'x',kind:'openApp',x:0,y:0},{id:'x',kind:'delay',x:0,y:0,delayMs:99},{id:'x',kind:'delay',x:0,y:0,delayMs:100,script:'exec'},{id:'x',kind:'delay',x:0,y:0,delayMs:100,target:null}]) expect(parse({...action,nodes:[action.nodes[0],node,action.nodes[1]],edges:[{id:'sx',source:'s',target:'x'},{id:'xe',source:'x',target:'e'}]}).success).toBe(false);
 });
 it('accepts parallel branches joining at end and keeps unavailable saved IDs', () => {
  const a={...action,nodes:[action.nodes[0],{id:'a1',kind:'openApp',target:{projectId:'deleted',itemId:'old'},x:1,y:1},{id:'d',kind:'delay',delayMs:200,x:1,y:2},action.nodes[1]],edges:[{id:'sa',source:'s',target:'a1'},{id:'sd',source:'s',target:'d'},{id:'ae',source:'a1',target:'e'},{id:'de',source:'d',target:'e'}]};
  expect((parse(a) as any).data?.actions?.[0].nodes[1].target).toEqual({projectId:'deleted',itemId:'old'});
 });
});

describe('action lifecycle and compatibility',()=>{
 it('orders parallel layers by canvas position, keeps ends last and retains unknown historical nodes',()=>{
  const graph=makeAction('design');graph.id='a';graph.nodes.reverse();
  const run:ActionRun={runId:'r',actionId:'a',name:'test',status:'completed',serial:1,nodes:['end','folder','layers','place','aiReady','psReady','ai','ps','start','old'].map(nodeId=>({nodeId,status:'completed',message:'',verified:true})),startedAt:'2026-10-03T05:00:00Z',finishedAt:null};
  const original=run.nodes.map(n=>n.nodeId);
  expect(orderedRunNodes(run,graph).map(n=>n.nodeId)).toEqual(['start','ps','ai','folder','psReady','aiReady','layers','place','end','old']);
  expect(run.nodes.map(n=>n.nodeId)).toEqual(original);
  expect(orderedRunNodes(run)).toBe(run.nodes);
  expect(orderedRunNodes(run,{...graph,id:'different'})).toBe(run.nodes);
 });
 it('keeps unavailable references for repair, removes only ordinary bindings',()=>{
  const app={id:'p',name:'软件',description:'',color:'mint',pinned:true,workflowId:'a',items:[{id:'i',name:'软件',kind:'app',path:'C:\\App.exe'}]};
  const graph={...action,nodes:[action.nodes[0],{id:'o',kind:'openApp',x:10,y:0,target:{projectId:'p',itemId:'i'}},action.nodes[1]],edges:[{id:'so',source:'s',target:'o'},{id:'oe',source:'o',target:'e'}]};
  const state=StateSchema.parse({...initialState,projects:[app],actions:[graph],preferences:{...initialState.preferences,shortcuts:[{id:'k',code:'KeyA',ctrl:false,shift:false,alt:false,scope:'panel',action:'item',projectId:'p',itemId:'i'},{id:'w',code:'KeyB',ctrl:false,shift:false,alt:false,scope:'panel',action:'workflow',workflowId:'a'}]}});
  const removed=removeReference(state,'p'); expect(removed.preferences.shortcuts?.map(b=>b.id)).toEqual(['w']);expect(removed.actions).toEqual(state.actions);expect(actionErrors(removed.actions![0],removed).join()).toContain('已失效');expect(StateSchema.safeParse(removed).success).toBe(true);
  const deleted=removeAction(state,'a');expect(deleted.projects[0].workflowId).toBeUndefined();expect(deleted.preferences.shortcuts?.map(b=>b.id)).toEqual(['k']);
 });
 it('preserves workflow state across regroup, reorder and reconciliation',()=>{
  const state=StateSchema.parse({...initialState,actions:[action],projects:initialState.projects.map(p=>({...p,workflowId:'a'}))});
  expect(reorderProject(state,state.projects[0].id,state.projects[1].id).actions).toEqual(state.actions);
  const split=ungroupProject(state,state.projects[0].id);expect(split.projects.find(p=>p.id===state.projects[0].id)?.workflowId).toBe('a');
  expect(split.projects.filter(p=>!state.projects.some(s=>s.id===p.id)).every(p=>!p.workflowId)).toBe(true);
  const merged=mergeProjects(state,state.projects[0].id,state.projects[1].id);expect(merged.actions).toEqual(state.actions);expect(merged.projects[0].workflowId).toBe('a');
  const local={...state,preferences:{...state.preferences,historyEnabled:false}},remote={...state,revision:state.revision+1,actions:[{...state.actions![0],description:'remote'}]};expect(reconcile(state,local,remote).actions?.[0].description).toBe('remote');
 });
 it('exports enhanced envelope, imports both forms and refuses unknown minimum version',()=>{
  expect(workspaceExport(initialState)).toEqual(initialState);
  const state=StateSchema.parse({...initialState,actions:[action]}); const output=workspaceExport(state);expect(output).toMatchObject({format:'luma-workspace',minimumVersion:'0.5.0'});expect(workspaceImport(output)).toEqual(state);expect(workspaceImport(initialState)).toEqual(initialState);
  expect(()=>workspaceImport({...output,format:'luma-workspace',minimumVersion:'9.0.0'})).toThrow();expect(StateSchema.safeParse(output).success).toBe(false);
  expect(workspaceImport(JSON.stringify(output))).toEqual(state);
  expect(()=>workspaceImport(JSON.stringify(output).replace('"name":"工作区"','"name":"第一次","name":"工作区"'))).toThrow('重复');
 });
 it('preserves new edge preferences through export and import without exposing them to older clients',()=>{
  const state=StateSchema.parse({...initialState,preferences:{...initialState.preferences,edgeCollapseMode:'click',hoverReopensClosing:false}});
  const output=workspaceExport(state);expect(output).toMatchObject({format:'luma-workspace',minimumVersion:'0.5.1'});
  expect(workspaceImport(JSON.stringify(output))).toEqual(state);
 });
 it('marks exported success-notice preference as requiring 0.5.4',()=>{
  const state=StateSchema.parse({...initialState,preferences:{...initialState.preferences,showSuccessNotices:false}});
  const output=workspaceExport(state);expect(output).toMatchObject({format:'luma-workspace',minimumVersion:'0.5.4'});
  expect(workspaceImport(JSON.stringify(output))).toEqual(state);
 });
 it('accepts low serial on new run and refuses stale run/serial',()=>{
  const a:ActionRun={runId:'1',actionId:'a',name:'test',status:'completed',serial:100,nodes:[],startedAt:'2026-09-30T10:00:00Z',finishedAt:null};
  const b={...a,runId:'2',serial:1,startedAt:'2026-09-30T10:01:00Z'};expect(newerRun(a,b)).toBe(true);expect(newerRun(b,a)).toBe(false);expect(newerRun(b,{...b,serial:0})).toBe(false);expect(newerRun(b,{...b,serial:2})).toBe(true);
 });
 it('rejects waitReady without an upstream matching app and invalid document ancestry',()=>{
  const g={...action,nodes:[action.nodes[0],{id:'wait',kind:'waitReady',x:10,y:0,timeoutMs:5000,app:{projectId:'p',itemId:'a'}},action.nodes[1]],edges:[{id:'sw',source:'s',target:'wait'},{id:'we',source:'wait',target:'e'}]};
  expect(parse(g).success).toBe(false);
  const open={id:'o',kind:'openWith',x:20,y:0,app:{projectId:'p',itemId:'a'},files:[{projectId:'p',itemId:'f'}]},imp={id:'i',kind:'import',x:30,y:0,app:{projectId:'p',itemId:'a'},files:[{projectId:'p',itemId:'f'}],importMode:'psLayers',documentNodeId:'o'};
  expect(parse({...action,nodes:[action.nodes[0],open,imp,action.nodes[1]],edges:[{id:'so',source:'s',target:'o'},{id:'si',source:'s',target:'i'},{id:'oe',source:'o',target:'e'},{id:'ie',source:'i',target:'e'}]}).success).toBe(false);
 });
 it('templates require real targets and inserting delays preserves sequence',()=>{
  expect(actionErrors(makeAction('sequence'),initialState).length).toBeGreaterThan(0);expect(actionErrors(makeAction('design'),initialState).length).toBeGreaterThan(0);
  const g=appendNode(makeAction(),'delay','start');expect(actionErrors(g)).toEqual([]);expect(g.edges.find(e=>e.source==='start')?.target).toBe(g.nodes.at(-1)?.id);expect(g.edges.find(e=>e.target==='end')?.source).toBe(g.nodes.at(-1)?.id);
 });
});
