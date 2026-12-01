import {z} from 'zod';
import {ActionDefinitionSchema,type ActionDefinition,type AppState,type SavedTarget} from '../contracts';
import {actionErrors,targetItem,refKey,parseConfigJson} from './actions';
const envelope=z.object({format:z.literal('luma-action'),minimumVersion:z.literal('0.5.3'),action:ActionDefinitionSchema}).strict();
export const ACTION_CONFIG_MAX_BYTES=16*1024*1024;
function checkSize(text:string){if(new TextEncoder().encode(text).length>ACTION_CONFIG_MAX_BYTES)throw new Error('动作配置最多 16 MiB');}
const references=(n:ActionDefinition['nodes'][number])=>[n.target,n.app,n.sourceFolder,...n.files??[]].filter((r):r is SavedTarget=>!!r);
function mapReferences(graph:ActionDefinition,map:(r:SavedTarget)=>SavedTarget):ActionDefinition{
 return {...graph,nodes:graph.nodes.map(n=>({...n,...(n.target?{target:map(n.target)}:{}),...(n.app?{app:map(n.app)}:{}),...(n.sourceFolder?{sourceFolder:map(n.sourceFolder)}:{}),...(n.files?{files:n.files.map(map)}:{})}))};
}
export function exportAction(graph:ActionDefinition,state:Pick<AppState,'projects'>&Partial<Pick<AppState,'actions'>>){
 const action=ActionDefinitionSchema.parse(graph),sources={...state,actions:[...state.actions?.filter(a=>a.id!==action.id)??[],action]};
 const errors=actionErrors(action,sources);if(errors.length)throw new Error(errors.join('；'));
 const targets=new Map<string,NonNullable<ActionDefinition['customTargets']>[number]>();
 const portable=mapReferences(action,r=>{
  const key=refKey(r);if(!targets.has(key)){const item=targetItem(sources,r)!;if(item.kind==='url')throw new Error('动作目标类型不符');targets.set(key,{id:crypto.randomUUID(),name:item.name,path:item.path,kind:item.kind});}
  return {actionId:action.id,targetId:targets.get(key)!.id};
 });
 const output=envelope.parse({format:'luma-action',minimumVersion:'0.5.3',action:{...portable,customTargets:[...targets.values()]}});checkSize(JSON.stringify(output,null,2));return output;
}
export function importAction(raw:unknown):ActionDefinition{
 if(typeof raw==='string'){checkSize(raw);raw=parseConfigJson(raw);}
 const graph=envelope.parse(raw).action;
 if(graph.nodes.some(n=>references(n).some(r=>r.actionId!==graph.id)))throw new Error('动作配置必须包含独立自定义目标');
 const errors=actionErrors(graph,{projects:[],actions:[graph]});if(errors.length)throw new Error(errors.join('；'));
 const id=crypto.randomUUID();return ActionDefinitionSchema.parse({...mapReferences(graph,r=>({actionId:id,targetId:r.targetId!})),id,pinned:false});
}
