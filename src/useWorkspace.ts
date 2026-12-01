import { useCallback, useEffect, useRef, useState } from 'react';
import type { AppState } from './contracts';
import { request, subscribeHost } from './bridge';
import { confirmsMutation, fingerprint, reconcile } from './core/workspaceSync';

export function useWorkspace() {
  const [state, setState] = useState<AppState | null>(null), [error, setError] = useState(''), [status, setStatus] = useState('正在连接');
  const [tick, setTick] = useState(0);
  const current = useRef<AppState | null>(null), saved = useRef<AppState | null>(null), saving = useRef(false), blocked = useRef(false), alive = useRef(true);
  const sequence = useRef(0);
  const waiters = useRef<{sequence:number;signature:string;base:AppState;intended:AppState;resolve:(state:AppState)=>void;reject:(error:Error)=>void}[]>([]);
  const failWaiters = (error:Error) => { waiters.current.splice(0).forEach(w=>w.reject(error)); };
  const confirmMatching = (remote:AppState, converged=false) => {
    waiters.current = waiters.current.filter(waiter => {
      if (confirmsMutation(waiter.base, waiter.intended, remote)) { waiter.resolve(remote); return false; }
      // No further save can confirm a superseded request once local and remote agree.
      if (converged) { waiter.reject(new Error('保存内容已被后续编辑替换，未确认此次提交；草稿已保留。')); return false; }
      return true;
    });
  };
  const deferred = useRef<AppState | null>(null);
  const commit = useCallback((next: AppState) => { current.current = next; setState(next); }, []);
  const accept = useCallback((remote: AppState) => {
    if (!alive.current || saved.current && remote.revision <= saved.current.revision) return;
    if (saving.current) { if (!deferred.current || deferred.current.revision < remote.revision) deferred.current = remote; return; }
    try {
      const next = saved.current && current.current ? reconcile(saved.current, current.current, remote) : remote;
      const converged = fingerprint(next) === fingerprint(remote);
      saved.current = remote; confirmMatching(remote, converged); commit(next); setStatus(converged ? '已保存' : '待保存');
    } catch (reason) { blocked.current = true; failWaiters(reason as Error); setError((reason as Error).message); setStatus('保存冲突'); }
  }, [commit]);
  useEffect(() => {
    alive.current = true;
    let visibility = '';
    const refresh = () => void request('app.getState', {}).then(accept).catch(reason => alive.current && setError(reason.message));
    const unsubscribe = subscribeHost(event => {
      if (event.event === 'app.stateChanged') accept(event.data);
      else if (event.event === 'window.visibility') {
        const { visible, visibilityId, stateRevision } = event.data;
        const key = `${visible}/${visibilityId ?? ''}/${stateRevision ?? ''}`;
        if (key === visibility) return;
        visibility = key;
        if (visible && (stateRevision === undefined || stateRevision !== saved.current?.revision)) refresh();
      }
    });
    const focus = () => { if (!document.hidden) refresh(); };
    window.addEventListener('focus', focus); document.addEventListener('visibilitychange', focus); refresh();
    return () => { alive.current = false; failWaiters(new Error('页面已关闭，未确认保存')); unsubscribe(); window.removeEventListener('focus', focus); document.removeEventListener('visibilitychange', focus); };
  }, [accept]);
  useEffect(() => {
    if (!state || !saved.current || blocked.current) return;
    if (fingerprint(saved.current) === fingerprint(state)) { if (!saving.current) confirmMatching(saved.current, true); return; }
    setStatus('待保存');
    const timer = setTimeout(async () => {
      if (saving.current || !current.current || !saved.current) return;
      saving.current = true; setStatus('保存中');
      const submittedSequence = sequence.current;
      const base = saved.current, submitted = { ...current.current, revision: base.revision };
      try {
        const result = await request('app.saveState', { state: submitted, expectedRevision: base.revision });
        if (!alive.current) return;
        const next = { ...current.current!, revision: result.revision };
        saved.current = result; commit(next);
        const matches = (w:{sequence:number;signature:string})=>w.sequence<=submittedSequence||w.signature===fingerprint(result);
        const confirmed = waiters.current.filter(matches); waiters.current=waiters.current.filter(w=>!matches(w)); confirmed.forEach(w=>w.resolve(result)); setStatus(fingerprint(next) === fingerprint(result) ? '已保存' : '待保存');
      } catch (reason) {
        if (!alive.current) return;
        try {
          const remote = await request('app.getState', {});
          if (remote.revision <= base.revision) throw reason;
          const next = reconcile(base, current.current!, remote), converged = fingerprint(next) === fingerprint(remote);
          commit(next); saved.current = remote; confirmMatching(remote, converged); setStatus(converged ? '已保存' : '待保存');
        } catch (failure) { blocked.current = true; failWaiters(failure as Error); setError((failure as Error).message); setStatus('保存失败'); }
      } finally {
        saving.current = false;
        if (alive.current) { const remote = deferred.current; deferred.current = null; if (remote) accept(remote); setTick(t => t + 1); }
      }
    }, 200);
    return () => clearTimeout(timer);
  }, [state, tick, commit, accept]);
  const update = useCallback((change: (s: AppState) => AppState) => { if (current.current && !blocked.current) { sequence.current++; commit(change(current.current)); } }, [commit]);
  const updateAndWait = useCallback((change:(s:AppState)=>AppState):Promise<AppState> => {
    if(!current.current || blocked.current) return Promise.reject(new Error('配置存在冲突，请重新载入后保存；草稿尚未提交'));
    let next:AppState; try { next=change(current.current); } catch(error) { return Promise.reject(error); }
    if(saved.current && fingerprint(next)===fingerprint(saved.current) && !saving.current) return Promise.resolve(saved.current);
    const ticket=++sequence.current;
    const promise=new Promise<AppState>((resolve,reject)=>waiters.current.push({sequence:ticket,signature:fingerprint(next),base:saved.current!,intended:next,resolve,reject})); commit(next);return promise;
  },[commit]);
  return { state, update, updateAndWait, status, error };
}
