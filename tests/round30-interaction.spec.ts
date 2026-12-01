import {test,expect,type Page} from '@playwright/test';
import {preferenceTab} from './settings-navigation';
import {browserFixture,fixtureState,enterSavedAction} from './action-fixture';

async function boxes(page:Page){return Promise.all(['已保存动作','新建动作','从模板创建'].map(name=>page.getByRole(name==='已保存动作'?'combobox':'button',{name,exact:true}).boundingBox()));}
test('action picker and creation controls share a row and equal height; template is a popover',async({page})=>{
 await browserFixture(page);await page.goto('/?section=actions');await enterSavedAction(page);
 const initial=await boxes(page);for(const b of initial){expect(b).not.toBeNull();expect(b!.height).toBeGreaterThanOrEqual(40);expect(Math.abs(b!.y-initial[0]!.y)).toBeLessThan(1);expect(Math.abs(b!.height-initial[0]!.height)).toBeLessThan(1);}
 await page.getByRole('button',{name:'从模板创建',exact:true}).click();await expect(page.getByRole('menu')).toBeVisible();expect(await boxes(page)).toEqual(initial);
 await page.getByRole('menuitem').first().press('Escape');await expect(page.getByRole('menu')).toHaveCount(0);await expect(page.getByRole('button',{name:'从模板创建',exact:true})).toBeFocused();
});
test('idle activation line can be hidden without disabling click or hover activation',async({page})=>{
 await browserFixture(page);await page.goto('/?section=opening');
 await page.getByText('更多唤出和收起选项',{exact:true}).click();
 await page.getByRole('checkbox',{name:'鼠标未悬停时隐藏激活线',exact:true}).check();
 await page.getByLabel('入口唤出方式').selectOption('click');await page.getByLabel('收起方式',{exact:true}).selectOption('click');
 await preferenceTab(page, '外观');
 await page.mouse.move(5,950);await expect(page.locator('.dock-handle')).toHaveCSS('opacity','0');
 await page.getByRole('button',{name:'收起面板',exact:true}).click();await expect(page.locator('.dock-wrap')).toHaveCount(0);
 await page.mouse.move(5,950);await page.locator('.dock-handle').hover();await expect(page.locator('.dock-handle')).toHaveCSS('opacity','1');
 await page.locator('.dock-handle').click();await expect(page.locator('.dock-wrap')).toBeVisible();
 await page.mouse.move(5,950);await expect(page.locator('.dock-handle')).toHaveCSS('opacity','0');
 await page.reload();await page.getByText('更多唤出和收起选项',{exact:true}).click();await expect(page.getByRole('checkbox',{name:'鼠标未悬停时隐藏激活线',exact:true})).toBeChecked();
});
test('whole saved action drag pins only on the explicit adding zone and never runs',async({page})=>{
 await page.addInitScript(s=>localStorage.setItem('luma.state.v1',JSON.stringify(s)),{...fixtureState,actions:[{...fixtureState.actions[0],pinned:false}]});await page.goto('/?section=actions');await enterSavedAction(page);
 await page.getByLabel('动作名称').fill('未保存名称');
 const source=page.getByRole('button',{name:'拖动已保存动作到顶部面板',exact:true});await expect(source).toBeEnabled();
 const data=await page.evaluateHandle(()=>new DataTransfer());await source.dispatchEvent('dragstart',{dataTransfer:data});
 const drop=page.getByRole('button',{name:'添加动作到顶部面板',exact:true});await expect(drop).toBeVisible();
 await drop.dispatchEvent('dragover',{dataTransfer:data});await drop.dispatchEvent('drop',{dataTransfer:data});
 await expect.poll(()=>page.evaluate(()=>{const s=JSON.parse(localStorage.getItem('luma.state.v1')!);return [s.actions.length,s.actions[0].name,s.projects[0].workflowId,s.actions[0].pinned];})).toEqual([1,'设计工作区','flow',true]);
 await source.dispatchEvent('dragstart',{dataTransfer:data});
 await page.getByRole('button',{name:'添加动作到顶部面板',exact:true}).dispatchEvent('drop',{dataTransfer:data});
 await page.getByRole('button',{name:'保存动作',exact:true}).click();
 await expect.poll(()=>page.evaluate(()=>JSON.parse(localStorage.getItem('luma.state.v1')!).actions[0].name)).toBe('未保存名称');
 await preferenceTab(page, '外观');
 await expect(page.getByRole('button',{name:'运行动作 未保存名称',exact:true})).toHaveCount(1);
 await expect(page.getByText('动作执行仅适用于', {exact:false})).toHaveCount(0);
});
test('narrow action picker uses two rows with paired equal-height creation controls',async({page})=>{
 await page.setViewportSize({width:600,height:1000});await browserFixture(page);await page.goto('/?section=actions');await enterSavedAction(page);
 const [picker,fresh,template]=await boxes(page);expect(picker!.y+picker!.height).toBeLessThan(fresh!.y);expect(Math.abs(fresh!.y-template!.y)).toBeLessThan(1);expect(Math.abs(fresh!.height-template!.height)).toBeLessThan(1);
});
test('new unsaved action cannot be dragged',async({page})=>{
 await browserFixture(page);await page.goto('/?section=actions');await enterSavedAction(page);await page.getByRole('button',{name:'新建动作',exact:true}).click();await page.getByRole('button',{name:'进阶',exact:true}).click();
 await expect(page.getByRole('button',{name:'拖动已保存动作到顶部面板',exact:true})).toBeDisabled();
});
