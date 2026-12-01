import type {ActionDefinition} from '../contracts';
import type {ActionRuntime} from './useActionRuntime';
import {nodeNames,resultNames,orderedRunNodes} from '../core/actions';
export function ActionRunStatus({runtime,action}:{runtime:ActionRuntime;action?:ActionDefinition}){
 const {run,stopping}=runtime;if(!run)return null;
 return <section className="action-run" aria-label="动作运行结果"><header><strong>{run.name} · {run.status==='running'?'运行中':run.status==='completed'?`运行结束${run.nodes.some(node=>node.status==='completed'&&!node.verified)?' · 含待核验步骤':''}`:run.status==='failed'?'运行失败':'已停止'}</strong>{run.status==='running'&&<button disabled={stopping} onClick={()=>void runtime.cancel()}>{stopping?'正在停止，等待当前操作结束':'停止动作'}</button>}</header>
 <p>按工作流连线顺序展示，保留最近 20 次摘要。“请求已发送”表示系统接受了调用，软件窗口或文档结果尚未核验；需要确认软件就绪时，可添加“等待软件就绪”步骤。</p>{runtime.error&&<p role="alert">{runtime.error}</p>}
 <ul>{orderedRunNodes(run,action).map(n=>{const node=action?.nodes.find(item=>item.id===n.nodeId);return <li key={n.nodeId} data-status={n.status}><strong>{node?.label|| (node?nodeNames[node.kind]:n.nodeId)}</strong><span>{n.status==='completed'&&!n.verified?(node?.kind==='end'?'运行结束 · 含未核验步骤':'请求已发送 · 结果未核验'):resultNames[n.status]}{n.verified?' · 已验证':''}</span><small>{n.message}</small></li>;})}</ul></section>;
}
