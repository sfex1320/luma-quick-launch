import { test, expect, type Page } from '@playwright/test';
import { defaults } from '../src/data';

const makeEntries = (count: number) => Array.from({ length: count }, (_, i) => ({ id: `h${i}`, name: `编辑记录${i}.docx`, directory: '文档', change: 'modified', time: '2026-09-28T09:30:00.0000000+08:00', sourceKey: 'docs/main' }));

async function setup(page: Page, entries: unknown[], viewport?: { width: number; height: number }) {
  if (viewport) await page.setViewportSize(viewport);
  await page.addInitScript(list => {
    const host = window as any, listeners: any[] = [];
    host.__calls = [];
    const state = { schemaVersion: 1, revision: 1, preferences: { width: 640, height: 88, iconSize: 40, radius: 22, material: 'frost', theme: 'light', reducedMotion: true, autoHide: true }, projects: [{ id: 'docs', name: '文档', description: '', color: 'mint', pinned: true, items: [{ id: 'main', name: '文档', path: 'C:\\Fixture\\docs', kind: 'folder' }] }] };
    const handle = (req: any) => {
      host.__calls.push(req);
      const respond = (result: unknown) => setTimeout(() => listeners.forEach(callback => callback({ data: { protocol: 1, type: 'response', id: req.id, ok: true, result } })), 1);
      if (req.method === 'app.getState') { respond(state); setTimeout(() => listeners.forEach(callback => callback({ data: { protocol: 1, type: 'event', event: 'window.visibility', data: { visible: true, visibilityId: 1 } } })), 80); return; }
      if (req.method === 'history.list') { respond({ entries: list }); return; }
      respond(req.method === 'window.sync' ? { applied: true } : { accepted: true });
    };
    host.chrome ||= {}; host.chrome.webview = { addEventListener: (_: string, callback: any) => listeners.push(callback), postMessage: handle };
  }, entries);
  await page.goto('/?view=dock&mode=native');
  await expect(page.locator('.dock')).toBeVisible();
}

test('recent projects render in two columns on a widened strip', async ({ page }) => {
  await setup(page, makeEntries(4));
  const strip = page.locator('.history-strip');
  await expect(strip).toBeVisible();
  const width = (await strip.boundingBox())!.width;
  expect(width).toBeGreaterThan(640);
  const chips = strip.locator('.history-chip');
  await expect(chips).toHaveCount(4);
  const first = (await chips.nth(0).boundingBox())!, second = (await chips.nth(1).boundingBox())!, third = (await chips.nth(2).boundingBox())!;
  expect(Math.abs(first.y - second.y)).toBeLessThan(2);
  expect(second.x).toBeGreaterThan(first.x + 100);
  expect(Math.abs(first.x - third.x)).toBeLessThan(2);
  expect(third.y).toBeGreaterThan(first.y + 20);
});

test('grip rail drags the list vertically; idle when nothing to scroll', async ({ page }) => {
  await setup(page, makeEntries(10), { width: 1440, height: 360 });
  const list = page.locator('.history-list');
  await expect(list).toBeVisible();
  await expect.poll(() => list.evaluate(el => el.scrollHeight > el.clientHeight)).toBe(true);
  const grip = page.locator('.history-grip');
  await expect(grip).not.toHaveClass(/idle/);
  const box = (await grip.boundingBox())!;
  const before = await list.evaluate(el => el.scrollTop);
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  await page.mouse.down();
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2 - 90, { steps: 4 });
  await page.mouse.up();
  expect(await list.evaluate(el => el.scrollTop)).toBeGreaterThan(before + 30);
});

test('grip is idle for a short list', async ({ page }) => {
  await setup(page, makeEntries(1));
  await expect(page.locator('.history-grip')).toHaveClass(/idle/);
});

test('blank area right-click offers manage and clear without touching entries', async ({ page }) => {
  await setup(page, makeEntries(2));
  await page.locator('.history-strip .history-heading').click({ button: 'right', position: { x: 60, y: 6 } });
  const menu = page.locator('.luma-context-menu');
  await expect(menu.getByText('管理文件夹…')).toBeVisible();
  await expect(menu.getByText('清空最近历史')).toBeVisible();
  await menu.getByText('清空最近历史').click();
  await expect.poll(() => page.evaluate(() => (window as any).__calls.filter((call: any) => call.method === 'history.clear').length)).toBe(1);
});
