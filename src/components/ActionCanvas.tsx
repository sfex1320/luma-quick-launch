import {useEffect,useRef,useState} from 'react';
import {ReactFlow,ReactFlowProvider,Handle,Position,Background,Controls,applyNodeChanges,useReactFlow,useNodesInitialized,getViewportForBounds,type EdgeChange,type Viewport,type Node,type NodeProps,type NodeChange,type Connection} from '@xyflow/react';
import '@xyflow/react/dist/style.css';
import type {ActionDefinition,ActionNode,ActionRun,AppState} from '../contracts';
import {nodeNames,targetItem,resultNames} from '../core/actions';
import {ActionKindIcon} from './ActionIcon';
type StepNode=Node<{step:ActionNode;summary:string;result?:ActionRun['nodes'][number]},'step'>;
function Step({data,selected}:NodeProps<StepNode>){const {step,summary,result}=data;return <div className={`action-node ${selected?'selected':''}`} data-status={result?.status}>
 {step.kind!=='start'&&<Handle type="target" position={Position.Left} aria-label="步骤入口"/>}<span className="action-node-kind"><ActionKindIcon kind={step.kind} size={14}/>{nodeNames[step.kind]}</span><strong>{step.label||nodeNames[step.kind]}</strong><small>{summary}</small>{result&&<em>{result.status==='completed'&&!result.verified?'请求已接受 · 待确认':resultNames[result.status]}</em>}{step.kind!=='end'&&<Handle type="source" position={Position.Right} aria-label="步骤出口"/>}</div>;}
