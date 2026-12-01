import { hasUrlText, parseUrls } from './core/urls';
import { fuzzyIncludes } from './core/searchMatch';
import { useEffect, useRef, useState, lazy, Suspense, type DragEvent } from 'react';
import { Layers3, SlidersHorizontal, Search, Plus, ArrowUpRight, ArrowRight, Pin, PinOff, Pencil, Trash2, Check, ExternalLink, Monitor, MousePointer2, Download, Upload, ChevronRight, MoveLeft, MoveRight, Command, X, FolderOpen } from 'lucide-react';
import type { AppState, ImportedShortcut, LaunchItem, Project } from './contracts';
import { workspaceExport, workspaceImport, actionErrors, cleanReferences } from './core/actions';
import { useActionRuntime } from './components/useActionRuntime';
import { SettingsSidebar, SettingsTabs, settingsHeading, settingsPage, type SettingsPage } from './components/SettingsNavigation';
const OpeningSettings = lazy(() => import('./components/OpeningSettings').then(m => ({ default: m.OpeningSettings })));
const DesktopOrganizerSettings = lazy(() => import('./components/DesktopOrganizerSettings').then(m => ({ default: m.DesktopOrganizerSettings })));
const ActionSettings = lazy(() => import('./components/ActionSettings'));
import {pinSavedAction} from './core/actionDrag';
import {openingNotice,shouldShowNotice,type NoticeKind} from './core/noticePolicy';
import { nativeMode, request, resetDemoStorage } from './bridge';
import { useWorkspace } from './useWorkspace';
import { recordLaunch } from './core/frequentEntries';
import { ItemIcon } from './components/ItemIcon';
import { Dock } from './components/Dock';
const Appearance = lazy(() => import('./components/Appearance').then(m => ({ default: m.Appearance })));
const SystemIntegration = lazy(() => import('./components/SystemIntegration').then(m => ({ default: m.SystemIntegration })));
const ShortcutSettings = lazy(() => import('./components/ShortcutSettings').then(m => ({ default: m.ShortcutSettings })));
const HistorySettings = lazy(() => import('./components/HistorySettings').then(m => ({ default: m.HistorySettings })));
const UpdateCard = lazy(() => import('./components/UpdateCard').then(m => ({ default: m.UpdateCard })));
import { Modal } from './components/Modal';
import { ProjectEditor } from './components/ProjectEditor';
import { addShortcuts } from './core/shortcuts';
import { GroupIcon } from './components/GroupIcon';
import { BrandMark } from './components/BrandMark';
import { mergeProjects, ungroupProject, reorderProject, removeReference, moveReference } from './core/groups';
import { toggleFavorite } from './core/favorites';
import { hasExternalFiles, hasProjectDrag, PROJECT_DRAG_TYPE } from './core/settingsDrop';
import './components/settings-drop.css';
import './components/settings-layout.css';
import { version as appVersion } from '../package.json';

