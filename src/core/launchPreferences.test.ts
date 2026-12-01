import {it,expect} from 'vitest';
import {StateSchema,resultSchemas} from '../contracts';
import {initialState} from '../data';
import {workspaceExport,workspaceImport} from './actions';
it('persists continuous launch and placement with required workspace version',()=>{
 for(const placement of ['top','taskbar-left','taskbar-right','taskbar-both']){
 const preferences={...initialState.preferences,keepOpenAfterLaunch:true,activationPlacement:placement};
 const state=StateSchema.parse({...initialState,preferences});
 expect(state.preferences).toEqual(preferences);
 const exported=workspaceExport(state);expect(exported).toHaveProperty('minimumVersion','0.6.0');
 expect(workspaceImport(exported).preferences).toEqual(preferences);
 }
});
it('rejects invalid preferences and strips retired OS capability',()=>{
 for(const invalid of [{keepOpenAfterLaunch:'yes'},{activationPlacement:'bottom'}]) expect(StateSchema.safeParse({...initialState,preferences:{...initialState.preferences,...invalid}}).success).toBe(false);
 expect(resultSchemas['action.getCapabilities'].parse({apps:[],tabs:false,note:'',taskbarEntrySupported:false})).toEqual({apps:[],tabs:false,note:''});
});
