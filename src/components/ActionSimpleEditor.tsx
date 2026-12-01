import { ArrowDown, ArrowUp, FilePlus2, FolderPlus, GripVertical, Play, Plus, Trash2 } from 'lucide-react';
import type { DragEvent } from 'react';
import type { ActionDefinition, ActionNode, AppState, ImportedShortcut } from '../contracts';
import { request } from '../bridge';
import { appendSavedStep, moveSequenceStep, removeSequenceStep } from '../core/actionSequence';
import { nodeNames, refKey, targetItem } from '../core/actions';
import { ActionStepIcon } from './ActionIcon';

type Props = {
  action: ActionDefinition;
  steps: ActionNode[];
  state: AppState;
  busy: boolean;
  dirty: boolean;
  saved: boolean;
  canUndo: boolean;
  canRedo: boolean;
  onEdit: (action: ActionDefinition) => void;
  onImport: (pick: () => Promise<ImportedShortcut[]>) => void;
  onSave: () => void;
  onRun: () => void;
  onUndo: () => void;
  onRedo: () => void;
  onExport: () => void;
  onReload: () => void;
  onDelete: () => void;
  onError: (message: string) => void;
};

export function ActionSimpleEditor({ action, steps, state, busy, dirty, saved, canUndo, canRedo, onEdit, onImport, onSave, onRun, onUndo, onRedo, onExport, onReload, onDelete, onError }: Props) {
  const entries = state.projects.flatMap(project => project.items.filter(item => item.kind !== 'url').map(item => ({
    project, item, ref: { projectId: project.id, itemId: item.id },
  })));
  const edit = (change: () => ActionDefinition) => {
    try { onEdit(change()); } catch (error) { onError((error as Error).message); }
  };
  const drop = (event: DragEvent) => {
    if (!Array.from(event.dataTransfer.types).includes('Files')) return;
    event.preventDefault(); event.stopPropagation();
    if (busy) return;
    const files = Array.from(event.dataTransfer.files);
    if (!files.length) { onError('请从资源管理器拖入实际的软件、文件或文件夹。'); return; }
    onImport(() => request('action.resolveDrop', { mode: 'mixed' }, files));
  };
  return <fieldset className="action-simple-editor" disabled={busy} aria-label="简单动作设置">
    <div className="action-simple-meta">
      <label>动作名称<input value={action.name} maxLength={60} onChange={event => onEdit({ ...action, name: event.target.value })}/></label>
      <label className="action-simple-pin"><input type="checkbox" checked={action.pinned} onChange={event => onEdit({ ...action, pinned: event.target.checked })}/>固定到浮岛</label>
    </div>
    <section className="action-sequence-box" aria-label="执行顺序" onDrop={drop} onDragOver={event => {
      if (Array.from(event.dataTransfer.types).includes('Files')) { event.preventDefault(); event.stopPropagation(); event.dataTransfer.dropEffect = busy ? 'none' : 'copy'; }
    }}>
      <header><h3>执行顺序</h3><span>{steps.length} 个步骤</span></header>
      {steps.length > 0 && <ol className="action-sequence-list">
        {steps.map((node, index) => {
          const item = node.target?.actionId === action.id ? action.customTargets?.find(t => t.id === node.target!.targetId) : targetItem(state, node.target);
          const name = node.label || item?.name || (node.kind === 'delay' ? `等待 ${(node.delayMs ?? 0) / 1000} 秒` : '目标已失效');
          const hint = node.kind === 'delay' ? `${(node.delayMs ?? 0) / 1000} 秒` : item?.path || '目标已失效，可移除后重新添加';
          return <li key={node.id}>
            <ActionStepIcon action={action} state={state} node={node} size={32}/>
            <div className="action-step-label"><strong>{name}</strong><small title={hint}>{node.beforeDelayMs ? `等待 ${node.beforeDelayMs / 1000} 秒 · ` : ''}{hint}</small></div>
            <span className="action-step-kind">{nodeNames[node.kind]}</span>
            <div className="action-step-buttons">
              <button type="button" disabled={index === 0} aria-label={`上移第 ${index + 1} 步`} title="上移" onClick={() => edit(() => moveSequenceStep(action, node.id, -1))}><ArrowUp size={15}/></button>
              <button type="button" disabled={index + 1 === steps.length} aria-label={`下移第 ${index + 1} 步`} title="下移" onClick={() => edit(() => moveSequenceStep(action, node.id, 1))}><ArrowDown size={15}/></button>
              <button type="button" aria-label={`移除第 ${index + 1} 步`} title="移除步骤" onClick={() => edit(() => removeSequenceStep(action, node.id))}><Trash2 size={15}/></button>
            </div>
          </li>;
        })}
      </ol>}
      <div className="action-sequence-add">
        <p><GripVertical size={16} aria-hidden="true"/>拖入软件、文件或文件夹，按列表顺序打开。</p>
        <div className="action-simple-pickers">
          <button type="button" onClick={() => onImport(() => request('action.pickFiles', { mode: 'mixed' }))}><FilePlus2 size={15}/>添加软件或文件</button>
          <button type="button" title="可一次选择多个文件夹" onClick={() => onImport(() => request('action.pickFiles', { mode: 'folders' }))}><FolderPlus size={15}/>添加文件夹</button>
          {entries.length > 0 && <label className="action-entry-picker"><Plus size={15}/><select aria-label="从快捷项添加" value="" onChange={event => {
            const entry = entries.find(option => refKey(option.ref) === event.target.value);
            if (entry && entry.item.kind !== 'url') {
              const { kind, name } = entry.item;
              edit(() => appendSavedStep(action, entry.ref, kind, name));
            }
          }}><option value="" disabled>从快捷项添加</option>{entries.map(entry =>
            <option key={refKey(entry.ref)} value={refKey(entry.ref)}>{entry.project.name} / {entry.item.name}</option>)}</select></label>}
        </div>
      </div>
    </section>
    <div className="action-simple-footer">
      <details><summary>更多操作</summary><div>
        <button type="button" disabled={!canUndo} onClick={onUndo}>撤销</button><button type="button" disabled={!canRedo} onClick={onRedo}>重做</button>
        <button type="button" onClick={onExport}>导出此动作</button><button type="button" disabled={!saved} onClick={onReload}>重新载入已保存动作</button>
        <button type="button" onClick={onDelete}>删除动作…</button>
      </div></details>
      <span className="action-save-state">{dirty ? '有未保存变更' : '已保存'}</span>
      <button type="button" disabled={!saved || dirty || !steps.length} title={dirty || !saved ? '先保存动作，再试运行' : '运行已保存的动作'} onClick={onRun}><Play size={14}/>试运行</button>
      <button type="button" className="cp-primary" onClick={onSave} disabled={!dirty}>{busy ? '请稍候…' : '保存动作'}</button>
    </div>
  </fieldset>;
}
