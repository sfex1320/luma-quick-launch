import {test, expect, type Page, type Locator} from '@playwright/test';
import {readFileSync, readdirSync, mkdirSync, writeFileSync} from 'node:fs';
import {join} from 'node:path';
import {nativeFixture, browserFixture, fixtureState} from './action-fixture';

// These tests catch alpha-bearing solid fills, a later glass override, and portals
// missing the selected material. They use real CSS and components in isolated Edge.
const evidence = process.env.LUMA_SURFACE_EVIDENCE;
const css = readdirSync('src/components').filter(name => name.endsWith('.css'))
  .map(name => readFileSync(join('src/components', name), 'utf8')).join('\n')
  + '\n' + readFileSync('src/styles.css', 'utf8');
const surfaces = ['dock', 'stack-panel', 'history-strip', 'more-panel',
  'luma-context-menu', 'desktop-organizer-menu', 'desktop-organizer-notice', 'file-transfer-panel'];
async function finishAnimations(target: Locator) {
  await expect.poll(() => target.evaluateAll(nodes => nodes.every(node =>
    node.getAnimations().every(animation => animation.playState === 'finished')))).toBe(true);
}
async function painted(target: Locator) {
  return target.evaluate(element => {
    const style = getComputedStyle(element);
    const rgba = style.backgroundColor.match(/[\d.]+/g)?.map(Number) ?? [];
    return {alpha: rgba.length === 4 ? rgba[3] : 1, background: style.backgroundColor,
      image: style.backgroundImage, blur: style.backdropFilter, webkitBlur: style.getPropertyValue('-webkit-backdrop-filter'),
      opacity: Number(style.opacity), color: style.color};
  });
}
async function opaque(target: Locator) {
  await finishAnimations(target);
  await expect.poll(() => painted(target)).toMatchObject({alpha: 1, image: 'none', blur: 'none', opacity: 1});
}
function contrast(foreground:string,background:string) {
  const luminance=(color:string)=>{
    const rgb=color.match(/[\d.]+/g)!.slice(0,3).map(Number).map(value=>value/255)
      .map(value=>value<=.04045?value/12.92:((value+.055)/1.055)**2.4);
    return rgb[0]*.2126+rgb[1]*.7152+rgb[2]*.0722;
  };
  const a=luminance(foreground),b=luminance(background);
  return (Math.max(a,b)+.05)/(Math.min(a,b)+.05);
}
function record(name: string, value: unknown) {
  if (!evidence) return;
  mkdirSync(evidence, {recursive: true});
  writeFileSync(join(evidence, `${name}.json`), JSON.stringify(value, null, 2));
}

