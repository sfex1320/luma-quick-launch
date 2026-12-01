import {test,expect} from '@playwright/test';
import {nativeFixture,fixtureState} from './action-fixture';

for(const placement of ['taskbar-left','taskbar-right','taskbar-both'] as const){
 test(`legacy ${placement} keeps top toolbar and no retired settings`,async({page})=>{
  await nativeFixture(page);
  await page.goto('/?section=opening&mode=native');
  const preferences={...fixtureState.preferences,activationPlacement:placement,taskbarEntryName:'保留名称',taskbarEntryIcon:'simple' as const};
  await page.evaluate(s=>(window as any).__state(s),{...fixtureState,revision:2,preferences});
  await expect(page.getByLabel('入口位置',{exact:true})).toHaveCount(0);
  await expect(page.getByLabel('任务栏入口名称')).toHaveCount(0);
  await expect(page.getByRole('button',{name:'加入组件'})).toHaveCount(0);
  await page.getByLabel('打开后保持工具栏展开').check();
  await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='app.saveState').at(-1)?.params.state.preferences)).toMatchObject({activationPlacement:placement,taskbarEntryName:'保留名称',taskbarEntryIcon:'simple',keepOpenAfterLaunch:true});
  await page.goto('/?view=dock&mode=native');
  await page.evaluate(({s,preferences})=>{(window as any).__state({...s,revision:3,preferences});(window as any).__emit('window.visibility',{visible:true,placement:'bottom',anchorPercent:0});},{s:fixtureState,preferences});
  await expect(page.locator('.dock')).toBeVisible();
  await expect(page.locator('.dock-container')).toHaveAttribute('data-placement','top');
  expect((await page.locator('.dock').boundingBox())!.y).toBeLessThan(32);
  expect(await page.evaluate(()=>(window as any).__calls.some((r:any)=>r.method.startsWith('widget.')))).toBe(false);
 });
}

test('stale bottom event still reveals only the top toolbar',async({page})=>{
 await nativeFixture(page);await page.goto('/?view=dock&mode=native');
 await expect(page.locator('.dock')).toBeVisible();
 await page.evaluate(()=>(window as any).__emit('window.visibility',{visible:true,placement:'bottom',anchorPercent:100}));
 await expect(page.locator('.dock-container')).toHaveAttribute('data-placement','top');
});
