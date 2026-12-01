import { test, expect, type Page } from '@playwright/test';
import { defaults } from '../src/data';

async function setup(page: Page, preferences: object) {
  await page.addInitScript(prefs => {
    const host = window as any, listeners: any[] = [];
    const state = { schemaVersion: 1, revision: 1, preferences: prefs, projects: [{ id: 'group', name: '工作组', description: '', color: 'mint', pinned: true, items: [
      { id: 'a', name: '甲目录', path: 'C:\\Fixture\\a', kind: 'folder' },
      { id: 'b', name: '乙目录', path: 'C:\\Fixture\\b', kind: 'folder' },
      { id: 'c', name: '丙文件', path: 'C:\\Fixture\\c.txt', kind: 'file' },
    ] }] };
    const handle = (req: any) => {
      const respond = (result: unknown) => setTimeout(() => listeners.forEach(callback => callback({ data: { protocol: 1, type: 'response', id: req.id, ok: true, result } })), 1);
      if (req.method === 'app.getState') { respond(state); setTimeout(() => listeners.forEach(callback => callback({ data: { protocol: 1, type: 'event', event: 'window.visibility', data: { visible: true, visibilityId: 1 } } })), 80); return; }
      respond(req.method === 'window.sync' ? { applied: true } : req.method === 'shell.getAppCapabilities' ? { recentSupported: false } : req.method === 'shell.getIcon' || req.method === 'folder.getThumbnail' ? { dataUrl: null } : { accepted: true });
    };
    host.chrome ||= {}; host.chrome.webview = { addEventListener: (_: string, callback: any) => listeners.push(callback), postMessage: handle };
  }, preferences);
  await page.goto('/?view=dock&mode=native');
  await expect(page.locator('.dock')).toBeVisible();
  await page.locator('.dock-slot .dock-project').press('ArrowDown');
  await expect(page.locator('.stack-panel .stack-item').first()).toBeVisible();
}

test('default grid keeps 88px tiles', async ({ page }) => {
  await setup(page, { ...defaults, reducedMotion: true });
  const grid = page.locator('.group-column .launch-grid');
  await expect(grid).not.toHaveClass(/view-compact/);
  await expect(grid).not.toHaveClass(/view-list/);
  expect((await grid.locator('.stack-item').first().boundingBox())!.width).toBe(88);
});

test('compact view shrinks tiles to 64px named squares', async ({ page }) => {
  await setup(page, { ...defaults, reducedMotion: true, menuView: 'compact' });
  const grid = page.locator('.group-column .launch-grid.view-compact');
  await expect(grid).toBeVisible();
  const box = (await grid.locator('.stack-item').first().boundingBox())!;
  expect(box.width).toBe(64);
  expect(box.height).toBe(78);
});

test('list view renders one full-width 36px row per entry', async ({ page }) => {
  await setup(page, { ...defaults, reducedMotion: true, menuView: 'list' });
  const grid = page.locator('.group-column .launch-grid.view-list');
  await expect(grid).toBeVisible();
  const first = grid.locator('.stack-item').first();
  const box = (await first.boundingBox())!, gridBox = (await grid.boundingBox())!;
  expect(box.height).toBe(36);
  expect(box.width).toBeGreaterThan(gridBox.width - 20);
});