for (const theme of ['light', 'dark']) for (const overlay of [false, true]) {
  test(`solid ${theme} ${overlay ? 'native carrier' : 'preview'} blocks wallpaper on every surface and portal`, async ({page}) => {
    await page.setContent(`<html data-theme="${theme}" data-material="solid" class="${overlay ? 'overlay-html' : ''}"><head><style>${css}</style></head>
      <body class="${overlay ? 'overlay-body' : ''}"><div id="wallpaper"></div><div id="root"><div class="${overlay ? 'overlay-dock' : ''}">
      ${surfaces.slice(0,4).map(name => `<section data-proof="${name}" class="${name} glass material-solid"><span>${name}</span></section>`).join('')}
      </div>${surfaces.slice(4).map(name => `<section data-proof="${name}" class="${name} glass"><span>${name}</span></section>`).join('')}</div></body></html>`);
    // Layout only: retain production fill, filters, colors and opacity. Portals are
    // siblings of the dock, so an ancestor-only material selector cannot pass.
    await page.addStyleTag({content: `#wallpaper{position:fixed;inset:0;background:repeating-conic-gradient(#f000c6 0 25%,#00ecff 0 50%) 0/40px 40px;z-index:0}
      #root{position:relative;z-index:1;display:grid;grid-template-columns:repeat(3,300px);gap:32px;padding:32px}
      #root>div{display:contents}
      [data-proof]{position:relative!important;inset:auto!important;transform:none!important;width:300px!important;height:180px!important;min-height:180px;max-width:none!important;max-height:none!important;margin:0!important;flex:none!important;animation:none!important}
      [data-proof]>span{position:absolute;top:12px;left:12px}`});
    const paints = await Promise.all(surfaces.map(name => painted(page.locator(`[data-proof="${name}"]`))));
    record(`computed-${theme}-${overlay}`, paints);
    if(evidence) await page.screenshot({path: join(evidence, `checkerboard-${theme}-${overlay}.png`)});
    for (const name of surfaces) await opaque(page.locator(`[data-proof="${name}"]`));
    if(theme==='dark') for(const name of surfaces) {
      const surface=page.locator(`[data-proof="${name}"]`);
      const value=await painted(surface);
      expect(contrast(value.color,value.background), `${name} normal text contrast`).toBeGreaterThanOrEqual(4.5);
      await surface.locator('span').evaluate(el=>el.classList.add('muted'));
      const muted=await surface.locator('span').evaluate(el=>getComputedStyle(el).color);
      expect(contrast(muted,value.background), `${name} secondary text contrast`).toBeGreaterThanOrEqual(4.5);
    }
    const samples = await Promise.all(surfaces.map(async name => {
      const box = (await page.locator(`[data-proof="${name}"]`).boundingBox())!;
      return page.screenshot({clip:{x:Math.round(box.x+box.width/2), y:Math.round(box.y+box.height/2), width:8, height:8}});
    }));
    await page.locator('#wallpaper').evaluate(element => (element as HTMLElement).style.background = '#2014ff');
    for (let index=0; index<surfaces.length; index++) {
      const box = (await page.locator(`[data-proof="${surfaces[index]}"]`).boundingBox())!;
      expect(await page.screenshot({clip:{x:Math.round(box.x+box.width/2), y:Math.round(box.y+box.height/2), width:8, height:8}}), `${surfaces[index]} center changed with wallpaper`).toEqual(samples[index]);
    }
    if(overlay) expect(await page.locator('body').evaluate(el => getComputedStyle(el).backgroundColor)).toBe('rgba(0, 0, 0, 0)');
  });
}

async function realDock(page: Page, material = 'solid', theme = 'light') {
  await nativeFixture(page);
  await page.addInitScript(({initial,material,theme}) => {
    const host = window as any;
    host.__solidState = {...initial, revision:3, preferences:{...initial.preferences,material,theme,autoHide:false},
      projects:initial.projects.map(project=>project.id==='folders'?{...project,items:[project.items[0]]}:project)};
    const previous=host.chrome.webview.postMessage;
    const callbacks: Array<(event:any)=>void>=[];
    const add=host.chrome.webview.addEventListener;
    host.chrome.webview.addEventListener=(name:string,fn:(event:any)=>void)=>{callbacks.push(fn);add(name,fn);};
    host.chrome.webview.postMessage=(req:any)=>{
      const reply=(result:unknown)=>setTimeout(()=>callbacks.forEach(fn=>fn({data:{protocol:1,type:'response',id:req.id,ok:true,result}})),1);
      if(req.method==='folder.list') return reply(req.params.folderId
        ?{folderId:'child',name:'子目录',parentId:'root',entries:[{id:'file',name:'文件.png',kind:'file'}],truncated:false}
        :{folderId:'root',name:'素材',parentId:null,entries:[{id:'child',name:'子目录',kind:'folder'}],truncated:false});
      if(req.method==='desktop.getStatus') return reply({available:true,message:'已读取',autoArrange:false,revision:0,restoreTime:null,entries:[],lastResult:null,saveAccepted:false});
      if(req.method==='desktop.organize') return reply({completed:false,changedCount:0,verifiedCount:0,message:'隔离浏览器提示夹具，未操作桌面'});
      if(req.method==='clipboard.prepare') return reply({token:'isolated-paste-token',operation:'copy',count:1,names:['fixture.txt']});
      previous(req);
    };
  }, {initial:fixtureState,material,theme});
  await page.goto('/?view=dock&mode=native');
  await expect(page.locator('.dock')).toBeVisible();
  await page.evaluate(() => (window as any).__state((window as any).__solidState));
  await expect(page.locator('.dock')).toHaveClass(new RegExp(`material-${material}`));
}

