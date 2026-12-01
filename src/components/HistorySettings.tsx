import { useState } from 'react';
import { request } from '../bridge';
import type { AppState } from '../contracts';

export function HistorySettings({ state, onToggle, onAdd, onEnabled }: { state: AppState; onEnabled:(enabled:boolean)=>void; onToggle: (projectId: string, itemId: string) => void; onAdd: () => void }) {
  const [message,setMessage]=useState('');
  const sources = state.preferences.historySources ?? [];
  const folders = state.projects.flatMap(project => project.items.filter(item => item.kind === 'folder').map(item => ({ project, item })));
  return <section className="cp-card history-settings">
    <label style={{display:"flex",gap:10,padding:16}}><input type="checkbox" checked={state.preferences.historyEnabled!==false} onChange={e=>onEnabled(e.target.checked)}/>启用最近项目</label>
    {state.preferences.historyEnabled===false&&<p>已暂停记录并隐藏列表；已选文件夹与已有记录保留，重新开启不会补录。</p>}
    <header className="cp-card-head"><strong>记录哪些文件夹</strong><span>{sources.length} / 8</span></header>
    <p>最多选择 8 个文件夹，保留最近 10 条编辑记录。</p>
    <p>在 Luma 打开的文件和文件夹自动记录，并显示上次打开时间。所选文件夹从启用后记录新增、保存、更改、移动、重命名和删除，包含子文件夹。展开其他二级菜单时，最近项目会收起。</p>
    <div className="history-source-list">{folders.map(({ project, item }) => {
      const checked = sources.some(source => source.projectId === project.id && source.itemId === item.id);
      return <label key={`${project.id}/${item.id}`}><input type="checkbox" checked={checked} disabled={!checked && sources.length >= 8} onChange={() => onToggle(project.id, item.id)}/><span><strong>{project.name} · {item.name}</strong><small>{item.path}</small></span></label>;
    })}</div>
    {!folders.length && <p>还没有文件夹入口，先添加一个文件夹。</p>}
    <button className="cp-secondary" onClick={()=>{if(confirm("清空最近历史记录？已选文件夹会保留。"))void request("history.clear",{}).then(()=>setMessage("最近历史已清空")).catch(e=>setMessage(e.message));}}>清空最近历史</button>{message&&<p role="status">{message}</p>}
    <button className="cp-secondary" onClick={onAdd}>添加文件夹入口</button>
  </section>;
}
