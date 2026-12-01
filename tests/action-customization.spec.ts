import {test,expect} from '@playwright/test';
import {readFile} from 'node:fs/promises';
import {nativeFixture,browserFixture,enterSavedAction} from './action-fixture';
test('custom target and per-step delay export/import without changing public launchers or running',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=actions&mode=native');await enterSavedAction(page);
 await page.locator('.react-flow__node[data-id="app"]').click();
 await page.evaluate(()=>(window as any).__pickedFiles=[{name:'独立软件',kind:'app',path:'C:\\Private\\App.exe'}]);
 await page.getByRole('button',{name:'选择自定义目标…',exact:true}).click();
 await page.getByLabel('执行前延迟（秒）').fill('1.2');
 await expect(page.locator('.react-flow__node[data-id="app"]')).toContainText('等待 1.2 秒');
 const pending=page.waitForEvent('download');await page.getByRole('button',{name:'导出此动作',exact:true}).click();const download=await pending;
 const portable=JSON.parse(await readFile((await download.path())!,'utf8'));expect(portable.format).toBe('luma-action');expect(portable.action.customTargets).toHaveLength(1);expect(portable.action.nodes.find((n:any)=>n.id==='app').beforeDelayMs).toBe(1200);expect(JSON.stringify(portable)).not.toContain('设计稿');
 await page.getByRole('button',{name:'保存动作',exact:true}).click();await expect(page.getByRole('status')).toContainText('已保存');
 const saved=await page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='app.saveState').at(-1).params.state);expect(saved.projects.flatMap((p:any)=>p.items).some((i:any)=>i.name==='独立软件')).toBe(false);
 await page.locator('input[type=file]').last().setInputFiles({name:'saved-action.json',mimeType:'application/json',buffer:Buffer.from(JSON.stringify(portable))});await expect(page.getByRole('status')).toContainText('新动作草稿');
 await expect(page.getByLabel('显示独立动作按钮')).not.toBeChecked();
 await page.getByRole('button',{name:'保存动作',exact:true}).click();await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='app.saveState').at(-1).params.state.actions.length)).toBe(2);
 expect(await page.evaluate(()=>(window as any).__calls.some((r:any)=>r.method==='action.run'))).toBe(false);
});
test('running feedback appears before the canvas and invalid delay cannot be saved',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=actions&mode=native');await enterSavedAction(page);await page.getByRole('button',{name:'保存并试运行',exact:true}).click();await expect(page.getByLabel('动作运行结果')).toContainText('运行中');
 const result=(await page.getByLabel('动作运行结果').boundingBox())!,canvas=(await page.getByLabel('动作画布').boundingBox())!;expect(result.y).toBeLessThan(canvas.y);
 await page.locator('.react-flow__node[data-id="app"]').click();await page.getByLabel('执行前延迟（秒）').fill('601');await page.getByRole('button',{name:'保存动作',exact:true}).click();await expect(page.getByRole('alert')).toBeVisible();
});
test('new action exposes independent target and delay controls',async({page})=>{
 await browserFixture(page);await page.goto('/?section=actions');await page.getByRole('button',{name:'新建动作',exact:true}).click();await page.getByRole('button',{name:'进阶',exact:true}).click();await page.getByRole('button',{name:'＋ 打开软件',exact:true}).click();await expect(page.getByRole('button',{name:'选择自定义目标…',exact:true})).toBeVisible();await expect(page.getByLabel('执行前延迟（秒）')).toBeVisible();
});
test('reading an action import excludes concurrent saves and creates a saveable draft',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=actions&mode=native');await enterSavedAction(page);
 await page.evaluate(()=>{const original=File.prototype.text;File.prototype.text=function(){const file=this;return new Promise(resolve=>{(window as any).__finishImport=()=>original.call(file).then(resolve);});};});
 const action={id:'imported',name:'导入草稿',description:'',color:'mint',pinned:false,customTargets:[],nodes:[{id:'s',kind:'start',x:0,y:0},{id:'e',kind:'end',x:200,y:0}],edges:[{id:'se',source:'s',target:'e'}]};
 await page.locator('input[type=file]').last().setInputFiles({name:'action.json',mimeType:'application/json',buffer:Buffer.from(JSON.stringify({format:'luma-action',minimumVersion:'0.5.3',action}))});
 await expect(page.getByRole('button',{name:'保存动作',exact:true})).toBeDisabled();
 await page.evaluate(()=>(window as any).__finishImport());await expect(page.getByRole('status')).toContainText('新动作草稿');await page.getByRole('button',{name:'保存动作',exact:true}).click();await expect(page.getByRole('status')).toContainText('已保存');
});