const nodeTypes={step:Step};
function Canvas({graph,state,selected,onSelect,onChange,onAdd,run}:{graph:ActionDefinition;state:AppState;selected:string|null;onSelect:(id:string|null)=>void;onChange:(g:ActionDefinition)=>void;onAdd:(kind:ActionNode['kind'],position:{x:number;y:number})=>void;run:ActionRun|null}){
 const flow=useReactFlow<StepNode>(),dragging=useRef(false),container=useRef<HTMLDivElement>(null);
 const initialized=useNodesInitialized(),baseline=useRef<Viewport|undefined>(undefined);
 const mapNodes=()=>graph.nodes.map(n=>({id:n.id,type:'step' as const,position:{x:n.x,y:n.y},selected:n.id===selected,data:{step:n,summary:(n.beforeDelayMs?`等待 ${n.beforeDelayMs/1000} 秒 · `:'')+(n.kind==='delay'?`${(n.delayMs??0)/1000} 秒`:n.kind==='waitReady'?`最多 ${(n.timeoutMs??30000)/1000} 秒`:targetItem(state,n.target??n.app)?.name||(n.target||n.app?'目标已失效':n.kind==='start'?'从这里开始':n.kind==='end'?'汇总实际结果':'请选择入口')),result:run?.actionId===graph.id?run.nodes.find(r=>r.nodeId===n.id):undefined}}));
 const [nodes,setNodes]=useState<StepNode[]>(mapNodes);
 const [selectedEdge,setSelectedEdge]=useState<string|null>(null);
 const selectEdge=(id:string|null)=>{setSelectedEdge(id);if(id)onSelect(null);};
 const edgeChanges=(changes:EdgeChange[])=>{for(const change of changes)if(change.type==='select')setSelectedEdge(id=>change.selected?change.id:id===change.id?null:id);};
 const deleteEdge=(id:string)=>{onChange({...graph,edges:graph.edges.filter(e=>e.id!==id)});setSelectedEdge(null);};
 const [viewport,setViewport]=useState(graph.viewport??{x:0,y:0,zoom:1});
 // An absent saved viewport has a renderer-local fitted baseline, not a graph edit.
 // Controlled sync is tagged by React Flow; the move-end handler ignores that tag.
 useEffect(()=>{
  if(graph.viewport){setViewport(graph.viewport);return;}
  if(!initialized||!container.current)return;
  baseline.current??=getViewportForBounds(flow.getNodesBounds(flow.getNodes()),container.current.clientWidth,container.current.clientHeight,.1,4,.1);
  setViewport(baseline.current);
 },[graph.viewport,initialized,flow]);
 useEffect(()=>{if(!dragging.current)setNodes(mapNodes());},[graph,state,selected,run]);
 const changes=(next:NodeChange<StepNode>[])=>{
  setNodes(ns=>applyNodeChanges(next,ns));
  if(dragging.current)return;
  const positions=new Map(next.flatMap(change=>change.type==='position'&&change.position&&!change.dragging?[[change.id,change.position] as const]:[]));
  if(positions.size)onChange({...graph,nodes:graph.nodes.map(node=>{const position=positions.get(node.id);return position?{...node,x:position.x,y:position.y}:node;})});
 };
 const connect=({source,target}:Connection)=>{if(!source||!target||source===target||graph.edges.some(e=>e.source===source&&e.target===target))return;onChange({...graph,edges:[...graph.edges,{id:crypto.randomUUID(),source,target}]});};
 return <div ref={container} className="action-canvas" aria-label="动作画布" tabIndex={0} onFocusCapture={e=>{const target=e.target as Element,edge=target.closest('.react-flow__edge');if(edge)selectEdge(edge.getAttribute('data-id'));else if(target.closest('.react-flow__node'))setSelectedEdge(null);}} onKeyDown={e=>{if(!selectedEdge||!['Delete','Backspace'].includes(e.key)||e.nativeEvent.isComposing||e.repeat||(e.target as Element).closest('input,textarea,select,[contenteditable="true"]')||document.querySelector('[role="dialog"],dialog[open]'))return;e.preventDefault();e.stopPropagation();deleteEdge(selectedEdge);}} onDragOver={e=>{if(e.dataTransfer.types.includes('application/luma-action-step')){e.preventDefault();e.stopPropagation();e.dataTransfer.dropEffect='copy';}}} onDrop={e=>{const kind=e.dataTransfer.getData('application/luma-action-step') as ActionNode['kind'];if(!Object.hasOwn(nodeNames,kind))return;e.preventDefault();e.stopPropagation();onAdd(kind,flow.screenToFlowPosition({x:e.clientX,y:e.clientY}));}}>
 <ReactFlow<StepNode> nodes={nodes} edges={graph.edges.map(e=>({...e,selected:e.id===selectedEdge,interactionWidth:24,animated:false,style:run?.actionId===graph.id&&run.nodes.find(n=>n.nodeId===e.source)?.status==='completed'?{stroke:'#22835c',strokeWidth:3}:undefined}))} nodeTypes={nodeTypes} onNodesChange={changes} onEdgesChange={edgeChanges} onEdgeClick={(event,edge)=>{selectEdge(edge.id);container.current?.focus();event.stopPropagation();}} onNodeClick={(_,node)=>{setSelectedEdge(null);onSelect(node.id);}} onPaneClick={()=>{setSelectedEdge(null);onSelect(null);}} onConnect={connect} onNodeDragStart={()=>{dragging.current=true;}} onNodeDragStop={(_,node)=>{dragging.current=false;onChange({...graph,nodes:graph.nodes.map(n=>n.id===node.id?{...n,x:node.position.x,y:node.position.y}:n)});}} onEdgeDoubleClick={(_,edge)=>deleteEdge(edge.id)} onMoveEnd={(event,viewport)=>{if(event&&'sync' in event&&event.sync===true)return;if(JSON.stringify(viewport)!==JSON.stringify(graph.viewport))onChange({...graph,viewport});}} viewport={viewport} onViewportChange={setViewport} minZoom={.1} maxZoom={4} deleteKeyCode={null} multiSelectionKeyCode={null} proOptions={{hideAttribution:false}} ariaLabelConfig={{'controls.zoomIn.ariaLabel':'放大画布','controls.zoomOut.ariaLabel':'缩小画布','controls.fitView.ariaLabel':'适合窗口','controls.interactive.ariaLabel':'切换画布交互'}}><Background/><Controls showInteractive={false}/></ReactFlow>
 </div>;
}
export function ActionCanvas(props:Parameters<typeof Canvas>[0]){return <ReactFlowProvider><Canvas {...props}/></ReactFlowProvider>;}
