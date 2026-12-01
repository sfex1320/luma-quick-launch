import { useEffect, useMemo, useRef, useState } from 'react';
import { ArrowUpRight, Globe, Maximize2, Minus, Search, Settings2, X, LoaderCircle } from 'lucide-react';
import { nativeMode, request, subscribeHost } from '../bridge';
import type { SearchResult, SearchScope } from '../contracts';
import { parseUrls } from '../core/urls';
import { ContextMenu, type MenuAction } from './ContextMenu';
import { fileClipboardActions } from './fileClipboard';
import { ItemIcon } from './ItemIcon';

const scopes: { id: SearchScope; title: string }[] = [
  { id: 'all', title: '全部' }, { id: 'shortcuts', title: '快捷项' }, { id: 'files', title: '文件' }, { id: 'content', title: '文件内容' }, { id: 'settings', title: '设置' },
];
type OnlineAction = { url: string; query: string; direct: boolean };
function onlineActionFor(query: string): OnlineAction | null {
  const text = query.trim();
  if (!text) return null;
  try { const urls = parseUrls(text); if (urls.length === 1) return { url: urls[0], query: text, direct: true }; } catch { /* Not a bare URL: fall back to a web search. */ }
  return { url: `https://www.bing.com/search?q=${encodeURIComponent(text)}`, query: text, direct: false };
}
export function SearchPanel() {
  const [context, setContext] = useState<{ x: number; y: number; actions: MenuAction[] } | null>(null);
  const [indexWarning, setIndexWarning] = useState(false);
  const [notice, setNotice] = useState('');
  const [query, setQuery] = useState(''), [scope, setScope] = useState<SearchScope>('all');
  const [appAliases, setAppAliases] = useState(true), [fuzzyNames, setFuzzyNames] = useState(true);
  const [results, setResults] = useState<SearchResult[]>([]), [error, setError] = useState('');
  const [loading, setLoading] = useState(true), [opening, setOpening] = useState(false), [selected, setSelected] = useState(0), [version, setVersion] = useState(0);
  const input = useRef<HTMLInputElement>(null), resultList = useRef<HTMLDivElement>(null), openingRef = useRef(false);
  const online = useMemo(() => onlineActionFor(query), [query]);
  const onlineIndex = online ? (online.direct ? 0 : results.length) : -1;
  const rowCount = results.length + (online ? 1 : 0);
  const resultRow = (i: number) => i + (online?.direct ? 1 : 0);
  const close = () => { if (nativeMode) void request('window.closeSearch', {}).catch(e => setError(e.message)); else window.close(); };
  const frame = (action: 'drag' | 'minimize' | 'maximize') => { if (nativeMode) void request('search.window', { action }).catch(e => setError(e.message)); };
  useEffect(() => {
    document.title = 'Luma 搜索'; document.body.classList.add('search-body');
    const applyTheme = (theme: string) => { document.documentElement.dataset.theme = theme; };
    void request('app.getState', {}).then(s => applyTheme(s.preferences.theme)).catch(e => setError(e.message));
    const unsubscribe = subscribeHost(e => { if (e.event === 'app.stateChanged') { applyTheme(e.data.preferences.theme); setVersion(v => v + 1); } });
    const focus = () => { input.current?.focus(); };
    window.addEventListener('focus', focus);
    return () => { unsubscribe(); document.body.classList.remove('search-body'); window.removeEventListener('focus', focus); };
  }, []);
  useEffect(() => {
    let cancelled = false;
    setLoading(true); setError(''); setIndexWarning(false); setContext(null); setResults([]); setSelected(0);
    const timer = setTimeout(() => {
      void request('search.query', { query: query.trim(), scope, appAliases, fuzzyNames }).then(data => {
        if (cancelled) return;
        setResults(data.results); setIndexWarning(!!query.trim() && ['all', 'files', 'content'].includes(scope) && !data.indexAvailable); setLoading(false);
      }).catch(e => { if (!cancelled) { setError(e.message); setLoading(false); } });
    }, query ? 160 : 0);
    return () => { cancelled = true; clearTimeout(timer); };
  }, [query, scope, version, appAliases, fuzzyNames]);
  useEffect(() => { resultList.current?.querySelector('[aria-selected="true"]')?.scrollIntoView({ block: 'nearest' }); }, [selected, results]);
  const open = async (item: SearchResult, target: 'file' | 'folder' = 'file') => {
    if (openingRef.current) return;
    openingRef.current = true; setOpening(true); setError('');
    try {
      const result = await request('search.open', { resultId: item.id, ...(target === 'folder' ? { target } : {}) });
      if (!result.accepted) throw new Error('系统未接受打开请求');
      if (nativeMode) close(); else setError('浏览器演示：未访问真实文件。');
    } catch (e) { setError((e as Error).message); }
    finally { openingRef.current = false; setOpening(false); }
  };
  const openOnline = async (action: OnlineAction) => {
    if (openingRef.current) return;
    openingRef.current = true; setOpening(true); setError('');
    try {
      const result = await request('search.openUrl', { url: action.url });
      if (!result.accepted) throw new Error('系统未接受打开请求');
      if (nativeMode) close();
    } catch (e) { setError((e as Error).message); }
    finally { openingRef.current = false; setOpening(false); }
  };
  const onlineRow = online && <button key="online" id="result-online" role="option" aria-selected={selected === onlineIndex} disabled={opening} className="search-online-row" onPointerMove={() => setSelected(onlineIndex)} onClick={() => void openOnline(online)}>
    <span className="search-setting-icon"><Globe size={22}/></span>
    <span className="search-result-label"><strong>{online.direct ? '在浏览器中打开网址' : `在线搜索「${online.query}」`}</strong><small>{online.url}</small></span><span className="search-source">在线</span><ArrowUpRight size={16}/>
  </button>;
  const resultContext = (event: React.MouseEvent, item: SearchResult, index: number) => {
    event.preventDefault(); setSelected(index);
    const file = !['setting', 'url'].includes(item.kind);
    setContext({ x: event.clientX, y: event.clientY, actions: [
      { label: '打开', action: () => void open(item) },
      ...(file ? [{ label: '打开所在位置', action: () => void open(item, 'folder') }, ...fileClipboardActions({ type: 'search', resultId: item.id }, setNotice)] : []),
    ] });
  };
  return <main className="search-surface" onKeyDown={e => {
    if (e.defaultPrevented || e.nativeEvent.isComposing || context || (e.target as Element).closest('[role="menu"]')) return;
    if (e.key === 'Escape') { e.preventDefault(); close(); }
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); setSelected(i => Math.max(0, Math.min(Math.max(0, rowCount - 1), i + (e.key === 'ArrowDown' ? 1 : -1)))); }
    if (e.key === 'Enter' && (e.target === input.current || (e.target as Element).closest('[role="option"]')) && rowCount > 0) {
      e.preventDefault();
      if (online && selected === onlineIndex) void openOnline(online);
      else { const item = results[selected - (online?.direct ? 1 : 0)]; if (item) void open(item, e.ctrlKey ? 'folder' : 'file'); }
    }
  }}>
    <header className="search-frame" onPointerDown={e => { if (e.button === 0 && !(e.target as HTMLElement).closest('button')) frame('drag'); }} onDoubleClick={e => { if (!(e.target as HTMLElement).closest('button')) frame('maximize'); }}>
      <div className="search-frame-buttons">
        {nativeMode && <button className="icon-button" aria-label="最小化" onClick={() => frame('minimize')}><Minus size={15}/></button>}
        {nativeMode && <button className="icon-button" aria-label="最大化或还原" onClick={() => frame('maximize')}><Maximize2 size={13}/></button>}
        <button className="icon-button" aria-label="关闭搜索" onClick={close}><X size={16}/></button>
      </div>
    </header>
    <div className="search-hero-input"><Search size={28}/><input ref={input} onContextMenu={event => {
      event.preventDefault(); const element = event.currentTarget; const start = element.selectionStart ?? 0, end = element.selectionEnd ?? 0;
      const updateText = (text: string) => { const value = element.value.slice(0, start) + text + element.value.slice(end); setQuery(value.slice(0, 200)); requestAnimationFrame(() => { element.focus(); element.setSelectionRange(start + text.length, start + text.length); }); };
      setContext({ x: event.clientX, y: event.clientY, actions: [
        { label: '复制', disabled: start === end, action: () => void navigator.clipboard.writeText(element.value.slice(start, end)).catch(e => setError(e.message)) },
        { label: '剪切', disabled: start === end, action: () => void navigator.clipboard.writeText(element.value.slice(start, end)).then(() => updateText('')).catch(e => setError(e.message)) },
        { label: '粘贴', action: () => void navigator.clipboard.readText().then(updateText).catch(() => setError('读取剪贴板失败，可使用 Ctrl + V 粘贴')) },
        { label: '全选', action: () => { element.focus(); element.select(); } },
      ] });
    }} autoFocus maxLength={200} role="combobox" aria-label="搜索快捷项、文件、设置和内容" aria-controls="global-search-results" aria-expanded={rowCount > 0} aria-activedescendant={rowCount > 0 ? (selected === onlineIndex ? 'result-online' : `result-${selected - (online?.direct ? 1 : 0)}`) : undefined} placeholder="文件、软件、设置，或文档里的一句话…" value={query} onChange={e => setQuery(e.target.value)}/>{loading && <LoaderCircle size={18} className="search-spinner"/>}</div>
    <nav className="search-scopes" aria-label="搜索范围">{scopes.map(s => <button key={s.id} aria-pressed={scope === s.id} onClick={() => { setScope(s.id); input.current?.focus(); }}>{s.title}</button>)}</nav>
    <div className="global-search-results" ref={resultList} id="global-search-results" role="listbox" aria-label="搜索结果" aria-busy={loading || opening}>
      {online?.direct && onlineRow}
      {results.map((item, i) => <button key={item.id} id={`result-${i}`} role="option" aria-selected={resultRow(i) === selected} disabled={opening} onPointerMove={() => setSelected(resultRow(i))} onClick={() => void open(item)} onContextMenu={e => resultContext(e, item, resultRow(i))}>
        {item.kind === 'setting' ? <span className="search-setting-icon"><Settings2 size={22}/></span> : <ItemIcon kind={item.kind} size={38}/>}
        <span className="search-result-label"><strong>{item.title}</strong><small>{item.subtitle}</small></span><span className="search-source">{item.source === 'shortcut' ? '快捷项' : item.source === 'settings' ? '设置' : '索引'}</span><ArrowUpRight size={16}/>
      </button>)}
      {online && !online.direct && onlineRow}
      {!loading && !results.length && <p className="search-empty">{scope === 'content' && !query ? '输入文档内的关键词，搜索已索引的文件内容。' : '当前范围没有匹配结果，试试其他关键词或范围。'}</p>}
    </div>
    {indexWarning && <p className="search-index-warning" role="status">索引暂不可用，已保存入口仍可打开。<button onClick={() => { setScope('settings'); setQuery('搜索与索引'); input.current?.focus(); }}>检查索引设置</button><button onClick={() => setVersion(v => v + 1)}>重试</button></p>}
    {notice && <p role="status" className="search-notice">{notice}</p>}
    {error && <p className="search-error" role="alert">{error}</p>}
    <footer className="search-bottom">
      <div className="search-options"><label><input type="checkbox" checked={appAliases} onChange={e => setAppAliases(e.target.checked)}/>软件别名（AI、PS）</label><label><input type="checkbox" checked={fuzzyNames} onChange={e => setFuzzyNames(e.target.checked)}/>已保存文件 / 目录轻度模糊匹配</label></div>
      <span className="search-keys"><kbd>↑ ↓</kbd>选择 <kbd>Enter</kbd>打开 <kbd>Esc</kbd>关闭</span>
    </footer>
    {context && <ContextMenu {...context} onClose={() => setContext(null)}/>}
  </main>;
}
