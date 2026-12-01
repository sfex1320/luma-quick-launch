import {describe,it,expect} from 'vitest';
import {StateSchema} from '../contracts';
import {initialState} from '../data';
import {actionErrors,targetItem,workspaceExport} from './actions';
const custom={id:'private',name:'独立软件',path:'C:\\Private\\App.exe',kind:'app'};
const graph={id:'a',name:'自定义动作',description:'',color:'mint',pinned:false,customTargets:[custom],nodes:[{id:'s',kind:'start',x:0,y:0},{id:'o',kind:'openApp',x:200,y:0,target:{actionId:'a',targetId:'private'},beforeDelayMs:800},{id:'e',kind:'end',x:400,y:0}],edges:[{id:'so',source:'s',target:'o'},{id:'oe',source:'o',target:'e'}]};
describe('independent action configuration',()=>{
 it('runs private references without adding launcher projects',()=>{
  const state=StateSchema.parse({...initialState,projects:[],actions:[graph]});
  expect(state.projects).toEqual([]);expect(targetItem(state,state.actions![0].nodes[1].target)).toEqual(custom);expect(actionErrors(state.actions![0],state)).toEqual([]);
  expect(workspaceExport(state)).toMatchObject({minimumVersion:'0.5.3'});
 });
 it('rejects mixed scopes, cross-action private references, duplicate targets and unsafe delay values',()=>{
  const parse=(g:unknown)=>StateSchema.safeParse({...initialState,actions:[g]}).success;
  for(const target of [{actionId:'other',targetId:'private'},{actionId:'a',targetId:'private',projectId:'p',itemId:'i'}])expect(parse({...graph,nodes:graph.nodes.map(n=>n.id==='o'?{...n,target}:n)})).toBe(false);
  expect(parse({...graph,customTargets:[custom,custom]})).toBe(false);
  for(const beforeDelayMs of [-100,99,600100,null])expect(parse({...graph,nodes:graph.nodes.map(n=>n.id==='o'?{...n,beforeDelayMs}:n)})).toBe(false);
  expect(parse({...graph,nodes:graph.nodes.map(n=>n.id==='s'?{...n,beforeDelayMs:100}:n)})).toBe(false);
 });
});
