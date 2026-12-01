import { test, expect } from '@playwright/test';
import { browserFixture, nativeFixture, fixtureState, enterSavedAction } from './action-fixture';
test('create/save an action, show pinned button, and never simulate execution',async({page})=>{
 await page.goto('/?section=actions');
 await page.getByRole('button',{name:'新建动作',exact:true}).click();
 await page.getByLabel('动作名称').fill('工作区');
 await page.getByLabel('从快捷项添加').selectOption({index:1});
 await page.getByLabel('固定到浮岛').check();
 await page.getByRole('button',{name:'保存动作',exact:true}).click();
 await expect.poll(()=>page.evaluate(()=>JSON.parse(localStorage.getItem('luma.state.v1')||'{}').actions?.[0]?.name)).toBe('工作区');
 await page.getByRole('button',{name:'试运行',exact:true}).click();
 await expect(page.getByRole('alert')).toContainText('桌面');
 await page.reload();await enterSavedAction(page,'工作区');await expect(page.getByLabel('动作名称')).toHaveValue('工作区');
 await page.goto('/?view=dock'); await expect(page.getByRole('button',{name:'运行动作 工作区',exact:true})).toBeVisible();
});

test('waits for actual save acknowledgement before sending only saved action ID',async({page})=>{
 await nativeFixture(page,true);await page.goto('/?section=actions&mode=native');await enterSavedAction(page);
 await page.getByLabel('动作名称').fill('改名后运行');await page.getByRole('button',{name:'保存并试运行',exact:true}).click();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='app.saveState').length)).toBe(1);
 expect(await page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='action.run').length)).toBe(0);
 await page.evaluate(()=>(window as any).__replySave());
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='action.run').map((r:any)=>r.params))).toEqual([{id:'flow'}]);
 await expect(page.getByLabel('动作运行结果')).toContainText('运行中');
});

test('retains conflict draft and never executes it',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=actions&mode=native');await enterSavedAction(page);await page.getByLabel('动作名称').fill('我的草稿');
 await page.evaluate(s=>(window as any).__state({...s,revision:2,actions:[{...s.actions[0],name:'另一窗口'}]}),fixtureState);
 await page.getByRole('button',{name:'保存并试运行',exact:true}).click();
 await expect(page.getByRole('alert')).toContainText('另一窗口');await expect(page.getByLabel('动作名称')).toHaveValue('我的草稿');
 expect(await page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='action.run').length)).toBe(0);
});

test('save-run joins a pending identical save instead of waiting forever',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=actions&mode=native');await enterSavedAction(page);await page.getByLabel('动作名称').fill('确认过的基线');await page.getByRole('button',{name:'保存动作',exact:true}).click();await expect(page.getByText(/已保存 · 修订/)).toBeVisible();
 await page.evaluate(()=>(window as any).__holdSave=true);await page.getByText('连线与按钮绑定',{exact:true}).click();await page.getByLabel('点击动作 设计工具').selectOption('');
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='app.saveState').length)).toBe(2);
 await page.getByRole('button',{name:'保存并试运行',exact:true}).click();await page.evaluate(()=>(window as any).__replySave());
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='action.run').length)).toBe(1);
});

