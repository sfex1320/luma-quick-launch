import {test,expect,type Page} from '@playwright/test';
import {fixtureState,nativeFixture,enterSavedAction} from './action-fixture';

const viewport={x:30,y:40,zoom:.8};
async function canvas(page:Page,savedViewport:typeof viewport|null=viewport){
 await page.addInitScript(s=>{if(!localStorage.getItem('luma.state.v1'))localStorage.setItem('luma.state.v1',JSON.stringify(s));},{...fixtureState,actions:[{...fixtureState.actions[0],...(savedViewport?{viewport:savedViewport}:{})}]});
 await page.goto('/?section=actions');await enterSavedAction(page);await expect(page.locator('.react-flow__node')).toHaveCount(4);
}
const visibleViewport=(page:Page)=>page.locator('.react-flow__viewport').evaluate(el=>{const m=new DOMMatrix(getComputedStyle(el).transform);return {x:m.m41,y:m.m42,zoom:m.a};});
const storedAction=(page:Page)=>page.evaluate(()=>JSON.parse(localStorage.getItem('luma.state.v1')!).actions[0]);
async function expectStoredViewport(page:Page,expected:typeof viewport){const actual=(await storedAction(page)).viewport;for(const key of ['x','y','zoom'] as const)expect(actual[key]).toBeCloseTo(expected[key],5);}
async function save(page:Page){await page.getByRole('button',{name:'保存动作',exact:true}).click();await expect(page.getByText(/已保存 · 修订/)).toBeVisible();}
async function saveNativeBaseline(page:Page){await page.getByLabel('动作名称').fill('确认过的基线');await save(page);}

test('absent viewport initializes fitted and clean without automatic undo history',async({page})=>{
 await canvas(page,null);await expect.poll(async()=>(await visibleViewport(page)).zoom).toBeGreaterThan(1);
 await expect(page.locator('.action-toolbar')).toContainText('已保存');await expect(page.getByRole('button',{name:'撤销',exact:true})).toBeDisabled();
 expect((await storedAction(page)).viewport).toBeUndefined();await save(page);expect((await storedAction(page)).viewport).toBeUndefined();
});

test('absent viewport undo redo restores visible baseline without clearing redo or becoming dirty',async({page})=>{
 await canvas(page,null);await expect.poll(async()=>(await visibleViewport(page)).zoom).toBeGreaterThan(1);const baseline=await visibleViewport(page);
 await page.getByRole('button',{name:'放大画布',exact:true}).click();await expect.poll(async()=>(await visibleViewport(page)).zoom).toBeGreaterThan(baseline.zoom);const zoomed=await visibleViewport(page);
 await page.getByRole('button',{name:'撤销',exact:true}).click();await expect.poll(()=>visibleViewport(page)).toEqual(baseline);
 await expect(page.getByRole('button',{name:'撤销',exact:true})).toBeDisabled();await expect(page.locator('.action-toolbar')).toContainText('已保存');await expect(page.getByRole('button',{name:'重做',exact:true})).toBeEnabled();
 await page.getByRole('button',{name:'重做',exact:true}).click();await expect.poll(()=>visibleViewport(page)).toEqual(zoomed);await expect(page.locator('.action-toolbar')).toContainText('有未保存变更');
 await page.getByRole('button',{name:'适合窗口',exact:true}).click();await expect.poll(()=>visibleViewport(page)).toEqual(baseline);
 await page.getByRole('button',{name:'撤销',exact:true}).click();await expect.poll(()=>visibleViewport(page)).toEqual(zoomed);
 await page.getByRole('button',{name:'撤销',exact:true}).click();await expect.poll(()=>visibleViewport(page)).toEqual(baseline);await expect(page.getByRole('button',{name:'撤销',exact:true})).toBeDisabled();
});

