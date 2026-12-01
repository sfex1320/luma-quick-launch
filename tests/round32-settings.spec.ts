import {test,expect} from '@playwright/test';
import {fixtureAction,fixtureState,nativeFixture} from './action-fixture';
import { launchTab, preferenceTab } from './settings-navigation';

test('opening settings omit the duplicate preview while appearance still previews live changes',async({page})=>{
 await page.goto('/?section=opening');
 await expect(page.getByText('唤出与收起预览')).toHaveCount(0);
 await expect(page.getByLabel('文件夹打开容器')).toHaveValue('tab');
 await expect(page.getByLabel('同一文件夹再次打开')).toHaveValue('reuse');
 await page.getByRole('button',{name:'外观',exact:true}).click();
 await expect(page.getByText('实时预览')).toBeVisible();
 await page.getByRole('slider',{name:'面板高度'}).focus();await page.keyboard.press('End');
 await expect(page.locator('.cp-card-foot')).toContainText('高度 160px');
});

test('appearance preview reflects size, material, theme and submenu layout',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=appearance&mode=native');
 const dock=page.getByRole('navigation',{name:'快捷启动面板'});
 await expect(dock).toHaveClass(/material-frost/);
 await page.getByRole('slider',{name:'面板高度'}).focus();await page.keyboard.press('End');
 await expect.poll(()=>dock.evaluate(element=>Math.round(element.getBoundingClientRect().height))).toBe(160);
 await page.getByRole('button',{name:'实色',exact:true}).click();await expect(dock).toHaveClass(/material-solid/);
 await page.getByRole('button',{name:'深色模式'}).click();await expect.poll(()=>page.evaluate(()=>document.documentElement.dataset.theme)).toBe('dark');
 await dock.getByRole('button',{name:/打开 设计工具/}).click({button:'right'});
 await page.getByText('进入子菜单',{exact:true}).click();
 await expect(page.locator('.stack-items')).toBeVisible();
 await page.getByLabel('子菜单显示方式').selectOption('list');
 await expect(page.locator('.stack-items')).toHaveClass(/view-list/);
});

test('saved actions form four cards per row and back retains the unsaved detail draft',async({page})=>{
 await page.setViewportSize({width:1180,height:850});
 const actions=Array.from({length:5},(_,i)=>({...fixtureAction,id:`flow-${i}`,name:`动作 ${i+1}`}));
 await page.addInitScript(s=>localStorage.setItem('luma.state.v1',JSON.stringify(s)),{...fixtureState,actions,projects:fixtureState.projects.map(project=>({...project,workflowId:undefined}))});
 await page.goto('/?section=actions');
 const cards=page.locator('.action-card');await expect(cards).toHaveCount(5);
 const boxes=await cards.evaluateAll(items=>items.map(item=>{const r=item.getBoundingClientRect();return {x:r.x,y:r.y};}));
 expect(new Set(boxes.slice(0,4).map(box=>box.y)).size).toBe(1);
 expect(boxes[4].y).toBeGreaterThan(boxes[0].y);
 await page.getByRole('button',{name:'编辑动作 动作 1'}).click();
 await page.getByLabel('动作名称').fill('未保存的名称');
 await page.getByRole('button',{name:'返回动作列表'}).click();
 await expect(page.getByRole('button',{name:'编辑动作 动作 1'})).toContainText('未保存');
 await page.getByRole('button',{name:'编辑动作 动作 1'}).click();
 await expect(page.getByLabel('动作名称')).toHaveValue('未保存的名称');
 await expect(page.getByLabel('动作画布')).toBeVisible();
});

test('success notices default off, opt in, and errors remain visible',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=opening&mode=native');
 await page.getByText('更多唤出和收起选项',{exact:true}).click();
 await expect(page.getByLabel('显示成功与已请求提示')).not.toBeChecked();
 await launchTab(page, '浮岛预览');
 await page.locator('.dock-project').first().click();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((call:any)=>call.method==='shell.openItem').length)).toBe(1);
 await expect(page.locator('.toast')).toHaveCount(0);
 await preferenceTab(page, '打开与唤出');
 await page.getByText('更多唤出和收起选项',{exact:true}).click();
 await page.getByLabel('显示成功与已请求提示').check();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((call:any)=>call.method==='app.saveState').at(-1)?.params.state.preferences.showSuccessNotices)).toBe(true);
 await expect(page.locator('.cp-footer')).toHaveCount(0);
 await launchTab(page, '浮岛预览');
 await page.locator('.dock-project').first().click();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((call:any)=>call.method==='shell.openItem').length)).toBe(2);
 await expect(page.locator('.toast[role=status]')).toContainText('已请求打开');
 await preferenceTab(page, '打开与唤出');
 await page.getByText('更多唤出和收起选项',{exact:true}).click();
 await page.getByLabel('显示成功与已请求提示').uncheck();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((call:any)=>call.method==='app.saveState').at(-1)?.params.state.preferences.showSuccessNotices)).toBe(false);
 await expect(page.locator('.cp-footer')).toHaveCount(0);
 await page.evaluate(()=>(window as any).__openResult={accepted:false});
 await launchTab(page, '浮岛预览');
 await page.locator('.dock-project').first().click();
 await expect(page.locator('.toast[role=alert]')).toContainText('系统未接受启动请求');
});

test('app target picker uses its dedicated method and leaves ordinary file picker separate',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=actions&mode=native');
 await page.getByRole('button',{name:'编辑动作 设计工作区'}).click();
 await page.locator('.react-flow__node[data-id="app"]').click();
 await page.evaluate(()=>(window as any).__pickedFiles=[{name:'已验证软件',kind:'app',path:'C:\\ActionFixture\\Verified.exe'}]);
 await page.getByRole('button',{name:'选择自定义目标…',exact:true}).click();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.some((call:any)=>call.method==='action.pickFiles'))).toBe(true);
 await expect(page.getByLabel('动作目标')).toContainText('已验证软件');
});

test('external software drop adds a private unsaved step through native additional objects',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=actions&mode=native');
 await page.getByRole('button',{name:'编辑动作 设计工作区'}).click();
 await page.evaluate(()=>(window as any).__pickedFiles=[{name:'拖入软件',kind:'app',path:'C:\\ActionFixture\\Dropped.exe'}]);
 await page.locator('.action-external-drop').evaluate(target=>{
  const transfer=new DataTransfer();transfer.items.add(new File(['fixture'],'Dropped.exe'));
  target.dispatchEvent(new DragEvent('dragover',{bubbles:true,cancelable:true,dataTransfer:transfer}));
  target.dispatchEvent(new DragEvent('drop',{bubbles:true,cancelable:true,dataTransfer:transfer}));
 });
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.some((call:any)=>call.method==='action.resolveDrop'))).toBe(true);
 await expect.poll(()=>page.evaluate(()=>(window as any).__droppedFiles)).toEqual(['Dropped.exe']);
 await expect(page.locator('.react-flow__node')).toHaveCount(5);
 await expect(page.locator('.react-flow__node').filter({hasText:'拖入软件'})).toBeVisible();
 expect(await page.evaluate(()=>(window as any).__calls.some((call:any)=>call.method==='app.saveState'||call.method==='action.run'))).toBe(false);
});
