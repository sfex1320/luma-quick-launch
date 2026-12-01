import { HostEventSchema, resultSchemas, type HostEvent, type Method, type Methods } from './contracts';
interface WebView { postMessage(message: unknown): void; postMessageWithAdditionalObjects?(message: unknown, objects: File[]): void; addEventListener(type: 'message', callback: (event: MessageEvent) => void): void }
declare global { interface Window { chrome?: { webview?: WebView } } }
const webview = window.chrome?.webview;
export const nativeMode = !!webview || new URLSearchParams(location.search).get('mode') === 'native';
type Pending = { method: Method; resolve: (value: unknown) => void; reject: (reason: Error) => void; timeout: ReturnType<typeof setTimeout> | undefined };
const pending = new Map<string, Pending>();
const listeners = new Set<(event: HostEvent) => void>();
// Local persistence acknowledgement for read-only derived resources, separate from host state events.
const committedListeners = new Set<() => void>();
export function subscribeCommittedState(listener: () => void) { committedListeners.add(listener); return () => { committedListeners.delete(listener); }; }
function notifyCommittedState() { committedListeners.forEach(listener => listener()); }
webview?.addEventListener('message', ({ data }) => {
  if (!data || typeof data !== 'object' || data.protocol !== 1) return;
  if (data.type === 'event') {
    const parsed = HostEventSchema.safeParse(data);
    if (parsed.success) {
      if (parsed.data.event === 'app.stateChanged') notifyCommittedState();
      listeners.forEach(listener => listener(parsed.data));
    }
    return;
  }
  if (data.type !== 'response' || typeof data.id !== 'string') return;
  const task = pending.get(data.id); if (!task) return;
  clearTimeout(task.timeout); pending.delete(data.id);
  if (data.ok !== true) { task.reject(new Error(typeof data.error?.message === 'string' ? data.error.message : '内核请求失败')); return; }
  const parsed = resultSchemas[task.method].safeParse(data.result);
  if (!parsed.success) task.reject(new Error('内核返回的数据格式不符合协议 v1'));
  else {
    if (task.method === 'app.saveState') notifyCommittedState();
    task.resolve(parsed.data);
  }
});
export function subscribeHost(listener: (event: HostEvent) => void) { listeners.add(listener); return () => { listeners.delete(listener); }; }
export async function request<M extends Method>(method: M, params: Methods[M]['params'], files?: File[]): Promise<Methods[M]['result']> {
  if (nativeMode) {
    if (!webview) throw new Error('未连接原生内核，请在 WebView2 宿主中打开');
    return new Promise((resolve, reject) => {
      const id = crypto.randomUUID();
      // Once a disk mutation commits it cannot safely time out as "failed": retain
      // the final response and the UI busy state. Native admission is bounded to two.
      const diskMutation = method === 'desktop.organize' || method === 'desktop.restore' || method === 'desktop.saveCategories' || method === 'desktop.saveOptions' || method === 'folder.createFolder' || method === 'folder.rename' || method === 'folder.move' || method === 'folder.transfer' || method === 'folder.paste';
      const timeout = diskMutation ? undefined : setTimeout(() => { pending.delete(id); reject(new Error('内核响应超时，请检查连接')); }, method === 'action.beginDrag' ? 125000 : method === 'action.pickFiles' || method === 'shell.pickFolder' || method === 'shell.pickFiles' ? 120000 : ['search.open', 'folder.list', 'shell.openItem'].includes(method) ? 30000 : 8000);
      pending.set(id, { method, resolve: resolve as (value: unknown) => void, reject, timeout });
      try {
        const message = { protocol: 1, type: 'request', id, method, params };
        if (files) {
          if ((method !== 'shell.resolveDrop' && method !== 'action.resolveDrop' && method !== 'folder.transfer') || !webview.postMessageWithAdditionalObjects) throw new Error('当前内核不支持拖入');
          webview.postMessageWithAdditionalObjects(message, files);
        } else webview.postMessage(message);
      }
      catch { clearTimeout(timeout); pending.delete(id); reject(new Error('无法向内核发送请求')); }
    });
  }
  const { previewRequest } = await import('./previewBridge');
  return previewRequest(method, params);
}
export function resetDemoStorage() { localStorage.removeItem('luma.state.v1'); location.reload(); }
