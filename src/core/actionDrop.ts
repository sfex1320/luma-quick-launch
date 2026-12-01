import {ActionDefinitionSchema,type ActionDefinition,type ImportedShortcut} from '../contracts';
import {appendNode} from './actions';
import {referenceKey} from './urls';

export function addDroppedApps(graph:ActionDefinition,files:ImportedShortcut[]):ActionDefinition{
 if(files.some(file=>file.kind!=='app'))throw new Error('只能拖入软件快捷方式或 EXE');
 if(!files.length)return graph;
 if(graph.nodes.length+files.length>64)throw new Error('每条动作最多 64 个步骤');
 const targets=[...graph.customTargets??[]];
 let next=graph,after=graph.nodes.find(node=>node.kind==='start')?.id;
 for(const file of files){
  let target=targets.find(entry=>entry.kind==='app'&&referenceKey(entry.path)===referenceKey(file.path));
  if(!target){target={id:crypto.randomUUID(),name:file.name,path:file.path,kind:'app'};targets.push(target);}
  if(targets.length>200)throw new Error('每条动作最多 200 个自定义目标');
  next=appendNode(next,'openApp',after);
  const node=next.nodes.at(-1)!;
  next={...next,nodes:[...next.nodes.slice(0,-1),{...node,label:file.name,target:{actionId:graph.id,targetId:target.id}}]};
  after=node.id;
 }
 const checked=ActionDefinitionSchema.safeParse({...next,customTargets:targets});
 if(!checked.success)throw new Error(checked.error.issues[0]?.message||'软件路径不符合动作要求');
 return checked.data;
}
