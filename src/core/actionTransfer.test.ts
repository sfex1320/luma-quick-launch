import {it,expect} from 'vitest';
import {StateSchema} from '../contracts';
import {initialState} from '../data';
import {makeAction,appendNode,actionErrors} from './actions';
import {exportAction,importAction} from './actionTransfer';
it('exports only the selected action and its targets, then imports an independent draft',()=>{
 let graph=appendNode(makeAction(),'openApp','start');graph.nodes.at(-1)!.target={projectId:'p',itemId:'app'};graph.nodes.at(-1)!.beforeDelayMs=1200;
 const state=StateSchema.parse({...initialState,projects:[{id:'p',name:'软件',description:'',color:'mint',pinned:true,items:[{id:'app',name:'软件',kind:'app',path:'C:\\App.exe',note:'unrelated note'},{id:'other',name:'private',kind:'file',path:'C:\\Secret.txt'}]}],actions:[graph,makeAction()]});
 const output=exportAction(state.actions![0],state);expect(JSON.stringify(output)).not.toContain('Secret');expect(JSON.stringify(output)).not.toContain('unrelated');expect(output.action.customTargets).toHaveLength(1);
 const imported=importAction(JSON.stringify(output));expect(imported.id).not.toBe(graph.id);expect(imported.pinned).toBe(false);expect(imported.nodes.at(-1)!.beforeDelayMs).toBe(1200);expect(actionErrors(imported,{projects:[],actions:[imported]})).toEqual([]);
 expect(()=>importAction(JSON.stringify(output).replace('"minimumVersion":"0.5.3"','"minimumVersion":"9.0"'))).toThrow();
 expect(()=>importAction(JSON.stringify(output).replace('"format":"luma-action"','"format":"bad","format":"luma-action"'))).toThrow('重复');
});
it('refuses to export unresolved references or import nonportable references',()=>{
 const graph=appendNode(makeAction(),'openFile','start');graph.nodes.at(-1)!.target={projectId:'missing',itemId:'missing'};
 expect(()=>exportAction(graph,{projects:[]})).toThrow('失效');
 expect(()=>importAction({format:'luma-action',minimumVersion:'0.5.3',action:graph})).toThrow();
});
it('restores large valid exports with repeated file references and Unicode paths',()=>{
 const graph=makeAction();graph.nodes=[];graph.edges=[];graph.customTargets=[{id:'app',name:'软件',kind:'app',path:'C:\\App.exe'},...Array.from({length:100},(_,i)=>({id:`f${i}`,name:`文件${i}`,kind:'file' as const,path:`C:\\${'中'.repeat(2500)}\\file-${i}.txt`}))];
 graph.nodes.push({id:'s',kind:'start',x:0,y:0});for(let i=0;i<62;i++)graph.nodes.push({id:`o${i}`,kind:'openWith',x:0,y:0,app:{actionId:graph.id,targetId:'app'},files:graph.customTargets.slice(1).map(t=>({actionId:graph.id,targetId:t.id}))});graph.nodes.push({id:'e',kind:'end',x:0,y:0});graph.edges=graph.nodes.slice(1).map((n,i)=>({id:`edge${i}`,source:graph.nodes[i].id,target:n.id}));
 const exported=JSON.stringify(exportAction(graph,{projects:[],actions:[graph]}),null,2);expect(new TextEncoder().encode(exported).length).toBeGreaterThan(1024*1024);expect(importAction(exported).nodes).toHaveLength(64);
});
it('rejects oversized UTF-8 before parsing even when the character count is below the cap',()=>{expect(()=>importAction('中'.repeat(6*1024*1024))).toThrow('16 MiB');});