export default function App() {
  const { state, update, updateAndWait, status, error } = useWorkspace();
  const runtime = useActionRuntime();
  const section = new URLSearchParams(location.search).get('section');
  const [previewActionDrag,setPreviewActionDrag]=useState(false);
  useEffect(()=>{const update=(e:Event)=>setPreviewActionDrag(!!(e as CustomEvent).detail?.active);window.addEventListener('luma:action-drag',update);return()=>window.removeEventListener('luma:action-drag',update);},[]);
  const [page, setPage] = useState<SettingsPage>(() => settingsPage(section)), [query, setQuery] = useState(''), [editor, setEditor] = useState<Project | 'new' | null>(null), [searchOpen, setSearchOpen] = useState(section === 'search'), [help, setHelp] = useState(false), [toast, setToast] = useState<{message:string;kind:NoticeKind}|null>(null);
  const toastTimer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined), fileInput = useRef<HTMLInputElement>(null), launchBusy = useRef(false);
  const workspace = useRef({ state, error }); workspace.current = { state, error };
  const importing = useRef(false);
  const [dropTarget, setDropTarget] = useState<string | null>(null);
  const [dropIntent, setDropIntent] = useState('merge');
  const [managingProjects, setManagingProjects] = useState(false);
  const [groupSourceId, setGroupSourceId] = useState<string | null>(null);
  const draggingProject = useRef<string | null>(null);
  const overlay = new URLSearchParams(location.search).get('view') === 'dock';
  const pendingSearch = useRef(false);
  useEffect(() => {
    if (!nativeMode || overlay) return;
    const navigate = () => {
      const target = new URLSearchParams(location.search).get('section');
      if (target === 'search') { if (editor) pendingSearch.current = true; else setSearchOpen(true); }
      else if (target) setPage(settingsPage(target));
    };
    window.addEventListener('popstate', navigate);
    if (!editor && pendingSearch.current) { pendingSearch.current = false; setSearchOpen(true); }
    return () => window.removeEventListener('popstate', navigate);
  }, [overlay, editor]);
  const notify = (message: string,kind:NoticeKind='error') => { if(!shouldShowNotice(kind,workspace.current.state?.preferences.showSuccessNotices))return;clearTimeout(toastTimer.current); setToast({message,kind}); toastTimer.current = setTimeout(() => setToast(null), 4500); };
  const notifySuccess = (message:string) => notify(message,'success');
  useEffect(() => () => clearTimeout(toastTimer.current), []);
  useEffect(() => {
    if (overlay) return;
    // Prevent WebView's default navigation even outside an active drop zone.
    const preventFileNavigation = (event: globalThis.DragEvent) => { if (event.dataTransfer && (hasExternalFiles(event.dataTransfer) || hasUrlText(event.dataTransfer))) event.preventDefault(); };
    window.addEventListener('dragover', preventFileNavigation);
    window.addEventListener('drop', preventFileNavigation);
    return () => { window.removeEventListener('dragover', preventFileNavigation); window.removeEventListener('drop', preventFileNavigation); };
  }, [overlay]);
  useEffect(() => { document.documentElement.dataset.material = state?.preferences.material ?? 'frost'; document.documentElement.dataset.theme = state?.preferences.theme ?? 'light'; document.documentElement.dataset.motion = state?.preferences.reducedMotion ? 'reduced' : 'full'; document.body.classList.toggle('overlay-body', overlay); document.documentElement.classList.toggle('overlay-html', overlay); }, [state?.preferences.material, state?.preferences.theme, state?.preferences.reducedMotion, overlay]);
  useEffect(() => { const handler = (e: KeyboardEvent) => { if (!e.defaultPrevented && !e.repeat && !e.isComposing && !e.altKey && !e.shiftKey && (e.ctrlKey || e.metaKey) && e.code === 'KeyK' && !(e.target as Element)?.closest?.('input,textarea,select,[contenteditable]:not([contenteditable="false"]),[role="dialog"]') && !document.querySelector('dialog[open],[role="dialog"]')) { e.preventDefault(); if (nativeMode) void request('window.openSettings', { section: 'search' }).catch(error => notify(error.message)); else setSearchOpen(true); } }; window.addEventListener('keydown', handler); return () => window.removeEventListener('keydown', handler); }, [overlay]);
  const openItem = async (project: Project, item: LaunchItem, original = true) => {
    if (launchBusy.current) return false;
    if (status !== '已保存') { notify('正在保存配置，请稍后再打开。'); return false; }
    launchBusy.current = true;
    try { if(!original && project.workflowId) { const action = state?.actions?.find(a=>a.id===project.workflowId); if(!action || !state) throw new Error('绑定动作已失效'); const problems=actionErrors(action,state); if(problems.length) throw new Error(problems[0]); } const result = await request('shell.openItem', { projectId: project.id, itemId: item.id, original }); if(result.run) { runtime.accept(result.run); notifySuccess('动作已开始，可在动作页查看进度'); return true; } if (!result.accepted) throw new Error('系统未接受启动请求'); void recordLaunch(project.id, item.id); notifySuccess(nativeMode ? openingNotice(item.name,result) : `演示：打开「${item.name}」 · 未访问真实文件`); return true; }
    catch (e) { notify((e as Error).message); return false; }
    finally { launchBusy.current = false; }
  };
  const openSettings = () => {
    if (overlay && nativeMode) void request('window.openSettings', { section: 'opening' }).catch(e => notify(e.message));
    else setPage('opening');
  };
  const openSearch = () => { if (nativeMode) void request('window.openSettings', { section: 'search' }).catch(e => notify(e.message)); else setSearchOpen(true); };
  if (!state) return <div className="loading-screen"><BrandMark/><h2>{error ? '暂时无法载入 Luma' : '正在准备 Luma'}</h2><p>{error || '正在读取项目和外观配置…'}</p>{error && <><button className="primary-button" onClick={() => location.reload()}>重新连接</button>{!nativeMode && <button className="text-button" onClick={() => { if (confirm('清除浏览器预览配置并恢复示例项目？')) resetDemoStorage(); }}>恢复预览默认配置</button>}</>}</div>;
  const projectQuery = query.toLowerCase();
  const projects = projectQuery
    ? state.projects.filter(p => `${p.name} ${p.description} ${p.items.map(i => i.name).join(' ')}`.toLowerCase().includes(projectQuery))
    : state.projects;
  const pruneHistorySources = (s: AppState): AppState => {
    const sources = s.preferences.historySources;
    if (!sources?.length) return s;
    const kept = sources.filter(source => s.projects.some(p => p.id === source.projectId && p.items.some(i => i.id === source.itemId && i.kind === 'folder')));
    return kept.length === sources.length ? s : { ...s, preferences: { ...s.preferences, historySources: kept.length ? kept : undefined } };
  };
  const change = (fn: (s: AppState) => AppState) => { if (error) { notify('配置存在冲突，请重新载入后编辑。'); return; } update(s => cleanReferences(pruneHistorySources(fn(s)))); };
  const changeGrouping = (transform: (s: AppState) => AppState, message: string) => {
    try {
      const current = workspace.current;
      if (!current.state || current.error) throw new Error('配置存在冲突，请重新载入后编辑。');
      const next = cleanReferences(transform(current.state));
      workspace.current = { ...current, state: next };
      update(() => next);
      setGroupSourceId(null);
      notifySuccess(message);
    } catch (e) { notify((e as Error).message); }
  };
  const groupProjects = (sourceId: string, targetId: string) => changeGrouping(s => mergeProjects(s, sourceId, targetId), '已组合图标，正在保存');
  const splitProject = (projectId: string) => changeGrouping(s => ungroupProject(s, projectId), '已拆成独立图标，正在保存');
  const exportConfig = () => { const blob = new Blob([JSON.stringify(workspaceExport(state), null, 2)], { type: 'application/json' }); const url = URL.createObjectURL(blob); const link = document.createElement('a'); link.href = url; link.download = 'luma-workspace.json'; link.click(); setTimeout(() => URL.revokeObjectURL(url), 1000); };
  const importConfig = async (file: File) => { try { if (file.size > 2_000_000) throw new Error('配置文件不能超过 2 MB'); const candidate = workspaceImport(await file.text()); if (!confirm(`将替换为导入的 ${candidate.projects.length} 个项目，是否继续？`)) return; change(s => ({ ...candidate, revision: s.revision })); notifySuccess('已导入配置，正在保存'); } catch { notify('配置格式不正确，或文件超过 2 MB。原配置保持不变。'); } };
  const shift = (id: string, delta: number) => change(s => { const list = [...s.projects]; const index = list.findIndex(p => p.id === id); const target = index + delta; if (target < 0 || target >= list.length) return s; [list[index], list[target]] = [list[target], list[index]]; return { ...s, projects: list }; });
  const importShortcuts = async (load: () => Promise<ImportedShortcut[]>, projectId?: string) => {
    if (importing.current) { notify('正在添加上一批入口，请稍后重试本次拖入。'); return; }
    importing.current = true;
    try {
      const items = await load(); if (!items.length) return;
      const current = workspace.current;
      if (!current.state || current.error) throw new Error('配置存在冲突，请重新载入后添加。');
      const next = addShortcuts(current.state, items, projectId);
      update(() => next);
      const before = current.state.projects.reduce((sum, p) => sum + p.items.length, 0);
      const added = next.projects.reduce((sum, p) => sum + p.items.length, 0) - before;
      notifySuccess(`已加入 ${added} 个快捷项${items.length > added ? `，已跳过 ${items.length - added} 个重复入口` : ''}，正在保存`);
    } catch (e) { notify((e as Error).message); }
    finally { importing.current = false; }
  };
  const dragOver = (event: DragEvent, projectId?: string) => {
    if (!hasExternalFiles(event.dataTransfer) && !hasUrlText(event.dataTransfer) && !(projectId && hasProjectDrag(event.dataTransfer))) return;
    event.preventDefault(); event.stopPropagation();
    event.dataTransfer.dropEffect = hasExternalFiles(event.dataTransfer) ? 'copy' : 'move';
    if (hasProjectDrag(event.dataTransfer)) { const rect = event.currentTarget.getBoundingClientRect(), ratio = (event.clientY - rect.top) / rect.height; setDropIntent(ratio < .22 ? 'before' : ratio > .78 ? 'after' : 'merge'); } else setDropIntent('merge');
    setDropTarget(projectId ?? 'blank');
  };
  const dropFiles = (event: DragEvent, projectId?: string) => {
    if (!hasExternalFiles(event.dataTransfer) && !hasProjectDrag(event.dataTransfer) && !hasUrlText(event.dataTransfer)) return;
    event.preventDefault(); event.stopPropagation(); setDropTarget(null);
    if (!hasExternalFiles(event.dataTransfer) && !hasProjectDrag(event.dataTransfer)) { void importUrls(event.dataTransfer.getData('text/uri-list') || event.dataTransfer.getData('text/plain'), projectId); return; }
    if (hasExternalFiles(event.dataTransfer)) {
      const files = Array.from(event.dataTransfer.files);
      if (!nativeMode) { notify('请在 Luma 桌面程序中拖入文件夹、软件和文件，浏览器预览无法读取真实路径。'); return; }
      if (!files.length) { notify('未收到文件对象，请从资源管理器重新拖入。'); return; }
      if (files.length > 100) { notify('每次最多拖入 100 个入口，本次未添加；每个堆叠可分批添加至 200 个入口。'); return; }
      void importShortcuts(() => request('shell.resolveDrop', {}, files), projectId);
    } else {
      const source = draggingProject.current;
      draggingProject.current = null;
      if (!source || !projectId || source === projectId || event.dataTransfer.getData(PROJECT_DRAG_TYPE) !== source) return;
      const rect = event.currentTarget.getBoundingClientRect(), ratio = (event.clientY - rect.top) / rect.height;
      if (ratio < .22 || ratio > .78) changeGrouping(s => reorderProject(s, source, projectId, ratio > .78), '已调整顺序');
      else groupProjects(source, projectId);
    }
  };
  const importUrls = (text: string, projectId?: string) => importShortcuts(async () => {
    const urls = parseUrls(text), result: ImportedShortcut[] = [];
    for (const url of urls) {
      const metadata = await request('website.inspect', { url });
      result.push({ name: metadata.title.slice(0,120), path: metadata.url, kind: 'url', ...(metadata.dataUrl ? { websiteIcon: metadata.dataUrl } : {}) });
    }
    return result;
  }, projectId);
  const copyItemReference = (sourceId: string, itemId: string, targetId?: string) => {
    const item = workspace.current.state?.projects.find(project => project.id === sourceId)?.items.find(item => item.id === itemId);
    if (!item) { notify('无法读取快捷引用，请重新拖入。'); return; }
    void importShortcuts(async () => [{ name: item.name, path: item.path, kind: item.kind, ...(item.launch ? { launch: item.launch } : {}), ...(item.note ? { note: item.note } : {}), ...(item.websiteIcon ? { websiteIcon: item.websiteIcon } : {}) }], targetId);
  };
  const toggleHistorySource = (projectId: string, itemId: string) => {
    const sources = state?.preferences.historySources ?? [];
    const exists = sources.some(source => source.projectId === projectId && source.itemId === itemId);
    if (!exists && sources.length >= 8) { notify('最近历史监看最多 8 个文件夹'); return; }
    change(s => { const current = s.preferences.historySources ?? []; const next = exists ? current.filter(source => !(source.projectId === projectId && source.itemId === itemId)) : [...current, { projectId, itemId }]; return { ...s, preferences: { ...s.preferences, historySources: next.length ? next : undefined } }; });
    notifySuccess(exists ? '已移出最近历史监看' : '已加入最近历史监看，编辑过的文件会显示在面板下方');
  };
  const dock = <Dock state={state} canReleaseWhileIdle={status === '已保存' && !error && runtime.run?.status !== 'running'} onDesktopSettings={() => {
    if (nativeMode) void request('window.openSettings', { section: 'desktop' }).catch(e => notify(e.message));
    else setPage('desktop');
  }} onPinAction={async id=>{const already=state.actions?.find(a=>a.id===id)?.pinned;if(!already)await updateAndWait(s=>pinSavedAction(s,id));notifySuccess(already?'此动作已在顶部面板':'已添加动作入口，未执行动作');}} onFavorite={(name, color, items) => changeGrouping(s => toggleFavorite(s, name, color, items), '收藏已更新，仅保存快捷引用')} projects={state.projects} preferences={state.preferences} actions={state.actions??[]} onUnpinAction={id=>change(s=>({...s,actions:s.actions?.map(a=>a.id===id?{...a,pinned:false}:a)}))} onActions={()=>{if(overlay&&nativeMode)void request('window.openSettings',{section:'actions'}).catch(e=>notify(e.message));else setPage('actions');}} onRunAction={async id => { if(status !== '已保存') { notify('正在保存配置，请稍后运行'); return false; } const action=state.actions?.find(a=>a.id===id); const problems=action? actionErrors(action,state):['动作已失效']; if(problems.length){notify(problems[0]);return false;} try{await runtime.start(id);notifySuccess('动作已开始，可在动作页查看进度');return true;}catch(e){notify((e as Error).message);return false;} }} onOpen={openItem} onSettings={openSettings} onSearch={openSearch} overlay={overlay} onDropText={importUrls} onGroup={groupProjects} onUngroup={splitProject} onReorder={(source, target, after) => changeGrouping(s => reorderProject(s, source, target, after), '已调整顺序')} onRemove={(projectId, itemId) => changeGrouping(s => removeReference(s, projectId, itemId), '已移除快捷引用，源文件保留')} onMoveItem={(source, item, target) => changeGrouping(s => moveReference(s, source, item, target), '已调整快捷引用')} onCopyEntry={(source, item, entry, target) => importShortcuts(() => request('folder.resolveReference', { projectId: source, itemId: item, entryId: entry }), target)} onCopyItem={copyItemReference} onToggleHistorySource={toggleHistorySource} onDropFiles={(files, projectId) => importShortcuts(() => request('shell.resolveDrop', {}, files), projectId)}/>;
  return <>
    {overlay ? <main className="native-surface">{dock}</main> : <div className="cockpit">
      <div className="cp-body">
        <SettingsSidebar page={page} onSelect={setPage} onSearch={openSearch} onHelp={() => setHelp(true)}/>
        <main className={`cp-content ${page === 'actions' ? 'cp-actions-content' : ''} ${dropTarget === 'blank' ? 'settings-drop-active' : ''}`} onDragOver={page === 'projects' ? e => dragOver(e) : undefined} onDrop={page === 'projects' ? e => dropFiles(e) : undefined} onDragLeave={e => { if (!(e.relatedTarget instanceof Node) || !e.currentTarget.contains(e.relatedTarget)) setDropTarget(null); }}>
          <header className="cp-pagehead">
            <h1>{settingsHeading(page)}</h1>
            {page === 'projects' && <div className="cp-pagehead-actions">
              {nativeMode && <button className="cp-secondary" onClick={() => void importShortcuts(() => request('shell.pickFiles', {}))}><Plus size={15}/>软件 / 文件</button>}
              {nativeMode && <button className="cp-secondary" onClick={() => void importShortcuts(async () => {
                const folder = await request('shell.pickFolder', {});
                return folder ? [{ ...folder, kind: 'folder' as const }] : [];
              })}><FolderOpen size={15}/>添加文件夹</button>}
              <button className="cp-primary" onClick={() => setEditor('new')}><Plus size={15}/>新建项目</button>
            </div>}
          </header>
          <SettingsTabs page={page} onSelect={setPage}/>
          {error && <div className="error-banner" role="alert">{error}<button onClick={() => location.reload()}>重新载入</button></div>}

          <Suspense fallback={<p role="status" className="empty-message">正在载入设置…</p>}>
          {page === 'overview' && <>
            <section className="cp-card">
              <header className="cp-card-head"><strong><Monitor size={14}/>顶边面板</strong><span className="cp-pill"><i/>实时预览</span></header>
              <div className="desktop-scene"><div className="scene-grid"/>{dock}<div className="scene-center"><span className="scene-line"/><span>长按项目 · 滑向目标 · 松手打开</span></div></div>
              <footer className="cp-card-foot"><span><MousePointer2 size={13}/><strong>单击</strong>打开主目录 · <strong>长按</strong>展开堆叠滑选</span><button className="text-button" onClick={() => window.open(`${location.pathname}?view=dock`, '_blank', 'noopener,noreferrer')}>独立预览<ExternalLink size={12}/></button></footer>
            </section>
            <section className="cp-card">
              <header className="cp-card-head"><strong><Layers3 size={14}/>项目速览</strong><button className="text-button" onClick={() => setPage('projects')}>管理全部项目<ArrowRight size={13}/></button></header>
              <div className="cp-quick-list">{state.projects.slice(0, 5).map(project => <button key={project.id} onClick={() => setEditor(project)}><GroupIcon projectId={project.id} items={project.items} color={project.color} size={32}/><span className="cp-quick-name">{project.name}</span><span className="cp-quick-path">{project.items[0]?.path}</span><span className="cp-badge">{project.items.length} 入口</span><ChevronRight size={14}/></button>)}{!state.projects.length && <p className="empty-message">还没有项目。点右上角「新建项目」，把常用文件夹收进来。</p>}</div>
            </section>
          </>}

          {page === 'projects' && <>
            <div className="settings-drop-guide"><FolderOpen size={21}/><div><strong>把软件、文件夹或文件拖到这里</strong><p>拖到空白处创建快捷项，拖到已有图标就能组成堆叠。</p></div></div>
            <section className="cp-card">
              <header className="cp-card-head"><strong>我的快捷项 <small>{state.projects.length}</small></strong>
                <div className="project-list-controls"><label className="project-filter"><Search size={14}/><input aria-label="筛选项目" placeholder="查找项目…" value={query} onChange={e => setQuery(e.target.value)}/>{query && <button aria-label="清空筛选" onClick={() => setQuery('')}><X size={13}/></button>}</label>
                  {state.projects.length > 0 && <button className="cp-secondary" aria-pressed={managingProjects} onClick={() => setManagingProjects(value => !value)}>{managingProjects ? '完成管理' : '管理快捷项'}</button>}
                </div></header>
              <div className="project-grid">{projects.map(project => <article className={`project-card card-${project.color} ${dropTarget === project.id ? 'settings-drop-active drop-' + dropIntent : ''}`} key={project.id} onDragOver={e => dragOver(e, project.id)} onDrop={e => dropFiles(e, project.id)}>
                <div className="project-card-top"><button className="card-folder-button" draggable onDragStart={event => { draggingProject.current = project.id; event.dataTransfer.setData(PROJECT_DRAG_TYPE, project.id); event.dataTransfer.effectAllowed = 'move'; }} onDragEnd={() => { draggingProject.current = null; setDropTarget(null); }} aria-label={`编辑 ${project.name}`} onClick={() => setEditor(project)}><GroupIcon projectId={project.id} items={project.items} color={project.color} size={52}/></button>
                  {managingProjects && <div className="cp-card-tools">
                    <button className="project-drag-handle" aria-label={`拖动排序 ${project.name}`} title="拖到中心合并，拖到上 / 下边缘排序" draggable onDragStart={e => { draggingProject.current = project.id; e.dataTransfer.setData(PROJECT_DRAG_TYPE, project.id); e.dataTransfer.effectAllowed = 'move'; }} onDragEnd={() => { draggingProject.current = null; setDropTarget(null); }}>⠿</button>
                    <button className={`pin-button ${project.pinned ? 'pinned' : ''}`} aria-label={`${project.pinned ? '取消置顶' : '置顶'} ${project.name}`} onClick={() => change(s => ({ ...s, projects: s.projects.map(p => p.id === project.id ? { ...p, pinned: !p.pinned } : p) }))}>{project.pinned ? <Pin size={14}/> : <PinOff size={14}/>}</button>
                    <button aria-label={`修改 ${project.name}`} onClick={() => setEditor(project)}><Pencil size={14}/></button>
                    <button aria-label={`移除 ${project.name}`} onClick={() => { if (confirm(`移除「${project.name}」的快捷入口？实际文件不会删除。`)) change(s => ({ ...s, projects: s.projects.filter(p => p.id !== project.id) })); }}><Trash2 size={14}/></button>
                  </div>}</div>
                <button className="project-title" onClick={() => setEditor(project)}>{project.name}<ArrowUpRight size={15}/></button>
                {project.description && <p>{project.description}</p>}
                <span className="cp-path"><FolderOpen size={11}/>{project.items[0]?.path}</span>
                {managingProjects && <div className="project-group-actions"><button aria-label={`组合 ${project.name}`} disabled={state.projects.length < 2} onClick={() => setGroupSourceId(project.id)}>合并到其他图标…</button>{project.items.length > 1 && <button aria-label={`拆分 ${project.name}`} onClick={() => splitProject(project.id)}>拆成独立图标</button>}</div>}
                <footer><span className="cp-badge">{project.items.length} 个入口</span>{managingProjects ? <div className="cp-shift"><button aria-label={`向前移动 ${project.name}`} disabled={state.projects[0].id === project.id} onClick={() => shift(project.id, -1)}><MoveLeft size={13}/></button><button aria-label={`向后移动 ${project.name}`} disabled={state.projects.at(-1)?.id === project.id} onClick={() => shift(project.id, 1)}><MoveRight size={13}/></button></div> : project.pinned && <span className="project-pinned"><Pin size={12}/>已固定到浮岛</span>}</footer>
              </article>)}
              {!state.projects.length && <button className="add-project-card" onClick={() => setEditor('new')}><span><Plus size={20}/></span><strong>新建项目</strong><small>文件夹、软件和文件，随手打开</small></button>}</div>
              {!projects.length && query && <p className="empty-message">没有找到「{query}」，试试其他关键词。</p>}
            </section>
          </>}

          {page === 'actions' && !nativeMode && previewActionDrag && <div className="action-dock-preview">{dock}</div>}
          {page === 'actions' && <ActionSettings state={state} save={updateAndWait} runtime={runtime}/>}
          {page === 'desktop' && <DesktopOrganizerSettings/>}
          {page === 'opening' && <OpeningSettings value={state.preferences} onChange={preferences=>change(s=>({...s,preferences}))}/>}
          {page === 'history' && <HistorySettings state={state} onEnabled={enabled=>change(s=>({...s,preferences:{...s.preferences,historyEnabled:enabled}}))} onToggle={toggleHistorySource} onAdd={() => void request('shell.pickFolder', {}).then(folder => { if (folder) void importShortcuts(async () => [{ ...folder, kind: 'folder' }]); }).catch(e => notify(e.message))}/> }

          {page === 'appearance' && <Appearance value={state.preferences} preview={dock} onChange={preferences => change(s => ({ ...s, preferences }))}/>}

          {page === 'system' && <>
            <SystemIntegration/>
            <section className="cp-card">
              <header className="cp-card-head"><strong>关于 Luma</strong><span className="cp-badge">v{appVersion} · 测试版</span></header>
              <div className="cp-kv"><span>升级方式</span><strong>安装版覆盖升级 · 便携版完整解压</strong></div>
              <div className="info-box"><Download size={18}/><p>升级保留项目与外观配置。建议先导出配置，再退出旧版本。新版下载与更新说明见项目 GitHub Releases。</p></div>
            </section>
            <section className="cp-card">
              <header className="cp-card-head"><strong>内核连接</strong><span className="cp-health"><span className={`status-dot ${nativeMode ? 'ok' : 'demo'}`}/>{nativeMode ? '已连接原生内核' : '浏览器预览模式'}</span></header>
              <div className="cp-kv"><span>全局搜索快捷键</span><strong>Ctrl + Alt + Space</strong></div>
              <div className="cp-kv"><span>配置存储</span><strong>{nativeMode ? '本机 %LOCALAPPDATA%\\Luma\\state.json' : '当前浏览器 localStorage'}</strong></div>
              <div className="cp-kv"><span>保存状态</span><strong>{status}{state.revision > 0 && ` · 修订 r${state.revision}`}</strong></div>
              <div className="cp-kv"><span>面板唤出</span><strong>{state.preferences.edgeActivationMode === 'click' ? '点击顶边' : state.preferences.edgeActivationMode === 'shortcut' ? '仅快捷键' : `任意屏幕顶边居中 · 停稳 ${state.preferences.hoverDelayMs??350}ms`}</strong></div>
            </section>
            <section className="cp-card">
              <header className="cp-card-head"><strong>偏好与备份</strong></header>
              <div className="settings-actions"><button className="cp-secondary" onClick={exportConfig}><Download size={15}/>导出配置</button><button className="cp-secondary" onClick={() => fileInput.current?.click()}><Upload size={15}/>导入配置</button><input hidden ref={fileInput} type="file" accept=".json,application/json" onChange={e => { const file = e.target.files?.[0]; if (file) void importConfig(file); e.target.value = ''; }}/></div>
              <div className="info-box"><Monitor size={18}/><p>{nativeMode ? '文件夹、软件和文件均可添加；拖到浮岛空白处独立置顶，拖到已有图标加入堆叠。' : '当前为前端预览。系统热区、真实文件启动和桌面背景磨砂由原生内核接入。预览不会修改你的文件。'}</p></div>
              <button className="text-button" onClick={() => { setPage('overview'); setHelp(true); }}>查看操作指南<ArrowRight size={14}/></button>
            </section>
            {nativeMode && <UpdateCard/>}
          </>}

          {page === 'shortcuts' && <ShortcutSettings actions={state.actions??[]} preferences={state.preferences} projects={state.projects} onCommit={async mutation => (await updateAndWait(s => ({ ...s, preferences: mutation(s.preferences) }))).preferences}/>}

          </Suspense>
          {page !== 'actions' && page !== 'desktop' && status !== '已保存' && <div className="cp-footer" role="status">{status}</div>}
        </main>
      </div>
    </div>}
    {editor && <ProjectEditor project={editor === 'new' ? undefined : editor} onClose={() => setEditor(null)} onSave={project => { change(s => ({ ...s, projects: s.projects.some(p => p.id === project.id) ? s.projects.map(p => p.id === project.id ? project : p) : [...s.projects, project] })); setEditor(null); notifySuccess('项目已更新'); }}/>}
    {searchOpen && <Modal title="搜索项目与入口" onClose={() => { setSearchOpen(false); setQuery(''); }}><div className="search-input"><Search size={20}/><input autoFocus aria-label="搜索项目和文件夹" placeholder="项目名称、文件夹、路径…" value={query} onChange={e => setQuery(e.target.value)}/><kbd>ESC</kbd></div><div className="search-results">{state.projects.flatMap(project => project.items.filter(item => fuzzyIncludes(query, `${project.name} ${item.name} ${item.path}`)).map(item => <button key={`${project.id}-${item.id}`} onClick={() => { void openItem(project, item); setSearchOpen(false); setQuery(''); }}><ItemIcon kind={item.kind} color={project.color} size={30} projectId={project.id} itemId={item.id} pathKey={item.path}/><span><strong>{item.name}</strong><small>{project.name} · {item.path}</small></span><ArrowUpRight size={16}/></button>))}{!state.projects.some(p => p.items.some(i => fuzzyIncludes(query, `${p.name} ${i.name} ${i.path}`))) && <p className="empty-message">没有匹配的入口</p>}</div></Modal>}
    {help && <Modal title="使用指南" onClose={() => setHelp(false)}><div className="help-steps"><div><MousePointer2/><span><strong>长按 · 滑动 · 松手</strong><p>在面板上长按项目约 300 毫秒，滑向其他文件夹，松手打开。滑出面板松手取消。</p></span></div><div><FolderOpen/><span><strong>单击，直达主目录</strong><p>单个入口直接打开，软件组点击进入；悬停“进入”、长按或右键可展开。</p></span></div><div><SlidersHorizontal/><span><strong>留出恰好的空间</strong><p>在外观页调整尺寸。主栏右键横拖；子菜单按住空白处，用左键抓手上下拖动。</p></span></div><div><Command/><span><strong>键盘也一样顺手</strong><p>在偏好设置的快捷键页添加快捷键。单键仅面板有焦点时生效，组合键可全局使用；输入时暂停面板快捷键。</p></span></div></div></Modal>}
    {groupSourceId && <Modal title="合并到其他图标" onClose={() => setGroupSourceId(null)}><p className="group-description">将「{state.projects.find(p => p.id === groupSourceId)?.name}」的入口加入下列目标。目标保留名称、颜色、置顶状态及默认入口；重复路径只保留一份，实际文件不会移动。</p><div className="group-targets">{state.projects.filter(p => p.id !== groupSourceId).map(project => <button key={project.id} aria-label={`合并到 ${project.name}`} onClick={() => groupProjects(groupSourceId, project.id)}><GroupIcon projectId={project.id} items={project.items} color={project.color} size={36}/><span><strong>{project.name}</strong><small>{project.items.length} 个入口{project.pinned ? ' · 已置顶' : ' · 未置顶'}</small></span></button>)}</div></Modal>}
    {toast&&shouldShowNotice(toast.kind,state.preferences.showSuccessNotices)&&<div role={toast.kind==='error'?'alert':'status'} data-native-hit={overlay ? true : undefined} className="toast">{toast.kind==='error'?<X size={16}/>:<Check size={16}/>} {toast.message}<button aria-label="关闭提示" onClick={() => setToast(null)}><X size={14}/></button></div>}
  </>;
}