test('absent viewport reload same saved action stays clean without a restoration history entry',async({page})=>{
 await canvas(page,null);await expect.poll(async()=>(await visibleViewport(page)).zoom).toBeGreaterThan(1);const baseline=await visibleViewport(page);
 await page.getByRole('button',{name:'放大画布',exact:true}).click();await expect.poll(async()=>(await visibleViewport(page)).zoom).toBeGreaterThan(baseline.zoom);
 page.once('dialog',dialog=>dialog.accept());await page.getByRole('button',{name:'重新载入已保存动作',exact:true}).click();await expect.poll(()=>visibleViewport(page)).toEqual(baseline);
 await expect(page.locator('.action-toolbar')).toContainText('已保存');await expect(page.getByRole('button',{name:'撤销',exact:true})).toBeDisabled();await expect(page.getByRole('button',{name:'重做',exact:true})).toBeDisabled();
 await save(page);expect((await storedAction(page)).viewport).toBeUndefined();
});

test('new and template actions fit without an automatic history entry',async({page})=>{
 await page.goto('/?section=actions');await page.getByRole('button',{name:'新建动作',exact:true}).click();await page.getByRole('button',{name:'进阶',exact:true}).click();
 await expect.poll(async()=>(await visibleViewport(page)).zoom).toBeGreaterThan(1);await expect(page.getByRole('button',{name:'撤销',exact:true})).toBeDisabled();
 for(const name of ['依次打开三款软件','设计工作区']){
  await page.getByRole('button',{name:'从模板创建',exact:true}).click();await page.getByRole('menuitem',{name,exact:true}).click();await expect.poll(()=>visibleViewport(page)).not.toEqual({x:0,y:0,zoom:1});
  await expect(page.getByRole('button',{name:'撤销',exact:true})).toBeDisabled();await expect(page.getByRole('button',{name:'重做',exact:true})).toBeDisabled();
 }
});

for(const recovery of ['CAS rejection','missed acknowledgement','committed event'])test(`save waiter settles after ${recovery} with an unrelated remote preference`,async({page})=>{
 await nativeFixture(page);await page.goto('/?section=actions&mode=native');await enterSavedAction(page);await saveNativeBaseline(page);
 await page.evaluate(()=>(window as any).__holdSave=true);
 await page.getByLabel('动作名称').fill('已提交的动作');
 if(recovery==='committed event'){
  await page.evaluate(()=>{const h=window as any;const prior=h.__calls.filter((r:any)=>r.method==='app.saveState').at(-1).params.state;
   (Array.from(document.querySelectorAll('button')).find(b=>b.textContent==='保存并试运行') as HTMLButtonElement).click();
   h.__state({...prior,revision:prior.revision+2,preferences:{...prior.preferences,width:700},actions:[{...prior.actions[0],name:'已提交的动作'}]});
  });
 }else{
  await page.getByRole('button',{name:'保存并试运行',exact:true}).click();
  await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='app.saveState').length)).toBe(2);
  await page.evaluate(reject=>{const h=window as any;const intended=h.__calls.filter((r:any)=>r.method==='app.saveState').at(-1).params.state;
   h.__state({...intended,revision:intended.revision+2,preferences:{...intended.preferences,width:700}},false);if(reject)h.__rejectSave();
  },recovery==='CAS rejection');
 }
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='action.run').map((r:any)=>r.params)),{timeout:12000}).toEqual([{id:'flow'}]);
 await expect(page.getByRole('button',{name:'保存并试运行',exact:true})).toBeEnabled();
 expect(await page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='app.saveState').length)).toBe(recovery==='committed event'?1:2);
});

