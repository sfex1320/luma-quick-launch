import { StateSchema, ActionDefinitionSchema, type ActionDefinition, type ActionNode, type AppState, type SavedTarget, type ActionRun } from '../contracts';
export { refKey } from './actionSchema';
export const nodeNames: Record<ActionNode['kind'],string> = {start:'开始',openApp:'打开软件',openFolder:'打开文件夹',openFile:'打开文件',openWith:'用软件打开文件',import:'导入当前文档',delay:'等待',waitReady:'等待软件就绪',end:'完成'};
export const resultNames = {pending:'等待',running:'进行中',completed:'已完成',failed:'失败',skipped:'跳过',cancelled:'已停止'};
/** Connections define the summary order; parallel layers follow the canvas top to bottom. */
export function orderedRunNodes(run:ActionRun,action?:ActionDefinition) {
 if(!action||action.id!==run.actionId)return run.nodes;
 const remaining=new Map(action.nodes.map(n=>[n.id,n])),done=new Set<string>(),ids:string[]=[];
 while(remaining.size){
  const ready=[...remaining.values()].filter(n=>action.edges.filter(e=>e.target===n.id).every(e=>done.has(e.source))).sort((a,b)=>a.y-b.y||a.x-b.x||a.id.localeCompare(b.id));
  if(!ready.length)break;
  ready.forEach(n=>{ids.push(n.id);done.add(n.id);remaining.delete(n.id);});
 }
 const ends=new Set(action.nodes.filter(n=>n.kind==='end').map(n=>n.id));
 const ordered=[...ids.filter(id=>!ends.has(id)),...ids.filter(id=>ends.has(id))],rank=new Map(ordered.map((id,i)=>[id,i]));
 return [...run.nodes].sort((a,b)=>(rank.get(a.nodeId)??ordered.length)-(rank.get(b.nodeId)??ordered.length));
}
export function targetItem(state: Pick<AppState,'projects'> & Partial<Pick<AppState,'actions'>>, ref?: SavedTarget) { return ref?.actionId?state.actions?.find(a=>a.id===ref.actionId)?.customTargets?.find(t=>t.id===ref.targetId):state.projects.find(p=>p.id===ref?.projectId)?.items.find(i=>i.id===ref?.itemId); }
export function actionErrors(action: ActionDefinition, state?: Pick<AppState,'projects'> & Partial<Pick<AppState,'actions'>>): string[] {
 const parsed=ActionDefinitionSchema.safeParse(action), errors=parsed.success?[]:parsed.error.issues.map(i=>i.message);
 if(state) for(const n of action.nodes){
  const check=(ref:SavedTarget|undefined,kind:string)=>{if(!ref||targetItem(state,ref)?.kind!==kind)errors.push(`${n.label||nodeNames[n.kind]}：目标已失效，请重新选择${kind==='app'?'软件':kind==='folder'?'文件夹':'文件'}`);};
  if(['openApp','openFolder','openFile'].includes(n.kind))check(n.target,n.kind==='openApp'?'app':n.kind==='openFolder'?'folder':'file');
  if(['openWith','import','waitReady'].includes(n.kind))check(n.app,'app');
  n.files?.forEach(f=>check(f,'file'));if(n.sourceFolder)check(n.sourceFolder,'folder');
  if(n.kind==='import'){const item=targetItem(state,n.app);if(item&&/\.exe$/i.test(item.path)){const name=item.path.split(/[\\/]/).pop()?.toLowerCase();if(n.importMode?.startsWith('ps')?name!=='photoshop.exe':name!=='illustrator.exe')errors.push('导入模式与软件不匹配');}}
 }
 return [...new Set(errors)];
}
export function makeAction(template:'empty'|'sequence'|'design'='empty'): ActionDefinition {
 const nodes: ActionNode[]=[{id:'start',kind:'start',x:0,y:120}];
 let pairs: [string,string][]=[];
 if(template==='sequence'){
  nodes.push({id:'a',kind:'openApp',label:'软件 A',x:200,y:120},{id:'d1',kind:'delay',delayMs:3000,x:400,y:120},{id:'b',kind:'openApp',label:'软件 B',x:600,y:120},{id:'d2',kind:'delay',delayMs:2000,x:800,y:120},{id:'c',kind:'openApp',label:'软件 C',x:1000,y:120});
  const order=nodes.map(n=>n.id).concat('end');pairs=order.slice(1).map((id,i)=>[order[i],id]);
 }else if(template==='design'){
  nodes.push({id:'ps',kind:'openApp',label:'Photoshop',x:220,y:0},{id:'ai',kind:'openApp',label:'Illustrator',x:220,y:220},{id:'folder',kind:'openFolder',label:'文件夹 C',x:220,y:440},{id:'psReady',kind:'waitReady',timeoutMs:30000,x:450,y:0},{id:'aiReady',kind:'waitReady',timeoutMs:30000,x:450,y:220},{id:'layers',kind:'import',importMode:'psLayers',x:680,y:0},{id:'place',kind:'import',importMode:'aiEmbedded',x:680,y:220});
  pairs=[['start','ps'],['start','ai'],['start','folder'],['ps','psReady'],['ai','aiReady'],['psReady','layers'],['aiReady','place'],['folder','layers'],['folder','place'],['layers','end'],['place','end']];
 }else pairs=[['start','end']];
 nodes.push({id:'end',kind:'end',x:template==='empty'?240:template==='sequence'?1200:920,y:120});
 return {id:crypto.randomUUID(),name:template==='empty'?'新动作':template==='sequence'?'依次打开三款软件':'设计工作区',description:'',color:'mint',pinned:false,nodes,edges:pairs.map(([source,target],i)=>({id:`edge-${i}`,source,target}))};
}
export function appendNode(g:ActionDefinition,kind:ActionNode['kind'],after?:string,position?:{x:number;y:number}):ActionDefinition {
 if(g.nodes.length>=64)throw new Error('每条动作最多 64 个步骤');
 const anchor=g.nodes.find(n=>n.id===after), id=crypto.randomUUID();
 const node:ActionNode={id,kind,x:position?.x??(anchor?.x??0)+220,y:position?.y??anchor?.y??220,...(kind==='delay'?{delayMs:1000}:{}),...(kind==='waitReady'?{timeoutMs:30000}:{}),...(kind==='import'?{importMode:'psLayers' as const}: {})};
 const outgoing=after?g.edges.filter(e=>e.source===after):[];
 const edges=anchor&&anchor.kind!=='end'?[...g.edges.filter(e=>!outgoing.includes(e)),{id:crypto.randomUUID(),source:anchor.id,target:id},...outgoing.map(e=>({...e,source:id}))]:g.edges;
 return {...g,nodes:[...g.nodes,node],edges};
}
export function layoutAction(g:ActionDefinition):ActionDefinition {
 const levels=new Map(g.nodes.map(n=>[n.id,0]));
 for(let i=0;i<g.nodes.length;i++){let changed=false;for(const e of g.edges){if((levels.get(e.target)??0)<(levels.get(e.source)??0)+1){levels.set(e.target,(levels.get(e.source)??0)+1);changed=true;}}if(!changed)break;}
 const rows=new Map<number,number>();return {...g,nodes:g.nodes.map(n=>{const level=Math.min(levels.get(n.id)??0,g.nodes.length);const row=rows.get(level)??0;rows.set(level,row+1);return {...n,x:level*240,y:row*140};})};
}
export function removeAction(state:AppState,id:string):AppState {return {...state,actions:state.actions?.filter(a=>a.id!==id),projects:state.projects.map(p=>p.workflowId===id?{...p,workflowId:undefined}:p),preferences:{...state.preferences,shortcuts:state.preferences.shortcuts?.filter(b=>b.workflowId!==id)}};}
/** Deleting ordinary references never rewrites workflow source IDs. */
export function cleanReferences(state:AppState):AppState {return {...state,preferences:{...state.preferences,shortcuts:state.preferences.shortcuts?.filter(b=>!b.projectId||state.projects.some(p=>p.id===b.projectId&&(!b.itemId||p.items.some(i=>i.id===b.itemId)))),historySources:state.preferences.historySources?.filter(r=>targetItem(state,r)?.kind==='folder')}};}
export function workspaceExport(state:AppState) {
 const p=state.preferences;
 const entryEnhanced=['taskbarEntryName','taskbarEntryIcon','taskbarEntryCustomIcon','collapseOnOutsideClick','collapseDelayMs'].some(k=>p[k as keyof typeof p]!==undefined);
 const actionEnhanced=state.actions?.some(a=>a.customTargets!==undefined||a.nodes.some(n=>n.beforeDelayMs!==undefined));
 const launchEnhanced=p.keepOpenAfterLaunch!==undefined||p.activationPlacement!==undefined;
 const noticeEnhanced=p.showSuccessNotices!==undefined;
 const lineEnhanced=p.hideActivationLineWhenIdle!==undefined;
 const edgeEnhanced=p.edgeCollapseMode!==undefined||p.hoverReopensClosing!==undefined;
 const enhanced=!!state.actions?.length||state.projects.some(p=>p.workflowId)||p.shortcuts?.some(b=>b.action==='workflow')||['historyEnabled','folderOpenContainer','folderRepeat','appRepeat','tabFallback','edgeActivationMode','hoverDelayMs'].some(k=>p[k as keyof typeof p]!==undefined);
 return entryEnhanced||launchEnhanced||noticeEnhanced||actionEnhanced||lineEnhanced||edgeEnhanced||enhanced?{format:'luma-workspace',minimumVersion:entryEnhanced?'0.7.2':launchEnhanced?'0.6.0':noticeEnhanced?'0.5.4':actionEnhanced?'0.5.3':lineEnhanced?'0.5.2':edgeEnhanced?'0.5.1':'0.5.0',state}:state;
}
export function workspaceImport(raw:unknown):AppState {
 if(typeof raw==='string') raw=parseConfigJson(raw);
 if(raw&&typeof raw==='object'&&'format' in raw){const v=raw as {format:unknown;minimumVersion:unknown;state:unknown};if(v.format!=='luma-workspace'||!['0.5.0','0.5.1','0.5.2','0.5.3','0.5.4','0.6.0','0.7.2'].includes(String(v.minimumVersion))||Object.keys(raw).some(k=>!['format','minimumVersion','state'].includes(k)))throw new Error('不支持此配置版本');return StateSchema.parse(v.state);}
 return StateSchema.parse(raw);
}
// JSON.parse discards duplicate keys; reject them before an action can be reinterpreted.
export function parseConfigJson(text:string):unknown {
 const parsed:unknown=JSON.parse(text),tokens=text.match(/"(?:\\.|[^"\\])*"|[{}\[\],:]|-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?|true|false|null/g)??[];let at=0;
 const walk=()=>{const token=tokens[at++];if(token==='{'){const keys=new Set<string>();if(tokens[at]==='}'){at++;return;}while(at<tokens.length){const key=JSON.parse(tokens[at++]) as string;if(keys.has(key))throw new Error(`配置包含重复字段：${key}`);keys.add(key);at++;walk();if(tokens[at++]==='}')break;}}else if(token==='['){if(tokens[at]===']'){at++;return;}while(at<tokens.length){walk();if(tokens[at++]===']')break;}}};walk();return parsed;
}
export function newerRun(current:ActionRun|null,incoming:ActionRun):boolean {return !current || (current.runId===incoming.runId?incoming.serial>current.serial:incoming.startedAt>=current.startedAt);}
export const normalizedExtensions=(text:string)=>[...new Set(text.split(/[\s,，;；]+/).filter(Boolean).map(s=>(s.startsWith('.')?s:'.'+s).toLowerCase()))];
