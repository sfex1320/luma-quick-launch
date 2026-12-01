import { test, expect, type Page } from '@playwright/test';
import { defaults } from '../src/data';

async function setup(page: Page) {
  await page.addInitScript(preferences => {
    const host = window as any, listeners: any[] = [];
    host.__calls = []; host.__epoch = 1;
    host.__emit = (visible: boolean) => listeners.forEach(cb => cb({ data: { protocol: 1, type: 'event', event: 'window.visibility', data: { visible, visibilityId: ++host.__epoch } } }));
    host.chrome = { webview: { addEventListener: (_: string, cb: any) => listeners.push(cb), postMessage: (req: any) => {
      host.__calls.push(req);
      const respond = (result: any) => setTimeout(() => listeners.forEach(cb => cb({ data: { protocol: 1, type: 'response', id: req.id, ok: true, result } })), 5);
      if (req.method === 'app.getState') { respond({ schemaVersion: 1, revision: 1, preferences, projects: ['a', 'b'].map(id => ({ id, name: id, description: '', color: 'mint', pinned: true, items: [{ id: 'root', name: id, path: `C:\\Fixture\\${id}`, kind: 'folder' }] })) }); if (!host.__started) { host.__started = true; setTimeout(() => host.__emit(true), 80); } return; }
      if (req.method === 'folder.list') {
        const level = req.params.folderId ? Number(req.params.folderId.split('-')[1]) : 0;
        respond({ folderId: `folder-${level}`, name: `层${level}`, parentId: level ? `folder-${level - 1}` : null, truncated: false, entries: [{ id: `folder-${level + 1}`, name: `层${level + 1}`, kind: 'folder' }, { id: `file-${level}`, name: `文件${level}.txt`, kind: 'file' }] }); return;
      }
      respond(req.method === 'history.list' ? { entries: [{ id: 'recent', name: '刚打开的目录', directory: 'Fixture', kind: 'folder', change: 'opened', time: '2026-09-27T10:00:00+08:00', lastOpened: '2026-09-27T10:00:00+08:00', sourceKey: 'a/root' }] } : req.method === 'project.detectTest' ? { task: null } : req.method === 'shell.getIcon' || req.method === 'folder.getThumbnail' ? { dataUrl: null } : req.method === 'window.sync' ? { applied: true } : { accepted: true });
    } } };
  }, { ...defaults, reducedMotion: true });
  await page.goto('/?view=dock&mode=native');
  await expect(page.locator('.dock')).toBeVisible();
}
async function enterRoot(page: Page, id = 'a') { await page.locator(`.dock-slot[data-drop-project="${id}"] .dock-project`).press('ArrowDown'); await expect(page.locator('[data-folder-level="0"]')).toBeVisible(); }
async function enter(page: Page, index: number) {
  const item = page.locator(`[data-folder-level="${index}"] .stack-item[data-item-id="folder-${index + 1}"]`);
  await item.click({ button: 'right' });
  await page.getByRole('menuitem', { name: '进入', exact: true }).click();
  await expect(page.locator(`[data-folder-level="${index + 1}"] .directory-row`)).toHaveCount(2);
}

test('four directory levels remain reachable and the newest column is inside the scroll viewport', async ({ page }) => {
  await setup(page); await enterRoot(page);
  for (let index = 0; index < 3; index++) {
    await enter(page, index);
    const geometry = await page.locator('.stack-body-cascade').evaluate(el => { const frame = el.getBoundingClientRect(), last = el.querySelector('.folder-cascade')!.lastElementChild!.getBoundingClientRect(); return { left: last.left, right: last.right, start: frame.left, end: frame.right, scroll: el.scrollLeft }; });
    expect(geometry.left).toBeGreaterThanOrEqual(geometry.start - 1);
    expect(geometry.right).toBeLessThanOrEqual(geometry.end + 1);
  }
  await expect(page.locator('.folder-column')).toHaveCount(4);
});

test('a wide screen displays four expanded levels together instead of capping them at the primary bar', async ({ page }) => {
  await page.setViewportSize({ width: 1920, height: 1100 });
  await setup(page); await enterRoot(page);
  for (let index = 0; index < 3; index++) await enter(page, index);
  const widths = await page.locator('.stack-body-cascade').evaluate(el => ({ viewport: el.clientWidth, content: el.scrollWidth }));
  expect(widths.viewport).toBeGreaterThan(1600);
  expect(widths.content).toBeLessThanOrEqual(widths.viewport + 1);
});

test('a fresh reveal shows history only; explicit same-root entry restores all remembered levels', async ({ page }) => {
  await setup(page); await enterRoot(page); await enter(page, 0); await enter(page, 1);
  await page.evaluate(() => (window as any).__emit(false));
  await expect(page.locator('.dock')).toHaveCount(0);
  await page.evaluate(() => (window as any).__emit(true));
  await expect(page.locator('.history-strip')).toBeVisible();
  await expect(page.locator('.stack-panel')).toHaveCount(0);
  await expect(page.getByText('刚打开的目录')).toBeVisible();
  await enterRoot(page, 'b'); await expect(page.locator('.folder-column')).toHaveCount(1);
  await enterRoot(page); await expect(page.locator('.folder-column')).toHaveCount(3);
});

test('file and folder context open location sends capabilities only', async ({ page }) => {
  await setup(page); await enterRoot(page);
  for (const entryId of ['file-0', 'folder-1']) {
    await page.locator(`.stack-item[data-item-id="${entryId}"]`).click({ button: 'right' });
    await page.getByRole('menuitem', { name: '打开文件目录', exact: true }).click();
    await expect.poll(() => page.evaluate(() => (window as any).__calls.filter((c: any) => c.method === 'shell.openLocation').at(-1)?.params)).toEqual({ source: { type: 'folder', projectId: 'a', itemId: 'root', entryId } });
  }
});
