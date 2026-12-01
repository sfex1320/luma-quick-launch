import { useEffect, useRef, useState } from 'react';
import { Keyboard, Plus, Trash2 } from 'lucide-react';
import { ShortcutListSchema, type ActionDefinition, type Preferences, type Project, type ShortcutBinding, type Methods } from '../contracts';
import { nativeMode, request, subscribeCommittedState } from '../bridge';
import { bindingFromKey, contextActions, formatHotkey, hotkeyActions, shortcutTargetLabel } from '../core/hotkeys';
import './shortcut-settings.css';
import { actionErrors } from '../core/actions';

export function ShortcutSettings({ preferences, projects, actions = [], onCommit }: { actions?:ActionDefinition[]; preferences: Preferences; projects: Project[]; onCommit: (change: (value: Preferences) => Preferences) => Promise<Preferences> }) {
  const bindings = preferences.shortcuts ?? [];
  const [action, setAction] = useState<ShortcutBinding['action']>('dock');
  const [workflowId,setWorkflowId]=useState('');
  const [projectId, setProjectId] = useState(''), [itemId, setItemId] = useState('');
  const [scope, setScope] = useState<ShortcutBinding['scope']>('panel');
  const [chord, setChord] = useState<ReturnType<typeof bindingFromKey>>(null);
  const [recording, setRecording] = useState(false), [recordingReady, setRecordingReady] = useState(false);
  const [editingId, setEditingId] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const pending = useRef(false);
  const [commitFailed, setCommitFailed] = useState(false);
  const [message, setMessage] = useState('');
  const [statuses, setStatuses] = useState<Methods['shortcut.getStatus']['result']['bindings']>([]);
  const refreshStatus = useRef<() => void>(() => {});
  const contextOnly = (contextActions as readonly string[]).includes(action);
  const modifier = chord && (chord.ctrl || chord.alt || chord.shift);
  useEffect(() => {
    let alive = true, sequence = 0;
    const refresh = () => { const ticket = ++sequence; if (nativeMode) void request('shortcut.getStatus', {}).then(result => { if (alive && ticket === sequence) setStatuses(result.bindings); }).catch(error => { if (alive && ticket === sequence) setMessage(error.message); }); };
    refreshStatus.current = refresh;
    refresh(); const unsubscribe = subscribeCommittedState(refresh);
    window.addEventListener('focus', refresh);
    return () => { alive = false; unsubscribe(); refreshStatus.current = () => {}; window.removeEventListener('focus', refresh); };
  }, []);
  useEffect(() => {
    if (!recording) return;
    let alive = true;
    const acquire = () => {
      if (!nativeMode) { setRecordingReady(true); return; }
      void request('shortcut.setRecording', { active: true }).then(result => { if (alive) { setRecordingReady(result.accepted); refreshStatus.current(); } }).catch(error => { if (alive) { setRecordingReady(false); setMessage(error.message); } });
    };
    acquire();
    const timer = nativeMode ? setInterval(acquire, 15000) : undefined;
    const blur = () => setRecording(false);
    window.addEventListener('blur', blur);
    return () => { alive = false; clearInterval(timer); setRecordingReady(false); window.removeEventListener('blur', blur); if (nativeMode) void request('shortcut.setRecording', { active: false }).then(() => refreshStatus.current()).catch(() => {}); };
  }, [recording]);
  const commit = async (change: (value: Preferences) => Preferences, success: string, clearDraft = false) => {
    if (pending.current) return;
    pending.current = true; setBusy(true); setCommitFailed(false); setMessage('正在保存快捷键…');
    try {
      await onCommit(change);
      if (clearDraft) { setChord(null); setEditingId(null); }
      setMessage(success); refreshStatus.current();
    } catch (error) { setCommitFailed(true); setMessage(`保存失败：${(error as Error).message}`); }
    finally { pending.current = false; setBusy(false); }
  };
  const save = () => {
    if (!chord) { setMessage('请先录制快捷键'); return; }
    const binding: ShortcutBinding = { id: editingId ?? crypto.randomUUID(), ...chord, action, ...(action==='workflow'?{workflowId}:{}), scope: !modifier || contextOnly ? 'panel' : scope, ...(action === 'item' || action === 'project' ? { projectId } : {}), ...(action === 'item' ? { itemId } : {}) };
    void commit(latest => {
      const current = latest.shortcuts ?? [];
      if (editingId && !current.some(item => item.id === editingId)) throw new Error('原快捷键已删除，请取消编辑后重新添加');
      const candidate = editingId ? current.map(item => item.id === editingId ? binding : item) : [...current, binding];
      const parsed = ShortcutListSchema.safeParse(candidate);
      if (!parsed.success) throw new Error(parsed.error.issues[0].message);
      return { ...latest, shortcuts: parsed.data };
    }, '快捷键已保存；请查看下方生效状态', true);
  };
  const edit = (binding: ShortcutBinding) => {
    setRecording(false); setEditingId(binding.id); setChord({ code: binding.code, ctrl: binding.ctrl, shift: binding.shift, alt: binding.alt }); setAction(binding.action);
    setScope(binding.scope); setProjectId(binding.projectId ?? ''); setItemId(binding.itemId ?? '');
    setWorkflowId(binding.workflowId ?? ''); setMessage('正在编辑快捷键，完成设置后提交');
  };
  return <section className="cp-card shortcut-settings" aria-label="快捷键设置">
    <header className="cp-card-head"><strong><Keyboard size={18}/>快捷键</strong></header>
    <div className="shortcut-settings-body">
      <p className="shortcut-hint">单键在面板有焦点时生效；组合键可全局使用。输入文字、命名或录制按键时，面板快捷键暂停。内置 Ctrl + Alt + 空格随时唤出搜索窗；把「搜索」或「浮岛」功能绑定为全局组合键，即可自定义唤出弹窗的方式。</p>
      <fieldset className="shortcut-config-grid" disabled={busy}>
        <label>功能<select aria-label="快捷键功能" value={action} onChange={event => { setAction(event.target.value as ShortcutBinding['action']); setMessage(''); }}>{Object.entries(hotkeyActions).map(([value, label]) => <option value={value} key={value}>{label}</option>)}</select></label>
        {action==='workflow'&&<label>动作<select aria-label="快捷键动作" value={workflowId} onChange={e=>setWorkflowId(e.target.value)}><option value="">选择已保存动作</option>{actions.map(a=><option key={a.id} value={a.id}>{a.name}</option>)}</select></label>}
        {(action === 'project' || action === 'item') && <label>项目<select aria-label="快捷键项目" value={projectId} onChange={event => { setProjectId(event.target.value); setItemId(''); }}><option value="">选择项目或集合</option>{projects.map(project => <option key={project.id} value={project.id}>{project.name}</option>)}</select></label>}
        {action === 'item' && <label>入口<select aria-label="快捷键入口" value={itemId} onChange={event => setItemId(event.target.value)}><option value="">选择软件、文件夹或文件</option>{projects.find(project => project.id === projectId)?.items.map(item => <option key={item.id} value={item.id}>{item.name}</option>)}</select></label>}
        <label>按键<input aria-label="录制快捷键" readOnly value={recording ? recordingReady ? '请按下快捷键…' : '正在准备录制…' : chord ? formatHotkey(chord) : ''} placeholder="点击后按下快捷键" onFocus={() => { setMessage(''); setRecording(true); }} onBlur={() => setRecording(false)} onKeyDown={event => {
          event.preventDefault(); event.stopPropagation();
          if (!recordingReady) return;
          const key = bindingFromKey(event.nativeEvent);
          if (key) { setChord(key); setScope(key.ctrl || key.shift || key.alt ? 'global' : 'panel'); event.currentTarget.blur(); }
        }}/></label>
        <label>生效范围<select aria-label="快捷键生效范围" value={!modifier || contextOnly ? 'panel' : scope} disabled={!modifier || contextOnly} onChange={event => setScope(event.target.value as ShortcutBinding['scope'])}><option value="panel">面板有焦点时</option><option value="global">全局</option></select></label>
      </fieldset>
      <div className="shortcut-controls">
        <button className="cp-secondary" disabled={busy} onClick={save} aria-label={editingId ? '完成快捷键修改' : '添加快捷键'}><Plus size={15}/>{editingId ? '完成修改' : '完成设置 · 添加快捷键'}</button>
        <button className="cp-secondary" disabled={busy || !chord} onClick={() => { setRecording(false); setChord(null); setMessage('已清除录制按键，尚未更改已保存快捷键'); }}>清除录制</button>
        {editingId && <button className="cp-secondary" disabled={busy} onClick={() => { setRecording(false); setEditingId(null); setChord(null); setMessage('已取消编辑'); }}>取消编辑</button>}
        {nativeMode && <button className="cp-secondary" onClick={() => refreshStatus.current()}>刷新注册状态</button>}
      </div>
      {message && <p className="shortcut-message" role="status">{message}</p>}
      <div className="shortcut-bindings">{bindings.map(binding => {
        const status = statuses.find(status => status.id === binding.id);
        const target = shortcutTargetLabel(binding, projects, actions), workflow=actions.find(a=>a.id===binding.workflowId), unavailable = target === '目标已失效'||!!workflow&&actionErrors(workflow,{projects}).length>0;
        return <div className="shortcut-binding" key={binding.id}>
          <div><strong>{target}</strong><small className={unavailable || status && !status.registered ? 'shortcut-unavailable' : ''}>{busy ? '正在保存，尚未确认生效' : commitFailed ? '保存失败，当前修改尚未确认生效' : unavailable ? binding.action==='workflow'?'动作目标不可用，请到动作页修复':'目标已失效，请移除后重新绑定' : status?.message || (nativeMode ? '正在检查注册状态…' : binding.scope === 'global' ? '全局快捷键需在桌面版生效' : '面板有焦点时生效')}</small></div>
          <kbd>{formatHotkey(binding)}</kbd><span className="shortcut-scope">{binding.scope === 'global' ? '全局' : '面板'}</span><button className="cp-secondary" disabled={busy} aria-label={`编辑快捷键 ${formatHotkey(binding)}`} onClick={() => edit(binding)}>修改</button><button className="cp-secondary" disabled={busy} aria-label={`移除快捷键 ${formatHotkey(binding)}`} onClick={() => { void commit(latest => ({ ...latest, shortcuts: (latest.shortcuts ?? []).filter(item => item.id !== binding.id) }), '快捷键已删除', editingId === binding.id); }}><Trash2 size={15}/>删除</button>
        </div>;
      })}</div>
      {!bindings.length && <p className="shortcut-hint">尚未添加自定义快捷键。Ctrl + Alt + 空格和 Ctrl + K 保留用于搜索。</p>}
    </div>
  </section>;
}
