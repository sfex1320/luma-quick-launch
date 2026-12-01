import { useEffect, useLayoutEffect, useRef, useState, type PointerEvent } from 'react';
import { FileText, FolderOpen } from 'lucide-react';
import { request, subscribeHost } from '../bridge';
import type { HistoryEntry, Methods } from '../contracts';
import { fileClipboardActions } from './fileClipboard';
import { ContextMenu, type MenuAction } from './ContextMenu';
import { useMenuPan } from './useMenuPan';

const changeLabel = (change: HistoryEntry['change']) => ({ created: '新增', renamed: '重命名', modified: '保存 / 更改', opened: '打开', moved: '移动', deleted: '删除' })[change];
const changeTime = (time: string) => { const date = new Date(time.replace(/(\.\d{3})\d+/, '$1')); return Number.isNaN(date.getTime()) ? time : date.toLocaleString('zh-CN', { month: 'numeric', day: 'numeric', hour: '2-digit', minute: '2-digit' }); };

// Keep one bounded snapshot per renderer. The host broadcasts real changes, including
// clears. A later reopen still asks the host to prune files removed outside Luma.
let snapshot: HistoryEntry[] | undefined, checkedAt = -Infinity, generation = 0;
let pendingRead: Promise<HistoryEntry[]> | undefined;
subscribeHost(event => {
  if (event.event !== 'history.changed') return;
  generation++;
  snapshot = event.data.entries;
  checkedAt = performance.now();
});

function readHistory(): Promise<HistoryEntry[]> {
  if (snapshot && performance.now() - checkedAt < 5000) return Promise.resolve(snapshot);
  if (pendingRead) return pendingRead;
  const started = generation;
  pendingRead = request('history.list', {}).then(result => {
    if (started === generation) { snapshot = result.entries; checkedAt = performance.now(); }
    return snapshot ?? result.entries;
  }).finally(() => { pendingRead = undefined; });
  return pendingRead;
}

