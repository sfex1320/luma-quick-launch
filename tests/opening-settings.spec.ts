import { test, expect } from '@playwright/test';
import {nativeFixture,fixtureState} from './action-fixture';
test('opening and history preferences persist independently', async ({page})=>{
 await page.goto('/?section=opening');
 await page.getByLabel('文件夹打开容器').selectOption('tab');
 await page.getByLabel('同一文件夹再次打开').selectOption('new');
 await page.getByLabel('软件再次打开').selectOption('new');
 await page.getByText('更多唤出和收起选项').click();
 await page.getByLabel('标签失败时').selectOption('window');
 await page.getByLabel('入口唤出方式').selectOption('click');
 await expect.poll(()=>page.evaluate(()=>JSON.parse(localStorage.getItem('luma.state.v1')||'{}').preferences?.edgeActivationMode)).toBe('click');
 await page.reload(); await expect(page.getByLabel('文件夹打开容器')).toHaveValue('tab');
 await page.getByRole('navigation',{name:'设置主导航'}).getByRole('button',{name:'快捷启动',exact:true}).click();
 await page.getByRole('button',{name:'最近项目',exact:true}).click();
 await page.getByLabel('启用最近项目').uncheck();
 await expect.poll(()=>page.evaluate(()=>JSON.parse(localStorage.getItem('luma.state.v1')||'{}').preferences?.historyEnabled)).toBe(false);
});
test('remote history disable hides list and preserves selected sources',async({page})=>{
 await nativeFixture(page);await page.goto('/?view=dock&mode=native');await expect(page.locator('.history-strip')).toBeVisible();
 await page.evaluate(s=>(window as any).__state({...s,revision:2,preferences:{...s.preferences,historyEnabled:false,historySources:[{projectId:'folders',itemId:'root'}]}}),fixtureState);await expect(page.locator('.history-strip')).toHaveCount(0);
 await page.evaluate(s=>(window as any).__state({...s,revision:3,preferences:{...s.preferences,historyEnabled:true,historySources:[{projectId:'folders',itemId:'root'}]}}),fixtureState);await expect(page.locator('.history-strip')).toBeVisible();
});

async function launchState(page:import('@playwright/test').Page,keep?:boolean){
 await nativeFixture(page);await page.goto('/?view=dock&mode=native');await expect(page.locator('.dock-project').first()).toBeVisible();
 await page.evaluate(({s,keep})=>(window as any).__state({...s,revision:2,actions:[],projects:s.projects.map(p=>({...p,workflowId:undefined,items:[p.items[0]]})),preferences:{...s.preferences,keepOpenAfterLaunch:keep,edgeCollapseMode:'click'}}),{s:fixtureState,keep});
}
test('continuous launch keeps first and second targets available',async({page})=>{
 await launchState(page,true);
 await page.locator('.dock-project').first().click();await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='shell.openItem').length)).toBe(1);
 await expect(page.locator('.dock')).toBeVisible();await page.locator('.dock-project').nth(1).click();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='shell.openItem').length)).toBe(2);await expect(page.locator('.dock')).toBeVisible();
});
test('default launch collapses while failed launch stays expanded',async({page})=>{
 await launchState(page);await page.evaluate(()=>(window as any).__openResult={accepted:false});
 await page.locator('.dock-project').first().click();await expect(page.locator('.dock')).toBeVisible();
 await page.evaluate(()=>(window as any).__openResult={accepted:true});await page.locator('.dock-project').first().click();await expect(page.locator('.dock')).not.toBeVisible();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='window.sync'&&!r.params.expanded).at(-1)?.params.collapseReason)).toBe('launch');
});
test('continuous launch setting remains without placement controls',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=opening&mode=native');await page.getByLabel('打开后保持工具栏展开').check();
 await expect(page.getByLabel('收起方式', {exact:true})).toBeVisible();await expect(page.getByLabel('打开后保持工具栏展开')).toBeChecked();await expect(page.getByLabel('入口位置',{exact:true})).toHaveCount(0);
});

