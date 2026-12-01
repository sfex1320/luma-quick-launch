import {describe,it,expect} from 'vitest';
import {makeAction} from './actions';
import {addDroppedApps} from './actionDrop';

describe('external software drop',()=>{
 it('adds a private target and connected open step without touching saved state',()=>{
  const before=makeAction('empty');
  const after=addDroppedApps(before,[{name:'设计软件',path:'C:\\Apps\\Design.exe',kind:'app'}]);
  expect(before.customTargets).toBeUndefined();
  expect(after.customTargets).toEqual([expect.objectContaining({name:'设计软件',path:'C:\\Apps\\Design.exe',kind:'app'})]);
  const step=after.nodes.find(node=>node.kind==='openApp');
  expect(step?.target).toEqual({actionId:before.id,targetId:after.customTargets?.[0].id});
  expect(after.edges.some(edge=>edge.source==='start'&&edge.target===step?.id)).toBe(true);
  expect(after.edges.some(edge=>edge.source===step?.id&&edge.target==='end')).toBe(true);
 });
 it('rejects mixed drops atomically',()=>{
  const before=makeAction('empty');
  expect(()=>addDroppedApps(before,[{name:'software',path:'C:\\Apps\\Design.exe',kind:'app'},{name:'file',path:'C:\\Docs\\file.txt',kind:'file'}])).toThrow('软件');
  expect(before.nodes).toHaveLength(2);
 });
});
