import { describe, expect, it } from 'vitest';
import { ActionDefinitionSchema, type ImportedShortcut } from '../contracts';
import { makeAction } from './actions';
import { appendSavedStep, appendSequenceImports, moveSequenceStep, removeSequenceStep, sequenceSteps } from './actionSequence';

const targets: ImportedShortcut[] = [
  { name: '编辑器', kind: 'app', path: 'G:\\Apps\\Editor.exe' },
  { name: '素材', kind: 'folder', path: 'G:\\Demo' },
  { name: '项目文档', kind: 'file', path: 'G:\\Demo\\record.txt' },
];

describe('simple action sequence', () => {
  it('appends a mixed batch in drop order, reuses targets and opens a saved reference', () => {
    const empty = makeAction();
    let graph = appendSequenceImports(empty, targets);
    const first = sequenceSteps(graph)![0];
    graph = appendSequenceImports(graph, [targets[0]]);
    graph = appendSavedStep(graph, { projectId: 'p', itemId: 'f' }, 'file', '记录');
    expect(graph.customTargets).toHaveLength(3);
    expect(sequenceSteps(graph)!.map(node => node.kind)).toEqual(['openApp', 'openFolder', 'openFile', 'openApp', 'openFile']);
    expect(sequenceSteps(graph)![3].target).toEqual(first.target);
    expect(ActionDefinitionSchema.safeParse(graph).success).toBe(true);
    expect(empty.customTargets).toBeUndefined();
  });

  it('follows edges in old actions, keeping delays, parameters, references and surviving edge IDs', () => {
    const graph = appendSequenceImports(makeAction(), targets);
    const [app, folder, file] = sequenceSteps(graph)!;
    Object.assign(folder, { beforeDelayMs: 1500, repeat: 'new', container: 'window', failurePolicy: 'continue' });
    graph.nodes.reverse();
    const delayEdge = graph.edges.find(edge => edge.source === app.id)!;
    const trailing = graph.edges.find(edge => edge.source === file.id)!;
    graph.viewport = { x: 12, y: 40, zoom: 1.3 };
    expect(sequenceSteps(graph)!.map(node => node.id)).toEqual([app.id, folder.id, file.id]);
    const moved = moveSequenceStep(graph, folder.id, -1);
    expect(sequenceSteps(moved)!.map(node => node.id)).toEqual([folder.id, app.id, file.id]);
    expect(sequenceSteps(moved)![0]).toMatchObject({ target: folder.target, beforeDelayMs: 1500, repeat: 'new', container: 'window', failurePolicy: 'continue' });
    expect(moved.edges).toContainEqual(trailing);
    expect(moved.edges.find(edge => edge.source === app.id)?.id).toBe(delayEdge.id);
    expect(moved.viewport).toEqual(graph.viewport);
    expect(ActionDefinitionSchema.safeParse(moved).success).toBe(true);
  });

  it('retains explicit wait steps and releases only the last reference to a removed custom target', () => {
    let graph = appendSequenceImports(makeAction(), [targets[0], targets[0]]);
    const [a, b] = sequenceSteps(graph)!;
    graph.nodes.push({ id: 'pause', kind: 'delay', delayMs: 500, x: 500, y: 0 });
    const edge = graph.edges.find(edge => edge.source === a.id)!;
    edge.target = 'pause';
    graph.edges.push({ id: 'resume', source: 'pause', target: b.id });
    expect(sequenceSteps(graph)![1].delayMs).toBe(500);
    graph = removeSequenceStep(graph, a.id);
    expect(graph.customTargets).toHaveLength(1);
    graph = removeSequenceStep(graph, b.id);
    expect(graph.customTargets).toHaveLength(0);
    expect(sequenceSteps(graph)!.map(node => node.id)).toEqual(['pause']);
    expect(ActionDefinitionSchema.safeParse(graph).success).toBe(true);
  });

  it('never converts a branch, disconnected chain, or graph with document dependencies', () => {
    const branched = makeAction('design');
    expect(sequenceSteps(branched)).toBeNull();
    expect(() => appendSequenceImports(branched, targets)).toThrow('进阶');
    const disconnected = appendSequenceImports(makeAction(), targets);
    disconnected.edges.pop();
    expect(sequenceSteps(disconnected)).toBeNull();
    const advanced = appendSequenceImports(makeAction(), [targets[0]]);
    const node = advanced.nodes.find(n => n.kind === 'openApp')!;
    node.kind = 'openWith';
    expect(sequenceSteps(advanced)).toBeNull();
  });

  it('rejects excess steps and unsupported imports without changing the original draft', () => {
    const graph = makeAction();
    expect(() => appendSequenceImports(graph, Array(63).fill(targets[0]))).toThrow('62');
    expect(graph.nodes).toHaveLength(2);
    expect(graph.customTargets).toBeUndefined();
    expect(() => appendSequenceImports(graph, [...targets, { ...targets[0], kind: 'url' }])).toThrow();
    expect(moveSequenceStep(graph, 'start', 1)).toBe(graph);
  });
});
