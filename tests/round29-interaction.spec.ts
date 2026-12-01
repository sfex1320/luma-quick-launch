import {test,expect,type Page} from '@playwright/test';
import {browserFixture,fixtureState,enterSavedAction} from './action-fixture';
import {initialState} from '../src/data';

async function preview(page:Page,preferences:Record<string,unknown>){
 const state={...initialState,preferences:{...initialState.preferences,reducedMotion:true,...preferences}};
 await page.addInitScript(s=>localStorage.setItem('luma.state.v1',JSON.stringify(s)),state);
 await page.goto('/?section=appearance');
}

test('Delete removes only the selected connection and undo restores it',async({page})=>{
 await page.addInitScript(s=>localStorage.setItem('luma.state.v1',JSON.stringify(s)),{...fixtureState,actions:[{...fixtureState.actions[0],edges:[...fixtureState.actions[0].edges,{id:'se',source:'s',target:'e'}]}]});await page.goto('/?section=actions');await enterSavedAction(page);
 const edge=page.locator('.react-flow__edge[data-id="se"]');
 await edge.focus();await edge.press('Delete');
 await expect(edge).toHaveCount(0);await expect(page.locator('.react-flow__node')).toHaveCount(4);
 await page.getByRole('button',{name:'撤销',exact:true}).click();await expect(edge).toHaveCount(1);
 await edge.focus();await edge.press('Delete');await page.getByRole('button',{name:'保存动作',exact:true}).click();
 await expect.poll(()=>page.evaluate(()=>JSON.parse(localStorage.getItem('luma.state.v1')!).actions[0].edges.map((e:any)=>e.id))).toEqual(['sa','sd','ae','de']);
});

test('Delete in an inspector text field does not remove a selected connection',async({page})=>{
 await browserFixture(page);await page.goto('/?section=actions');await enterSavedAction(page);
 await page.locator('.react-flow__edge[data-id="sa"]').focus();
 await page.getByLabel('动作名称').fill('AB');await page.getByLabel('动作名称').press('Home');await page.getByLabel('动作名称').press('Delete');
 await expect(page.getByLabel('动作名称')).toHaveValue('B');await expect(page.locator('.react-flow__edge')).toHaveCount(4);
});

test('click preview toggles immediately and hover cannot reopen it',async({page})=>{
 await preview(page,{edgeActivationMode:'click',edgeCollapseMode:'click'});
 await page.getByRole('button',{name:'收起面板',exact:true}).click();
 await page.mouse.move(100,700);await page.locator('.dock-handle').hover();await page.waitForTimeout(600);await expect(page.locator('.dock-wrap')).toHaveCount(0);
 await page.getByRole('button',{name:'展开面板',exact:true}).click();await expect(page.locator('.dock-wrap')).toBeVisible();
 await page.mouse.move(100,700);await page.waitForTimeout(900);await expect(page.locator('.dock-wrap')).toBeVisible();
 await page.getByRole('button',{name:'收起面板',exact:true}).click();await expect(page.locator('.dock-wrap')).toHaveCount(0);
});

test('hover reveal and click collapse are independently applied in preview',async({page})=>{
 await preview(page,{edgeActivationMode:'hover',edgeCollapseMode:'click',hoverDelayMs:500});
 await page.getByRole('button',{name:'收起面板',exact:true}).click();await page.mouse.move(100,700);
 await page.locator('.dock-handle').hover();await page.waitForTimeout(200);expect(await page.locator('.dock-wrap').count()).toBe(0);
 await expect(page.locator('.dock-wrap')).toBeVisible();await page.mouse.move(100,700);await page.waitForTimeout(900);await expect(page.locator('.dock-wrap')).toBeVisible();
});

