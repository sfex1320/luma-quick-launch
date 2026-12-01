import {lazy,Suspense,useEffect,useMemo,useRef,useState} from 'react';
import {ListOrdered,Workflow} from 'lucide-react';
import {ActionDefinitionSchema,StateSchema,type ActionDefinition,type ActionNode,type AppState,type ActionCapabilities,type ImportedShortcut,type SavedTarget} from '../contracts';
import {request,subscribeCommittedState} from '../bridge';
import {actionErrors,appendNode,layoutAction,makeAction,nodeNames,removeAction} from '../core/actions';
import {fingerprint} from '../core/workspaceSync';
import {exportAction,importAction,ACTION_CONFIG_MAX_BYTES} from '../core/actionTransfer';
import {referenceKey} from '../core/urls';
import {ActionSimpleEditor} from './ActionSimpleEditor';
import {ActionIcon} from './ActionIcon';
import {appendSequenceImports,sequenceSteps} from '../core/actionSequence';
import {ActionNodeInspector} from './ActionNodeInspector';
import {ActionRunStatus} from './ActionRunStatus';
import type {ActionRuntime} from './useActionRuntime';
import './action-settings.css';
import {nativeMode} from '../bridge';
import {ACTION_DRAG_MIME,beginActionDrag,endActionDrag} from '../core/actionDrag';
import {ActionTemplatePicker} from './ActionTemplatePicker';
import {addDroppedApps} from '../core/actionDrop';

const ActionCanvas = lazy(() => import('./ActionCanvas').then(module => ({default: module.ActionCanvas})));

