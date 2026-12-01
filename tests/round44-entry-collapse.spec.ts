import {test,expect,type Page} from '@playwright/test';
import {initialState} from '../src/data';
import {nativeFixture,fixtureState} from './action-fixture';
async function setup(page:Page,p:Record<string,unknown>={},section='opening'){
 await page.addInitScript(s=>{if(!localStorage.getItem('luma.state.v1'))localStorage.setItem('luma.state.v1',JSON.stringify(s));},{...initialState,preferences:{...initialState.preferences,reducedMotion:true,...p}});
 await page.goto('/?section='+section);
}
test('independent collapse settings persist and Appearance re-enables timed leave rule',async({page})=>{
 await setup(page,{edgeCollapseMode:'click'});
 await page.getByText('更多唤出和收起选项',{exact:true}).click();
 await expect(page.getByLabel('鼠标移出后收起',{exact:true})).not.toBeChecked();
 await expect(page.getByLabel('点击外部收起',{exact:true})).toBeChecked();
 await page.getByLabel('点击外部收起',{exact:true}).uncheck();await page.getByLabel('收起延时（毫秒）').fill('1200');
 await page.getByRole('button',{name:'外观',exact:true}).click();await expect(page.getByLabel('自动收起',{exact:true})).not.toBeChecked();await page.getByLabel('自动收起',{exact:true}).check();
 await page.getByRole('button',{name:'打开与唤出',exact:true}).click();await page.getByText('更多唤出和收起选项',{exact:true}).click();await expect(page.getByLabel('鼠标移出后收起',{exact:true})).toBeChecked();
 await expect.poll(()=>page.evaluate(()=>{const p=JSON.parse(localStorage.getItem('luma.state.v1')!).preferences;return [p.collapseOnOutsideClick,p.collapseDelayMs,p.autoHide,p.edgeCollapseMode];})).toEqual([false,1200,true,'leave']);
 await page.reload();await page.getByText('更多唤出和收起选项',{exact:true}).click();await expect(page.getByLabel('点击外部收起',{exact:true})).not.toBeChecked();await expect(page.getByLabel('收起延时（毫秒）')).toHaveValue('1200');
});
test('outside pointerdown collapses preview while blur and keyboard do not',async({page})=>{
 await setup(page,{autoHide:false},'appearance');await expect(page.locator('.dock-wrap')).toBeVisible();
 await page.evaluate(()=>window.dispatchEvent(new Event('blur')));await page.keyboard.press('a');await expect(page.locator('.dock-wrap')).toBeVisible();
 await page.getByRole('heading',{name:'偏好设置',exact:true}).dispatchEvent('pointerdown',{button:0});await expect(page.locator('.dock-wrap')).toHaveCount(0);
});
test('disabled outside rule preserves preview and timed delay remains independent',async({page})=>{
 await setup(page,{collapseOnOutsideClick:false,collapseDelayMs:1200},'appearance');
 await page.locator('.dock').hover();await page.mouse.move(100,950);await page.waitForTimeout(800);await expect(page.locator('.dock-wrap')).toBeVisible();await expect(page.locator('.dock-wrap')).toHaveCount(0);
});
test('appearance controls keep a live preview and can reveal it after explicit collapse',async({page})=>{
 await setup(page,{autoHide:false},'appearance');
 await page.getByRole('button',{name:'实色',exact:true}).click();await expect(page.locator('.dock')).toHaveClass(/material-solid/);
 await page.getByRole('button',{name:'收起面板',exact:true}).click();await expect(page.locator('.dock-wrap')).toHaveCount(0);
 await page.getByRole('button',{name:'强磨砂',exact:true}).click();await expect(page.locator('.dock')).toHaveClass(/material-frost/);
 await page.getByRole('heading',{name:'偏好设置',exact:true}).dispatchEvent('pointerdown',{button:0});await expect(page.locator('.dock-wrap')).toHaveCount(0);
});
test('native sync protects real dragging but not pending launch or keyboard',async({page})=>{
 await nativeFixture(page);await page.goto('/?view=dock&mode=native');await page.evaluate(s=>(window as any).__state({...s,revision:2,projects:s.projects.map(p=>({...p,workflowId:undefined,items:[p.items[0]]})),preferences:{...s.preferences,keepOpenAfterLaunch:true,autoHide:false}}),fixtureState);
 await page.evaluate(()=>(window as any).__holdOpen=true);await page.locator('.dock-project').first().click();await page.keyboard.press('a');await page.evaluate(()=>window.dispatchEvent(new CustomEvent('luma:context-menu',{detail:{open:true}})));
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='window.sync'&&r.params.interacting).at(-1)?.params.outsideClickProtected)).toBe(false);
 await page.evaluate(()=>window.dispatchEvent(new CustomEvent('luma:action-drag',{detail:{active:true,name:'owned test drag'}})));
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='window.sync').at(-1)?.params.outsideClickProtected)).toBe(true);
});