/** Recently edited files from the folders the user chose to watch. */
export function EditHistoryStrip({ material, leaving, onToggleSource, sourceKeys, onOpen }: { material: string; leaving: boolean; onToggleSource?: (projectId: string, itemId: string) => void; sourceKeys?: ReadonlySet<string>; onOpen?: (id: string, target: 'file' | 'folder') => Promise<Methods['history.open']['result']> }) {
  const [entries, setEntries] = useState<HistoryEntry[]>(() => snapshot ?? []);
  const [error, setError] = useState('');
  const [context, setContext] = useState<{ x: number; y: number; actions: MenuAction[] } | null>(null);
  const [scrollable, setScrollable] = useState(false);
  const list = useRef<HTMLDivElement>(null);
  const gripDrag = useRef<{ pointer: number; y: number; scroll: number } | null>(null);
  const pan = useMenuPan();
  useEffect(() => {
    let alive = true;
    void readHistory().then(latest => { if (alive) setEntries(latest); }).catch(e => { if (alive) setError(e.message); });
    const unsubscribe = subscribeHost(event => { if (event.event === 'history.changed' && alive) setEntries(event.data.entries); });
    return () => { alive = false; unsubscribe(); };
  }, []);
  useLayoutEffect(() => {
    const element = list.current;
    if (!element) return;
    const measure = () => setScrollable(element.scrollHeight > element.clientHeight + 1);
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(element);
    return () => observer.disconnect();
  }, [entries.length]);
  const manage = () => { setError(''); void request('window.openSettings', { section: 'history' }).catch(e => setError(e.message)); };
  const open = (entry: HistoryEntry, target: 'file' | 'folder' = 'file') => { setError(''); void (onOpen ? onOpen(entry.id, target) : request('history.open', { id: entry.id, target })).then(result => { if (!result.accepted) setError('系统未接受打开请求'); }).catch(e => setError(e.message)); };
  const grip = {
    onPointerDown: (event: PointerEvent<HTMLElement>) => {
      if (event.button !== 0 || !list.current) return;
      gripDrag.current = { pointer: event.pointerId, y: event.clientY, scroll: list.current.scrollTop };
      event.currentTarget.setPointerCapture(event.pointerId);
      event.currentTarget.dataset.grabPanning = 'true';
    },
    onPointerMove: (event: PointerEvent<HTMLElement>) => {
      const record = gripDrag.current;
      if (!record || record.pointer !== event.pointerId) return;
      if (!(event.buttons & 1)) { gripDrag.current = null; delete event.currentTarget.dataset.grabPanning; return; }
      if (list.current) list.current.scrollTop = record.scroll - (event.clientY - record.y);
      event.preventDefault();
    },
    end: (event: PointerEvent<HTMLElement>) => {
      if (event.pointerId !== gripDrag.current?.pointer) return;
      gripDrag.current = null;
      delete event.currentTarget.dataset.grabPanning;
      if (event.currentTarget.hasPointerCapture(event.pointerId)) event.currentTarget.releasePointerCapture(event.pointerId);
    },
  };
  return <section aria-label="最近项目" data-native-hit className={`history-strip glass material-${material}${leaving ? ' stack-leaving' : ''}`}
    onContextMenu={event => { if ((event.target as HTMLElement).closest('button')) return; event.preventDefault(); setContext({ x: event.clientX, y: event.clientY, actions: [
      { label: '管理文件夹…', action: manage },
      { label: '清空最近历史', disabled: !entries.length, action: () => { setError(''); void request('history.clear', {}).catch(e => setError(e.message)); } },
    ] }); }}>
    <header className="history-heading"><strong>最近项目</strong><span>{entries.length} / 10</span><button onClick={manage}>管理文件夹</button></header>
    <div className="history-body">
      <button type="button" tabIndex={-1} className={`history-grip${scrollable ? '' : ' idle'}`} aria-label="按住拖动上下滑动" title="按住拖动上下滑动"
        onPointerDown={grip.onPointerDown} onPointerMove={grip.onPointerMove} onPointerUp={grip.end} onPointerCancel={grip.end} onLostPointerCapture={grip.end}>⠿</button>
      <div className="history-list" ref={list} {...pan}>{!entries.length && <p className="history-empty">在 Luma 打开的文件、文件夹会显示在这里；选择监看文件夹可同时记录文件变更。</p>}
      {entries.map(entry => <button key={entry.id} className="history-chip" title={`${entry.name}\n${entry.directory} · ${changeLabel(entry.change)} · ${changeTime(entry.time)}${entry.lastOpened ? `\n上次打开：${changeTime(entry.lastOpened)}` : ''}`} onClick={() => entry.change === 'deleted' ? setError('此项目已删除，可右键打开文件目录。') : open(entry)} onContextMenu={event => { event.preventDefault(); event.stopPropagation(); setContext({ x: event.clientX, y: event.clientY, actions: [
        { label: '打开', disabled: entry.change === 'deleted', action: () => open(entry) },
        { label: '打开文件目录', action: () => open(entry, 'folder') },
        ...(entry.change === 'deleted' ? [] : fileClipboardActions({ type: 'history', id: entry.id }, setError)),
        { label: '从历史移除', action: () => { setError(''); void request('history.remove', { id: entry.id }).catch(e => setError(e.message)); } },
        { label: '清空最近历史', action: () => { setError(''); void request('history.clear', {}).catch(e => setError(e.message)); } },
        ...(onToggleSource && sourceKeys?.has(entry.sourceKey) ? [{ label: `不再监看「${entry.directory}」`, action: () => { const [projectId, itemId] = entry.sourceKey.split('/'); if (projectId && itemId) onToggleSource(projectId, itemId); }, danger: true }] : []),
      ] }); }}>
        {entry.kind === 'folder' ? <FolderOpen size={18}/> : <FileText size={18}/>}<span className="history-file"><strong>{entry.name}</strong><small>{entry.directory}{entry.lastOpened ? ` · 上次打开 ${changeTime(entry.lastOpened)}` : ''}</small></span><span className="history-change">{changeLabel(entry.change)}</span><time>{changeTime(entry.time)}</time>
      </button>)}</div>
    </div>
    {error && <span className="history-error" role="alert">{error}</span>}
    {context && <ContextMenu {...context} onClose={() => setContext(null)}/>}
  </section>;
}
