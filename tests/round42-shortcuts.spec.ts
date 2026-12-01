import { test, expect } from '@playwright/test';
import { preferenceTab } from './settings-navigation';
import { defaults } from '../src/data';
test('Ctrl+U draft clear, explicit commit, edit, deletion and reload', async ({page}) => {
  await page.addInitScript(preferences => { if(!localStorage.getItem('luma.state.v1'))localStorage.setItem('luma.state.v1',JSON.stringify({schemaVersion:1,revision:1,projects:[],preferences:{...preferences,shortcuts:[]}})); },defaults);
  await page.goto('/'); await preferenceTab(page, '快捷键');
  const recorder=page.getByLabel('录制快捷键');
  await recorder.click(); await expect(recorder).toHaveValue('请按下快捷键…'); await recorder.press('Control+u');
  await expect(recorder).toHaveValue('Ctrl + U'); await expect(page.locator('.shortcut-binding')).toHaveCount(0);
  expect(await page.evaluate(()=>JSON.parse(localStorage.getItem('luma.state.v1')!).preferences.shortcuts)).toEqual([]);
  await page.getByRole('button',{name:'清除录制',exact:true}).click(); await expect(recorder).toHaveValue('');
  await recorder.click(); await expect(recorder).toHaveValue('请按下快捷键…'); await recorder.press('Control+u');
  await page.getByRole('button',{name:'添加快捷键',exact:true}).click();
  await expect(page.getByRole('status').filter({hasText:'快捷键已保存'})).toBeVisible();
  await expect.poll(()=>page.evaluate(()=>JSON.parse(localStorage.getItem('luma.state.v1')!).preferences.shortcuts[0])).toMatchObject({code:'KeyU',ctrl:true,action:'dock',scope:'global'});
  await page.reload(); await preferenceTab(page, '快捷键');
  await page.getByRole('button',{name:'编辑快捷键 Ctrl + U',exact:true}).click();
  await recorder.click(); await expect(recorder).toHaveValue('请按下快捷键…'); await recorder.press('Control+y');
  await page.getByRole('button',{name:'完成快捷键修改',exact:true}).click();
  await expect(page.locator('.shortcut-binding kbd')).toHaveText('Ctrl + Y');
  await expect(page.getByRole('status').filter({hasText:'快捷键已保存'})).toBeVisible();
  await page.getByRole('button',{name:'移除快捷键 Ctrl + Y',exact:true}).click();
  await expect(page.getByRole('status').filter({hasText:'快捷键已删除'})).toBeVisible();
  await page.reload(); await preferenceTab(page, '快捷键'); await expect(page.locator('.shortcut-binding')).toHaveCount(0);
});

for (const fail of [false,true]) test(`native commit acknowledgement and failure visibility (${fail})`, async ({page}) => {
  await page.addInitScript(({preferences,fail})=>{
    const w=window as any, listeners:any[]=[];
    let state:any={schemaVersion:1,revision:1,projects:[],preferences:{...preferences,shortcuts:[]}};
    w.__saved=()=>state; w.__calls=[];
    w.__remote=()=>{state={...state,revision:state.revision+1,preferences:{...state.preferences,keepOpenAfterLaunch:true}};listeners.forEach(cb=>cb({data:{protocol:1,type:'event',event:'app.stateChanged',data:state}}));};
    w.chrome={webview:{addEventListener:(_:string,cb:any)=>listeners.push(cb),postMessage:(req:any)=>{
      w.__calls.push(req); let result:any={accepted:true};
      if(req.method==='app.getState') result=state;
      if(req.method==='shortcut.getStatus') result={bindings:state.preferences.shortcuts.map((b:any)=>({id:b.id,registered:true,message:'全局快捷键已注册。'}))};
      if(req.method==='app.saveState'&&!fail){state={...req.params.state,revision:state.revision+1};result=state;}
      setTimeout(()=>listeners.forEach(cb=>cb({data:{protocol:1,type:'response',id:req.id,ok:!(fail&&req.method==='app.saveState'),...(fail&&req.method==='app.saveState'?{error:{code:'SAVE_FAILED',message:'fixture save denied'}}:{result})}})),req.method==='app.saveState'?400:2);
    }}};
  },{preferences:defaults,fail});
  await page.goto('/?mode=native'); await preferenceTab(page, '快捷键');
  const recorder=page.getByLabel('录制快捷键'); await recorder.click(); await expect(recorder).toHaveValue('请按下快捷键…'); await recorder.press('Control+u');
  if(!fail)await page.evaluate(()=>(window as any).__remote());
  await page.getByRole('button',{name:'添加快捷键',exact:true}).evaluate((button:HTMLButtonElement)=>{button.click();button.click();});
  await expect(page.getByRole('button',{name:'添加快捷键',exact:true})).toBeDisabled();
  if(fail){await expect(page.locator('.shortcut-message')).toContainText('保存失败');await expect(recorder).toHaveValue('Ctrl + U');expect(await page.evaluate(()=>(window as any).__saved().preferences.shortcuts)).toEqual([]);}
  else {await expect(page.locator('.shortcut-message')).toContainText('快捷键已保存');await expect(page.locator('.shortcut-binding small')).toHaveText('全局快捷键已注册。');expect(await page.evaluate(()=>(window as any).__saved().preferences.keepOpenAfterLaunch)).toBe(true);}
  expect(await page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='app.saveState').length)).toBe(1);
  const recordings=await page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='shortcut.setRecording').map((r:any)=>r.params.active));
  if(fail)expect(recordings).toEqual([true,false]);
});

test('change item to project to dock without re-recording removes obsolete targets', async ({page})=>{
  await page.addInitScript(preferences=>localStorage.setItem('luma.state.v1',JSON.stringify({schemaVersion:1,revision:1,preferences:{...preferences,shortcuts:[{id:'binding',code:'KeyU',ctrl:true,shift:false,alt:false,scope:'global',action:'item',projectId:'p',itemId:'i'}]},projects:[{id:'p',name:'fixture',description:'',color:'mint',pinned:true,items:[{id:'i',name:'target',path:'C:\\Fixture',kind:'folder'}]}]})),defaults);
  await page.goto('/');await preferenceTab(page, '快捷键');
  for(const action of ['project','dock']){
    await page.getByRole('button',{name:'编辑快捷键 Ctrl + U',exact:true}).click();
    await page.getByLabel('快捷键功能').selectOption(action);
    await page.getByRole('button',{name:'完成快捷键修改',exact:true}).click();
    await expect(page.locator('.shortcut-message')).toContainText('快捷键已保存');
    const saved=await page.evaluate(()=>JSON.parse(localStorage.getItem('luma.state.v1')!).preferences.shortcuts[0]);
    expect(saved).toMatchObject({id:'binding',code:'KeyU',ctrl:true,action});expect(saved).not.toHaveProperty('itemId');expect(saved).not.toHaveProperty('workflowId');
    if(action==='project')expect(saved.projectId).toBe('p');else expect(saved).not.toHaveProperty('projectId');
  }
});
