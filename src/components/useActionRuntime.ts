import {useEffect,useRef,useState} from 'react';
import {nativeMode,request,subscribeHost} from '../bridge';
import type {ActionRun} from '../contracts';
import {newerRun} from '../core/actions';
const storageKey='luma.latestActionRun';
const readId=()=>{try{return localStorage.getItem(storageKey);}catch{return null;}};
export function useActionRuntime(){
 const [run,setRun]=useState<ActionRun|null>(null),[error,setError]=useState(''),[stopping,setStopping]=useState(false);
 const current=useRef<ActionRun|null>(null),id=useRef(readId()),busy=useRef(false),alive=useRef(true),epoch=useRef(0);
 const retired=useRef(new Set<string>());
 const accept=(next:ActionRun)=>{if(!alive.current||retired.current.has(next.runId)||!newerRun(current.current,next))return;if(current.current&&current.current.runId!==next.runId){retired.current.add(current.current.runId);while(retired.current.size>64)retired.current.delete(retired.current.values().next().value!);}current.current=next;id.current=next.runId;epoch.current++;setRun(next);if(next.status!=='running')setStopping(false);try{localStorage.setItem(storageKey,next.runId);}catch{/* optional ID cache */}};
 useEffect(()=>{
  alive.current=true;
  const refresh=()=>{const requested=id.current,generation=epoch.current;if(!nativeMode||!requested)return;void request('action.getRun',{runId:requested}).then(result=>{if(epoch.current===generation)accept(result);}).catch(e=>{if(!alive.current||epoch.current!==generation)return;if(/不存在|过期|已失效|not found/i.test(e.message)){id.current=null;current.current=null;setRun(null);try{localStorage.removeItem(storageKey);}catch{}}else setError(e.message);});};
  const unsub=subscribeHost(e=>{if(e.event==='action.changed')accept(e.data);else if(e.event==='app.stateChanged'||e.event==='window.visibility'&&e.data.visible)refresh();});
  const storage=(e:StorageEvent)=>{if(e.key===storageKey&&e.newValue&&e.newValue!==id.current){id.current=e.newValue;epoch.current++;refresh();}};
  window.addEventListener('focus',refresh);window.addEventListener('storage',storage);refresh();
  return ()=>{alive.current=false;unsub();window.removeEventListener('focus',refresh);window.removeEventListener('storage',storage);};
 },[]);
 const start=async(actionId:string)=>{if(busy.current)throw new Error('正在提交运行请求');busy.current=true;setError('');try{const next=await request('action.run',{id:actionId});accept(next);return next;}catch(e){setError((e as Error).message);throw e;}finally{busy.current=false;}};
 const cancel=async()=>{if(!current.current)return;setStopping(true);try{accept(await request('action.cancel',{runId:current.current.runId}));}catch(e){setError((e as Error).message);setStopping(false);}};
 return {run,error,stopping,start,cancel,accept};
}
export type ActionRuntime=ReturnType<typeof useActionRuntime>;
