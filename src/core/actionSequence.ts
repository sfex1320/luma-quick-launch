import type { ActionDefinition, ActionNode, ImportedShortcut, SavedTarget } from '../contracts';
import { ActionTargetSchema } from './actionSchema';
import { referenceKey } from './urls';

type EntryKind = 'app' | 'file' | 'folder';
const openKind = { app: 'openApp', file: 'openFile', folder: 'openFolder' } as const;

/** Follow saved edges, including graphs whose node array is in a different order. */
export function sequenceSteps(graph: ActionDefinition): ActionNode[] | null {
  const start = graph.nodes.find(node => node.kind === 'start');
  if (!start || graph.edges.length !== graph.nodes.length - 1) return null;
  const nodes = new Map(graph.nodes.map(node => [node.id, node]));
  const next = new Map(graph.edges.map(edge => [edge.source, edge.target]));
  const edgeIds = new Set(graph.edges.map(edge => edge.id));
  if (nodes.size !== graph.nodes.length || next.size !== graph.edges.length || edgeIds.size !== graph.edges.length) return null;

  const steps: ActionNode[] = [];
  const visited = new Set([start.id]);
  let current = start;
  while (current.kind !== 'end') {
    const target = nodes.get(next.get(current.id) ?? '');
    if (!target || visited.has(target.id) || target.kind === 'start') return null;
    visited.add(target.id);
    if (target.kind !== 'end') {
      if (target.kind !== 'delay' && !(['openApp', 'openFile', 'openFolder'].includes(target.kind) && target.target)) return null;
      steps.push(target);
    }
    current = target;
  }
  return visited.size === nodes.size ? steps : null;
}

function requireSequence(graph: ActionDefinition) {
  const steps = sequenceSteps(graph);
  if (!steps) throw new Error('这个动作包含分支或进阶步骤，请在进阶画布中编辑。');
  return steps;
}

function reconnect(graph: ActionDefinition, previous: ActionNode[], steps: ActionNode[]): ActionDefinition {
  if (steps.length + 2 > 64) throw new Error('每条动作最多包含 62 个中间步骤。');
  const start = graph.nodes.find(node => node.kind === 'start')!;
  const end = graph.nodes.find(node => node.kind === 'end')!;
  const positions = [start, ...previous, end];
  const nodes = [start, ...steps, end].map((node, index) => {
    const slot = positions[index];
    const x = slot?.x ?? end.x + (index - positions.length + 1) * 220;
    const y = slot?.y ?? end.y;
    return node.x === x && node.y === y ? node : { ...node, x, y };
  });
  const outgoing = new Map(graph.edges.map(edge => [edge.source, edge]));
  const edges = nodes.slice(1).map((node, index) => {
    const source = nodes[index].id;
    const old = outgoing.get(source);
    return old?.target === node.id ? old : { id: old?.id ?? crypto.randomUUID(), source, target: node.id };
  });
  return { ...graph, nodes, edges };
}

function openStep(target: SavedTarget, kind: EntryKind, name: string): ActionNode {
  return { id: crypto.randomUUID(), kind: openKind[kind], target, label: name, x: 0, y: 0 };
}

export function appendSavedStep(graph: ActionDefinition, target: SavedTarget, kind: EntryKind, name: string) {
  const steps = requireSequence(graph);
  return reconnect(graph, steps, [...steps, openStep(target, kind, name)]);
}

export function appendSequenceImports(graph: ActionDefinition, files: ImportedShortcut[]): ActionDefinition {
  const steps = requireSequence(graph);
  if (!files.length) return graph;
  const targets = [...graph.customTargets ?? []];
  const added = files.map(file => {
    if (file.kind !== 'app' && file.kind !== 'file' && file.kind !== 'folder') throw new Error('请选择软件、文件或文件夹。');
    const key = referenceKey(file.path);
    let target = targets.find(item => item.kind === file.kind && referenceKey(item.path) === key);
    if (!target) {
      target = ActionTargetSchema.parse({ id: crypto.randomUUID(), name: file.name, path: file.path, kind: file.kind });
      targets.push(target);
    }
    return openStep({ actionId: graph.id, targetId: target.id }, file.kind, target.name);
  });
  if (targets.length > 200) throw new Error('每条动作最多保存 200 个自定义目标。');
  return { ...reconnect(graph, steps, [...steps, ...added]), customTargets: targets };
}

export function moveSequenceStep(graph: ActionDefinition, id: string, offset: -1 | 1): ActionDefinition {
  const steps = requireSequence(graph);
  const from = steps.findIndex(node => node.id === id);
  const to = from + offset;
  if (from < 0 || to < 0 || to >= steps.length) return graph;
  const ordered = [...steps];
  [ordered[from], ordered[to]] = [ordered[to], ordered[from]];
  return reconnect(graph, steps, ordered);
}

export function removeSequenceStep(graph: ActionDefinition, id: string): ActionDefinition {
  const steps = requireSequence(graph);
  const removed = steps.find(node => node.id === id);
  if (!removed) return graph;
  const remaining = steps.filter(node => node.id !== id);
  const next = reconnect(graph, steps, remaining);
  const target = removed.target;
  if (target?.actionId !== graph.id || remaining.some(node => node.target?.targetId === target.targetId)) return next;
  return { ...next, customTargets: next.customTargets?.filter(item => item.id !== target.targetId) };
}