test('viewport undo redo and reload saved restore visible transform and persisted viewport',async({page})=>{
 await canvas(page);await expect.poll(()=>visibleViewport(page)).toEqual(viewport);
 await page.getByRole('button',{name:'放大画布',exact:true}).click();await expect.poll(async()=>(await visibleViewport(page)).zoom).toBeGreaterThan(.8);
 const zoomed=await visibleViewport(page);
 await page.getByRole('button',{name:'撤销',exact:true}).click();await expect.poll(()=>visibleViewport(page)).toEqual(viewport);
 await save(page);expect((await storedAction(page)).viewport).toEqual(viewport);
 await page.getByRole('button',{name:'重做',exact:true}).click();await expect.poll(()=>visibleViewport(page)).toEqual(zoomed);await save(page);await expectStoredViewport(page,zoomed);
 await page.getByRole('button',{name:'缩小画布',exact:true}).click();await expect.poll(async()=>(await visibleViewport(page)).zoom).toBeLessThan(zoomed.zoom);
 page.once('dialog',dialog=>dialog.accept());await page.getByRole('button',{name:'重新载入已保存动作',exact:true}).click();await expect.poll(()=>visibleViewport(page)).toEqual(zoomed);
 await save(page);await expectStoredViewport(page,zoomed);await expect(page.getByRole('button',{name:'撤销',exact:true})).toBeDisabled();
 const pane=(await page.locator('.react-flow__pane').boundingBox())!;
 await page.mouse.move(pane.x+pane.width-100,pane.y+pane.height-30);await page.mouse.down();await page.mouse.move(pane.x+pane.width-140,pane.y+pane.height-60,{steps:12});await page.mouse.up();
 await expect.poll(()=>visibleViewport(page)).not.toEqual(zoomed);await page.getByRole('button',{name:'撤销',exact:true}).click();
 await expect.poll(()=>visibleViewport(page)).toEqual(zoomed);await expect(page.getByRole('button',{name:'撤销',exact:true})).toBeDisabled();
});

test('recovered action with independent same-action edits settles without running a mismatched snapshot',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=actions&mode=native');await enterSavedAction(page);await saveNativeBaseline(page);await page.evaluate(()=>(window as any).__holdSave=true);
 await page.getByLabel('动作名称').fill('已提交的动作');await page.getByRole('button',{name:'保存并试运行',exact:true}).click();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='app.saveState').length)).toBe(2);
 await page.evaluate(()=>{const h=window as any;const intended=h.__calls.filter((r:any)=>r.method==='app.saveState').at(-1).params.state;
  h.__state({...intended,revision:intended.revision+2,actions:[{...intended.actions[0],description:'另一窗口修改描述'}]},false);h.__rejectSave();
 });
 await expect(page.getByRole('alert')).toContainText('保存确认与草稿不一致');await expect(page.getByRole('button',{name:'保存并试运行',exact:true})).toBeEnabled();
 expect(await page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='action.run').length)).toBe(0);
});

test('arrow movement persists, supports undo redo, and survives page reload',async({page})=>{
 await canvas(page);const node=page.locator('.react-flow__node[data-id="delay"]');await node.click();await node.focus();await node.press('ArrowRight');
 await expect(node).toHaveCSS('transform','matrix(1, 0, 0, 1, 235, 180)');await save(page);expect((await storedAction(page)).nodes.find((n:any)=>n.id==='delay').x).toBe(235);
 await page.getByRole('button',{name:'撤销',exact:true}).click();await expect(node).toHaveCSS('transform','matrix(1, 0, 0, 1, 230, 180)');
 await page.getByRole('button',{name:'重做',exact:true}).click();await save(page);await page.reload();await enterSavedAction(page);await expect(node).toHaveCSS('transform','matrix(1, 0, 0, 1, 235, 180)');
});

test('pointer drag remains one undo entry across multiple position updates',async({page})=>{
 await canvas(page);const node=page.locator('.react-flow__node[data-id="delay"]');const box=(await node.boundingBox())!;
 await page.mouse.move(box.x+50,box.y+30);await page.mouse.down();await page.mouse.move(box.x+110,box.y+70,{steps:12});await page.mouse.up();
 await expect(node).not.toHaveCSS('transform','matrix(1, 0, 0, 1, 230, 180)');await page.getByRole('button',{name:'撤销',exact:true}).click();
 await expect(node).toHaveCSS('transform','matrix(1, 0, 0, 1, 230, 180)');await expect(page.getByRole('button',{name:'撤销',exact:true})).toBeDisabled();
});

