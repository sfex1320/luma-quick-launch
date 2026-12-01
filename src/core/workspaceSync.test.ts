import { describe, expect, it } from 'vitest';
import { initialState } from '../data';
import { fingerprint, reconcile, confirmsMutation } from './workspaceSync';
describe('multi-window state reconciliation', () => {
  it('confirms a committed mutation despite independent remote changes, not absent or superseded edits',()=>{
    const base=structuredClone(initialState),intended=structuredClone(base);
    intended.projects[0].name='已提交';
    const remote=structuredClone(intended);remote.revision++;remote.preferences.width=700;
    expect(confirmsMutation(base,intended,remote)).toBe(true);
    expect(confirmsMutation(base,intended,base)).toBe(false);
    remote.projects[0].name='已被替换';expect(confirmsMutation(base,intended,remote)).toBe(false);
  });
  it('treats removed optional bindings as the same JSON persisted by native',()=>{
    expect(fingerprint({workflowId:undefined,preferences:{historyEnabled:false,shortcuts:undefined}})).toBe(fingerprint({preferences:{historyEnabled:false}}));
  });
  it('compares content independent of property order', () => {
    expect(fingerprint({ a: 1, b: 2, revision: 0 })).toBe(fingerprint({ revision: 3, b: 2, a: 1 }));
  });
  it('keeps local grouping and remote appearance', () => {
    const base = structuredClone(initialState), local = structuredClone(base), remote = structuredClone(base);
    local.projects[0].items.push(...local.projects[1].items.map(i => ({ ...i, id: 'merged-' + i.id }))); local.projects.splice(1, 1);
    remote.revision++; remote.preferences.width = 800;
    const result = reconcile(base, local, remote);
    expect(result.projects).toEqual(local.projects); expect(result.preferences.width).toBe(800);
  });
  it('rejects competing edits to the same field', () => {
    const base = structuredClone(initialState), local = structuredClone(base), remote = structuredClone(base);
    local.projects[0].name = '甲'; remote.projects[0].name = '乙';
    expect(() => reconcile(base, local, remote)).toThrow('同一入口');
  });
});