test('async launch completion uses the latest keep-open preference',async({page})=>{
 await launchState(page,false);await page.evaluate(()=>(window as any).__holdOpen=true);await page.locator('.dock-project').first().click();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='shell.openItem').length)).toBe(1);
 await page.evaluate(s=>(window as any).__state({...s,revision:3,preferences:{...s.preferences,keepOpenAfterLaunch:true,edgeCollapseMode:'click'}}),fixtureState);
 await page.evaluate(()=>(window as any).__replyOpen());await page.waitForTimeout(600);await expect(page.locator('.dock')).toBeVisible();
 expect(await page.evaluate(()=>(window as any).__calls.some((r:any)=>r.method==='window.sync'&&r.params.collapseReason==='launch'))).toBe(false);
});

test('pending launch temporarily protects native leave collapse and clears on completion',async({page})=>{
 await launchState(page,true);await page.evaluate(()=>(window as any).__holdOpen=true);await page.locator('.dock-project').first().click();await page.mouse.move(10,800);
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='window.sync').at(-1)?.params.interacting)).toBe(true);
 await page.evaluate(()=>(window as any).__replyOpen());
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='window.sync').at(-1)?.params.interacting)).toBe(false);
});

test('continuous opening preserves the current group menu',async({page})=>{
 await nativeFixture(page);await page.goto('/?view=dock&mode=native');await expect(page.locator('.dock-project').first()).toBeVisible();
 await page.evaluate(s=>(window as any).__state({...s,revision:2,preferences:{...s.preferences,keepOpenAfterLaunch:true,edgeCollapseMode:'click'}}),fixtureState);
 await page.locator('.dock-project').first().press('ArrowDown');await expect(page.getByLabel('设计工具 组内入口')).toBeVisible();
 await page.locator('.stack-item[data-item-id="ps"]').click();await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='shell.openItem').length)).toBe(1);
 await expect(page.getByLabel('设计工具 组内入口')).toBeVisible();await page.locator('.stack-item[data-item-id="f"]').click();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='shell.openItem').length)).toBe(2);await expect(page.getByLabel('设计工具 组内入口')).toBeVisible();
});

async function historyFixture(page:import('@playwright/test').Page,keep?:boolean){
 await launchState(page,keep);await expect(page.locator('.history-strip')).toBeVisible();
 await page.evaluate(()=>(window as any).__emit('history.changed',{entries:[{id:'h1',name:'报告.docx',directory:'文档',change:'modified',time:'2026-10-03T12:00:00Z',sourceKey:'folders/root'}]}));
 await expect(page.locator('.history-chip')).toBeVisible();
}
test('history default accepted launch collapses',async({page})=>{
 await historyFixture(page);await page.locator('.history-chip').click();await expect(page.locator('.dock')).not.toBeVisible();
});
test('history keep-open context launches retain the strip',async({page})=>{
 await historyFixture(page,true);
 for(const label of ['打开','打开文件目录']){await page.locator('.history-chip').click({button:'right'});await page.getByRole('menuitem',{name:label,exact:true}).click();await expect(page.locator('.dock')).toBeVisible();}
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='history.open').map((r:any)=>r.params.target))).toEqual(['file','folder']);
});
test('history rejected and failed launches preserve errors and release protection',async({page})=>{
 await historyFixture(page,false);await page.evaluate(()=>(window as any).__historyResult={accepted:false});await page.locator('.history-chip').click();
 await expect(page.getByRole('alert')).toHaveText('系统未接受打开请求');await expect(page.locator('.dock')).toBeVisible();
 await page.evaluate(()=>(window as any).__historyError='历史入口失效');await page.locator('.history-chip').click();await page.mouse.move(10,800);
 await expect(page.getByRole('alert')).toHaveText('历史入口失效');await expect(page.locator('.dock')).toBeVisible();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='window.sync').at(-1)?.params.interacting)).toBe(false);
});
test('held history launch uses latest policy and temporary interaction protection',async({page})=>{
 await historyFixture(page,false);await page.evaluate(()=>(window as any).__holdHistory=true);await page.locator('.history-chip').click();await page.mouse.move(10,800);
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='window.sync').at(-1)?.params.interacting)).toBe(true);
 await page.evaluate(s=>(window as any).__state({...s,revision:4,preferences:{...s.preferences,keepOpenAfterLaunch:true,edgeCollapseMode:'click'}}),fixtureState);
 await page.evaluate(()=>(window as any).__replyHistory());await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='window.sync').at(-1)?.params.interacting)).toBe(false);
 await expect(page.locator('.dock')).toBeVisible();
});
