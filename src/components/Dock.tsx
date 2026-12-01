import { useFileTransfer } from './useFileTransfer';
import { useAppCapabilities, appCapabilityKey } from './useAppCapabilities';
import { transferOperation, transferLabel, hasTransferModifier, referenceDropEffect, SAVED_ENTRY_MIME, FILE_ENTRY_MIME, readTransferSource } from '../core/fileTransfer';
import { hasUrlText } from '../core/urls';
import { useEffect, useLayoutEffect, useMemo, useRef, useState, type CSSProperties, type PointerEvent } from 'react';
import { Search, Settings2, X, Pencil, Check, RefreshCw, ArrowLeft, Clock3 } from 'lucide-react';
import type { ActionDefinition, AppState, CollapseReason, Color, LaunchItem, Preferences, Project, ShortcutBinding } from '../contracts';
import { badgeText, contextActions, matchPanelShortcut } from '../core/hotkeys';
import { compactSurfaceHeight, computeLayout } from '../core/layout';
import { releaseGesture } from '../core/gesture';
import { FrequentEntries } from './FrequentEntries';
import { ActionIcon } from './ActionIcon';
import { GroupIcon } from './GroupIcon';
import { FavoriteButton } from './FavoriteButton';
import { favoriteSignature } from '../core/favorites';
import { referenceKey } from '../core/urls';
import './favorites.css';
import { FolderBrowser, type FolderHeaderControls } from './FolderBrowser';
import { SplitFolderTile } from './SplitFolderTile';
import { GroupEntryMenu } from './GroupEntryMenu';
import { useDockMotion } from './useDockMotion';
import { nativeMode, request, subscribeHost } from '../bridge';
import { RecentProjects } from './RecentProjects';
import { fileClipboardActions } from './fileClipboard';
import { EditHistoryStrip } from './EditHistoryStrip';
import { LauncherRail } from './LauncherRail';
import { displayEntryName } from '../core/displayName';
import { ContextMenu, type MenuAction } from './ContextMenu';
import { DesktopOrganizer } from './DesktopOrganizer';
const isSoftwareGroup = (project: Project) => project.items.length > 1 && project.items.some(item => item.kind === 'app');
const DOCK_SPEEDS = {
  relaxed: { enter: 650, exit: 600, stack: 200 },
  standard: { enter: 150, exit: 260, stack: 160 },
  brisk: { enter: 85, exit: 180, stack: 100 },
} as const;
import {ACTION_DRAG_MIME,readActionDrag,endActionDrag,actionDragActive,actionDragName} from '../core/actionDrag';
interface Props { state: AppState; canReleaseWhileIdle?: boolean; onDesktopSettings?:()=>void; onPinAction?:(id:string)=>Promise<void>; onActions?:()=>void; onUnpinAction?:(id:string)=>void; actions?:ActionDefinition[]; onRunAction?:(id:string)=>Promise<boolean>; onFavorite?: (name: string, color: Color, items: LaunchItem[]) => void; projects: Project[]; preferences: Preferences; onOpen: (p: Project, item: LaunchItem, original?:boolean) => void | boolean | Promise<boolean | void>; onSettings: () => void; onSearch: () => void; onDropFiles?: (files: File[], projectId?: string) => Promise<void>; onDropText?: (text: string, projectId?: string) => Promise<void>; onGroup?: (sourceId: string, targetId: string) => void; onUngroup?: (projectId: string) => void; onReorder?: (sourceId: string, targetId: string, after: boolean) => void; onRemove?: (projectId: string, itemId?: string) => void; onMoveItem?: (sourceId: string, itemId: string, targetId?: string) => void; onCopyEntry?: (source: string, item: string, entry: string, target?: string) => Promise<void>; onCopyItem?: (sourceId: string, itemId: string, targetId?: string) => void; onToggleHistorySource?: (projectId: string, itemId: string) => void; overlay?: boolean }
export function Dock({ state, canReleaseWhileIdle = false, onDesktopSettings, onPinAction, onActions, onUnpinAction, actions = [], onRunAction, onFavorite, projects, preferences: p, onOpen, onSettings, onSearch, onDropFiles, onDropText, onGroup, onUngroup, onReorder, onRemove, onMoveItem, onCopyEntry, onCopyItem, onToggleHistorySource, overlay = false }: Props) {
  const capabilities = useAppCapabilities(projects);
  const canBrowse = (project: Project, item: LaunchItem) => item.kind === 'folder' || (item.kind === 'app' && capabilities.has(appCapabilityKey(project.id, item.id)));
  const canStack = (project: Project) => editing || project.items.length > 1 || canBrowse(project, project.items[0]);
  const favoriteKeys = useMemo(() => new Set(projects.filter(project => project.favorite).map(project => favoriteSignature(project.items))), [projects]);
  const { badgeByAction, badgeByProject, badgeByItem } = useMemo(() => {
    const byAction = new Map<string, string>(), byProject = new Map<string, string>(), byItem = new Map<string, string>();
    for (const binding of p.shortcuts ?? []) {
      const text = badgeText(binding);
      if (binding.action === 'item' && binding.projectId && binding.itemId) byItem.set(`${binding.projectId}:${binding.itemId}`, text);
      else if (binding.action === 'project' && binding.projectId) byProject.set(binding.projectId, text);
      else byAction.set(binding.action, text);
    }
    return { badgeByAction: byAction, badgeByProject: byProject, badgeByItem: byItem };
  }, [p.shortcuts]);
  const badgeForProject = (project: Project) => badgeByItem.get(`${project.id}:${project.items[0].id}`) ?? badgeByProject.get(project.id);
  const historySourceKeys = useMemo(() => new Set((p.historySources ?? []).map(source => `${source.projectId}/${source.itemId}`)), [p.historySources]);
  const historyToggleAction = (projectId: string, itemId: string) => onToggleHistorySource ? [{ label: historySourceKeys.has(`${projectId}/${itemId}`) ? '移出最近历史' : '加入最近历史', action: () => onToggleHistorySource(projectId, itemId) }] : [];
  const [folderHeader, setFolderHeader] = useState<FolderHeaderControls | null>(null);
  const session = useRef(new Map<string, { browse: string | null; trails: Map<string, string[]> }>());
  const memoryKey = (project: Project) => JSON.stringify([project.id, project.items.map(item => [item.id, referenceKey(item.path)])]);
  const remember = (project: Project) => { const key = memoryKey(project); let saved = session.current.get(key); if (!saved) saved = { browse: null, trails: new Map() }; session.current.delete(key); session.current.set(key, saved); while (session.current.size > 32) session.current.delete(session.current.keys().next().value!); return saved; };
  const [directoryOperationBusy, setDirectoryBusy] = useState(false), [contextOpen, setContextOpen] = useState(false);
  const [desktopInteraction,setDesktopInteraction]=useState(false);
  const [desktopToolbar,setDesktopToolbar]=useState<HTMLDivElement|null>(null);
  useEffect(() => { const listener = (event: Event) => setContextOpen(!!(event as CustomEvent).detail?.open); window.addEventListener('luma:context-menu', listener); return () => window.removeEventListener('luma:context-menu', listener); }, []);
  useEffect(() => { const listener = (event: Event) => setDirectoryBusy(!!(event as CustomEvent).detail?.busy); window.addEventListener('luma:directory-operation', listener); return () => window.removeEventListener('luma:directory-operation', listener); }, []);
  const [context, setContext] = useState<{ x: number; y: number; actions: MenuAction[] } | null>(null);
  const container = useRef<HTMLDivElement>(null);
  const dock = useRef<HTMLElement>(null);
  const previousDockWidth = useRef<number | undefined>(undefined);
  const widthAnimation = useRef<{ animation: Animation; x: number; width: number; height: number } | null>(null);
  const [space, setSpace] = useState(900), [visible, setVisible] = useState(!(overlay && nativeMode)), [stack, setStack] = useState<string | null>(null), [more, setMore] = useState(false), [highlight, setHighlight] = useState<string | null>(null);
  const [visibilityEpoch, setVisibilityEpoch] = useState(0);
  const collapseReason = useRef<CollapseReason>('unknown');
  const collapse = (reason:CollapseReason) => { collapseReason.current=reason; setVisible(false); };
  // A renderer reload has no host event history yet; omit the id so native can accept
  // the fresh document's first collapsed layout before replaying the current sequence.
  const [hostVisibilityId, setHostVisibilityId] = useState<number | undefined>(undefined);
  const [filter, setFilter] = useState('');
  const [editing, setEditing] = useState(false), [browseItemId, setBrowseItemId] = useState<string | null>(null), [menuError, setMenuError] = useState('');
  const [groupSource, setGroupSource] = useState<string | null>(null), [groupTarget, setGroupTarget] = useState<string | null>(null);
  const [groupDragging,setGroupDragging]=useState(false);
  const [groupIntent, setGroupIntent] = useState('merge');
  const menuGeneration = useRef(0);
  const lastVisibility = useRef<number | undefined>(undefined);
  const testRequest = useRef(false);
  const lastShortcutSerial = useRef(-1), shortcutBusy = useRef(false);
  const [runningTest, setRunningTest] = useState(false);
  const groupDrag = useRef<{ source: string; x: number; y: number; moved: boolean; button: HTMLButtonElement; pointer: number } | null>(null);
  const [pressing, setPressing] = useState(false), [keyboard, setKeyboard] = useState(false), [importing, setImporting] = useState(false);
  const dragLeaveTimer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const press = useRef<{ project: Project; origin: 'project' | 'entry'; long: boolean; x: number; y: number; lastX: number; lastY: number; needsMove: boolean; timer: ReturnType<typeof setTimeout>; button: HTMLButtonElement; pointer: number } | null>(null);
  const hideTimer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined), showTimer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const activationMode = p.edgeActivationMode ?? 'hover', collapseMode = p.edgeCollapseMode ?? 'leave';
  const hotzoneInside = useRef(false), hoverBlocked = useRef(false), hoverAnchor = useRef({x:0,y:0});
  const beginPreviewHover = (x:number,y:number) => {
    clearTimeout(hideTimer.current);
    if (overlay && nativeMode || activationMode !== 'hover' || visible || hoverBlocked.current) return;
    if (present && !p.hoverReopensClosing) { hoverBlocked.current = true; return; }
    clearTimeout(showTimer.current); hoverAnchor.current = {x,y};
    showTimer.current = setTimeout(() => { if(hotzoneInside.current && !hoverBlocked.current) setVisible(true); }, p.hoverDelayMs ?? 350);
  };
  useEffect(() => { clearTimeout(showTimer.current); }, [activationMode,p.hoverDelayMs,p.hoverReopensClosing]);
  const [draggedActionName,setDraggedActionName]=useState(actionDragName);
  const [actionDragging,setActionDragging]=useState(actionDragActive);
  useEffect(()=>{const update=(e:Event)=>{const active=!!(e as CustomEvent).detail?.active;setActionDragging(active);setDraggedActionName((e as CustomEvent).detail?.name??'');if(active){clearTimeout(hideTimer.current);setVisible(true);}};window.addEventListener('luma:action-drag',update);const unsub=subscribeHost(e=>{if(e.event==='action.dragChanged'){setActionDragging(e.data.active);setDraggedActionName(e.data.name??'');}});return()=>{window.removeEventListener('luma:action-drag',update);unsub();};},[]);
  const showActionAddingZone=actionDragging;
  const pinnedActions=actions.filter(a=>a.pinned);
  const pinned = projects.filter(project => project.pinned);
  const toolAllowance = space - 24 < 385 ? 103 : (space <= 420 ? 186 : 212);
  const layout = computeLayout(p.width, p.height, p.iconSize, space, 1, toolAllowance + (showActionAddingZone?80:0) + (pinned.some(project => project.favorite) ? 41 : 0) + (pinnedActions.length ? 41 : 0), pinned.length + pinnedActions.length);
  const normal = pinned.filter(project => !project.favorite), favorites = pinned.filter(project => project.favorite);
  const active = projects.find(project => project.id === stack);
  const browseItem = active?.items.find(item => item.id === browseItemId) ?? (active?.items.length === 1 && ['folder','app'].includes(active.items[0].kind) ? active.items[0] : undefined);
  const [dragging, setDragging] = useState(false), [pointerInside, setPointerInside] = useState(false);
  const clearPress = () => { const prev = press.current; if (prev) { clearTimeout(prev.timer); press.current = null; if (prev.button.hasPointerCapture(prev.pointer)) prev.button.releasePointerCapture(prev.pointer); } setPressing(false); setHighlight(null); };
  const transfer = useFileTransfer(projects, clearPress);
  useEffect(() => {
    const pointerDrop = (event: Event) => {
      const detail = (event as CustomEvent<{ source: { projectId: string; itemId: string; entryId: string; name: string }; target: Element; keys: { altKey: boolean; shiftKey: boolean; ctrlKey: boolean } }>).detail;
      if (detail && !editing) transfer.queue(undefined, detail.source, detail.target, detail.keys);
    };
    window.addEventListener('luma:real-entry-pointer-drop', pointerDrop);
    return () => window.removeEventListener('luma:real-entry-pointer-drop', pointerDrop);
  }, [editing, transfer.queue]);
  const directoryBusy = directoryOperationBusy || transfer.busy;
  const sourceDrag = useRef<{project: Project; pointer: number; button: HTMLButtonElement} | null>(null);
  const [dragOperation, setDragOperation] = useState<'copy' | 'move' | 'link'>('copy');
  const [dragFileOp, setDragFileOp] = useState(false);
  const clearGroupDrag = () => { const record = groupDrag.current; groupDrag.current = null; setGroupDragging(false); if (record?.button.hasPointerCapture(record.pointer)) record.button.releasePointerCapture(record.pointer); setGroupSource(null); setGroupTarget(null); };
  const close = () => { menuGeneration.current++; clearPress(); clearGroupDrag(); setFilter(''); setStack(null); setBrowseItemId(null); setMenuError(''); setMore(false); };
  const showStack = (id: string | null) => { menuGeneration.current++; const project = projects.find(project => project.id === id); if (project && !canStack(project)) return; setFilter(''); setBrowseItemId(project ? remember(project).browse : null); setMenuError(''); setStack(id); setMore(false); };
  const selectBrowse = (id: string | null) => { if (active && id && !canBrowse(active, active.items.find(item => item.id === id)!)) return; if (active) remember(active).browse = id; setFilter(''); setBrowseItemId(id); };
  const [launchesPending, setLaunchesPending] = useState(0);
  const launchRequest = async <T,>(operation: () => Promise<T>): Promise<T> => {
    clearTimeout(hideTimer.current);
    setLaunchesPending(count => count + 1);
    try { return await operation(); } finally { setLaunchesPending(count => count - 1); }
  };
  const latestPreferences = useRef(p);
  latestPreferences.current = p;
  const collapseAfterLaunch = () => { if (latestPreferences.current.keepOpenAfterLaunch) return; preserve(); collapse('launch'); };
  // Independent surfaces: primary first on reveal, submenu first on collapse.
  const motionDurations = DOCK_SPEEDS[p.motionSpeed ?? 'standard'];
  const preserve = () => { menuGeneration.current++; clearPress(); clearGroupDrag(); setMenuError(''); setMore(false); };
  const toggle = (project: Project, items = project.items, name = project.name) => { clearPress(); onFavorite?.(name, project.color, items); };
  useEffect(() => { if (stack && !active) close(); }, [active, stack]);
  const { present, wrap, getTranslationY, resumeEntrance } = useDockMotion({ visible, reducedMotion: p.reducedMotion, waitForLayout: overlay && nativeMode, durations: motionDurations, menuKey: `${stack}:${more}`, onExited: () => { if(!p.hoverReopensClosing && hotzoneInside.current) hoverBlocked.current=true; close(); } });
  const schedulePreviewCollapse = () => {
    clearTimeout(hideTimer.current);
    if (!(overlay && nativeMode) && collapseMode === 'leave' && p.autoHide && !desktopInteraction && !actionDragging && !press.current && !dragging && !importing && !runningTest && !launchesPending && !directoryBusy && !contextOpen && !context && !keyboard && !editing) hideTimer.current = setTimeout(() => collapse('pointer-leave'), p.collapseDelayMs??750);
  };
  const previousLaunchesPending = useRef(0);
  const previousDesktopInteraction=useRef(false);
  useEffect(()=>{const completed=previousDesktopInteraction.current&&!desktopInteraction;previousDesktopInteraction.current=desktopInteraction;if(desktopInteraction)clearTimeout(hideTimer.current);else if(completed&&visible&&!pointerInside&&!hotzoneInside.current)schedulePreviewCollapse();},[desktopInteraction]);
  useEffect(() => {
    const completed = previousLaunchesPending.current > 0 && launchesPending === 0;
    previousLaunchesPending.current = launchesPending;
    if (completed && visible && !pointerInside && !hotzoneInside.current) schedulePreviewCollapse();
  }, [launchesPending]);
  const previousCollapsePreferences = useRef({mode:collapseMode,autoHide:p.autoHide,delay:p.collapseDelayMs??750});
  useEffect(() => {
    const previous = previousCollapsePreferences.current;
    if (previous.mode === collapseMode && previous.autoHide === p.autoHide && previous.delay === (p.collapseDelayMs??750)) return;
    previousCollapsePreferences.current = {mode:collapseMode,autoHide:p.autoHide,delay:p.collapseDelayMs??750};
    clearTimeout(hideTimer.current);
    if (visible && !pointerInside && !hotzoneInside.current) schedulePreviewCollapse();
  }, [collapseMode,p.autoHide,p.collapseDelayMs,visible,pointerInside,overlay,dragging,importing,runningTest,directoryBusy,contextOpen,context,keyboard,editing,desktopInteraction]);
  useEffect(()=>{
    if(overlay&&nativeMode)return;
    const down=(event:globalThis.PointerEvent)=>{
      const target=event.target instanceof Element?event.target:null;
      // Adjusting this demo's appearance is an explicit request to see the result.
      // This applies to settings controls only, never to the native overlay.
      if(!overlay&&!container.current?.contains(target)&&target?.closest('[data-dock-preview-controls]')&&target.closest('button,input,select,label,[role="slider"]')){
        clearTimeout(hideTimer.current);setVisible(true);return;
      }
      if(!visible||!(p.collapseOnOutsideClick??true))return;
      if(event.button!==0&&event.button!==2||desktopInteraction||actionDragging||groupDragging||dragging||importing||document.querySelector('dialog[open],[role="dialog"]'))return;
      // Context menus are portalled beside the container but still actual hit surfaces.
      if(container.current?.contains(event.target as Node)||target?.closest('[data-native-hit]'))return;
      clearTimeout(hideTimer.current);preserve();collapse('outside-click');
    };
    document.addEventListener('pointerdown',down,true);
    return()=>document.removeEventListener('pointerdown',down,true);
  },[overlay,visible,p.collapseOnOutsideClick,desktopInteraction,actionDragging,groupDragging,dragging,importing]);
  useLayoutEffect(() => {
    const element = dock.current;
    const fromWidth = previousDockWidth.current;
    previousDockWidth.current = layout.width;
    widthAnimation.current?.animation.cancel();
    widthAnimation.current = null;
    if (!element || fromWidth === undefined || fromWidth === layout.width || p.reducedMotion) {
      if(element) delete element.dataset.widthAnimating;
      return;
    }
    const rect = element.getBoundingClientRect();
    const sweptWidth = Math.max(fromWidth, layout.width);
    const animation = element.animate(
      [{ transform: `scaleX(${fromWidth / layout.width})` }, { transform: 'scaleX(1)' }],
      { duration: 220, easing: 'cubic-bezier(.22,1,.36,1)' },
    );
    widthAnimation.current = { animation, x: rect.left + (rect.width - sweptWidth) / 2, width: sweptWidth, height: rect.height };
    element.dataset.widthAnimating = 'true';
    const finish = () => {
      if (widthAnimation.current?.animation !== animation) return;
      widthAnimation.current = null;
      delete element.dataset.widthAnimating;
    };
    animation.addEventListener('finish', finish, { once: true });
    animation.addEventListener('cancel', finish, { once: true });
    return () => animation.cancel();
  }, [present, layout.width, p.reducedMotion]);
  useEffect(() => {
    const element = container.current; if (!element) return;
    let previousWidth = -1;
    const observer = new ResizeObserver(entries => { const width = entries[0].contentRect.width; if (width !== previousWidth) { previousWidth = width; clearPress(); setSpace(width); } });
    observer.observe(element);
    return () => { observer.disconnect(); clearTimeout(hideTimer.current); clearTimeout(showTimer.current); clearTimeout(dragLeaveTimer.current); if (press.current) clearTimeout(press.current.timer); };
  }, []);
  useEffect(() => {
    const key = (event: KeyboardEvent) => { if (event.key === 'Escape') { if (directoryBusy) return; clearTimeout(showTimer.current); if (editing) { clearPress(); clearGroupDrag(); setEditing(false); } else if (stack || more) close(); else { close(); collapse('escape'); } } };
    const blur = () => { const source = sourceDrag.current; sourceDrag.current = null; if (source?.button.hasPointerCapture(source.pointer)) source.button.releasePointerCapture(source.pointer); setDragging(false); clearGroupDrag(); clearPress(); setKeyboard(false); };
    const cascade = () => { if (press.current) press.current.needsMove = true; };
    window.addEventListener('keydown', key); window.addEventListener('blur', blur); window.addEventListener('luma:cascade-layout', cascade);
    return () => { window.removeEventListener('keydown', key); window.removeEventListener('blur', blur); window.removeEventListener('luma:cascade-layout', cascade); };
  }, [stack, more, editing, directoryBusy]);
  // Arm the native reveal listener before the initial hit-region layout handshake.
  useLayoutEffect(() => subscribeHost(event => { if (overlay && event.event === 'window.visibility') { if (event.data.visibilityId !== undefined && lastVisibility.current !== undefined && event.data.visibilityId < lastVisibility.current) return; lastVisibility.current = event.data.visibilityId; clearTimeout(hideTimer.current); clearTimeout(showTimer.current); clearPress(); if(!event.data.visible) collapseReason.current='host'; setVisible(event.data.visible); setHostVisibilityId(event.data.visibilityId); setVisibilityEpoch(epoch => epoch + 1); if (!event.data.visible) { clearGroupDrag(); setEditing(false); setDragging(false); setKeyboard(false); } } }), [overlay]);
  useEffect(() => {
    if (!active || active.items.length < 2 || !highlight || !press.current?.long) return;
    const item = active.items.find(item => item.id === highlight && canBrowse(active, item));
    if (!item || browseItemId === item.id) return;
    const timer = setTimeout(() => { menuGeneration.current++; if (press.current) press.current.needsMove = true; selectBrowse(item.id); }, 450);
    return () => clearTimeout(timer);
  }, [active, highlight, browseItemId, capabilities]);
  const lastSync = useRef<{ payload: string; acknowledgement: Promise<{ applied: boolean }> } | null>(null);
  const lastCompactHeight = useRef<number | undefined>(undefined);
  const canRelease = canReleaseWhileIdle && !present && !visible && !directoryBusy && !launchesPending &&
    !importing && !runningTest && !actionDragging && !desktopInteraction && !dragging && !groupDragging &&
    !editing && !pressing && !context && !contextOpen && !stack && !more &&
    ![...session.current.values()].some(saved => saved.browse || [...saved.trails.values()].some(trail => trail.length));
  // Commit-time cleanup is essential: a passive effect can send yesterday's
  // `visible=false` with today's expanded DOM and immediately hide the HWND.
  useLayoutEffect(() => {
    if (!overlay || !nativeMode || !container.current) return;
    let previous = '';
    let disposed = false;
    const sync = () => {
      const wrapper = wrap.current;
      const wrapY = wrapper ? getTranslationY() : 0;
      const measured = [...document.querySelectorAll<HTMLElement>('[data-native-hit]')].map(el => {
        const r = el.getBoundingClientRect();
        const dy = wrapper?.contains(el) ? wrapY : getTranslationY(el);
        return { el, rect: { x: r.x, y: r.y - dy, width: r.width, height: r.height } };
      });
      const rects = measured.map(entry => entry.rect);
      if (present && wrapper?.parentElement) for (const { el, rect } of measured) {
        if (wrapper.parentElement.contains(el))
          rects.push({ x: rect.x, y: 0, width: rect.width, height: Math.max(0, rect.y + rect.height) });
      }
      const widthSweep = widthAnimation.current;
      if (widthSweep && dock.current) {
        const r = dock.current.getBoundingClientRect();
        rects.push({ x: widthSweep.x, y: r.y, width: widthSweep.width, height: widthSweep.height });
      }
      const actionZone=actionDragging&&visible?container.current?.querySelector<HTMLElement>('[data-action-drop-zone]')?.getBoundingClientRect():undefined;
      const actionDropRect=actionZone?{x:actionZone.x,y:actionZone.y-getTranslationY(container.current!.querySelector('[data-action-drop-zone]')!),width:actionZone.width,height:actionZone.height}:undefined;
      const modalOpen = !!document.querySelector('dialog[open],[role="dialog"]');
      let surfaceHeight: number | undefined;
      // Secondary panels and arbitrary portals retain the original full work-area viewport.
      if (!modalOpen && measured.every(({ el }) => el.matches('.dock,.dock-handle,.history-strip'))) {
        if (present && dock.current) {
          const history = measured.find(({ el }) => el.classList.contains('history-strip'));
          const list = history?.el.querySelector<HTMLElement>('.history-list');
          const bottom = Math.max(0, ...measured.map(({ rect }) => rect.y + rect.height));
          lastCompactHeight.current = compactSurfaceHeight(layout.height, bottom, history?.rect.height ?? 0,
            list ? list.scrollHeight - list.clientHeight : 0);
        }
        surfaceHeight = lastCompactHeight.current ?? Math.ceil((layout.height + 160) / 32) * 32;
      }
      const data = { expanded: present, devicePixelRatio: window.devicePixelRatio, surfaceHeight, idleReleaseEligible: canRelease && !modalOpen, collapseReason:visible?undefined:collapseReason.current, actionDropRect, rects, visibilityId: hostVisibilityId, outsideClickProtected:visible && present && (desktopInteraction || actionDragging || groupDragging || dragging || importing || modalOpen), interacting: visible && present && (desktopInteraction || actionDragging || editing || launchesPending > 0 || directoryBusy || contextOpen || !!context || dragging || importing || runningTest || pressing || keyboard || (pointerInside && (!!stack || more))) };
      const text = visibilityEpoch + ':' + JSON.stringify(data); if (text === previous) return; previous = text;
      if (lastSync.current?.payload !== text)
        lastSync.current = { payload: text, acknowledgement: request('window.sync', data) };
      const pending = lastSync.current;
      void pending.acknowledgement.then(result => {
        if (!disposed && visible && present && result.applied) resumeEntrance();
      }).catch(() => {
        if (lastSync.current === pending) lastSync.current = null;
        previous = '';
      });
    };
    const observer = new ResizeObserver(sync); container.current.querySelectorAll('[data-native-hit]').forEach(el => observer.observe(el));
    // 原生 toast 在 Dock 外渲染；必须随出现/消失更新 HWND 裁剪，否则错误提示不可见。
    const mutations = new MutationObserver(() => { document.querySelectorAll('[data-native-hit]').forEach(el => observer.observe(el)); sync(); });
    mutations.observe(document.getElementById('root')!, { childList: true, subtree: true, attributes: true, attributeFilter: ['data-width-animating', 'data-cascade-layout'] });
    sync(); window.addEventListener('resize', sync);
    const element = container.current; element.addEventListener('animationend', sync);
    return () => { disposed = true; mutations.disconnect(); observer.disconnect(); window.removeEventListener('resize', sync); element.removeEventListener('animationend', sync); };
  }, [canRelease,layout.height,desktopInteraction,launchesPending,actionDragging,groupDragging,visible, present, visibilityEpoch, hostVisibilityId, stack, more, p, overlay, projects, dragging, importing, runningTest, pressing, keyboard, editing, directoryBusy, contextOpen, context, pointerInside, getTranslationY, resumeEntrance, wrap]);
  const begin = (event: PointerEvent<HTMLButtonElement>, project: Project, origin: 'project' | 'entry' = 'project') => {
    if (event.button !== 0 || directoryBusy) return;
    clearPress(); clearTimeout(hideTimer.current);
    if (editing && origin === 'project') {
      clearGroupDrag(); event.currentTarget.setPointerCapture(event.pointerId);
      groupDrag.current = { source: project.id, x: event.clientX, y: event.clientY, moved: false, button: event.currentTarget, pointer: event.pointerId };
      setGroupSource(project.id); return;
    }
    setMore(false);
    event.currentTarget.setPointerCapture(event.pointerId);
    const record = { project, origin, long: false, x: event.clientX, y: event.clientY, lastX: event.clientX, lastY: event.clientY, needsMove: false, button: event.currentTarget, pointer: event.pointerId, timer: setTimeout(() => {}, 0) };
    record.timer = setTimeout(() => { record.long = true; if (origin === 'project') showStack(project.id); else setHighlight(event.currentTarget?.dataset.itemId ?? record.button.dataset.itemId ?? null); }, 300);
    press.current = record;
    setPressing(true);
  };
  const move = (event: PointerEvent) => {
    if (sourceDrag.current) { setDragOperation(transferOperation(event)); setDragFileOp(hasTransferModifier(event)); return; }
    const drag = groupDrag.current;
    if (drag) { drag.moved ||= Math.hypot(event.clientX - drag.x, event.clientY - drag.y) > 6; if(drag.moved)setGroupDragging(true); const tile = document.elementFromPoint(event.clientX, event.clientY)?.closest<HTMLElement>('[data-drop-project]'); const target = tile?.dataset.dropProject; if (tile) { const r = tile.getBoundingClientRect(), ratio = (event.clientX - r.left) / r.width; setGroupIntent(ratio < .22 ? 'before' : ratio > .78 ? 'after' : 'merge'); } setGroupTarget(drag.moved && target !== drag.source ? target ?? null : null); return; }
    const record = press.current; if (!record) return;
    if (event.clientX !== record.lastX || event.clientY !== record.lastY) record.needsMove = false;
    record.lastX = event.clientX; record.lastY = event.clientY;
    if (!record.long && Math.hypot(event.clientX - record.x, event.clientY - record.y) > 6) {
      clearPress();
      if ((record.origin === 'project' || record.button.closest('.dock-split')) && !editing && record.project.items.length === 1 && record.project.items[0].kind !== 'url') { sourceDrag.current = {project: record.project, pointer: event.pointerId, button: record.button}; record.button.setPointerCapture(event.pointerId); setDragging(true); setDragOperation(transferOperation(event)); setDragFileOp(hasTransferModifier(event)); }
      return;
    }
    const hit = document.elementFromPoint(event.clientX, event.clientY)?.closest<HTMLElement>('[data-item-id]');
    setHighlight(record.long && hit?.dataset.projectId === record.project.id ? hit.dataset.itemId ?? null : null);
  };
  const activateEntry = (project: Project, child: HTMLElement) => {
    if (child instanceof HTMLButtonElement && child.disabled) return;
    if (['enter', 'create-directory', 'copy-directory', 'move-directory'].includes(child.dataset.entryAction ?? '')) child.click();
    else if (child.dataset.recentItemId && child.dataset.itemId) void openRecent(project.id, child.dataset.recentItemId, child.dataset.itemId);
    else if (child.dataset.testTaskId && child.dataset.folderItemId) void runProjectTest(project.id, child.dataset.folderItemId, child.dataset.testTaskId);
    else if (child.dataset.folderItemId && child.dataset.itemId) void openDirectory(project.id, child.dataset.folderItemId, child.dataset.itemId);
    else { const item = project.items.find(item => item.id === child.dataset.itemId); if (item) open(project, item, !child.closest('.dock-split')); }
  };
  const openRecent = async (projectId: string, itemId: string, entryId: string) => { try { const result = await launchRequest(() => request('shell.openRecent', { projectId, itemId, entryId })); if (result.accepted) collapseAfterLaunch(); } catch (reason) { setMenuError((reason as Error).message); } };
  const runProjectTest = async (projectId: string, itemId: string, taskId: string) => {
    if (testRequest.current) return;
    testRequest.current = true; setRunningTest(true); setMenuError('');
    const generation = menuGeneration.current;
    const stillCurrent = () => generation === menuGeneration.current && [...container.current?.querySelectorAll<HTMLElement>('[data-test-task-id]') ?? []].some(element => element.dataset.testTaskId === taskId);
    try {
      const result = await request('project.runTest', { projectId, itemId, taskId });
      if (result.opened && stillCurrent()) collapseAfterLaunch();
      else if (!result.opened && stillCurrent()) setMenuError('终端未打开，请重试。');
    } catch (error) { if (stillCurrent()) setMenuError((error as Error).message); }
    finally { testRequest.current = false; setRunningTest(false); }
  };
  const openDirectory = async (projectId: string, itemId: string, entryId: string) => {
    const generation = menuGeneration.current;
    setMenuError('');
    try { const result = await launchRequest(() => request('folder.open', { projectId, itemId, entryId })); if (result.accepted && generation === menuGeneration.current) collapseAfterLaunch(); }
    catch (error) { if (generation === menuGeneration.current) setMenuError((error as Error).message); }
  };
  const end = (event: PointerEvent) => {
    const fileDrag = sourceDrag.current;
    if (fileDrag) { sourceDrag.current = null; setDragging(false); const target = document.elementFromPoint(event.clientX, event.clientY); if (fileDrag.button.hasPointerCapture(fileDrag.pointer)) fileDrag.button.releasePointerCapture(fileDrag.pointer); if (target?.closest('.dock-container') && hasTransferModifier(event)) transfer.queue(undefined, {projectId:fileDrag.project.id,itemId:fileDrag.project.items[0].id}, target, event); return; }
    const drag = groupDrag.current;
    if (drag) {
      const tile = document.elementFromPoint(event.clientX, event.clientY)?.closest<HTMLElement>('[data-drop-project]');
      const target = tile?.dataset.dropProject;
      clearGroupDrag();
      if (drag.moved && target && target !== drag.source && tile) { const r = tile.getBoundingClientRect(), ratio = (event.clientX - r.left) / r.width; if (ratio < .22 || ratio > .78) onReorder?.(drag.source, target, ratio > .78); else onGroup?.(drag.source, target); close(); }
      else if (!drag.moved) showStack(drag.source);
      return;
    }
    const record = press.current; if (!record) return;
    if (record.needsMove) { clearPress(); return; }
    const element = document.elementFromPoint(event.clientX, event.clientY);
    const child = element?.closest<HTMLElement>('[data-item-id]');
    const target = child?.dataset.projectId === record.project.id ? 'child' : record.button.contains(element ?? null) ? 'origin' : 'outside';
    const action = record.origin === 'entry' ? (target === 'child' && (record.long || record.button.contains(element)) ? 'child' : 'cancel') : releaseGesture(record.long, target, false);
    clearPress();
    if (action === 'root') { if (isSoftwareGroup(record.project) && !record.project.workflowId) showStack(record.project.id); else { void open(record.project, record.project.items[0], false); } }
    else if (action === 'child' && child) activateEntry(record.project, child);
    else if (action === 'cancel') setStack(null);
  };
  const open = async (project: Project, item: LaunchItem, original = true) => { const generation = menuGeneration.current; const accepted = await launchRequest(async () => onOpen(project, item, original)); if (accepted !== false && generation === menuGeneration.current) collapseAfterLaunch(); };
  useEffect(() => {
    const applyViewAction = (binding: ShortcutBinding) => {
      if (directoryBusy) return;
      clearPress(); clearGroupDrag(); clearTimeout(hideTimer.current); setKeyboard(true);
      if (binding.action === 'project') {
        if (projects.some(project => project.id === binding.projectId)) showStack(binding.projectId!);
        else setMenuError('快捷键目标已失效');
      } else if (binding.action === 'edit') { setEditing(value => !value); }
      else if (binding.action === 'dock') { setVisible(true); close(); }
    };
    const unsubscribe = subscribeHost(event => {
      if (!overlay || event.event !== 'shortcut.activated' || event.data.serial <= lastShortcutSerial.current) return;
      lastShortcutSerial.current = event.data.serial;
      const binding = p.shortcuts?.find(binding => binding.id === event.data.id);
      if (binding) applyViewAction(binding);
    });
    const key = (event: KeyboardEvent) => {
      if (event.defaultPrevented || (nativeMode && !overlay) || shortcutBusy.current || directoryBusy || press.current || dragging || groupDrag.current) return;
      const binding = matchPanelShortcut(p.shortcuts ?? [], event, {
        focused: document.hasFocus() && !!container.current?.contains(document.activeElement),
        visible: visible && !document.hidden,
        editing: !!(event.target as Element)?.closest?.('input,textarea,select,[contenteditable]:not([contenteditable="false"])') || !!document.querySelector('dialog[open],[role="dialog"]'),
      });
      if (!binding) return;
      event.preventDefault(); event.stopPropagation();
      if ((contextActions as readonly string[]).includes(binding.action)) {
        const columns = [...container.current?.querySelectorAll<HTMLElement>('.folder-column') ?? []];
        const column = columns.at(-1);
        const selectors: Record<string, string> = { openDirectory: '.directory-open-current:not(.directory-run-test)', newFolder: '[data-entry-action="create-directory"]', copyAddress: '[data-entry-action="copy-directory"]', runProject: '[data-test-task-id]' };
        const button = column?.querySelector<HTMLButtonElement>(selectors[binding.action]);
        if (button && !button.disabled) { clearPress(); button.click(); }
        else setMenuError('请先进入包含该功能的目录');
        return;
      }
      if (nativeMode) {
        shortcutBusy.current = true;
        void request('shortcut.execute', { id: binding.id }).then(result => { if (!result.accepted) setMenuError('快捷键暂不可用，请检查绑定和焦点'); }).catch(error => setMenuError(error.message)).finally(() => { shortcutBusy.current = false; });
      } else if (binding.action === 'workflow') { if(binding.workflowId) void onRunAction?.(binding.workflowId); else setMenuError('快捷键目标已失效'); } else if (binding.action === 'search') onSearch();
      else if (binding.action === 'settings') onSettings();
      else if (binding.action === 'item') {
        const project = projects.find(project => project.id === binding.projectId), item = project?.items.find(item => item.id === binding.itemId);
        if (project && item) open(project, item); else setMenuError('快捷键目标已失效');
      } else applyViewAction(binding);
    };
    window.addEventListener('keydown', key, true);
    return () => { unsubscribe(); window.removeEventListener('keydown', key, true); };
  }, [p.shortcuts, projects, visible, overlay, directoryBusy, dragging, onSearch, onSettings, onOpen]);
  const renderProject = (project: Project) => <div className={`dock-slot ${groupSource === project.id ? 'group-drag-source' : ''} ${groupTarget === project.id ? 'group-drop-target drop-' + groupIntent : ''}`} data-drop-project={project.id} key={project.id} style={{ width: layout.cell }} onContextMenu={event => { if (!(event.target as HTMLElement).closest('.split-folder-actions')) return; event.preventDefault(); clearPress(); setContext({ x: event.clientX, y: event.clientY, actions: [{ label: project.workflowId ? '打开原入口' : '打开', action: () => open(project, project.items[0], true) }, ...(canStack(project) ? [{ label: '进入子菜单', action: () => showStack(project.id) }] : []), ...(project.items[0].kind !== 'url' ? fileClipboardActions({ type: 'saved', projectId: project.id, itemId: project.items[0].id }, setMenuError, project.items[0].kind === 'folder' ? { projectId: project.id, itemId: project.items[0].id, name: project.items[0].name } : undefined) : []), { label: '复制地址', action: () => { void navigator.clipboard.writeText(project.items[0].path); } }, ...(project.items.length === 1 && project.items[0].kind === 'folder' ? historyToggleAction(project.id, project.items[0].id) : []), { label: '移除快捷项', action: () => onRemove?.(project.id), danger: true }] }); }}>
          <SplitFolderTile canEnter={canStack(project)} enabled={!editing && (project.items.length > 1 || ['folder','app'].includes(project.items[0].kind))} enterOnly={isSoftwareGroup(project) && !project.workflowId} software={project.items.length === 1 && project.items[0].kind === 'app'} className="dock-split" name={project.name} projectId={project.id} entryId={project.items[0].id} onOpen={() => open(project, project.items[0], false)} onEnter={() => showStack(project.id)} gesture={{ onPointerDown: event => begin(event, project, 'entry'), onPointerMove: move, onPointerUp: end, onPointerCancel: clearPress }}>
          <button className={`dock-project ${stack === project.id ? 'active' : ''}`} title={`${project.name} · ${project.workflowId ? '点击运行动作，长按展开原入口' : '单击主目录，长按展开'}`} aria-label={`打开 ${project.name} 主目录，长按展开堆叠`} onPointerDown={event => begin(event, project)} onPointerMove={move} onPointerUp={end} onPointerCancel={() => { sourceDrag.current = null; setDragging(false); clearPress(); clearGroupDrag(); }} onLostPointerCapture={() => { clearPress(); clearGroupDrag(); }} onContextMenu={event => { event.preventDefault(); clearPress(); setContext({ x: event.clientX, y: event.clientY, actions: [ { label: project.workflowId ? '打开原入口' : '打开', action: () => open(project, project.items[0], true) }, ...(canStack(project) ? [{ label: '进入子菜单', action: () => showStack(project.id) }] : []), ...(project.items[0].kind !== 'url' ? fileClipboardActions({ type: 'saved', projectId: project.id, itemId: project.items[0].id }, setMenuError, project.items[0].kind === 'folder' ? { projectId: project.id, itemId: project.items[0].id, name: project.items[0].name } : undefined) : []), { label: '复制地址', action: () => { void navigator.clipboard.writeText(project.items[0].path).catch(() => setMenuError('复制地址失败')); } }, ...(project.items.length === 1 && project.items[0].kind === 'folder' ? historyToggleAction(project.id, project.items[0].id) : []), { label: '整理快捷项', action: () => setEditing(true) }, { label: '移除快捷项', action: () => onRemove?.(project.id), danger: true } ] }); }} onClick={event => { if (event.detail === 0) { if (editing || isSoftwareGroup(project) && !project.workflowId) showStack(project.id); else open(project, project.items[0], false); } }} onKeyDown={event => { if (event.key === 'ArrowDown') { event.preventDefault(); showStack(project.id); } }}>
            <GroupIcon projectId={project.id} items={project.items} color={project.color} size={layout.icon}/>
            <span className="dock-label">{displayEntryName(project.name, project.items.every(item => item.kind === 'app') ? 'app' : 'folder')}</span>{project.workflowId&&<span className="dock-workflow-mark" title="点击运行动作">↗</span>}
          </button>
          </SplitFolderTile>
          {editing && onFavorite && <FavoriteButton name={project.name} active={favoriteKeys.has(favoriteSignature(project.items))} onToggle={() => toggle(project)}/>}
          {editing && badgeForProject(project) && <span className="shortcut-badge">{badgeForProject(project)}</span>}
          {editing && <button className="shortcut-remove" aria-label={`移除快捷项 ${project.name}`} title="仅移除快捷引用" onClick={() => onRemove?.(project.id)}><X size={12}/></button>}
        </div>;
  return <div ref={container} data-placement="top" style={{'--dock-stage-width':`${layout.width}px`} as CSSProperties} tabIndex={-1} aria-label="Luma 快捷面板" className={`dock-container ${overlay ? 'overlay-dock' : ''} ${dragging ? 'drop-active' : ''}`}
    onPointerDownCapture={event => { if (transfer.busy && !(event.target as Element).closest('.file-transfer-panel')) { event.preventDefault(); event.stopPropagation(); return; } if (!visible && (event.target as Element).closest('.dock-stage')) { event.preventDefault(); event.stopPropagation(); return; } if (event.button === 0 && !(event.target as Element).closest('button,input,textarea,select,[contenteditable]')) container.current?.focus({ preventScroll: true }); setKeyboard(false); }}
    onKeyDownCapture={event => { if (event.key !== 'Escape') { setKeyboard(true); clearTimeout(hideTimer.current); } }}
    onFocusCapture={event => { if (event.target.matches(':focus-visible')) { setKeyboard(true); clearTimeout(hideTimer.current); } }}
    onBlurCapture={event => { if (!event.currentTarget.contains(event.relatedTarget as Node | null)) setKeyboard(false); }}
    onDragOver={event => { if (!transfer.accepts(event.dataTransfer.types) && !hasUrlText(event.dataTransfer)) return; event.preventDefault(); event.stopPropagation(); event.dataTransfer.dropEffect = editing ? 'copy' : hasTransferModifier(event) ? transferOperation(event) : referenceDropEffect(event.dataTransfer.effectAllowed); setDragOperation(transferOperation(event)); setDragFileOp(hasTransferModifier(event)); clearTimeout(hideTimer.current); clearTimeout(dragLeaveTimer.current); setDragging(true); setVisible(true); }}
    onDragLeave={event => { if (!event.currentTarget.contains(event.relatedTarget as Node | null)) { clearTimeout(dragLeaveTimer.current); dragLeaveTimer.current = setTimeout(() => setDragging(false), 120); } }}
    onDrop={async event => { if(event.dataTransfer.types.includes(ACTION_DRAG_MIME)){event.preventDefault();event.stopPropagation();return;} event.preventDefault(); event.stopPropagation(); clearTimeout(dragLeaveTimer.current); setDragging(false); const projectId = (event.target as HTMLElement).closest<HTMLElement>('[data-drop-project]')?.dataset.dropProject; if (!editing && transfer.accepts(event.dataTransfer.types) && hasTransferModifier(event)) { transfer.drop(event); return; } if (!editing && !hasTransferModifier(event)) { const realSource = readTransferSource(event.dataTransfer.getData(FILE_ENTRY_MIME), true); if (realSource?.entryId) { await onCopyEntry?.(realSource.projectId, realSource.itemId, realSource.entryId, projectId); return; } const savedSource = readTransferSource(event.dataTransfer.getData(SAVED_ENTRY_MIME), false); if (savedSource) { onCopyItem?.(savedSource.projectId, savedSource.itemId, projectId); return; } } const files = Array.from(event.dataTransfer.files); if (importing) return; const text = event.dataTransfer.getData('text/uri-list') || event.dataTransfer.getData('text/plain'); if (!files.length && !text) return; setImporting(true); try { if (files.length) await onDropFiles?.(files, projectId); else await onDropText?.(text, projectId); } finally { setImporting(false); } }}>
    <div onDragOver={e=>{if(e.dataTransfer.types.includes(ACTION_DRAG_MIME)){e.preventDefault();e.dataTransfer.dropEffect='copy';clearTimeout(hideTimer.current);setVisible(true);setActionDragging(true);}}} className={`dock-hotzone activation-${activationMode} ${visible ? 'expanded' : 'collapsed'} ${p.reducedMotion ? 'reduced-feedback' : ''} ${p.hideActivationLineWhenIdle?'hide-idle-line':''}`} onPointerEnter={e => { hotzoneInside.current=true;beginPreviewHover(e.clientX,e.clientY); }} onPointerMove={e => { if(Math.abs(e.clientX-hoverAnchor.current.x)>3 || Math.abs(e.clientY-hoverAnchor.current.y)>3)beginPreviewHover(e.clientX,e.clientY); }} onPointerLeave={() => { hotzoneInside.current=false;hoverBlocked.current=false;clearTimeout(showTimer.current); }}>
      <button data-native-hit aria-label={visible ? '收起面板' : '展开面板'} className="dock-handle" disabled={!visible && activationMode === 'shortcut'} title={visible ? '点击收起面板' : activationMode === 'click' ? '点击立即展开，再次点击收起' : activationMode === 'shortcut' ? '使用快捷键唤出' : '停稳鼠标后展开，点击立即切换'} onClick={() => { clearTimeout(showTimer.current); clearTimeout(hideTimer.current); hoverBlocked.current=visible && hotzoneInside.current; preserve(); if(visible) collapse('entry-click'); else setVisible(true); }}><span className="dock-activation-glow" aria-hidden="true"/></button>
    </div>
    {!(overlay && nativeMode) && activationMode === 'shortcut' && !visible && <button className="preview-shortcut" onClick={() => { clearTimeout(showTimer.current);setVisible(true); }}>快捷键唤出预览</button>}
    {present && <div className="dock-stage" onPointerEnter={() => { setPointerInside(true); clearTimeout(hideTimer.current); }} onPointerMove={event => { if (!(overlay && nativeMode) && activationMode === 'hover' && p.hoverReopensClosing && !visible && (event.movementX || event.movementY)) setVisible(true); }} onPointerLeave={() => { setPointerInside(false); schedulePreviewCollapse(); }}>
      <div ref={wrap} className={`dock-wrap ${visible ? '' : 'dock-closing'}`}>
      <nav ref={dock} data-compact-tools={layout.width < 385 || undefined} aria-label="快捷启动面板" data-native-hit className={`dock glass material-${p.material} ${editing ? 'dock-editing' : ''}`} style={{ width: layout.width, height: layout.height, borderRadius: p.radius, transformOrigin: 'center top', '--dock-icon': `${layout.icon}px`, '--dock-font': `${layout.font}px` } as CSSProperties}>
        <LauncherRail reducedMotion={p.reducedMotion}
          onDragOver={event => { if (editing && event.dataTransfer.types.includes('application/x-luma-entry')) { event.preventDefault(); event.stopPropagation(); } }}
          onDrop={event => { if (!editing || !event.dataTransfer.types.includes('application/x-luma-entry')) return; event.preventDefault(); event.stopPropagation(); try { const { projectId, itemId } = JSON.parse(event.dataTransfer.getData('application/x-luma-entry')); onMoveItem?.(projectId, itemId, (event.target as HTMLElement).closest<HTMLElement>('[data-drop-project]')?.dataset.dropProject); } catch { setMenuError('无法读取快捷引用，请重新拖入。'); } }}>
        {normal.map(renderProject)}
        {!!pinnedActions.length&&<><span role="separator" aria-label="动作分隔线" className="dock-favorite-divider"/><div className="dock-workflows" role="group" aria-label="动作区">{pinnedActions.map(action=><div className="dock-slot" key={`action-${action.id}`} style={{width:layout.cell}}><button className={`dock-project dock-workflow card-${action.color}`} aria-label={`运行动作 ${action.name}`} title={`运行动作 ${action.name}`} onClick={()=>{if(editing){onActions?.();return;}void launchRequest(async()=>onRunAction?.(action.id)).then(accepted=>{if(accepted)collapseAfterLaunch();}).catch(error=>setMenuError((error as Error).message));}}><ActionIcon action={action} state={state} size={layout.icon}/><span className="dock-label">{action.name}</span></button>{editing&&<button className="shortcut-remove" aria-label={`移除动作按钮 ${action.name}`} onClick={()=>onUnpinAction?.(action.id)}><X size={12}/></button>}</div>)}</div></>}
        {!!favorites.length && <><span role="separator" aria-label="收藏分隔线" className="dock-favorite-divider"/><div className="dock-favorites" role="group" aria-label="收藏区">{favorites.map(renderProject)}</div></>}
        {!pinned.length && !pinnedActions.length && <span className="dock-empty">拖入文件夹、软件或文件</span>}
        </LauncherRail>
        {showActionAddingZone&&<button data-action-drop-zone className="dock-action-add" aria-label="添加动作到顶部面板" title={`添加动作按钮：${draggedActionName}`} onDragOver={e=>{if(!e.dataTransfer.types.includes(ACTION_DRAG_MIME))return;e.preventDefault();e.stopPropagation();e.dataTransfer.dropEffect='copy';clearTimeout(hideTimer.current);}} onDrop={async e=>{e.preventDefault();e.stopPropagation();const id=readActionDrag(e.dataTransfer.getData(ACTION_DRAG_MIME),{actions});if(!id){setMenuError('拖放来源已失效，请从已保存动作手柄重新拖入');return;}try{await onPinAction?.(id);}catch(error){setMenuError((error as Error).message);}finally{endActionDrag();setActionDragging(false);}}}>＋<span>添加动作</span><small>{draggedActionName}</small></button>}
        <div className="dock-tools" role="group" aria-label="面板工具">
        <button className="dock-action" aria-label="常用入口" title="常用入口" aria-expanded={more} onClick={() => { close(); setMore(!more); }}><Clock3 size={18}/></button>
        <button className="dock-action" aria-label="搜索项目" onClick={onSearch}><Search size={19}/>{editing && badgeByAction.get('search') && <span className="shortcut-badge">{badgeByAction.get('search')}</span>}</button>
        <button className="dock-action" aria-label={editing ? '完成整理' : '整理图标'} aria-pressed={editing} onClick={() => { setEditing(!editing); }}>{editing ? <Check size={19}/> : <Pencil size={18}/>}{editing && badgeByAction.get('edit') && <span className="shortcut-badge">{badgeByAction.get('edit')}</span>}</button>
        <button className="dock-action" aria-label="面板设置" onClick={onSettings}><Settings2 size={19}/>{editing && badgeByAction.get('settings') && <span className="shortcut-badge">{badgeByAction.get('settings')}</span>}</button>
        <div ref={setDesktopToolbar} className="desktop-organizer-slot"/>
        </div>
      </nav>
      {editing && <div data-native-hit className="dock-edit-hint">把图标拖到另一个图标上成组 · 完成整理后恢复快捷启动</div>}
      {dragging && <div data-native-hit className="dock-drop-hint">{editing ? '松手添加快捷入口 · 拖到图标加入组' : dragFileOp ? `松手${transferLabel[dragOperation]}到文件夹` : '松手加入快捷入口 · Ctrl 复制 / Shift 移动 / Alt 快捷方式到文件夹'}</div>}
      </div>
      <div className="dock-submenu-clip" style={{ '--dock-width': `${layout.width - 16}px`, '--dock-height': `${layout.height}px` } as CSSProperties}>
      {active && <section aria-label={`${active.name} 文件夹堆叠`} data-drop-project={active.id} data-native-hit className={`stack-panel glass material-${p.material}${!visible ? ' stack-leaving' : ''}${editing ? ' panel-editing' : ''}`} style={{ maxWidth: 'calc(100vw - 32px)', '--menu-available-height': `min(max(46vh, 336px), calc(100vh - ${layout.height + 40}px))`, maxHeight: `min(max(46vh, 336px), calc(100vh - ${layout.height + 40}px))`, '--stack-out-ms': `${motionDurations.stack}ms`, '--stack-in-ms': `${motionDurations.stack}ms` } as CSSProperties}>
        <header><div className="stack-heading"><span className={`project-dot dot-${active.color}`}/><strong className="stack-project-name" title={active.name}>{active.name}</strong><span className="stack-entry-count">{active.items.length} 个入口</span><input className="stack-filter" aria-label="筛选当前菜单" placeholder="筛选当前菜单…" value={filter} onChange={event => setFilter(event.target.value)} onKeyDown={event => { if (event.key === 'Escape' && filter) { event.stopPropagation(); setFilter(''); } }}/></div><div className="stack-header-actions">{folderHeader?.back && <button className="icon-button" aria-label="返回上一层" onClick={folderHeader.back}><ArrowLeft size={16}/></button>}{folderHeader && <strong className="stack-current-name" title={folderHeader.name}>{folderHeader.name}</strong>}{folderHeader && <button className="icon-button" aria-label="刷新目录" disabled={folderHeader.loading || folderHeader.disabled} onClick={folderHeader.refresh}><RefreshCw size={15}/></button>}<button className="icon-button" aria-label="关闭堆叠" onClick={close}><X size={16}/></button></div></header>
        {menuError && <p className="folder-browser-message" role="alert">{menuError}</p>}
        <div className="stack-body-cascade">
        {(active.items.length > 1 || !browseItem || (browseItem.kind === 'app' && !canBrowse(active, browseItem))) && <GroupEntryMenu project={active} editing={editing} filter={filter} view={p.menuView ?? 'grid'} historySourceKeys={historySourceKeys} onToggleHistorySource={onToggleHistorySource} badgeForItem={itemId => badgeByItem.get(`${active.id}:${itemId}`)} onRemove={itemId => onRemove?.(active.id, itemId)} onExtract={itemId => onMoveItem?.(active.id, itemId)} onMoveItem={onMoveItem} onUngroup={() => { onUngroup?.(active.id); close(); }} highlight={highlight} onOpen={item => open(active, item)} onBrowse={item => { menuGeneration.current++; selectBrowse(item.id); }} renderAccessory={editing && onFavorite ? item => <FavoriteButton name={item.name} active={favoriteKeys.has(favoriteSignature([item]))} onToggle={() => toggle(active, [item], item.name)}/> : undefined} onPointerDown={event => begin(event, active, 'entry')} onPointerMove={move} onPointerUp={end} onPointerCancel={clearPress}/>}
        {browseItem?.kind === 'app' && capabilities.has(appCapabilityKey(active.id, browseItem.id)) && <RecentProjects onHeaderChange={setFolderHeader} filter={filter} renderAccessory={editing && onFavorite ? entry => <FavoriteButton name={entry.name} active={favoriteKeys.has(favoriteSignature([entry]))} onToggle={() => toggle(active, [entry], entry.name)}/> : undefined} leadingColumns={active.items.length > 1 ? 1 : 0} projectId={active.id} item={browseItem} limit={p.recentLimit ?? 8} onOpen={entryId => void openRecent(active.id, browseItem.id, entryId)} onPointerDown={event => begin(event, active, 'entry')} onPointerMove={move} onPointerUp={end} onPointerCancel={clearPress}/>}
        {browseItem?.kind === 'folder' && <FolderBrowser key={`${active.id}/${browseItem.id}/${browseItem.path}`} projectId={active.id} item={browseItem} color={active.color} highlight={highlight} filter={filter} editing={editing} actionBadges={badgeByAction} view={p.menuView ?? 'grid'} leadingColumns={active.items.length > 1 ? 1 : 0}
          onHeaderChange={setFolderHeader}
          initialTrail={remember(active).trails.get(browseItem.id)} onTrailChange={trail => { const saved = remember(active); saved.trails.delete(browseItem.id); saved.trails.set(browseItem.id, trail); while (saved.trails.size > 32) saved.trails.delete(saved.trails.keys().next().value!); }}
          renderEntryAccessory={editing && onFavorite ? (entry, _listing, trail) => {
            const guessed = {...entry, path: [browseItem.path.replace(/[\\/]+$/, ''), ...trail, entry.name].join('\\')};
            return <FavoriteButton name={entry.name} active={favoriteKeys.has(favoriteSignature([guessed]))} onToggle={async () => { clearPress(); try { const resolved = await request('folder.getPath', { projectId: active.id, itemId: browseItem.id, entryId: entry.id }); toggle(active, [{...entry,path:resolved.path}], entry.name); } catch (error) { setMenuError((error as Error).message); } }}/>;
          } : undefined}
          onNavigate={() => { menuGeneration.current++; setMenuError(''); }}
          onRunTest={taskId => void runProjectTest(active.id, browseItem.id, taskId)} runningTest={runningTest}
          onOpen={entryId => void openDirectory(active.id, browseItem.id, entryId)} onBackToGroup={active.items.length > 1 ? () => selectBrowse(null) : undefined}
          onPointerDown={event => begin(event, active, 'entry')} onPointerMove={move} onPointerUp={end} onPointerCancel={clearPress}/>}
        </div>
      </section>}
      {more && <section className={`more-panel glass material-${p.material}${!visible ? ' stack-leaving' : ''}`} style={{ '--stack-out-ms': `${motionDurations.stack}ms` } as CSSProperties} data-native-hit aria-label="常用快捷项">
        <FrequentEntries projects={projects} onOpen={(project, item) => void open(project, item)}/>
      </section>}
      {p.historyEnabled !== false && present && !active && !more && <EditHistoryStrip material={p.material} leaving={!visible} onToggleSource={onToggleHistorySource} sourceKeys={historySourceKeys} onOpen={async (id, target) => { const result = await launchRequest(() => request('history.open', { id, target })); if (result.accepted) collapseAfterLaunch(); return result; }}/>}
      </div>
    </div>}
    <DesktopOrganizer toolbar={desktopToolbar} expanded={visible} showSuccessNotices={p.showSuccessNotices??false} onInteraction={setDesktopInteraction} onSettings={onDesktopSettings??onSettings}/>
    {menuError && !active && <aside data-native-hit className="file-transfer-panel glass" role="status">{menuError}<button className="text-button" onClick={() => setMenuError('')}>关闭</button></aside>}
    {transfer.ui}
    {context && <ContextMenu {...context} onClose={() => setContext(null)}/>}
  </div>;
}