test('new run low serial survives old events; reconnect refresh and cancel use run ID',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=actions&mode=native');await enterSavedAction(page);
 const older={runId:'old',actionId:'flow',name:'旧运行',status:'completed',serial:50,nodes:[{nodeId:'app',status:'completed',message:'已接受但未核验',verified:false}],startedAt:'2026-09-30T10:00:00Z',finishedAt:null};
 const newer={...older,runId:'new',name:'新运行',status:'running',serial:1,startedAt:'2026-09-30T10:01:00Z'};
 await page.evaluate(({a,b})=>{const h=window as any;h.__emit('action.changed',a);h.__emit('action.changed',b);h.__emit('action.changed',a);h.__runs.new=b;},{a:older,b:newer});
 await expect(page.getByLabel('动作运行结果')).toContainText('新运行');await expect(page.getByLabel('动作运行结果')).toContainText('结果未核验');
 await page.screenshot({path:'docs/evidence/round30/actions-runtime-protocol-fixture.png',fullPage:true});
 await page.getByRole('navigation',{name:'设置主导航'}).getByRole('button',{name:'偏好设置',exact:true}).click();await page.getByRole('button',{name:'动作',exact:true}).click();
 await page.evaluate(()=>{const h=window as any;h.__runs.new={...h.__runs.new,serial:2,nodes:[{nodeId:'app',status:'running',message:'重新连接查询结果',verified:false}]};window.dispatchEvent(new Event('focus'));});await expect(page.getByLabel('动作运行结果')).toContainText('重新连接查询结果');
 await page.getByRole('button',{name:'停止动作',exact:true}).click();await expect(page.getByLabel('动作运行结果')).toContainText('已停止');
 expect(await page.evaluate(()=>(window as any).__calls.find((r:any)=>r.method==='action.cancel').params)).toEqual({runId:'new'});
});

test('connections may branch and join but a cycle cannot be saved',async({page})=>{
 await browserFixture(page);await page.goto('/?section=actions');await enterSavedAction(page);
 const connect=async(a:string,b:string)=>{const from=(await page.locator(`.react-flow__node[data-id="${a}"] .source`).boundingBox())!,to=(await page.locator(`.react-flow__node[data-id="${b}"] .target`).boundingBox())!;await page.mouse.move(from.x+from.width/2,from.y+from.height/2);await page.mouse.down();await page.mouse.move(to.x+to.width/2,to.y+to.height/2,{steps:8});await page.mouse.up();};
 await connect('app','delay');await connect('delay','app');await page.getByRole('button',{name:'保存动作',exact:true}).click();await expect(page.getByRole('alert')).toContainText('循环');expect(await page.evaluate(()=>JSON.parse(localStorage.getItem('luma.state.v1')!).actions[0].edges.length)).toBe(4);
});

test('folder-source preview explicitly labels truncation and extension filter',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=actions&mode=native');await enterSavedAction(page);await page.locator('.react-flow__node').filter({hasText:'设计软件'}).click();await page.getByRole('button',{name:'＋ 用软件打开文件',exact:true}).click();await page.getByLabel('目标软件').selectOption('["apps","ps"]');await page.getByLabel('文件来源').selectOption('folder');await page.getByLabel('来源文件夹').selectOption('["folders","root"]');await page.getByRole('textbox',{name:'扩展名筛选',exact:true}).fill('PNG, JPG');await page.getByRole('button',{name:'预览匹配文件',exact:true}).click();await expect(page.getByText(/预览不完整（目录超过 200 项）/)).toBeVisible();await expect(page.getByRole('textbox',{name:'扩展名筛选',exact:true})).toHaveValue('.png, .jpg');
 await page.getByRole('button',{name:'保存动作',exact:true}).click();await expect(page.getByText(/已保存 · 修订/)).toBeVisible();
});

test('removing an independent button keeps its workflow available',async({page})=>{
 await browserFixture(page);await page.goto('/?view=dock');await page.getByRole('button',{name:'整理图标',exact:true}).click();await page.getByRole('button',{name:'移除动作按钮 设计工作区',exact:true}).click();await expect.poll(()=>page.evaluate(()=>{const actions=JSON.parse(localStorage.getItem('luma.state.v1')!).actions;return [actions.length,actions[0].pinned];})).toEqual([1,false]);await expect(page.getByRole('button',{name:'运行动作 设计工作区',exact:true})).toHaveCount(0);
});

