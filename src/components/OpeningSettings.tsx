import { useEffect, useState } from 'react';
import { CollapseSettings } from './CollapseSettings';
import { request } from '../bridge';
import type { Preferences } from '../contracts';

export function OpeningSettings({ value, onChange }: { value: Preferences; onChange: (p: Preferences) => void }) {
  const [advanced, setAdvanced] = useState(false);
  const [note, setNote] = useState('');
  const activation = value.edgeActivationMode ?? 'hover';
  useEffect(() => {
    if (!advanced) return;
    let current = true;
    void request('action.getCapabilities', {}).then(result => { if (current) setNote(result.note); })
      .catch(reason => { if (current) setNote(reason.message); });
    return () => { current = false; };
  }, [advanced]);

  return <section className="opening-settings" aria-label="打开与唤出">
    <section className="preference-section">
      <h2>怎样唤出浮岛</h2>
      <div className="preference-rows">
        <label>入口唤出方式<select value={activation} onChange={e => onChange({ ...value, edgeActivationMode: e.target.value as Preferences['edgeActivationMode'] })}>
          <option value="hover">悬停顶边</option><option value="click">点击顶边</option><option value="shortcut">仅快捷键</option>
        </select></label>
        {activation === 'hover' && <label>悬停停稳时间<select value={value.hoverDelayMs ?? 350} onChange={e => onChange({ ...value, hoverDelayMs: Number(e.target.value) as 180 | 350 | 500 })}>
          <option value={180}>灵敏 · 180 毫秒</option><option value={350}>均衡 · 350 毫秒</option><option value={500}>稳妥 · 500 毫秒</option>
        </select></label>}
      </div>
    </section>
    <section className="preference-section">
      <h2>文件夹和软件怎么打开</h2>
      <div className="preference-rows">
        <label>文件夹打开容器<select value={value.folderOpenContainer ?? 'tab'} onChange={e => onChange({ ...value, folderOpenContainer: e.target.value as 'window' | 'tab' })}>
          <option value="tab">标签页</option><option value="window">独立窗口</option>
        </select></label>
        <label>同一文件夹再次打开<select value={value.folderRepeat ?? 'reuse'} onChange={e => onChange({ ...value, folderRepeat: e.target.value as 'reuse' | 'new' })}>
          <option value="reuse">切换到已打开的目录</option><option value="new">每次新开</option>
        </select></label>
        <label>软件再次打开<select value={value.appRepeat ?? 'reuse'} onChange={e => onChange({ ...value, appRepeat: e.target.value as 'reuse' | 'new' })}>
          <option value="reuse">切换到已有窗口</option><option value="new">再次请求打开</option>
        </select></label>
      </div>
    </section>
    <section className="preference-section">
      <h2>打开后何时收起</h2>
      <div className="preference-rows">
        <label>收起方式<select aria-label="收起方式" value={!value.autoHide && (value.edgeCollapseMode ?? 'leave') === 'leave' ? 'manual' : value.edgeCollapseMode ?? 'leave'}
          onChange={e => {
            const mode = e.target.value;
            onChange({ ...value, edgeCollapseMode: mode === 'click' ? 'click' : 'leave', autoHide: mode !== 'manual' });
          }}>
          <option value="leave">移开鼠标后自动收起</option><option value="click">点击入口收起</option><option value="manual">手动收起</option>
        </select></label>
        <label>打开后保持工具栏展开<input type="checkbox" checked={value.keepOpenAfterLaunch ?? false} onChange={e => onChange({ ...value, keepOpenAfterLaunch: e.target.checked })}/></label>
      </div>
    </section>
    <details className="advanced-options" open={advanced} onToggle={e => setAdvanced(e.currentTarget.open)}>
      <summary>更多唤出和收起选项</summary>
      {advanced && <>
        <CollapseSettings value={value} onChange={onChange}/>
        <div className="preference-rows">
          <label>标签失败时<select value={value.tabFallback ?? 'error'} onChange={e => onChange({ ...value, tabFallback: e.target.value as 'window' | 'error' })}>
            <option value="error">提示我选择</option><option value="window">改用新窗口</option>
          </select></label>
          <label>收回期间允许悬停重新展开<input type="checkbox" checked={value.hoverReopensClosing ?? false} onChange={e => onChange({ ...value, hoverReopensClosing: e.target.checked })}/></label>
          <label>鼠标未悬停时隐藏激活线<input type="checkbox" checked={value.hideActivationLineWhenIdle ?? false} onChange={e => onChange({ ...value, hideActivationLineWhenIdle: e.target.checked })}/></label>
          <label>显示成功与已请求提示<input type="checkbox" checked={value.showSuccessNotices ?? false} onChange={e => onChange({ ...value, showSuccessNotices: e.target.checked })}/></label>
        </div>
        {note && <p className="shortcut-hint">{note}</p>}
      </>}
    </details>
  </section>;
}
