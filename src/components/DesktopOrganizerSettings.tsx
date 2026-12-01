import { useEffect, useRef, useState } from 'react';
import { LayoutGrid, RotateCcw } from 'lucide-react';
import { request } from '../bridge';
import type { DesktopStatus } from '../contracts';

type Options = Pick<DesktopStatus, 'categoryCount' | 'selectionMode' | 'allowCrossScreen'>;
function optionsFrom(status: DesktopStatus): Options {
  return { categoryCount: status.categoryCount, selectionMode: status.selectionMode, allowCrossScreen: status.allowCrossScreen };
}

export function DesktopOrganizerSettings() {
  const [status, setStatus] = useState<DesktopStatus | null>(null);
  const [draft, setDraft] = useState<Options>({ categoryCount: 6, selectionMode: 'fixed', allowCrossScreen: false });
  const [busy, setBusy] = useState(true), [message, setMessage] = useState(''), [error, setError] = useState('');
  const [confirmAuto, setConfirmAuto] = useState(false), [showMoves, setShowMoves] = useState(false), [limit, setLimit] = useState(24);
  const alive = useRef(false), working = useRef(false);
  const refresh = async () => {
    const next = await request('desktop.preview', {});
    if (!alive.current) return;
    setStatus(next);
    if (next.available) setDraft(optionsFrom(next));
    else setError(next.message);
    setLimit(24);
  };
  useEffect(() => {
    alive.current = true;
    void refresh().catch(reason => { if (alive.current) setError(reason.message); })
      .finally(() => { if (alive.current) setBusy(false); });
    return () => { alive.current = false; };
  }, []);

  const changed = !!status && (draft.categoryCount !== status.categoryCount || draft.selectionMode !== status.selectionMode || draft.allowCrossScreen !== status.allowCrossScreen);
  function edit(changes: Partial<Options>) {
    setDraft(current => ({ ...current, ...changes })); setConfirmAuto(false); setMessage('');
  }
  async function run(work: () => Promise<void>) {
    if (working.current) return;
    working.current = true; setBusy(true); setMessage(''); setError('');
    try { await work(); } catch (e) { if (alive.current) setError((e as Error).message); }
    finally { working.current = false; if (alive.current) setBusy(false); }
  }
  const save = () => run(async () => {
    if (!status?.available || !changed) return;
    const next = await request('desktop.saveOptions', { expectedRevision: status.revision, ...draft });
    if (!alive.current) return;
    setStatus(next);
    if (!next.saveAccepted) { setError(next.message); return; }
    setMessage('整理设置已保存'); await refresh();
  });
  const organize = (disableAutoArrange = false) => {
    if (status?.autoArrange && !disableAutoArrange) { setConfirmAuto(true); return; }
    void run(async () => {
      setConfirmAuto(false);
      const result = await request('desktop.organize', { disableAutoArrange });
      if (!alive.current) return;
      if (result.completed) setMessage(result.message); else setError(result.message);
      await refresh();
    });
  };
  const undo = () => run(async () => {
    const result = await request('desktop.restore', {});
    if (!alive.current) return;
    if (result.completed) setMessage(result.message); else setError(result.message);
    await refresh();
  });
  const disabled = busy || !status?.available;
  return <div className="organizer-page" aria-busy={busy}>
    <section aria-label="整理设置">
      <h2>整理规则</h2>
      <p className="organizer-note">点击整理时，按已保存的规则摆放桌面图标。</p>
      <div className="preference-rows">
        <label>分类方式<select aria-label="整理分类方式" disabled={disabled} value={draft.selectionMode} onChange={e => edit({ selectionMode: e.target.value as Options['selectionMode'] })}>
          <option value="automatic">自动识别用途</option><option value="fixed">指定分类总数</option>
        </select></label>
        {draft.selectionMode === 'fixed' && <label>分类总数<select aria-label="整理分类总数" disabled={disabled} value={draft.categoryCount} onChange={e => edit({ categoryCount: Number(e.target.value) })}>
          {Array.from({ length: 12 }, (_, i) => <option key={i} value={i + 1}>{i + 1} 类</option>)}
        </select></label>}
        <label>允许跨屏整理<input type="checkbox" disabled={disabled} checked={draft.allowCrossScreen} onChange={e => edit({ allowCrossScreen: e.target.checked })}/></label>
      </div>
      {draft.selectionMode === 'automatic' && <p className="organizer-note">按图标用途分组。{status?.selectionMode === 'automatic' && `当前为 ${status.groups.length} 组。`}</p>}
      {status?.catalogVersion && <details className="organizer-note"><summary>分类库详情</summary><p>软件库 {status.catalogVersion} · {status.catalogProductCount} 个产品族 · {status.catalogBytes} 字节</p></details>}
      <div className="organizer-actions"><button className="cp-secondary" disabled={disabled || !changed} onClick={() => void save()}>保存整理设置</button></div>
    </section>
    <div className="organizer-actions">
      <button className="cp-primary" disabled={disabled || changed || !!status?.previewError} onClick={() => organize()}><LayoutGrid size={16}/>按当前规则整理</button>
      <button className="cp-secondary" disabled={disabled || changed || !status?.restoreTime} onClick={() => void undo()}><RotateCcw size={15}/>撤销上次整理</button>
    </div>
    {confirmAuto && <section className="organizer-preview" aria-label="确认关闭自动排列"><p>Windows 已启用自动排列，整理前需要关闭。</p><div className="organizer-actions">
      <button className="cp-primary" disabled={disabled} onClick={() => organize(true)}>关闭自动排列并整理</button>
      <button className="cp-secondary" onClick={() => setConfirmAuto(false)}>取消</button>
    </div></section>}
    <section><h2>布局预览</h2>
      {busy && !status && <p role="status">正在读取桌面布局…</p>}
      {changed && <p className="organizer-note">保存修改后即可预览新规则。</p>}
      {!changed && status?.previewError && <p role="status">{status.previewError}</p>}
      {!changed && status?.plannedMoves && <div className="organizer-preview">
        {status.plannedMoves.length ? <>
          <button className="text-button" aria-expanded={showMoves} onClick={() => setShowMoves(!showMoves)}>预计移动 {status.plannedMoves.length} 个图标 · {showMoves ? '收起' : '查看'}</button>
          {showMoves && <><ul>{status.plannedMoves.slice(0, limit).map((name, index) => <li key={index}>{name}</li>)}</ul>
            {limit < status.plannedMoves.length && <button className="text-button" onClick={() => setLimit(limit + 24)}>显示更多</button>}</>}
        </> : '当前图标已按规则排列。'}
      </div>}
    </section>
    {message && <p role="status">{message}</p>}
    {error && <p className="organizer-error" role="alert">{error}</p>}
    {!busy && (!status?.available || status.previewError) && <button className="cp-secondary" onClick={() => void run(refresh)}>重新读取桌面布局</button>}
  </div>;
}