test('closing hover option prevents reversal and waits for pointer exit',async({page})=>{
 await preview(page,{edgeActivationMode:'hover',hoverReopensClosing:false,reducedMotion:false});
 const wrap=page.locator('.dock-wrap');await expect(wrap).toBeVisible();
 await expect.poll(()=>wrap.evaluate(e=>e.getAnimations().every(a=>a.playState==='finished'))).toBe(true);
 await page.getByRole('button',{name:'收起面板',exact:true}).click();
 await wrap.evaluate(e=>{const a=e.getAnimations()[0];a.pause();a.currentTime=100;e.dispatchEvent(new PointerEvent('pointermove',{bubbles:true,movementX:1,movementY:1}));});
 await expect(wrap).toHaveClass(/dock-closing/);
 await page.locator('.dock-handle').hover();await wrap.evaluate(e=>e.getAnimations()[0].finish());
 await page.waitForTimeout(600);await expect(wrap).toHaveCount(0);
 await page.mouse.move(100,700);await page.locator('.dock-handle').hover();await expect(wrap).toBeVisible();
});

test('shortcut preview ignores hover and offers an explicit shortcut demonstration',async({page})=>{
 await preview(page,{edgeActivationMode:'shortcut',edgeCollapseMode:'click'});
 await page.getByRole('button',{name:'收起面板',exact:true}).click();await page.mouse.move(100,700);
 await expect(page.locator('.dock-handle')).toBeDisabled();await page.waitForTimeout(600);await expect(page.locator('.dock-wrap')).toHaveCount(0);
 await page.getByRole('button',{name:'快捷键唤出预览',exact:true}).click();await expect(page.locator('.dock-wrap')).toBeVisible();
});

test('opening controls persist and immediately change the preview interaction',async({page})=>{
 await preview(page,{});await page.getByRole('button',{name:'打开与唤出',exact:true}).click();
 await page.getByLabel('入口唤出方式').selectOption('click');await page.getByLabel('收起方式',{exact:true}).selectOption('click');
 await page.getByText('更多唤出和收起选项',{exact:true}).click();
 await page.getByRole('checkbox',{name:'收回期间允许悬停重新展开',exact:true}).check();
 await expect.poll(()=>page.evaluate(()=>{const p=JSON.parse(localStorage.getItem('luma.state.v1')!).preferences;return [p.edgeActivationMode,p.edgeCollapseMode,p.hoverReopensClosing];})).toEqual(['click','click',true]);
 await page.getByRole('button',{name:'外观',exact:true}).click();
 await page.getByRole('button',{name:'收起面板',exact:true}).click();await page.mouse.move(100,700);await page.locator('.dock-handle').hover();await page.waitForTimeout(600);await expect(page.locator('.dock-wrap')).toHaveCount(0);
 await expect(page.locator('.dock-handle')).toHaveCSS('cursor',/data:image\/svg\+xml/);
 await page.screenshot({path:'docs/evidence/round29/opening-click-preview.png',fullPage:true});
});

test('changing collapse mode applies when returning to the appearance preview',async({page})=>{
 await preview(page,{edgeActivationMode:'click',edgeCollapseMode:'click'});await page.getByRole('button',{name:'打开与唤出',exact:true}).click();
 await page.getByLabel('收起方式',{exact:true}).selectOption('leave');await page.getByRole('button',{name:'外观',exact:true}).click();
 await page.locator('.dock').hover();await page.mouse.move(100,950);await expect(page.locator('.dock-wrap')).toHaveCount(0);
});

test('changed reveal delay keeps appearance preview collapse working',async({page})=>{
 await preview(page,{edgeCollapseMode:'leave'});await page.getByRole('button',{name:'打开与唤出',exact:true}).click();
 await page.getByLabel('悬停停稳时间').selectOption('500');await page.getByRole('button',{name:'外观',exact:true}).click();
 await page.locator('.dock').hover();await page.mouse.move(100,950);await expect(page.locator('.dock-wrap')).toHaveCount(0);
});

test('activation line stays available after changing collapse preferences',async({page})=>{
 await preview(page,{edgeActivationMode:'click',edgeCollapseMode:'click'});await page.getByRole('button',{name:'打开与唤出',exact:true}).click();
 await page.getByLabel('收起方式',{exact:true}).selectOption('leave');await page.getByRole('button',{name:'外观',exact:true}).click();
 await expect(page.locator('.dock-handle')).toBeVisible();await expect(page.locator('.dock-wrap')).toHaveCount(1);
});
