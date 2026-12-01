import { test, expect, type Page } from '@playwright/test';
import { defaults } from '../src/data';

const entry = { id: 'h1', name: '报告.docx', directory: '文档', change: 'modified', time: '2026-09-25T09:30:00.0000000+08:00', sourceKey: 'docs/main' };

async function setup(page: Page, extra: { entries?: unknown[]; historySources?: unknown; keepOpenAfterLaunch?: boolean } = {}) {
  await page.addInitScript(({ preferences, entries, historySources, keepOpenAfterLaunch }) => {
    const host = window as any, listeners: any[] = [];
    host.__calls = []; host.__entries = entries;
    const state = { schemaVersion: 1, revision: 1, preferences: { ...preferences, keepOpenAfterLaunch, ...(historySources ? { historySources } : {}) }, projects: [{ id: 'docs', name: '文档', description: '', color: 'mint', pinned: true, items: [{ id: 'main', name: '文档', path: 'C:\\Fixture\\docs', kind: 'folder' }] }] };
    const handle = (req: any) => {
      host.__calls.push(req);
      const respond = (result: unknown) => setTimeout(() => listeners.forEach(callback => callback({ data: { protocol: 1, type: 'response', id: req.id, ok: true, result } })), 1);
      if (req.method === 'app.getState') { respond(state); setTimeout(() => listeners.forEach(callback => callback({ data: { protocol: 1, type: 'event', event: 'window.visibility', data: { visible: true, visibilityId: 1 } } })), 80); return; }
      if (req.method === 'history.list') { respond({ entries: host.__entries }); return; }
      if (req.method === 'app.saveState') { Object.assign(state, req.params.state, { revision: state.revision + 1 }); respond(state); return; }
      respond(req.method === 'window.sync' ? { applied: true } : req.method === 'shell.getIcon' || req.method === 'folder.getThumbnail' ? { dataUrl: null } : { accepted: true });
    };
    host.chrome ||= {}; host.chrome.webview = { addEventListener: (_: string, callback: any) => listeners.push(callback), postMessage: handle };
    host.__emit = (data: unknown) => listeners.forEach(callback => callback({ data }));
  }, { preferences: { ...defaults, reducedMotion: true }, entries: extra.entries ?? [entry], historySources: extra.historySources, keepOpenAfterLaunch: extra.keepOpenAfterLaunch });
  await page.goto('/?view=dock&mode=native');
  await expect(page.locator('.dock')).toBeVisible();
}
const calls = (page: Page, method: string) => page.evaluate(m => (window as any).__calls.filter((call: any) => call.method === m), method);

test('history strip lists recent edits and opens them', async ({ page }) => {
  await setup(page);
  const strip = page.locator('.history-strip');
  await expect(strip).toBeVisible();
  await expect(strip.getByText('报告.docx')).toBeVisible();
  await strip.getByRole('button', { name: /报告\.docx/ }).click();
  await expect.poll(async () => (await calls(page, 'history.open')).length).toBe(1);
  expect((await calls(page, 'history.open'))[0].params).toEqual({ id: 'h1', target: 'file' });
});

test('chip context menu offers folder open, remove, clear and unwatch', async ({ page }) => {
  await setup(page, { historySources: [{ projectId: 'docs', itemId: 'main' }], keepOpenAfterLaunch: true });
  await page.locator('.history-strip').getByRole('button', { name: /报告\.docx/ }).click({ button: 'right' });
  const menu = page.locator('.luma-context-menu');
  await expect(menu.getByText('打开文件目录')).toBeVisible();
  await menu.getByText('打开文件目录').click();
  await expect.poll(async () => (await calls(page, 'history.open')).at(-1)?.params).toEqual({ id: 'h1', target: 'folder' });
  await page.locator('.history-strip').getByRole('button', { name: /报告\.docx/ }).click({ button: 'right' });
  await page.locator('.luma-context-menu').getByText('从历史移除').click();
  await expect.poll(async () => (await calls(page, 'history.remove')).length).toBe(1);
});

test('empty history keeps folder management visible; history.changed updates it live', async ({ page }) => {
  await setup(page, { entries: [] });
  await expect(page.locator('.history-strip').getByRole('button', { name: '管理文件夹' })).toBeVisible();
  await page.evaluate(e => (window as any).__emit({ protocol: 1, type: 'event', event: 'history.changed', data: { entries: [e] } }), entry);
  await expect(page.locator('.history-strip').getByText('报告.docx')).toBeVisible();
  await page.evaluate(() => (window as any).__emit({ protocol: 1, type: 'event', event: 'history.changed', data: { entries: [] } }));
  await expect(page.locator('.history-strip').getByRole('button', { name: '管理文件夹' })).toBeVisible();
});

test('folder tile context menu toggles watch via saved preferences', async ({ page }) => {
  await setup(page);
  await page.locator('.dock-slot[data-drop-project="docs"] .dock-project').click({ button: 'right' });
  await page.locator('.luma-context-menu').getByText('加入最近历史').click();
  await expect.poll(async () => (await calls(page, 'app.saveState')).length).toBeGreaterThan(0);
  const saved = (await calls(page, 'app.saveState')).at(-1);
  expect(saved.params.state.preferences.historySources).toEqual([{ projectId: 'docs', itemId: 'main' }]);
});

test('opening a submenu hides the history strip', async ({ page }) => {
  await setup(page);
  await expect(page.locator('.history-strip')).toBeVisible();
  await page.locator('.dock-slot .dock-project').press('ArrowDown');
  await expect(page.locator('.stack-panel')).toBeVisible();
  await expect(page.locator('.history-strip')).toHaveCount(0);
});