test('primary bound button runs workflow while explicit original and inner items retain original flag',async({page})=>{
 await nativeFixture(page);await page.goto('/?view=dock&mode=native');const tile=page.getByRole('button',{name:'打开 设计工具 主目录，长按展开堆叠',exact:true});await tile.click();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='shell.openItem').map((r:any)=>r.params))).toContainEqual({projectId:'apps',itemId:'ps',original:false});
 await page.evaluate(()=>(window as any).__emit('window.visibility',{visible:true,visibilityId:2}));await tile.click({button:'right'});await page.getByText('打开原入口',{exact:true}).click();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='shell.openItem').map((r:any)=>r.params))).toContainEqual({projectId:'apps',itemId:'ps',original:true});
 await page.evaluate(()=>(window as any).__emit('window.visibility',{visible:true,visibilityId:3}));await tile.click({button:'right'});await page.getByText('进入子菜单',{exact:true}).click();
 await page.getByLabel('设计工具 组内入口').getByText('设计稿',{exact:true}).click();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='shell.openItem').map((r:any)=>r.params))).toContainEqual({projectId:'apps',itemId:'f',original:true});
});

test('canvas insertion, undo and text-field Delete preserve intended edits',async({page})=>{
 await browserFixture(page);await page.goto('/?section=actions');await enterSavedAction(page);await page.locator('.react-flow__node').filter({hasText:'等待'}).click();
 await page.getByLabel('等待秒数').fill('2.5');await page.getByRole('button',{name:'保存动作',exact:true}).click();
 await expect.poll(()=>page.evaluate(()=>JSON.parse(localStorage.getItem('luma.state.v1')!).actions[0].nodes.find((n:any)=>n.id==='delay').delayMs)).toBe(2500);
 await page.getByRole('button',{name:'＋ 等待',exact:true}).click();await page.getByRole('button',{name:'撤销',exact:true}).click();await expect(page.locator('.react-flow__node')).toHaveCount(4);
 await page.getByLabel('动作名称').focus();await page.keyboard.press('Delete');await expect(page.locator('.react-flow__node')).toHaveCount(4);
});

test('dragged step position is saved and canvas zoom remains available',async({page})=>{
 await browserFixture(page);await page.goto('/?section=actions');await enterSavedAction(page);const node=page.locator('.react-flow__node[data-id="delay"]');const box=(await node.boundingBox())!;await page.mouse.move(box.x+50,box.y+30);await page.mouse.down();await page.mouse.move(box.x+100,box.y+70,{steps:6});await page.mouse.up();await page.getByRole('button',{name:'保存动作',exact:true}).click();
 await expect.poll(()=>page.evaluate(()=>JSON.parse(localStorage.getItem('luma.state.v1')!).actions[0].nodes.find((n:any)=>n.id==='delay').x)).toBeGreaterThan(250);await page.getByRole('button',{name:'放大画布',exact:true}).click();await page.getByRole('button',{name:'适合窗口',exact:true}).click();
});

test('native custom picker keeps private draft targets until explicit save acknowledgement',async({page})=>{
 await nativeFixture(page,true);await page.goto('/?section=actions&mode=native');await enterSavedAction(page);await page.locator('.react-flow__node').filter({hasText:'设计软件'}).click();await page.evaluate(()=>(window as any).__pickedFiles=[{name:'新增软件',path:'C:\\ActionFixture\\NewApp.exe',kind:'app'}]);await page.getByRole('button',{name:'选择自定义目标…',exact:true}).click();
 await expect(page.getByLabel('动作目标')).not.toHaveValue('["apps","ps"]');expect(await page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='app.saveState').length)).toBe(0);
 await page.getByRole('button',{name:'保存动作',exact:true}).click();await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='app.saveState').length)).toBe(1);
 const sent=await page.evaluate(()=>(window as any).__calls.find((r:any)=>r.method==='app.saveState').params.state);expect(sent.projects.flatMap((p:any)=>p.items).some((i:any)=>i.name==='新增软件')).toBe(false);expect(sent.actions[0].customTargets[0].name).toBe('新增软件');await page.evaluate(()=>(window as any).__replySave());await expect(page.getByRole('status')).toContainText('已保存');expect(await page.evaluate(()=>(window as any).__calls.some((r:any)=>r.method==='action.run'))).toBe(false);
});

