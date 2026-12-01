import { useEffect, useRef, useState, type ReactNode, type PointerEvent } from 'react';
import { AppWindow, FolderOpen, ArrowRight } from 'lucide-react';

type Gesture = { onPointerDown: (event: PointerEvent<HTMLButtonElement>) => void; onPointerMove: (event: PointerEvent) => void; onPointerUp: (event: PointerEvent) => void; onPointerCancel: () => void };
export function SplitFolderTile({ children, name, projectId, entryId, folderItemId, onOpen, onEnter, gesture, className = '', enabled = true, software = false, enterOnly = false, canEnter = true }: { children: ReactNode; name: string; projectId: string; entryId: string; folderItemId?: string; onOpen: () => void; onEnter: () => void; gesture: Gesture; className?: string; enabled?: boolean; software?: boolean; enterOnly?: boolean; canEnter?: boolean }) {
  const [ready, setReady] = useState(false);
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const hold = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const held = useRef(false);
  const origin = useRef<{ x: number; y: number; at: number } | null>(null);
  useEffect(() => () => { clearTimeout(timer.current); clearTimeout(hold.current); }, []);
  useEffect(() => { clearTimeout(hold.current); }, [canEnter, enabled]);
  const OpenIcon = software ? AppWindow : FolderOpen;
  const cancel = () => { clearTimeout(hold.current); held.current = false; gesture.onPointerCancel(); };
  const splitGesture = {
    onPointerDown: (event: PointerEvent<HTMLButtonElement>) => {
      if (event.button !== 0) return;
      held.current = true; gesture.onPointerDown(event);
      clearTimeout(hold.current);
      if (canEnter) hold.current = setTimeout(() => { if (held.current) { window.dispatchEvent(new Event('luma:cascade-layout')); onEnter(); } }, 320);
    },
    onPointerMove: gesture.onPointerMove,
    onPointerUp: (event: PointerEvent) => { clearTimeout(hold.current); held.current = false; gesture.onPointerUp(event); },
    onPointerCancel: cancel,
    onLostPointerCapture: cancel,
  };
  const identity = { 'data-item-id': entryId, 'data-project-id': projectId, ...(folderItemId ? { 'data-folder-item-id': folderItemId } : {}) };
  if (!enabled) return children;
  return <div className={`split-folder ${ready ? 'split-ready' : ''} ${className}`}
    onPointerEnter={() => { clearTimeout(timer.current); timer.current = setTimeout(() => setReady(true), 250); }}
    onPointerLeave={() => { clearTimeout(timer.current); if (!held.current) setReady(false); }}
    onPointerDownCapture={event => {
      if (event.button !== 0 || (event.target as Element).closest('.split-quick-enter')) return;
      held.current = true; origin.current = { x: event.clientX, y: event.clientY, at: performance.now() };
      clearTimeout(timer.current);
      if (!ready && canEnter) { clearTimeout(hold.current); hold.current = setTimeout(() => { if (held.current) { window.dispatchEvent(new Event('luma:cascade-layout')); onEnter(); } }, 320); }
    }}
    onPointerMoveCapture={event => { const start = origin.current; if (start && performance.now() - start.at < 300 && Math.hypot(event.clientX - start.x, event.clientY - start.y) > 6) { clearTimeout(hold.current); held.current = false; } }}
    onPointerUpCapture={() => { clearTimeout(hold.current); held.current = false; origin.current = null; }}
    onLostPointerCaptureCapture={() => { clearTimeout(hold.current); held.current = false; origin.current = null; }}
    onPointerCancelCapture={() => { clearTimeout(hold.current); held.current = false; origin.current = null; }}
    onDragStartCapture={() => { clearTimeout(timer.current); cancel(); origin.current = null; setReady(false); }}
    onKeyDown={event => { if (event.key === 'ArrowRight' && canEnter) { event.preventDefault(); gesture.onPointerCancel(); onEnter(); } }}>
    {children}
    {!ready && canEnter && !software && !enterOnly && <button type="button" className="split-quick-enter"
      data-entry-action="enter" aria-label={`展开 ${name}`} title="在浮岛内展开"
      onPointerEnter={() => clearTimeout(timer.current)} onPointerDown={e => e.stopPropagation()}
      onClick={e => { e.stopPropagation(); clearTimeout(timer.current); gesture.onPointerCancel(); onEnter(); }}>
      <ArrowRight size={13}/></button>}
    {ready && <div className={`split-folder-actions${enterOnly || !canEnter ? ' split-single-action' : ''}`}>
      {(!enterOnly || !canEnter) && <button {...identity} className="split-open" aria-label={`打开 ${name}`} title={canEnter ? '单击打开，长按进入' : `打开软件 · ${name}`} {...splitGesture} onClick={event => { if (event.detail === 0) onOpen(); }}><OpenIcon size={17}/><span>{software ? '打开软件' : '打开'}</span></button>}
      {canEnter && <button {...identity} data-entry-action="enter" className="split-enter" aria-label={enterOnly ? `进入 ${name} 子菜单` : software ? `查看 ${name} 最近项目` : `浏览 ${name} 子目录`} title="单击或长按进入" {...splitGesture} onClick={event => { if (event.detail === 0) onEnter(); }}><ArrowRight size={17}/><span>{software ? '最近' : '进入'}</span></button>}
    </div>}
  </div>;
}
