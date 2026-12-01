import type {AppState} from '../contracts';
export const ACTION_DRAG_MIME='application/x-luma-saved-action';
const leases=new Map<string,{id:string;name:string;expires:number}>();
export function beginActionDrag(id:string,name:string){leases.clear();const token=crypto.randomUUID();leases.set(token,{id,name,expires:Date.now()+120000});window.dispatchEvent(new CustomEvent('luma:action-drag',{detail:{active:true,name}}));return token;}
export function actionDragName(){return [...leases.values()].find(l=>l.expires>Date.now())?.name??'';}
export function actionDragActive(){return [...leases.values()].some(l=>l.expires>Date.now());}
export function readActionDrag(token:string,state:Pick<AppState,'actions'>){const lease=leases.get(token);return lease&&lease.expires>Date.now()&&state.actions?.some(a=>a.id===lease.id)?lease.id:null;}
export function endActionDrag(){leases.clear();window.dispatchEvent(new CustomEvent('luma:action-drag',{detail:{active:false}}));}
export function pinSavedAction(state:AppState,id:string):AppState{const action=state.actions?.find(a=>a.id===id);if(!action)throw new Error('此动作已删除，请重新选择已保存动作');return action.pinned?state:{...state,actions:state.actions!.map(a=>a.id===id?{...a,pinned:true}:a)};}
