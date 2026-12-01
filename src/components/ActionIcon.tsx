import { AppWindow, CheckCircle2, Clock3, FileInput, FileText, Flag, FolderOpen, PanelsTopLeft, Timer, Workflow } from 'lucide-react';
import type { ActionDefinition, ActionNode, AppState, SavedTarget } from '../contracts';
import { sequenceSteps } from '../core/actionSequence';
import { targetItem } from '../core/actions';
import { ItemIcon } from './ItemIcon';
import './ActionIcon.css';

type Props = { action: ActionDefinition; state: AppState; size?: number };

const kindIcons = {
  start: Flag, openApp: AppWindow, openFolder: FolderOpen, openFile: FileText,
  openWith: PanelsTopLeft, import: FileInput, delay: Timer, waitReady: Clock3, end: CheckCircle2,
};

export function ActionKindIcon({ kind, size = 15 }: { kind: ActionNode['kind']; size?: number }) {
  const Icon = kindIcons[kind];
  return <Icon size={size} aria-hidden="true"/>;
}

export function ActionStepIcon({ action, state, size = 36, node }: Props & { node: ActionNode }) {
  const ref = node.target ?? node.app;
  const saved = targetItem(state, ref);
  const draft = ref?.actionId === action.id ? action.customTargets?.find(target => target.id === ref.targetId) : undefined;
  const item = draft ?? saved;
  if (!item) {
    return <span className="action-symbol-fallback" style={{ width: size, height: size }} aria-hidden="true"><ActionKindIcon kind={node.kind} size={size * 0.56}/></span>;
  }
  // An edited or newly picked path stays a type icon until its exact target is committed.
  const source: SavedTarget | undefined = saved?.path === item.path && saved.kind === item.kind ? ref : undefined;
  return <ItemIcon kind={item.kind} color={action.color} size={size}
    projectId={source?.projectId} itemId={source?.itemId} actionId={source?.actionId} targetId={source?.targetId} pathKey={item.path}/>;
}

export function ActionIcon({ action, state, size = 36 }: Props) {
  const steps = sequenceSteps(action) ?? action.nodes;
  const first = steps.find(node => node.target || node.app);
  return <span className="action-symbol" style={{ width: size, height: size }} aria-hidden="true">
    {first ? <><ActionStepIcon action={action} state={state} node={first} size={size}/>
      <span className="action-symbol-badge" style={{ width: Math.max(12, size * 0.39), height: Math.max(12, size * 0.39) }}><Workflow size="72%"/></span></>
    : <span className="action-symbol-fallback" style={{ width: size, height: size }}><Workflow size={size * 0.56}/></span>}
  </span>;
}