for(const theme of ['light','dark']) test(`real ${theme} dock, history, stack, context and desktop portal use opaque solid`,async({page})=>{
  await realDock(page,'solid',theme);
  await opaque(page.locator('.dock'));
  await opaque(page.locator('.history-strip'));
  await page.locator('.dock-project').first().click({button:'right'});
  await expect(page.locator('.luma-context-menu')).toBeVisible();
  await opaque(page.locator('.luma-context-menu'));
  await page.keyboard.press('Escape');
  await page.locator('.dock-project').nth(1).press('ArrowDown');
  await expect(page.locator('.stack-panel')).toBeVisible();
  await opaque(page.locator('.stack-panel'));
  await expect(page.locator('.folder-column')).toHaveCount(1);
  await page.locator('.stack-item[data-item-id="child"]').hover();
  await page.getByRole('button',{name:'浏览 子目录 子目录',exact:true}).click();
  await expect(page.locator('.folder-column')).toHaveCount(2);
  await opaque(page.locator('.stack-panel'));
  // Both retained levels are painted by their common opaque panel. They need no
  // separate glass layer that would change cascade layout or hit testing.
  for(const column of await page.locator('.folder-column').all()) {
    expect(await column.evaluate(el=>el.closest('.glass')?.classList.contains('stack-panel'))).toBe(true);
  }
  await page.keyboard.press('Escape');
  await page.getByRole('button',{name:'桌面整理',exact:true}).click({button:'right'});
  await expect(page.locator('.desktop-organizer-menu')).toBeVisible();
  await opaque(page.locator('.desktop-organizer-menu'));
  await page.keyboard.press('Escape');
  await expect(page.locator('.desktop-organizer-menu')).toHaveCount(0);
  await page.getByRole('button',{name:'桌面整理',exact:true}).click();
  await expect(page.locator('.desktop-organizer-notice')).toBeVisible();
  await opaque(page.locator('.desktop-organizer-notice'));
  await page.getByRole('button',{name:'关闭桌面整理提示',exact:true}).click();
  await page.evaluate(()=>window.dispatchEvent(new CustomEvent('luma:paste-files',{detail:{projectId:'folders',itemId:'root',name:'素材'}})));
  await expect(page.locator('.file-transfer-panel')).toBeVisible();
  await opaque(page.locator('.file-transfer-panel'));
  await page.getByRole('button',{name:'取消',exact:true}).click();
});

test('live appearance switches frost to opaque solid to translucent soft, including an open portal',async({page})=>{
  await realDock(page,'frost');
  await page.locator('.dock-project').first().click({button:'right'});
  const portal=page.locator('.luma-context-menu');
  await expect(portal).toBeVisible();
  expect((await painted(page.locator('.dock'))).alpha).toBeLessThan(1);
  for(const material of ['solid','soft','frost','solid']) {
    await page.evaluate(material=>{
      const host=window as any;host.__solidState={...host.__solidState,revision:host.__solidState.revision+1,preferences:{...host.__solidState.preferences,material}};host.__state(host.__solidState);
    },material);
    await expect(page.locator('html')).toHaveAttribute('data-material',material);
    await expect(portal).toBeVisible();
    if(material==='solid') {await opaque(page.locator('.dock'));await opaque(portal);}
    else {
      await expect.poll(async()=>(await painted(page.locator('.dock'))).alpha).toBeLessThan(1);
      await expect.poll(async()=>(await painted(page.locator('.dock'))).blur).toContain('blur(');
      await expect.poll(async()=>(await painted(portal)).alpha).toBeLessThan(1);
      await expect.poll(async()=>(await painted(portal)).blur).toContain('blur(');
    }
  }
});

test('appearance controls repaint the preview immediately across materials and themes',async({page})=>{
  await browserFixture(page);
  await page.goto('/?section=appearance');
  const dock=page.locator('.appearance .dock');
  await expect(dock).toBeVisible();
  for(const theme of ['dark','light']) {
    await page.getByRole('button',{name:theme==='dark'?'深色模式':'浅色模式',exact:true}).click();
    await page.getByRole('button',{name:'强磨砂',exact:true}).click();
    await expect.poll(async()=>(await painted(dock)).blur).toContain('blur(28px)');
    await page.getByRole('button',{name:'实色',exact:true}).click();
    await opaque(dock);
    await page.getByRole('button',{name:'轻透',exact:true}).click();
    await expect.poll(async()=>(await painted(dock)).alpha).toBeLessThan(1);
    await expect.poll(async()=>(await painted(dock)).blur).toContain('blur(12px)');
  }
});
