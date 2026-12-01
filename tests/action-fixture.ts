import type {Page} from '@playwright/test';
import {defaults} from '../src/data';
export const fixtureAction={id:'flow',name:'设计工作区',description:'浏览器验收夹具 · 不执行桌面操作',color:'mint',pinned:true,nodes:[{id:'s',kind:'start',x:0,y:100},{id:'app',kind:'openApp',x:230,y:20,label:'设计软件',target:{projectId:'apps',itemId:'ps'}},{id:'delay',kind:'delay',x:230,y:180,delayMs:3000},{id:'e',kind:'end',x:480,y:100}],edges:[{id:'sa',source:'s',target:'app'},{id:'sd',source:'s',target:'delay'},{id:'ae',source:'app',target:'e'},{id:'de',source:'delay',target:'e'}]};
export const fixtureState={schemaVersion:1,revision:1,preferences:{...defaults,reducedMotion:true},actions:[fixtureAction],projects:[{id:'apps',name:'设计工具',description:'',color:'mint',pinned:true,workflowId:'flow',items:[{id:'ps',name:'Photoshop',kind:'app',path:'C:\\ActionFixture\\Photoshop.exe'},{id:'f',name:'设计稿',kind:'file',path:'C:\\ActionFixture\\design.psd'}]},{id:'folders',name:'素材',description:'',color:'blue',pinned:true,items:[{id:'root',name:'素材',kind:'folder',path:'C:\\ActionFixture\\Images'},{id:'image',name:'图像',kind:'file',path:'C:\\ActionFixture\\image.png'}]}]};
export async function browserFixture(page:Page){await page.addInitScript(state=>{if(!localStorage.getItem('luma.state.v1'))localStorage.setItem('luma.state.v1',JSON.stringify(state));},fixtureState);}
export async function enterSavedAction(page:Page,name='设计工作区'){await page.getByRole('button',{name:`编辑动作 ${name}`,exact:true}).click();}
/** Protocol boundary only. No file, application or desktop integration is exercised. */
export async function nativeFixture(page:Page,holdSave=false){
 await page.addInitScript(({initial,hold})=>{
  let state=initial;const callbacks:((event:any)=>void)[]=[];const host=window as any;host.__calls=[];host.__runs={};host.__pickedFiles=[];
  host.__emit=(event:string,data:any)=>callbacks.forEach(c=>c({data:{protocol:1,type:'event',event,data}}));
  host.__holdSave=hold;host.__replySave=()=>{};
  const respond=(req:any,result:any)=>setTimeout(()=>callbacks.forEach(c=>c({data:{protocol:1,type:'response',id:req.id,ok:true,result}})),1);
  host.__state=(next:any,emit=true)=>{state=next;if(emit)host.__emit('app.stateChanged',state);};
  host.__rejectSave=()=>{const req=host.__calls.filter((r:any)=>r.method==='app.saveState').at(-1);callbacks.forEach(c=>c({data:{protocol:1,type:'response',id:req.id,ok:false,error:{message:'配置版本已变化'}}}));};
  host.chrome||={};host.chrome.webview={addEventListener:(_:string,fn:any)=>callbacks.push(fn),postMessage:(req:any)=>{
   host.__calls.push(req);
   if(req.method==='app.getState'){respond(req,state);setTimeout(()=>host.__emit('window.visibility',{visible:true,visibilityId:1}),20);}
   else if(req.method==='app.saveState'){host.__replySave=()=>{state={...req.params.state,revision:state.revision+1};respond(req,state);};if(!host.__holdSave)host.__replySave();}
   else if(req.method==='action.getCapabilities')respond(req,{apps:[{projectId:'apps',itemId:'ps',openWith:true,importModes:['psLayers','psSmartObject'],message:'测试协议夹具，未操作 Adobe'}],tabs:false,note:'测试夹具，不代表真实桌面能力'});
   else if(req.method==='action.run'){const run={runId:'r1',actionId:req.params.id,name:'夹具运行',status:'running',serial:1,nodes:[{nodeId:'app',status:'running',message:'协议夹具',verified:false}],startedAt:'2026-09-30T11:00:00Z',finishedAt:null};host.__runs.r1=run;respond(req,run);}
   else if(req.method==='action.getRun'){const run=host.__runs[req.params.runId];if(run)respond(req,run);else setTimeout(()=>callbacks.forEach(c=>c({data:{protocol:1,type:'response',id:req.id,ok:false,error:{message:'运行记录不存在或已过期'}}})),1);}
   else if(req.method==='action.cancel'){const run={...host.__runs[req.params.runId],status:'cancelled',serial:3};host.__runs[req.params.runId]=run;respond(req,run);}
   else if(req.method==='shell.pickFiles'||req.method==='action.pickFiles'||req.method==='action.resolveDrop')respond(req,host.__pickedFiles);
   else if(req.method==='shell.openItem'){host.__replyOpen=()=>respond(req,host.__openResult??{accepted:true,openingResult:null,verified:false});if(!host.__holdOpen)host.__replyOpen();}
   else if(req.method==='shell.getAppCapabilities')respond(req,{recentSupported:false});
   else if(req.method==='shell.getIcon')respond(req,{dataUrl:null});
   else if(req.method==='history.list')respond(req,{entries:[]});
   else if(req.method==='history.open'){host.__replyHistory=()=>{if(host.__historyError)callbacks.forEach(c=>c({data:{protocol:1,type:'response',id:req.id,ok:false,error:{message:host.__historyError}}}));else respond(req,host.__historyResult??{accepted:true});};if(!host.__holdHistory)host.__replyHistory();}
   else if(req.method==='folder.list')respond(req,{folderId:'folder-token',name:'素材',entries:[{id:'file-token',name:'picture.png',kind:'file'}],parentId:null,truncated:true});
   else respond(req,req.method==='window.sync'?{applied:true}:{accepted:true,openingResult:null,verified:false});
  }};
  host.chrome.webview.postMessageWithAdditionalObjects=(req:any,files:File[])=>{host.__droppedFiles=files.map(file=>file.name);host.chrome.webview.postMessage(req);};
 },{initial:fixtureState,hold:holdSave});
}
