import {test,expect,type Page} from '@playwright/test';
import {nativeFixture,fixtureState} from './action-fixture';
const entry={id:'a',name:'Example.exe',category:'apps',system:false,detectedCategory:'apps',overridden:false};
async function fixture(page:Page,view='dock',statusOverrides:Record<string,unknown>={}){
 await nativeFixture(page);
 await page.addInitScript(({initial,statusOverrides})=>{
  const host=window as any;const previous=host.chrome.webview.postMessage;const callbacks:any[]=[];const add=host.chrome.webview.addEventListener;
  host.chrome.webview.addEventListener=(name:any,fn:any)=>{callbacks.push(fn);add(name,fn);};
  host.__desktopStatus={available:true,message:'已读取',autoArrange:false,revision:0,categoryCount:6,groups:[],restoreTime:'2026-10-05T08:00:00Z',entries:[initial,{...initial,id:'system',name:'回收站',category:'system',detectedCategory:'system',system:true}],lastResult:null,saveAccepted:false};
  Object.assign(host.__desktopStatus,statusOverrides);
  host.__desktopHold=false;host.__desktopReply=()=>{};
  host.chrome.webview.postMessage=(req:any)=>{
   if(!req.method.startsWith('desktop.'))return previous(req);
   host.__calls.push(req);
   const reply=(value:any)=>callbacks.forEach(fn=>fn({data:{protocol:1,type:'response',id:req.id,ok:true,result:value}}));
   if(req.method==='desktop.getStatus'||req.method==='desktop.preview')return setTimeout(()=>{if(host.__desktopFailStatus)callbacks.forEach(fn=>fn({data:{protocol:1,type:'response',id:req.id,ok:false,error:{message:'读取失败'}}}));else reply(host.__desktopStatus);},1);
   host.__desktopReply=()=>{
    if(req.method==='desktop.saveOptions'){if(!host.__desktopConflict)host.__desktopStatus={...host.__desktopStatus,...req.params,revision:host.__desktopStatus.revision+1};const {expectedRevision:_,...status}=host.__desktopStatus;host.__desktopStatus=status;reply({...status,saveAccepted:!host.__desktopConflict,message:host.__desktopConflict?'整理设置已变化，请刷新后重试。':'整理设置已保存'});}
    else {const result=host.__desktopResult??{completed:true,changedCount:1,verifiedCount:1,message:'桌面整理完成，已核验图标位置。'};if(!host.__desktopStaleResult)host.__desktopStatus.lastResult=result;reply(result);if(host.__desktopFailFollowup)host.__desktopFailStatus=true;}
   };if(!host.__desktopHold)setTimeout(host.__desktopReply,1);
  };
 },{initial:entry,statusOverrides});
 await page.goto(view==='dock'?'/?mode=native&view=dock':'/?mode=native&section=desktop');if(view==='dock')await expect(page.getByRole('button',{name:'桌面整理',exact:true})).toBeVisible();
}
test('named tools are ordered and fit the narrow dock',async({page})=>{
 await fixture(page);await page.setViewportSize({width:340,height:800});
 const tools=page.locator('.dock-tools');await expect(tools.getByRole('button')).toHaveText(['','','','','']);await expect(tools.locator('.desktop-organizer-main')).toHaveText('');await expect(tools.getByRole('button',{name:'桌面整理选项'})).toHaveCount(0);
 const settings=await page.getByRole('button',{name:'面板设置'}).boundingBox();const organize=await page.getByRole('button',{name:'桌面整理',exact:true}).boundingBox();
 expect(organize!.x).toBeGreaterThan(settings!.x);expect(organize!.x+organize!.width).toBeLessThan(340);
 expect(await page.locator('.dock-launchers').evaluate(el=>el.clientWidth)).toBeGreaterThanOrEqual(64);
});
test('main action is direct, duplicate submission stays disabled and retains response after 8 seconds',async({page})=>{
 await fixture(page);await page.evaluate(state=>{(window as any).__state({...state,revision:2,preferences:{...state.preferences,showSuccessNotices:true}});(window as any).__desktopHold=true;},fixtureState);
 await page.getByRole('button',{name:'桌面整理',exact:true}).click();await expect(page.getByRole('button',{name:'桌面整理',exact:true})).toBeDisabled();await page.waitForTimeout(8500);
 await expect(page.getByRole('button',{name:'桌面整理',exact:true})).toBeDisabled();expect(await page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='desktop.organize').length)).toBe(1);
 await page.evaluate(()=>(window as any).__desktopReply());await expect(page.getByRole('button',{name:'桌面整理',exact:true})).toBeEnabled();
 await page.getByRole('button',{name:'桌面整理',exact:true}).click({button:'right'});await expect(page.getByRole('status').filter({hasText:'已核验图标位置'})).toBeVisible();
});
test('auto arrange requires explicit choice and menu participates in native protection',async({page})=>{
 await fixture(page);await page.evaluate(()=>{(window as any).__desktopStatus.autoArrange=true;});await page.getByRole('button',{name:'桌面整理',exact:true}).click();
 expect(await page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='desktop.organize').length)).toBe(0);
 await expect(page.getByRole('button',{name:'关闭自动排列并整理'})).toBeVisible();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='window.sync').at(-1)?.params.outsideClickProtected)).toBe(true);
 await expect.poll(()=>page.evaluate(()=>{const bounds=document.querySelector('.desktop-organizer-menu')!.getBoundingClientRect();return (window as any).__calls.filter((r:any)=>r.method==='window.sync').at(-1).params.rects.some((rect:any)=>Math.abs(rect.x-bounds.x)<1&&Math.abs(rect.y-bounds.y)<1&&Math.abs(rect.width-bounds.width)<1&&Math.abs(rect.height-bounds.height)<1);})).toBe(true);
 await page.screenshot({path:'docs/evidence/round48/ui/desktop-auto-arrange.png',fullPage:true});
 await page.getByRole('button',{name:'关闭自动排列并整理'}).click();await expect.poll(()=>page.evaluate(()=>(window as any).__calls.find((r:any)=>r.method==='desktop.organize')?.params.disableAutoArrange)).toBe(true);
});
test('category count conflict retains draft and explicit retry saves durable options',async({page})=>{
 await fixture(page,'settings');await expect(page.getByLabel('整理分类总数')).toHaveValue('6');
 await expect(page.getByText('点击整理时，按已保存的规则摆放桌面图标。')).toBeVisible();
 await expect(page.getByLabel('Example.exe 分类')).toHaveCount(0);
 await expect(page.getByLabel('整理分类总数').locator('option')).toHaveCount(12);
 await page.getByLabel('整理分类总数').selectOption('9');await page.evaluate(()=>{(window as any).__desktopConflict=true;});
 await page.getByRole('button',{name:'保存整理设置'}).click();await expect(page.getByRole('alert').filter({hasText:'整理设置已变化'})).toBeVisible();await expect(page.getByLabel('整理分类总数')).toHaveValue('9');
 await page.evaluate(()=>{(window as any).__desktopConflict=false;});await page.getByRole('button',{name:'保存整理设置'}).click();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='desktop.saveOptions').at(-1)?.params)).toEqual({expectedRevision:0,categoryCount:9,selectionMode:'fixed',allowCrossScreen:false});
 await expect(page.getByRole('button',{name:'保存整理设置'})).toBeDisabled();
 await page.screenshot({path:'docs/evidence/round48/ui/desktop-settings.png',fullPage:true});
});
test('automatic purpose mode hides manual count and cross-screen defaults off for legacy status',async({page})=>{
 await fixture(page,'settings');
 await expect(page.getByLabel('整理分类方式')).toHaveValue('fixed');await expect(page.getByLabel('允许跨屏整理')).not.toBeChecked();
 await expect(page.getByRole('button',{name:'保存整理设置'})).toBeDisabled();
 await page.getByLabel('整理分类总数').selectOption('12');await page.getByLabel('整理分类方式').selectOption('automatic');
 await expect(page.getByLabel('整理分类总数')).toHaveCount(0);await expect(page.getByText(/按图标用途分组/)).toBeVisible();
 await page.getByLabel('允许跨屏整理').check();await page.getByRole('button',{name:'保存整理设置'}).click();
 await expect(page.getByRole('status').filter({hasText:'整理设置已保存'})).toBeVisible();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='desktop.saveOptions').at(-1)?.params)).toEqual({expectedRevision:0,categoryCount:12,selectionMode:'automatic',allowCrossScreen:true});
 await expect(page.getByRole('button',{name:'保存整理设置'})).toBeDisabled();
 await page.getByLabel('整理分类方式').selectOption('fixed');await expect(page.getByLabel('整理分类总数')).toHaveValue('12');
});
test('automatic and cross-screen drafts survive CAS conflict and retry uses returned revision',async({page})=>{
 await fixture(page,'settings');await page.getByLabel('整理分类总数').selectOption('9');await page.getByLabel('整理分类方式').selectOption('automatic');await page.getByLabel('允许跨屏整理').check();
 await page.evaluate(()=>{(window as any).__desktopConflict=true;(window as any).__desktopStatus.revision=4;});
 await page.getByRole('button',{name:'保存整理设置'}).click();await expect(page.getByRole('alert').filter({hasText:'整理设置已变化'})).toBeVisible();
 await expect(page.getByLabel('整理分类方式')).toHaveValue('automatic');await expect(page.getByLabel('允许跨屏整理')).toBeChecked();
 await page.evaluate(()=>{(window as any).__desktopConflict=false;});await page.getByRole('button',{name:'保存整理设置'}).click();
 await expect(page.getByRole('button',{name:'保存整理设置'})).toBeDisabled();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='desktop.saveOptions').at(-1)?.params)).toEqual({expectedRevision:4,categoryCount:9,selectionMode:'automatic',allowCrossScreen:true});
});
test('catalog status shows actual version, count and bytes with unverified population coverage',async({page})=>{
 await fixture(page,'settings',{selectionMode:'automatic',allowCrossScreen:false,catalogVersion:'2026.10',catalogProductCount:601,catalogBytes:700000,populationCoverageVerified:false,groups:Array.from({length:18},(_,i)=>({id:`purpose-${i}`,name:`用途${i}`,count:1}))});
 const panel=page.getByRole('region',{name:'整理设置'});await panel.getByText('分类库详情').click();await expect(panel).toContainText('2026.10');await expect(panel).toContainText('601 个产品族');await expect(panel).toContainText('700000 字节');await expect(panel).toContainText('当前为 18 组');await expect(panel).not.toContainText('90%');
 await expect(page.getByLabel('整理分类方式')).toHaveValue('automatic');await expect(page.getByLabel('整理分类总数')).toHaveCount(0);
 await page.screenshot({path:'docs/evidence/round48/ui/desktop-automatic-settings.png',fullPage:true});
});
test('mode and screen policy can each be saved independently of the category count',async({page})=>{
 await fixture(page,'settings');await page.getByLabel('整理分类方式').selectOption('automatic');await expect(page.getByRole('button',{name:'保存整理设置'})).toBeEnabled();await page.getByRole('button',{name:'保存整理设置'}).click();await expect(page.getByRole('button',{name:'保存整理设置'})).toBeDisabled();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='desktop.saveOptions').at(-1)?.params)).toEqual({expectedRevision:0,categoryCount:6,selectionMode:'automatic',allowCrossScreen:false});
 await page.getByLabel('允许跨屏整理').check();await expect(page.getByRole('button',{name:'保存整理设置'})).toBeEnabled();await page.getByRole('button',{name:'保存整理设置'}).click();await expect(page.getByRole('button',{name:'保存整理设置'})).toBeDisabled();
 await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='desktop.saveOptions').at(-1)?.params)).toEqual({expectedRevision:1,categoryCount:6,selectionMode:'automatic',allowCrossScreen:true});
});
test('native collapse closes menu while accepted mutation finishes and partial error is retained',async({page})=>{
 await fixture(page);await page.evaluate(()=>{(window as any).__desktopHold=true;(window as any).__desktopResult={completed:false,changedCount:1,verifiedCount:0,message:'定位未通过核验'};});
 await page.getByRole('button',{name:'桌面整理',exact:true}).click();await page.evaluate(()=>(window as any).__emit('window.visibility',{visible:false,visibilityId:2}));await expect(page.getByRole('region',{name:'桌面整理选项'})).toHaveCount(0);
 await page.evaluate(()=>(window as any).__desktopReply());await page.evaluate(()=>(window as any).__emit('window.visibility',{visible:true,visibilityId:3}));
 await expect(page.getByRole('status').filter({hasText:'定位未通过核验'})).toBeVisible();
});
test('browser shows desktop-only error without invented results',async({page})=>{
 await page.goto('/?section=desktop');await expect(page.getByRole('alert').filter({hasText:'桌面程序'})).toBeVisible();
});
test('reopened options replace old local outcome with latest native result',async({page})=>{
 await fixture(page);await page.evaluate(state=>(window as any).__state({...state,revision:2,preferences:{...state.preferences,showSuccessNotices:true}}),fixtureState);
 await page.evaluate(()=>{(window as any).__desktopStatus.lastResult={completed:true,changedCount:1,verifiedCount:1,message:'旧结果 A'};});
 await page.getByRole('button',{name:'桌面整理',exact:true}).click({button:'right'});await expect(page.getByRole('status')).toContainText('旧结果 A');
 await page.keyboard.press('Escape');
 await page.evaluate(()=>{(window as any).__desktopStatus.lastResult={completed:false,changedCount:1,verifiedCount:0,message:'最新失败 B'};});
 await page.getByRole('button',{name:'桌面整理',exact:true}).click({button:'right'});await expect(page.getByRole('status')).toContainText('最新失败 B');await expect(page.getByText(/旧结果 A/)).toHaveCount(0);
});
test('keyboard menu has only restore and settings, closes to icon and opens existing settings section',async({page})=>{
 await fixture(page);const icon=page.getByRole('button',{name:'桌面整理',exact:true});await expect(icon).toHaveAttribute('title','桌面整理');await icon.focus();await icon.press('Shift+F10');
 const menu=page.getByRole('menu',{name:'桌面整理操作'});await expect(menu.getByRole('button')).toHaveCount(0);await expect(menu.getByRole('menuitem')).toHaveText(['恢复整理前布局','整理设置']);
 await expect(menu.getByRole('menuitem',{name:'恢复整理前布局'})).toBeFocused();await page.keyboard.press('ArrowDown');await expect(menu.getByRole('menuitem',{name:'整理设置'})).toBeFocused();
 await page.keyboard.press('Escape');await expect(menu).toHaveCount(0);await expect(icon).toBeFocused();await expect(icon).toBeVisible();
 await icon.press('Shift+F10');await page.getByRole('menuitem',{name:'整理设置'}).click();await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='window.openSettings').at(-1)?.params)).toEqual({section:'desktop'});
});
test('context restore stays functional and outcome survives failed followup',async({page})=>{
 await fixture(page);await page.evaluate(()=>{(window as any).__desktopFailFollowup=true;(window as any).__desktopResult={completed:false,changedCount:1,verifiedCount:0,message:'恢复未通过核验'};});
 await page.getByRole('button',{name:'桌面整理',exact:true}).click({button:'right'});await page.getByRole('menuitem',{name:'恢复整理前布局'}).click();await expect(page.getByRole('status')).toContainText('恢复未通过核验');
 await expect(page.getByRole('status')).toContainText('已核验 0');await expect(page.getByRole('button',{name:'桌面整理',exact:true})).toBeEnabled();
 expect(await page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='desktop.restore').length)).toBe(1);
});
test('success respects notice preference',async({page})=>{
 await fixture(page);await page.getByRole('button',{name:'桌面整理',exact:true}).click();await expect.poll(()=>page.evaluate(()=>(window as any).__calls.filter((r:any)=>r.method==='desktop.organize').length)).toBe(1);
 await expect(page.getByRole('button',{name:'桌面整理',exact:true})).toBeEnabled();await expect(page.getByRole('status')).toHaveCount(0);
 await page.getByRole('button',{name:'桌面整理',exact:true}).click({button:'right'});await expect(page.getByRole('status')).toHaveCount(0);
});
test('browser preview opens the dedicated manual desktop settings',async({page})=>{
 await page.goto('/?section=overview');await page.locator('.dock-tools').getByRole('button',{name:'桌面整理',exact:true}).click({button:'right'});await page.getByRole('menuitem',{name:'整理设置'}).click();
 await expect(page.getByLabel('整理分类总数')).toBeVisible();await expect(page.getByRole('alert').filter({hasText:'桌面程序'})).toBeVisible();
});
test('stale followup status does not overwrite direct outcome but next authoritative refresh can',async({page})=>{
 await fixture(page);
 await page.evaluate(()=>{(window as any).__desktopStaleResult=true;(window as any).__desktopStatus.lastResult={completed:true,changedCount:1,verifiedCount:1,message:'持久化旧结果 A'};(window as any).__desktopResult={completed:false,changedCount:1,verifiedCount:0,message:'本次核验失败 B'};});
 await page.getByRole('button',{name:'桌面整理',exact:true}).click();await expect(page.getByRole('button',{name:'桌面整理',exact:true})).toBeEnabled();
 await expect(page.getByRole('status')).toContainText('本次核验失败 B');await expect(page.getByRole('status')).toContainText('已核验 0');
 await page.evaluate(state=>(window as any).__state({...state,revision:2,preferences:{...state.preferences,showSuccessNotices:true}}),fixtureState);await page.evaluate(()=>{(window as any).__desktopStatus.lastResult={completed:true,changedCount:2,verifiedCount:2,message:'其他窗口最新结果 C'};});
 await page.getByRole('button',{name:'桌面整理',exact:true}).click({button:'right'});await expect(page.getByRole('status')).toContainText('其他窗口最新结果 C');await expect(page.getByText(/本次核验失败 B/)).toHaveCount(0);
});
