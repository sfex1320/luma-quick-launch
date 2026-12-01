import {it,expect} from 'vitest';
import {PreferencesSchema} from '../contracts';
import {initialState} from '../data';
import {workspaceExport,workspaceImport} from './actions';
const parse=(fields:Record<string,unknown>)=>PreferencesSchema.safeParse({...initialState.preferences,...fields});
it('preserves new entry and independent collapse fields through workspace export',()=>{
 const fields={taskbarEntryName:'快捷入口',taskbarEntryIcon:'none',collapseOnOutsideClick:true,collapseDelayMs:750};
 const state=workspaceImport({...initialState,preferences:{...initialState.preferences,...fields}});
 expect(state.preferences).toMatchObject(fields);
 expect(workspaceExport(state)).toMatchObject({minimumVersion:'0.7.2'});
 expect(workspaceImport(workspaceExport(state))).toEqual(state);
 expect(workspaceImport(initialState)).toEqual(initialState);
});
it.each(['','  ','x'.repeat(21),'\u0001bad','bad\u007f','😀'.repeat(11)])('rejects invalid UTF16 entry caption %j',name=>expect(parse({taskbarEntryName:name}).success).toBe(false));
it.each([149,10001,150.5,null,'750'])('rejects invalid collapse delay %j',collapseDelayMs=>expect(parse({collapseDelayMs}).success).toBe(false));
it.each(['remote','',null])('rejects invalid icon mode %j',taskbarEntryIcon=>expect(parse({taskbarEntryIcon}).success).toBe(false));
it.each(['','https://example.com/icon.png','data:image/png;base64,AAAA','x'.repeat(32769)])('rejects invalid persisted image',taskbarEntryCustomIcon=>expect(parse({taskbarEntryCustomIcon}).success).toBe(false));
it('keeps valid boundary captions and delays',()=>{for(const taskbarEntryName of ['快捷入口','😀'.repeat(10)]) for(const collapseDelayMs of [150,750,10000])expect(parse({taskbarEntryName,collapseDelayMs}).success).toBe(true);});

// Independently generated 1x1 RGBA fixture with correct CRCs and zlib data.
const png='data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg==';
it('accepts a complete bounded PNG but rejects damaged envelope, CRC and oversized dimensions',()=>{
 expect(parse({taskbarEntryCustomIcon:png}).success).toBe(true);
 const bytes=Uint8Array.from(atob(png.slice(22)),c=>c.charCodeAt(0));
 const uri=(b:Uint8Array)=>'data:image/png;base64,'+btoa(String.fromCharCode(...b));
 const badCRC=bytes.slice();badCRC[badCRC.length-1]^=1;
 const trailing=new Uint8Array(bytes.length+1);trailing.set(bytes);
 const duplicate=new Uint8Array(bytes.length+25);duplicate.set(bytes.slice(0,-12));duplicate.set(bytes.slice(8,33),bytes.length-12);duplicate.set(bytes.slice(-12),bytes.length+13);
 const large=bytes.slice();new DataView(large.buffer).setUint32(16,129);
 const overflow=bytes.slice();new DataView(overflow.buffer).setUint32(bytes.length-12,0xffffffff);
 for(const b of [bytes.slice(0,-12),bytes.slice(0,-1),badCRC,trailing,duplicate,large,overflow]) expect(parse({taskbarEntryCustomIcon:uri(b)}).success).toBe(false);
});
