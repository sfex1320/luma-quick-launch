import { z } from 'zod';

const id = z.string().min(1).max(200).refine(v => !!v.trim(), '编号不能为空白');
export const SavedTargetSchema = z.object({ projectId: id.optional(), itemId: id.optional(), actionId: id.optional(), targetId: id.optional() }).strict().refine(r=>r.actionId!==undefined ? !!r.targetId&&!r.projectId&&!r.itemId : !!r.projectId&&!!r.itemId&&!r.targetId,'请选择完整且唯一的入口来源');
export const ActionTargetSchema = z.object({id,name:z.string().min(1).max(120),path:z.string().min(1).max(4096).refine(v=>!/\r|\n|\0/.test(v)&&/^(?:[a-zA-Z]:[\\/]|\\\\[^\\]+\\[^\\]+)/.test(v),'请选择绝对文件路径'),kind:z.enum(['app','file','folder'])}).strict();
export const ActionNodeSchema = z.object({
 id, kind: z.enum(['start','openApp','openFolder','openFile','openWith','import','delay','waitReady','end']),
 x: z.number(), y: z.number(), label: z.string().max(120).optional(),
 target: SavedTargetSchema.optional(), app: SavedTargetSchema.optional(), files: z.array(SavedTargetSchema).min(1).max(100).optional(),
 sourceFolder: SavedTargetSchema.optional(), extensions: z.array(z.string().regex(/^\.[a-zA-Z0-9]{1,16}$/)).min(1).max(32).optional(),
 delayMs: z.number().int().min(0).max(600000).multipleOf(100).optional(), timeoutMs: z.number().int().min(5000).max(120000).optional(),
 beforeDelayMs: z.number().int().min(0).max(600000).multipleOf(100).optional(),
 container: z.enum(['window','tab']).optional(), repeat: z.enum(['reuse','new']).optional(),
 importMode: z.enum(['psLayers','psSmartObject','aiEmbedded','aiLinked']).optional(), documentNodeId: id.optional(), failurePolicy: z.enum(['stop','continue']).optional(),
}).strict().superRefine((n, ctx) => {
 const fail = (message: string) => ctx.addIssue({code:'custom',message});
 const open = ['openApp','openFolder','openFile'].includes(n.kind), files = ['openWith','import'].includes(n.kind), app = files || n.kind === 'waitReady';
 if (open && !n.target || app && !n.app) fail('请选择有效的保存入口');
 if (!open && n.target || !app && n.app || !files && (n.files || n.sourceFolder || n.extensions) || n.kind !== 'delay' && n.delayMs !== undefined || n.kind !== 'waitReady' && n.timeoutMs !== undefined || n.kind !== 'openFolder' && n.container || !['openApp','openFolder'].includes(n.kind) && n.repeat || n.kind !== 'import' && (n.importMode || n.documentNodeId)) fail('节点包含不适用的参数');
 if (files) {
  if (!!n.files === !!n.sourceFolder) fail('请选择明确文件列表或一个来源目录');
  if (n.files && (n.extensions || new Set(n.files.map(refKey)).size !== n.files.length)) fail('文件列表不能重复，扩展名筛选仅用于目录');
  if (n.sourceFolder && !n.extensions?.length) fail('目录来源需要明确扩展名筛选');
 }
 if (n.kind === 'delay' && n.delayMs === undefined) fail('请设置等待时间');
 if (n.kind === 'waitReady' && n.timeoutMs === undefined) fail('请设置就绪超时');
 if (n.kind === 'import' && !n.importMode) fail('请选择导入模式');
 if (['start','end','delay'].includes(n.kind) && n.beforeDelayMs!==undefined) fail('执行前延迟仅用于操作步骤');
});
export const ActionDefinitionSchema = z.object({
 id, name: z.string().min(1).max(60).refine(v => !!v.trim(), '动作名称不能为空白'), description:z.string().max(160), color:z.enum(['mint','blue','violet','peach','gold']), pinned:z.boolean(),
 nodes:z.array(ActionNodeSchema).min(2).max(64), edges:z.array(z.object({id,source:id,target:id}).strict()).max(128),
 viewport:z.object({x:z.number(),y:z.number(),zoom:z.number().min(.1).max(4)}).strict().optional(),
 customTargets:z.array(ActionTargetSchema).max(200).optional(),
}).strict().superRefine((graph,ctx) => {
 const errors=graphErrors(graph);
 if(new Set(graph.customTargets?.map(t=>t.id)).size!==(graph.customTargets?.length??0))errors.push('自定义目标编号重复');
 for(const n of graph.nodes)for(const r of [n.target,n.app,n.sourceFolder,...n.files??[]])if(r?.actionId&&r.actionId!==graph.id)errors.push('自定义目标只能属于当前动作');
 errors.forEach(message=>ctx.addIssue({code:'custom',message}));
});
export type ActionNode = z.infer<typeof ActionNodeSchema>;
export type ActionDefinition = z.infer<typeof ActionDefinitionSchema>;
export type SavedTarget = z.infer<typeof SavedTargetSchema>;
export const refKey = (r?: SavedTarget) => r ? JSON.stringify(r.actionId?['action',r.actionId,r.targetId]:[r.projectId,r.itemId]) : '';
export function graphErrors(g: Pick<ActionDefinition,'nodes'|'edges'>): string[] {
 const errors: string[] = [], nodes = new Map(g.nodes.map(n=>[n.id,n]));
 const out = new Map(g.nodes.map(n=>[n.id,[] as string[]])), incoming = new Map(g.nodes.map(n=>[n.id,[] as string[]]));
 if(nodes.size !== g.nodes.length) errors.push('节点编号重复');
 const edgeIds = new Set<string>(), pairs = new Set<string>();
 for(const e of g.edges){ const pair=JSON.stringify([e.source,e.target]); if(edgeIds.has(e.id)||pairs.has(pair)||!nodes.has(e.source)||!nodes.has(e.target)||e.source===e.target){errors.push('连线无效、重复或目标不存在');continue;} edgeIds.add(e.id);pairs.add(pair);out.get(e.source)!.push(e.target);incoming.get(e.target)!.push(e.source); }
 const starts=g.nodes.filter(n=>n.kind==='start');
 if(starts.length!==1||!g.nodes.some(n=>n.kind==='end')) errors.push('必须恰好一个开始、至少一个完成节点');
 for(const n of g.nodes) if(n.kind==='start' && incoming.get(n.id)!.length || n.kind==='end' && out.get(n.id)!.length || n.kind!=='end'&&!out.get(n.id)!.length) errors.push('开始不能有上游，完成不能有下游，所有步骤须通向完成');
 const degree=new Map([...incoming].map(([k,v])=>[k,v.length])), queue=[...degree].filter(([,v])=>!v).map(([k])=>k); let visited=0;
 while(queue.length){const k=queue.shift()!;visited++;for(const next of out.get(k)!) {degree.set(next,degree.get(next)!-1);if(!degree.get(next))queue.push(next);}}
 if(visited!==nodes.size)errors.push('动作不能包含循环');
 const reaches=(from:string,to:string)=>{const seen=new Set<string>(),pending=[from];while(pending.length){const at=pending.pop()!;if(at===to)return true;if(!seen.has(at)){seen.add(at);pending.push(...out.get(at)??[]);}}return false;};
 if(starts.length===1&&g.nodes.some(n=>!reaches(starts[0].id,n.id)))errors.push('存在无法从开始到达的节点');
 for(const n of g.nodes){
  if(n.documentNodeId){const source=nodes.get(n.documentNodeId);if(!source||source.kind!=='openWith'||refKey(source.app)!==refKey(n.app)||source.files?.length!==1||!reaches(source.id,n.id))errors.push('目标文档必须来自同一软件的上游单文件打开节点');}
  if(n.kind==='waitReady'&&!g.nodes.some(s=>(s.kind==='openApp'&&refKey(s.target)===refKey(n.app)||s.kind==='openWith'&&refKey(s.app)===refKey(n.app))&&reaches(s.id,n.id)))errors.push('等待就绪必须选择上游已打开的软件');
 }
 return [...new Set(errors)];
}

export const ActionRunSchema=z.object({runId:z.string(),actionId:z.string(),name:z.string(),status:z.enum(['running','completed','failed','cancelled']),serial:z.number().int().nonnegative().max(Number.MAX_SAFE_INTEGER),nodes:z.array(z.object({nodeId:z.string(),status:z.enum(['pending','running','completed','failed','skipped','cancelled']),message:z.string(),verified:z.boolean()})).max(64),startedAt:z.string(),finishedAt:z.string().nullable()});
export type ActionRun=z.infer<typeof ActionRunSchema>;
export const ActionCapabilitiesSchema=z.object({apps:z.array(SavedTargetSchema.safeExtend({openWith:z.boolean(),importModes:z.array(z.string()),message:z.string()})).max(200),tabs:z.boolean(),note:z.string()});
export type ActionCapabilities=z.infer<typeof ActionCapabilitiesSchema>;