type Cached={graph:ActionDefinition;base:string};
const drafts=new Map<string,Cached>();let lastSelected='';
export default function ActionSettings({state,save,runtime}:{state:AppState;save:(change:(s:AppState)=>AppState)=>Promise<AppState>;runtime:ActionRuntime}){
 const actions=state.actions??[], first=actions.find(a=>a.id===lastSelected)??actions[0], initial=drafts.get(lastSelected)??(first?{graph:first,base:fingerprint(first)}:null);
 const [draft,setDraft]=useState<ActionDefinition|null>(initial?.graph??null),base=useRef(initial?.base??'');
 const [view,setView]=useState<'list'|'detail'>('list');
 const [mode,setMode]=useState<'simple'|'advanced'>('simple');
 const steps=useMemo(()=>draft ? sequenceSteps(draft) : null,[draft]);
 const simple=mode==='simple'&&steps!==null;
 const advancedOpen=view==='detail'&&!simple;
 const current=useRef(draft);current.current=draft;
 const [selected,setSelected]=useState<string|null>(null),[error,setError]=useState(''),[notice,setNotice]=useState(''),[busy,setBusy]=useState(false),busyRef=useRef(false);
 const [past,setPast]=useState<ActionDefinition[]>([]),[future,setFuture]=useState<ActionDefinition[]>([]);
 const [connectionsOpen,setConnectionsOpen]=useState(false);
 const selectedNode=draft?.nodes.find(node=>node.id===selected);
 const needsCapabilities=advancedOpen&&!!selectedNode?.app;
 const [capabilities,setCapabilities]=useState<ActionCapabilities|null>(null);
 const alive=useRef(true),importInput=useRef<HTMLInputElement>(null);
 const editState=useMemo(()=>draft?{...state,actions:[...state.actions?.filter(a=>a.id!==draft.id)??[],draft]}:state,[state,draft]);
 useEffect(()=>{alive.current=true;return()=>{alive.current=false;};},[]);
 useEffect(()=>{if(!needsCapabilities)return;let active=true;const refresh=()=>void request('action.getCapabilities',{}).then(c=>{if(active)setCapabilities(c);}).catch(e=>{if(active)setNotice(e.message);});refresh();const unsub=subscribeCommittedState(refresh);return()=>{active=false;unsub();};},[needsCapabilities]);
 const remember=(g:ActionDefinition)=>{current.current=g;setDraft(g);drafts.set(g.id,{graph:g,base:base.current});lastSelected=g.id;while(drafts.size>50)drafts.delete(drafts.keys().next().value!);};
 const edit=(g:ActionDefinition)=>{if(busyRef.current)return;if(current.current&&fingerprint(current.current)===fingerprint(g))return;const previous=current.current;setPast(p=>[...p,...(previous?[previous]:[])].slice(-50));setFuture([]);remember(g);setError('');setNotice('');};
 const choose=(g:ActionDefinition)=>{
  if(busyRef.current)return;
  const cached=drafts.get(g.id);
  const changed=cached&&fingerprint(cached.graph)!==cached.base?cached:undefined;
  base.current=changed?.base??fingerprint(g);remember(changed?.graph??g);
  setSelected(null);setPast([]);setFuture([]);setError('');setNotice('');setMode('simple');setView('detail');
 };
 const create=(template:Parameters<typeof makeAction>[0])=>{if(actions.length>=50){setError('最多保存 50 条动作');return;}base.current='';remember(makeAction(template));setSelected(null);setPast([]);setFuture([]);setError('');setNotice(template==='empty'?'':'请为模板选择目标。');setMode(template==='empty'?'simple':'advanced');setView('detail');};
 const undo=()=>{if(!past.length||!draft||busyRef.current)return;setFuture(f=>[draft,...f]);remember(past.at(-1)!);setPast(p=>p.slice(0,-1));};
 const redo=()=>{if(!future.length||!draft||busyRef.current)return;setPast(p=>[...p,draft]);remember(future[0]);setFuture(f=>f.slice(1));};
 const removeNode=()=>{if(!selected||!draft)return;edit({...draft,nodes:draft.nodes.filter(n=>n.id!==selected),edges:draft.edges.filter(e=>e.source!==selected&&e.target!==selected)});setSelected(null);};
 const duplicate=()=>{const node=draft?.nodes.find(n=>n.id===selected);if(!node||!draft)return;if(draft.nodes.length>=64){setError('每条动作最多 64 个步骤');return;}const copy={...node,id:crypto.randomUUID(),x:node.x+30,y:node.y+120};edit({...draft,nodes:[...draft.nodes,copy]});setSelected(copy.id);};
 const add=(kind:ActionNode['kind'],position?:{x:number;y:number})=>{if(!draft)return;try{const next=appendNode(draft,kind,position?undefined:selected??undefined,position);edit(next);setSelected(next.nodes.at(-1)!.id);}catch(e){setError((e as Error).message);}};
 const draftStamp=useMemo(()=>draft?fingerprint(draft):'',[draft]);
 const dirty=!!draft&&draftStamp!==base.current;
 const savedAction=actions.find(action=>action.id===draft?.id);
 const localDrafts=view==='list'?[...drafts.values()].filter(entry=>!actions.some(a=>a.id===entry.graph.id)&&(!entry.base||fingerprint(entry.graph)!==entry.base)):[];
 const savedStamp=useMemo(()=>savedAction?fingerprint(savedAction):'',[savedAction]);
 const problems=useMemo(()=>advancedOpen&&draft?actionErrors(draft,editState):[],[advancedOpen,draft,editState]);
 const invalidBindings=useMemo(()=>new Set(advancedOpen&&connectionsOpen?(state.actions??[]).filter(action=>actionErrors(action,state).length).map(action=>action.id):[]),[state,advancedOpen,connectionsOpen]);
 useEffect(()=>{const guard=(e:BeforeUnloadEvent)=>{if(dirty){e.preventDefault();e.returnValue='';}};window.addEventListener('beforeunload',guard);return()=>window.removeEventListener('beforeunload',guard);},[dirty]);
 useEffect(()=>{if(!draft)return;const remote=actions.find(a=>a.id===draft.id);
  if(!remote){
   if(base.current&&!dirty){
    drafts.delete(draft.id);base.current='';current.current=null;setDraft(null);setView('list');
   }
   return;
  }
  if(fingerprint(remote)===base.current)return;
  if(dirty&&base.current){const original=JSON.parse(base.current) as ActionDefinition;if(fingerprint({...original,pinned:remote.pinned})===fingerprint(remote)){base.current=fingerprint(remote);const next={...draft,pinned:draft.pinned===original.pinned?remote.pinned:draft.pinned};remember(next);setPast(p=>p.map(g=>({...g,pinned:g.pinned===original.pinned?remote.pinned:g.pinned})));setFuture(p=>p.map(g=>({...g,pinned:g.pinned===original.pinned?remote.pinned:g.pinned})));}return;}
  if(!dirty){base.current=fingerprint(remote);remember(remote);}
 },[state]);
 const commit=async(run:boolean)=>{
  if(!draft||busyRef.current)return;busyRef.current=true;setBusy(true);setError('');setNotice('');
  const snapshot=structuredClone(draft),expectedBase=base.current;
  try{
   const parsed=ActionDefinitionSchema.safeParse(snapshot);if(!parsed.success)throw new Error(parsed.error.issues.map(i=>i.message).filter((v,i,a)=>a.indexOf(v)===i).join('；'));
   const acknowledged=await save(s=>{const existing=s.actions?.find(a=>a.id===snapshot.id);if((existing?fingerprint(existing):'')!==expectedBase)throw new Error('此动作已在另一窗口更改。草稿已保留，请重新载入已保存动作后合并。');return StateSchema.parse({...s,actions:existing?(s.actions??[]).map(a=>a.id===snapshot.id?snapshot:a):[...s.actions??[],snapshot]});});
   const saved=acknowledged.actions?.find(a=>a.id===snapshot.id);if(!saved||fingerprint(saved)!==fingerprint(snapshot))throw new Error('保存确认与草稿不一致，本次未运行。');
   base.current=fingerprint(saved);drafts.delete(snapshot.id);if(alive.current)setNotice(`已保存 · 修订 r${acknowledged.revision}`);
   if(run){const errors=actionErrors(saved,acknowledged);if(errors.length)throw new Error(errors.join('；'));await runtime.start(saved.id);}
  }catch(e){if(alive.current)setError((e as Error).message);}finally{busyRef.current=false;if(alive.current)setBusy(false);}
 };
 const pick=async(kind:'app'|'file'|'folder'):Promise<SavedTarget[]>=>{
  const actionId=current.current?.id;if(!actionId)throw new Error('请先创建动作');
  const imported=kind==='folder'?await request('shell.pickFolder',{}).then(f=>f?[{...f,kind:'folder' as const}]:[]):await request(kind==='app'?'action.pickFiles':'shell.pickFiles',{});
  if(!imported.length)return [];if(imported.some(i=>i.kind!==kind))throw new Error(`请选择${kind==='app'?'软件':kind==='folder'?'文件夹':'文件'}，本次未添加不匹配目标。`);
  const graph=current.current;if(!alive.current||!graph||graph.id!==actionId||busyRef.current)throw new Error('动作已切换，请重新选择目标');
  const targets=[...graph.customTargets??[]];
  const refs=imported.map(i=>{let target=targets.find(t=>referenceKey(t.path)===referenceKey(i.path)&&t.kind===kind);if(!target){target={id:crypto.randomUUID(),name:i.name,path:i.path,kind};targets.push(target);}return {actionId,targetId:target.id};});
  if(targets.length>200)throw new Error('每条动作最多 200 个自定义目标');
  edit({...graph,customTargets:targets});return refs;
 };
 const dropApps=async(files:File[])=>{
  if(!draft||busyRef.current)return;
  if(!nativeMode){setError('请在 Luma 桌面程序中拖入软件快捷方式或 EXE');return;}
  if(!files.length){setError('未收到文件对象，请从资源管理器重新拖入');return;}
  const actionId=draft.id;busyRef.current=true;setBusy(true);setError('');
  try{
   const imported=await request('action.resolveDrop',{},files);
   if(!alive.current||current.current?.id!==actionId)throw new Error('动作已切换，请重新拖入软件');
   const next=addDroppedApps(current.current,imported);
   busyRef.current=false;
   edit(next);
   setSelected(next.nodes.at(-1)?.id??null);
   setNotice(`已把 ${imported.length} 个软件加入动作草稿，请检查连线后保存。`);
  }catch(e){if(alive.current)setError((e as Error).message);}
  finally{busyRef.current=false;if(alive.current)setBusy(false);}
 };
 const importSequence=async(pickEntries:()=>Promise<ImportedShortcut[]>)=>{
  if(!draft||busyRef.current)return;
  const actionId=draft.id;
  busyRef.current=true;setBusy(true);setError('');
  try{
   const files=await pickEntries();
   const active=current.current;
   if(!alive.current||!active||active.id!==actionId)return;
   if(!files.length)return;
   const next=appendSequenceImports(active,files);
   busyRef.current=false;
   edit(next);
  }catch(e){if(alive.current)setError((e as Error).message);}
  finally{busyRef.current=false;if(alive.current)setBusy(false);}
 };
 const runSaved=async()=>{
  if(!draft||busyRef.current||dirty)return;
  busyRef.current=true;setBusy(true);setError('');setNotice('');
  try{
   const latest=await request('app.getState',{});
   if(!alive.current)return;
   const saved=latest.actions?.find(action=>action.id===draft.id);
   if(!saved||fingerprint(saved)!==base.current)throw new Error('动作已在其他窗口修改，请重新载入后试运行。');
   const problems=actionErrors(saved,latest);
   if(problems.length)throw new Error(problems.join('；'));
   await runtime.start(saved.id);
  }catch(e){if(alive.current)setError((e as Error).message);}
  finally{busyRef.current=false;if(alive.current)setBusy(false);}
 };
 const forkConflictingDraft=()=>{
  if(!draft||busyRef.current)return;
  if(actions.length>=50){setError('最多保存 50 条动作，可先导出草稿。');return;}
  const copy=structuredClone(draft);
  copy.id=crypto.randomUUID();
  copy.name=copy.name.slice(0,55)+' · 副本';
  copy.pinned=false;
  for(const node of copy.nodes){
   for(const ref of [node.target,node.app,node.sourceFolder,...node.files??[]]){
    if(ref?.actionId===draft.id)ref.actionId=copy.id;
   }
  }
  drafts.delete(draft.id);base.current='';remember(copy);setSelected(null);setPast([]);setFuture([]);
  setError('');setNotice('已保留为独立草稿，可以保存副本。');
 };
 const reloadSaved=()=>{
  const saved=actions.find(action=>action.id===draft?.id);
  if(!saved||dirty&&!confirm('放弃此动作的本地草稿，载入已保存版本？'))return;
  drafts.delete(saved.id);choose(saved);
 };
 const exportSelected=()=>{if(!draft)return;try{const output=exportAction(draft,editState);const url=URL.createObjectURL(new Blob([JSON.stringify(output,null,2)],{type:'application/json'}));const link=document.createElement('a');link.href=url;link.download=`luma-action-${draft.name.replace(/[<>:"/\\|?*\x00-\x1f]/g,'_')}.json`;link.click();setTimeout(()=>URL.revokeObjectURL(url),1000);setNotice(`已导出「${draft.name}」当前配置${dirty?'（含未保存变更）':''}及所需目标。`);setError('');}catch(e){setError((e as Error).message);}};
 const importSelected=async(file:File)=>{if(busyRef.current)return;busyRef.current=true;setBusy(true);setError('');setNotice('正在读取动作配置…');try{if(file.size>ACTION_CONFIG_MAX_BYTES)throw new Error('动作配置最多 16 MiB');if(actions.length>=50)throw new Error('最多保存 50 条动作');const graph=importAction(await file.text());if(!alive.current)return;base.current='';remember(graph);setSelected(null);setPast([]);setFuture([]);setError('');setNotice('已导入为新动作草稿，请检查目标路径后保存。');setMode('simple');setView('detail');}catch(e){if(alive.current)setError((e as Error).message);}finally{busyRef.current=false;if(alive.current)setBusy(false);}};
 const deletion=async()=>{if(!draft||busyRef.current)return;const bindings=state.projects.filter(p=>p.workflowId===draft.id).map(p=>p.name),shortcuts=state.preferences.shortcuts?.filter(s=>s.workflowId===draft.id).length??0;if(!confirm(`删除动作「${draft.name}」？将解除按钮：${bindings.join('、')||'无'}；快捷键 ${shortcuts} 条。`))return;busyRef.current=true;setBusy(true);try{if(base.current)await save(s=>{
  const saved=s.actions?.find(action=>action.id===draft.id);
  if(!saved||fingerprint(saved)!==base.current)throw new Error('此动作已在另一窗口更改，请载入最新版本后删除。');
  return removeAction(s,draft.id);
 });drafts.delete(draft.id);base.current='';lastSelected='';setDraft(null);setError('');setView('list');}catch(e){setError((e as Error).message);}finally{busyRef.current=false;setBusy(false);}};
 return <div className="action-settings" onKeyDown={e=>{if(view!=='detail'||e.defaultPrevented||e.nativeEvent.isComposing||e.repeat||(e.target as Element).closest('input,textarea,select,[contenteditable]:not([contenteditable="false"]),[role="dialog"]')||document.querySelector('[role="dialog"],dialog[open]'))return;if(e.ctrlKey&&!e.altKey&&e.code==='KeyZ'){e.preventDefault();e.shiftKey?redo():undo();}else if(!simple&&e.code==='Delete'){e.preventDefault();removeNode();}}}>
 {view==='list'?<><ActionRunStatus runtime={runtime} action={actions.find(a=>a.id===runtime.run?.actionId)}/><section className="action-overview" aria-label="动作列表"><div className="action-overview-head"><strong>已保存动作 · {actions.length} / 50</strong><div className="action-overview-controls"><button disabled={busy} onClick={()=>create('empty')}>新建动作</button><ActionTemplatePicker disabled={busy} onCreate={create}/><button disabled={busy} onClick={()=>importInput.current?.click()}>导入动作…</button></div></div><div className="action-card-grid">{actions.map(a=>{const cached=drafts.get(a.id),unsaved=!!cached&&fingerprint(cached.graph)!==cached.base;return <button className="action-card" aria-label={`编辑动作 ${a.name}`} key={a.id} disabled={busy} onClick={()=>choose(a)}><ActionIcon action={a} state={state} size={34}/><strong>{a.name}</strong><small>{a.description||`${a.nodes.filter(n=>n.kind!=='start'&&n.kind!=='end').length} 个步骤`}</small><span className="action-card-foot">{unsaved?'有未保存草稿':a.pinned?'已显示独立按钮':'点击编辑'}</span></button>;})}{localDrafts.map(entry=><button className="action-card action-card-draft" aria-label={`编辑动作 ${entry.graph.name}`} key={entry.graph.id} disabled={busy} onClick={()=>choose(entry.graph)}><ActionIcon action={entry.graph} state={state} size={34}/><strong>{entry.graph.name}</strong><small>{entry.graph.nodes.filter(n=>n.kind!=='start'&&n.kind!=='end').length} 个步骤 · {entry.base?'原动作已删除':'尚未保存'}</small><span className="action-card-foot">继续编辑草稿</span></button>)}</div>{!actions.length&&!localDrafts.length&&<p>还没有动作。新建一个动作，或从模板开始。</p>}</section></>:<>
 <div className="action-detail-head"><button disabled={busy} onClick={()=>setView('list')}>← 返回动作列表</button><span>{draft?.name||'动作编辑'}</span>
  {draft&&<div className="action-modes" role="group" aria-label="编辑模式">
   <button aria-pressed={simple} disabled={busy||steps===null} title={steps===null?'分支、进阶步骤或待配置目标需要进阶编辑':'按执行顺序编辑'} onClick={()=>{setMode('simple');setSelected(null);}}><ListOrdered size={15}/>简单</button>
   <button aria-pressed={!simple} disabled={busy} onClick={()=>setMode('advanced')}><Workflow size={15}/>进阶</button>
  </div>}</div>
 {simple&&draft&&steps?<><ActionRunStatus runtime={runtime} action={actions.find(a=>a.id===runtime.run?.actionId)}/>
  <ActionSimpleEditor action={draft} state={state} steps={steps} busy={busy} dirty={dirty} saved={actions.some(a=>a.id===draft.id)}
   canUndo={past.length>0} canRedo={future.length>0} onEdit={edit} onError={setError} onImport={pickEntries=>void importSequence(pickEntries)}
   onSave={()=>void commit(false)} onRun={()=>void runSaved()} onUndo={undo} onRedo={redo} onExport={exportSelected} onReload={reloadSaved} onDelete={()=>void deletion()}/>
 </>:<>
 <section className="action-list"><label className="action-picker-label" htmlFor="saved-action-picker">已保存动作</label><div className="action-picker-row"><select id="saved-action-picker" aria-label="已保存动作" disabled={busy} value={actions.some(a=>a.id===draft?.id)?draft!.id:''} onChange={e=>{const a=actions.find(a=>a.id===e.target.value);if(a)choose(a);}}><option value="">选择动作 · {actions.length} / 50</option>{actions.map(a=><option key={a.id} value={a.id}>{a.name}</option>)}</select><button disabled={busy} onClick={()=>create('empty')}>新建动作</button><ActionTemplatePicker disabled={busy} onCreate={create}/></div></section>
 <ActionRunStatus runtime={runtime} action={actions.find(a=>a.id===runtime.run?.actionId)}/>
 <div className="action-drag-row"><button className="action-drag-handle" aria-label="拖动已保存动作到顶部面板" disabled={busy||!actions.some(a=>a.id===draft?.id)} draggable={!busy&&actions.some(a=>a.id===draft?.id)} title="按住此手柄，拖到顶部面板的添加动作区域" onDragEnd={endActionDrag} onDragStart={e=>{const saved=actions.find(a=>a.id===draft?.id);if(!saved){e.preventDefault();return;}setNotice(dirty?'拖入已保存版本；本地草稿不会保存或执行。':'拖到顶部添加动作区域；松手只添加入口。');if(nativeMode){e.preventDefault();void request('action.beginDrag',{id:saved.id}).then(r=>{if(alive.current)setNotice(r.message);}).catch(e=>{if(alive.current)setError(e.message);});}else{e.dataTransfer.setData(ACTION_DRAG_MIME,beginActionDrag(saved.id,saved.name));e.dataTransfer.effectAllowed='copy';}}}>⠿ 拖到顶部面板</button><span>{actions.some(a=>a.id===draft?.id)?'保存不会自动运行；点击顶部动作按钮或“保存并试运行”执行，也可绑定快捷键。':'请先保存新动作，再拖入顶部面板。'}</span></div>
 {draft?<><div className="action-meta"><label>动作名称<input maxLength={60} value={draft.name} onChange={e=>edit({...draft,name:e.target.value})}/></label><label>描述<input maxLength={160} value={draft.description} onChange={e=>edit({...draft,description:e.target.value})}/></label><label>颜色<select value={draft.color} onChange={e=>edit({...draft,color:e.target.value as ActionDefinition['color']})}>{Object.entries({mint:'薄荷绿',blue:'蓝色',violet:'紫色',peach:'蜜桃',gold:'金色'}).map(([k,v])=><option key={k} value={k}>{v}</option>)}</select></label><label className="action-check"><input type="checkbox" checked={draft.pinned} onChange={e=>edit({...draft,pinned:e.target.checked})}/>显示独立动作按钮</label></div>
 <div className="action-toolbar"><button disabled={busy||!past.length} onClick={undo}>撤销</button><button disabled={busy||!future.length} onClick={redo}>重做</button><button disabled={busy||!selected} onClick={duplicate}>复制步骤</button><button disabled={busy||!selected} onClick={removeNode}>删除步骤</button><button disabled={busy} onClick={()=>edit(layoutAction(draft))}>自动排布</button><span>{dirty?'有未保存变更':'已保存'}</span><button disabled={busy} onClick={()=>void commit(false)}>保存动作</button><button className="cp-primary" disabled={busy} onClick={()=>void commit(true)}>{busy?'正在确认保存…':'保存并试运行'}</button></div>
 <div className="action-transfer-row"><button disabled={busy} onClick={exportSelected}>导出此动作</button><button disabled={busy} onClick={()=>importInput.current?.click()}>导入动作…</button><span>配置包含步骤、延迟和目标路径，可独立备份。</span></div>
 <div className="action-external-drop" onDragOver={e=>{if(Array.from(e.dataTransfer.types).includes('Files')){e.preventDefault();e.stopPropagation();e.dataTransfer.dropEffect='copy';}}} onDrop={e=>{if(Array.from(e.dataTransfer.types).includes('Files')){e.preventDefault();e.stopPropagation();void dropApps(Array.from(e.dataTransfer.files));}}}>从资源管理器拖入软件快捷方式或 EXE，加入当前动作草稿；保存前不会运行。</div>
 <div className="action-workbench"><Suspense fallback={<p role="status">正在打开进阶画布…</p>}><ActionCanvas key={draft.id} graph={draft} state={editState} selected={selected} onSelect={setSelected} onChange={edit} onAdd={(kind,pos)=>add(kind,pos)} run={runtime.run}/></Suspense><aside className="action-tools"> {selectedNode?<ActionNodeInspector key={selected} node={selectedNode} graph={draft} state={editState} capabilities={capabilities} onChange={node=>edit({...current.current!,nodes:current.current!.nodes.map(n=>n.id===node.id?node:n)})} onPick={pick}/>:<p>点击画布步骤编辑参数。点击选中连线后按 Delete 删除，也可双击或在下方逐条删除。</p>}<details open><summary>步骤库 · 点击或拖入</summary><div className="action-library">{Object.entries(nodeNames).map(([kind,name])=><button disabled={busy||kind==='start'&&draft.nodes.some(n=>n.kind==='start')} key={kind} draggable onDragStart={e=>{e.dataTransfer.setData('application/luma-action-step',kind);e.dataTransfer.effectAllowed='copy';}} onClick={()=>add(kind as ActionNode['kind'])}>＋ {name}</button>)}</div><p>{selected?'新增步骤接在所选步骤后；完成节点后不自动连接。':'选择步骤再添加可自动接线。拖拽端口连线，多个出口并行，汇合等待全部上游。'}</p></details>
</aside></div>
 <details className="action-connections" open={connectionsOpen} onToggle={e=>setConnectionsOpen(e.currentTarget.open)}><summary>连线与按钮绑定</summary>{connectionsOpen&&<><div className="action-edge-list">{draft.edges.map(e=><div key={e.id}><span>{draft.nodes.find(n=>n.id===e.source)?.label||nodeNames[draft.nodes.find(n=>n.id===e.source)?.kind??'start']} → {draft.nodes.find(n=>n.id===e.target)?.label||nodeNames[draft.nodes.find(n=>n.id===e.target)?.kind??'end']}</span><button onClick={()=>edit({...draft,edges:draft.edges.filter(edge=>edge.id!==e.id)})}>删除连线</button></div>)}</div>
 <p>先保存动作，再绑定现有项目按钮。项目内部入口与“打开原入口”保留原打开方式。</p>{state.projects.map(p=><label className="action-binding" key={p.id}>{p.name}<select aria-label={`点击动作 ${p.name}`} value={p.workflowId??''} disabled={busy} onChange={e=>{const id=e.target.value;void save(s=>({...s,projects:s.projects.map(item=>item.id===p.id?{...item,workflowId:id||undefined}:item)})).catch(e=>setError(e.message));}}><option value="">打开原入口</option>{actions.map(a=><option key={a.id} value={a.id}>{a.name}{invalidBindings.has(a.id)?' · 目标不可用':''}</option>)}</select></label>)}
 </>}</details><div className="action-footer"><button disabled={busy} onClick={()=>void deletion()}>删除动作…</button><button disabled={busy||!actions.some(a=>a.id===draft.id)} onClick={reloadSaved}>重新载入已保存动作</button></div>
 {!!problems.length&&<details className="action-validation"><summary>需要检查 {problems.length} 项</summary><ul>{problems.map(e=><li key={e}>{e}</li>)}</ul></details>}
 </>:<p className="empty-message">把常用步骤连成动作。创建一个动作，或从模板开始。</p>}
 {!draft&&<button disabled={busy} onClick={()=>importInput.current?.click()}>导入动作…</button>}
 </>}
 </>}
 {view==='detail'&&draft&&dirty&&!busy&&base.current&&savedStamp!==base.current&&
  <div className="action-conflict"><span>已保存的动作已变更。</span><button onClick={forkConflictingDraft}>保留草稿为副本</button><button onClick={exportSelected}>导出草稿</button></div>}
 {notice&&<p role="status" className="action-notice">{notice}</p>}{error&&<p role="alert" className="action-error">{error}</p>}
 <input hidden ref={importInput} type="file" accept=".json,application/json" onChange={e=>{const file=e.target.files?.[0];if(file)void importSelected(file);e.target.value='';}}/>
 </div>;
}
