import {useEffect,useLayoutEffect,useRef,useState} from 'react';
import {createPortal} from 'react-dom';
import {LayoutGrid, RotateCcw} from 'lucide-react';
import {request} from '../bridge';
import type {DesktopResult,DesktopStatus} from '../contracts';
import './desktop-organizer.css';
interface Props {expanded:boolean;toolbar:HTMLDivElement|null;showSuccessNotices:boolean;onInteraction:(active:boolean)=>void;onSettings:()=>void}
export function DesktopOrganizer({expanded,toolbar,showSuccessNotices,onInteraction,onSettings}:Props){
 const [open,setOpen]=useState(false),[confirm,setConfirm]=useState(false),[busy,setBusy]=useState(false),[status,setStatus]=useState<DesktopStatus|null>(null),[result,setResult]=useState<DesktopResult|null>(null),[error,setError]=useState('');
 const root=useRef<HTMLDivElement>(null),menu=useRef<HTMLElement>(null),button=useRef<HTMLButtonElement>(null),working=useRef(false),visible=useRef(expanded);
 const [undoAfterMove, setUndoAfterMove] = useState(false);
 const [position,setPosition]=useState({top:120,right:24});
 const requestGeneration=useRef(0);
 visible.current=expanded;
 useEffect(()=>{onInteraction(expanded&&(busy||open||confirm));},[expanded,busy,open,confirm,onInteraction]);
 useEffect(()=>{if(!expanded){setOpen(false);setConfirm(false);}},[expanded]);
 useLayoutEffect(()=>{
  const place=()=>{const rect=root.current?.getBoundingClientRect();if(rect)setPosition({top:rect.bottom+17,right:Math.max(19,innerWidth-rect.right)});};
  place();window.addEventListener('resize',place);return()=>window.removeEventListener('resize',place);
 },[toolbar,expanded,open,confirm,busy]);
 useEffect(()=>{
  if(!open&&!confirm)return;
  const outside=(event:PointerEvent)=>{if(!root.current?.contains(event.target as Node)&&!menu.current?.contains(event.target as Node)){setOpen(false);setConfirm(false);}};
  const escape=(event:KeyboardEvent)=>{if(event.key==='Escape'){event.preventDefault();event.stopPropagation();setOpen(false);setConfirm(false);button.current?.focus();}};
  document.addEventListener('pointerdown',outside);document.addEventListener('keydown',escape);
  return()=>{document.removeEventListener('pointerdown',outside);document.removeEventListener('keydown',escape);};
 },[open,confirm]);
 useEffect(()=>{if(open&&!busy)menu.current?.querySelector<HTMLButtonElement>('button:not(:disabled)')?.focus();},[open,busy]);
 function acceptStatus(next:DesktopStatus,generation:number,authoritative=true){
  if(generation!==requestGeneration.current)return;
  setStatus(next);setUndoAfterMove(false);if(authoritative)setResult(next.lastResult);
 }
 async function readStatus(generation:number){const next=await request('desktop.getStatus',{});acceptStatus(next,generation);if(!next.available)throw new Error(next.message);return next;}
 function begin(){if(working.current)return 0;working.current=true;setBusy(true);setError('');return ++requestGeneration.current;}
 function end(generation:number){if(generation!==requestGeneration.current)return;working.current=false;setBusy(false);}
 async function showOptions(){
  if(open){setOpen(false);return;}const generation=begin();if(!generation)return;
  setConfirm(false);setOpen(true);try{await readStatus(generation);}catch(e){setError((e as Error).message);}finally{end(generation);}
 }
 async function organize(disableAutoArrange=false){
  const generation=begin();if(!generation)return;
  setOpen(false);setConfirm(false);
  try{
   const current=await readStatus(generation);
   if(current.autoArrange&&!disableAutoArrange){if(visible.current)setConfirm(true);return;}
   const next=await request('desktop.organize',{disableAutoArrange});setResult(next);
   if(!next.completed)setError(next.message);
   if(next.completed && next.changedCount > 0) {
     // A verified move has a durable undo snapshot. Read it again when the user requests options.
     setUndoAfterMove(true);
   }
  }catch(e){setError((e as Error).message);}finally{end(generation);}
 }
 async function restore(){
  const generation=begin();if(!generation)return;setOpen(false);
  try{const next=await request('desktop.restore',{});setResult(next);if(!next.completed)setError(next.message);}
  catch(e){setError((e as Error).message);}finally{end(generation);}
 }
 const outcome=result?`${result.message}（已改变 ${result.changedCount}，已核验 ${result.verifiedCount}）`:'';
 const showResult=result&&(!result.completed||showSuccessNotices);
 const popupParent=document.getElementById('root')??document.body;
 return toolbar?createPortal(<div ref={root} className="desktop-organizer" onKeyDown={event=>{
  if((event.shiftKey&&event.key==='F10')||event.key==='ContextMenu'){event.preventDefault();event.stopPropagation();void showOptions();}
 }}>
  <button ref={button} className="desktop-organizer-main" aria-label="桌面整理" title="桌面整理" aria-haspopup="menu" aria-expanded={open} disabled={busy} onClick={()=>void organize()} onContextMenu={event=>{event.preventDefault();event.stopPropagation();void showOptions();}}><LayoutGrid size={17}/></button>
  {(undoAfterMove || status?.restoreTime) && expanded && <button className="desktop-organizer-main desktop-undo" aria-label="撤销上次整理" title="撤销上次整理" disabled={busy} onClick={() => void restore()}><RotateCcw size={15}/></button>}
  {expanded&&(open||confirm)&&createPortal(<section ref={menu} style={position} data-cascade-layout={`${position.top}:${position.right}`} id="desktop-organizer-options" className="desktop-organizer-menu glass" data-native-hit aria-label={confirm?'确认桌面整理':'桌面整理选项'} aria-busy={busy}>
   {confirm?<><p>桌面已开启自动排列，需要明确关闭后才能整理。</p><button disabled={busy||!status?.available} onClick={()=>void organize(true)}>关闭自动排列并整理</button><button disabled={busy} onClick={()=>{setConfirm(false);button.current?.focus();}}>取消</button></>:<div role="menu" aria-label="桌面整理操作" onKeyDown={event=>{
    if(event.key==='ArrowDown'||event.key==='ArrowUp'){event.preventDefault();const items=Array.from(menu.current?.querySelectorAll<HTMLButtonElement>('button:not(:disabled)')??[]);const current=items.indexOf(document.activeElement as HTMLButtonElement);items[(current+(event.key==='ArrowDown'?1:-1)+items.length)%items.length]?.focus();}
   }}><button role="menuitem" disabled={busy||!status?.available||!status.restoreTime} onClick={()=>void restore()}>恢复整理前布局</button><button role="menuitem" disabled={busy} onClick={()=>{setOpen(false);onSettings();}}>整理设置</button></div>}
   {error&&error!==result?.message&&<p role="status" className="desktop-organizer-error">{error}</p>}
   {showResult&&<p role="status">{outcome}</p>}
  </section>,popupParent)}
  {expanded&&!open&&!confirm&&(error||showResult)&&createPortal(<aside style={position} data-cascade-layout={`${position.top}:${position.right}`} data-native-hit className="desktop-organizer-notice glass" role="status">{error&&error!==result?.message?error:outcome}<button aria-label="关闭桌面整理提示" onClick={()=>{setError('');setResult(null);}}>关闭</button></aside>,popupParent)}
 </div>,toolbar):null;
}
