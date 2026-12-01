import {it,expect} from 'vitest';
import {pinSavedAction} from './actionDrag';
import {makeAction,workspaceExport,workspaceImport} from './actions';
import {initialState} from '../data';
it('pinning preserves graph and bindings and an existing pin is a no-op',()=>{const action=makeAction(),state={...initialState,actions:[action]};const next=pinSavedAction(state,action.id);expect(next.actions![0]).toEqual({...action,pinned:true});expect(next.projects).toBe(state.projects);expect(next.preferences).toBe(state.preferences);expect(pinSavedAction(next,action.id)).toBe(next);expect(()=>pinSavedAction(state,'missing')).toThrow();});
it('idle line preference needs 0.5.2 and round-trips',()=>{const state={...initialState,preferences:{...initialState.preferences,hideActivationLineWhenIdle:true}};const exported=workspaceExport(state);expect(exported).toMatchObject({minimumVersion:'0.5.2'});expect(workspaceImport(exported)).toEqual(state);});
