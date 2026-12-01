import { test, expect, type Page } from '@playwright/test';
import { defaults } from '../src/data';

async function setup(page: Page, count = 18, menuView = 'grid', theme = 'light') {
  await page.addInitScript(({ count, preferences }) => {
    const host = window as any, listeners: any[] = [];
    host.__railCalls = [];
    const projects = Array.from({ length: count }, (_, i) => ({ id: `p${i}`, name: i ? `软件${i}.LNK` : '项目资料.lnk', description: '', color: 'mint', pinned: true,
      items: [{ id: 'main', name: i ? `软件${i}.LNK` : '项目资料.lnk', kind: i ? 'app' : 'folder', path: i ? `C:\\Fixture\\App${i}.lnk` : 'C:\\Fixture' }] }));
    const handle = (req: any) => {
      host.__railCalls.push(req);
      const respond = (result: unknown) => setTimeout(() => listeners.forEach(callback => callback({ data: { protocol: 1, type: 'response', id: req.id, ok: true, result } })), 1);
      if (req.method === 'app.getState') { respond({ schemaVersion: 1, revision: 1, preferences, projects }); setTimeout(() => listeners.forEach(callback => callback({ data: { protocol: 1, type: 'event', event: 'window.visibility', data: { visible: true, visibilityId: 1 } } })), 80); return; }
      if (req.method === 'folder.list') { respond({ folderId: req.params.folderId ?? 'root', name: '资料', parentId: null, truncated: false, entries: [
        { id: 'long', name: '非常长的设计项目归档文件夹名称', kind: 'folder' },
        { id: 'app', name: '绘图软件.lnk', kind: 'app' },
        { id: 'file', name: '文档.lnk', kind: 'file' },
      ] }); return; }
      respond(req.method === 'window.sync' ? { applied: true } : req.method === 'shell.getAppCapabilities' ? { recentSupported: false } : req.method === 'shell.getIcon' || req.method === 'folder.getThumbnail' ? { dataUrl: null } : { accepted: true });
    };
    host.chrome ||= {}; host.chrome.webview = { addEventListener: (_: string, callback: any) => listeners.push(callback), postMessage: handle };
  }, { count, preferences: { ...defaults, width: 640, reducedMotion: true, menuView, theme, material: 'solid' } });
  await page.goto('/?view=dock&mode=native');
  await expect(page.locator('.dock-label')).toHaveCount(count);
}

test('overflow uses circular arrows, reaches both ends and preserves fixed tools', async ({ page }) => {
  await setup(page);
  const rail = page.locator('.dock-launchers'), left = page.getByRole('button', { name: '向左浏览快捷项', exact: true }), right = page.getByRole('button', { name: '向右浏览快捷项', exact: true });
  await expect(rail).toHaveCSS('scrollbar-width', 'none');
  await expect(left).toBeDisabled(); await expect(right).toBeEnabled();
  const tools = await page.locator('.dock-tools').boundingBox();
  const circle = await right.boundingBox(); expect(circle!.width).toBe(circle!.height);
  await right.click(); await expect.poll(() => rail.evaluate(el => el.scrollLeft)).toBeGreaterThan(0);
  for (let i = 0; i < 20 && await right.isEnabled(); i++) await right.click();
  await expect(right).toBeDisabled(); await expect(left).toBeEnabled();
  await expect(page.locator('.dock-slot').last()).toBeInViewport();
  expect(await page.locator('.dock-tools').boundingBox()).toEqual(tools);
  await left.click(); await expect(right).toBeEnabled();
  await page.setViewportSize({ width: 390, height: 900 });
  await expect(right).toBeVisible();
  await right.click();
  await expect.poll(() => rail.evaluate(el => el.scrollLeft)).toBeGreaterThan(0);
  const before = await rail.evaluate(el => el.scrollLeft);
  await rail.dispatchEvent('wheel', { deltaY: -80 });
  await expect.poll(() => rail.evaluate(el => el.scrollLeft)).toBeLessThan(before);
  expect(await page.evaluate(() => (window as any).__railCalls.filter((r: any) => ['shell.openItem', 'app.saveState', 'folder.open'].includes(r.method)))).toEqual([]);
});

test('resize adds and removes arrows without threshold oscillation', async ({ page }) => {
  await setup(page, 7);
  const right = page.getByRole('button', { name: '向右浏览快捷项', exact: true });
  await expect(right).toHaveCount(0);
  await page.setViewportSize({ width: 390, height: 900 });
  await expect(right).toBeVisible(); await right.click();
  await page.setViewportSize({ width: 1440, height: 1100 });
  await expect(right).toHaveCount(0);
  await expect(page.locator('.dock-launchers')).toHaveCSS('scrollbar-width', 'none');
});

test('fitting items omit arrows and only software labels lose the shortcut suffix', async ({ page }) => {
  await setup(page, 2);
  await expect(page.getByRole('button', { name: '向右浏览快捷项', exact: true })).toHaveCount(0);
  await expect(page.locator('.dock-label')).toHaveText(['项目资料.lnk', '软件1']);
  await page.locator('.dock-project').first().press('ArrowDown');
  await expect(page.locator('.directory-items strong')).toHaveText(['非常长的设计项目归档文件夹名称', '绘图软件', '文档.lnk']);
  await expect(page.locator('[data-item-id="app"].stack-item')).toHaveAttribute('title', '绘图软件.lnk');
  expect(await page.evaluate(() => (window as any).__railCalls.filter((r: any) => r.method === 'app.saveState'))).toEqual([]);
});

for (const view of ['grid', 'compact']) for (const theme of ['light', 'dark']) test(`long names occupy two complete lines at each directory level: ${view}/${theme}`, async ({ page }, info) => {
  await setup(page, 1, view, theme);
  await page.locator('.dock-project').first().press('ArrowDown');
  const label = page.locator('[data-folder-level="0"] .stack-item strong').first();
  await expect(label).toBeVisible();
  const measure = async (selector: string) => page.locator(selector).first().evaluate(label => {
    const style = getComputedStyle(label), box = label.getBoundingClientRect(), tile = label.closest('button')!.getBoundingClientRect();
    return { height: box.height, line: parseFloat(style.lineHeight), bottom: box.bottom, tileBottom: tile.bottom, clamp: style.webkitLineClamp };
  });
  const bounds = await measure('[data-folder-level="0"] .stack-item strong');
  expect(bounds.height).toBe(bounds.line * 2); expect(bounds.bottom).toBeLessThanOrEqual(bounds.tileBottom - 3); expect(bounds.clamp).toBe('2');
  await page.locator('[data-folder-level="0"] .stack-item').first().press('ArrowRight');
  await expect(page.locator('[data-folder-level="1"] .stack-item strong').first()).toBeVisible();
  const deeper = await measure('[data-folder-level="1"] .stack-item strong');
  expect(deeper.height).toBe(deeper.line * 2); expect(deeper.bottom).toBeLessThanOrEqual(deeper.tileBottom - 3);
  if (view === 'grid') await page.locator('.dock-stage').screenshot({ path: `docs/evidence/round49/launcher-${theme}.png` });
  await info.attach('name-bounds', { body: JSON.stringify({ bounds, deeper }), contentType: 'application/json' });
});