test('root runtime captures a run while the lazy editor is absent and drops expired IDs on restart',async({page})=>{
 await nativeFixture(page);await page.goto('/?section=projects&mode=native');await expect(page.getByRole('heading',{name:'快捷启动',exact:true})).toBeVisible();
 await page.evaluate(()=>{const h=window as any;h.__runs.background={runId:'background',actionId:'flow',name:'后台运行协议夹具',status:'running',serial:1,nodes:[{nodeId:'delay',status:'running',message:'等待中',verified:false}],startedAt:'2026-09-30T13:00:00Z',finishedAt:null};h.__emit('action.changed',h.__runs.background);});
 await page.getByRole('button',{name:'动作',exact:true}).click();await expect(page.getByLabel('动作运行结果')).toContainText('后台运行协议夹具');await page.reload();await expect.poll(()=>page.evaluate(()=>localStorage.getItem('luma.latestActionRun'))).toBeNull();await expect(page.getByLabel('动作运行结果')).toHaveCount(0);
});

test('incomplete templates cannot save or run',async({page})=>{
 await page.goto('/?section=actions');await page.getByRole('button',{name:'从模板创建',exact:true}).click();await page.getByRole('menuitem',{name:'依次打开三款软件',exact:true}).click();await page.getByRole('button',{name:'保存并试运行',exact:true}).click();await expect(page.getByRole('alert')).toContainText('保存入口');expect(await page.evaluate(()=>JSON.parse(localStorage.getItem('luma.state.v1')||'{}').actions)).toBeUndefined();
});

test('workflow shortcut binding and deletion clear bindings atomically',async({page})=>{
 await browserFixture(page);await page.goto('/?section=shortcuts');await page.getByLabel('快捷键功能').selectOption('workflow');await page.getByLabel('快捷键动作').selectOption('flow');await page.getByLabel('录制快捷键').focus();await page.getByLabel('录制快捷键').press('Control+Shift+KeyJ');await page.getByRole('button',{name:'添加快捷键',exact:true}).click();
 await expect.poll(()=>page.evaluate(()=>JSON.parse(localStorage.getItem('luma.state.v1')!).preferences.shortcuts?.[0]?.workflowId)).toBe('flow');
 await page.getByRole('button',{name:'动作',exact:true}).click();await enterSavedAction(page);page.on('dialog',d=>d.accept());await page.getByRole('button',{name:'删除动作…',exact:true}).click();await expect.poll(()=>page.evaluate(()=>{const s=JSON.parse(localStorage.getItem('luma.state.v1')!);return [s.actions.length,s.projects[0].workflowId??null,s.preferences.shortcuts.length];})).toEqual([0,null,0]);
});

for(const size of [{width:1180,height:780},{width:1440,height:1100},{width:600,height:800}])test(`configured canvas and inspector fit ${size.width}x${size.height}`,async({page})=>{
 await page.setViewportSize(size);await browserFixture(page);await page.goto('/?section=actions');await enterSavedAction(page);await page.locator('.react-flow__node').filter({hasText:'设计软件'}).click();await expect(page.getByLabel('动作目标')).toHaveValue('["apps","ps"]');
 expect(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth)).toBe(true);await expect(page.getByRole('button',{name:'保存并试运行',exact:true})).toBeVisible();
 await page.screenshot({path:`docs/evidence/round30/actions-${size.width}x${size.height}-light.png`,fullPage:true});
 if(size.width===1180){await page.evaluate(()=>document.documentElement.dataset.theme='dark');await page.screenshot({path:'docs/evidence/round30/actions-1180x780-dark.png',fullPage:true});}
});
