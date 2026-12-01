import { test, expect, type Page } from '@playwright/test';
import { defaults } from '../src/data';

async function setup(page: Page) {
  await page.addInitScript(preferences => {
    const host = window as any, listeners: any[] = [];
    host.__calls = [];
    const state = { schemaVersion: 1, revision: 1, preferences, projects: [] };
    const handle = (req: any) => {
      host.__calls.push(req);
      const respond = (result: unknown) => setTimeout(() => listeners.forEach(callback => callback({ data: { protocol: 1, type: 'response', id: req.id, ok: true, result } })), 1);
      if (req.method === 'app.getState') { respond(state); return; }
      if (req.method === 'search.query') { respond({ results: req.params.query ? [] : [{ id: 'r1', title: '示例文件', subtitle: 'C:\\Fixture\\示例文件.txt', kind: 'file', source: 'index' }], indexAvailable: true, note: '' }); return; }
      respond({ accepted: true });
    };
    host.chrome ||= {}; host.chrome.webview = { addEventListener: (_: string, callback: any) => listeners.push(callback), postMessage: handle };
  }, { ...defaults, reducedMotion: true });
  await page.goto('/?view=search&mode=native');
  await expect(page.getByRole('combobox')).toBeFocused();
}
const calls = (page: Page, method: string) => page.evaluate(m => (window as any).__calls.filter((call: any) => call.method === m), method);

test('frame strip replaces the brand row and drives the borderless window', async ({ page }) => {
  await setup(page);
  await expect(page.locator('.search-top')).toHaveCount(0);
  await expect(page.getByText('随时找到，直接打开')).toHaveCount(0);
  const frame = page.locator('.search-frame');
  await expect(frame).toBeVisible();
  await frame.dispatchEvent('pointerdown', { button: 0 });
  await expect.poll(async () => (await calls(page, 'search.window')).length).toBe(1);
  await page.getByRole('button', { name: '最小化', exact: true }).click();
  await page.getByRole('button', { name: '最大化或还原', exact: true }).click();
  expect((await calls(page, 'search.window')).map((call: any) => call.params.action)).toEqual(['drag', 'minimize', 'maximize']);
});

test('search hero keeps the input and scopes, larger input, footer options on the right', async ({ page }) => {
  await setup(page);
  const hero = page.locator('.search-hero-input');
  await expect(hero).toBeVisible();
  expect(await hero.evaluate(el => parseFloat(getComputedStyle(el).minHeight))).toBeGreaterThanOrEqual(56);
  await expect(page.getByRole('navigation', { name: '搜索范围' })).toBeVisible();
  const bottom = page.locator('.search-bottom');
  await expect(bottom.locator('.search-options')).toBeVisible();
  await expect(bottom.getByText(/Windows 索引/)).toHaveCount(0);
  const order = await bottom.evaluate(el => [...el.children].map(child => (child as HTMLElement).className));
  expect(order.indexOf('search-options')).toBeLessThan(order.indexOf('search-keys'));
  await page.getByLabel('软件别名（AI、PS）').uncheck();
  await expect.poll(async () => (await calls(page, 'search.query')).at(-1)?.params.appAliases).toBe(false);
});

test('URL input offers a direct browser row and other queries offer web search', async ({ page }) => {
  await setup(page);
  const input = page.getByRole('combobox');
  await input.fill('https://example.com/page');
  const direct = page.getByRole('option', { name: /在浏览器中打开网址/ });
  await expect(direct).toBeVisible();
  await expect(direct).toHaveAttribute('aria-selected', 'true');
  await input.press('Enter');
  await expect.poll(async () => (await calls(page, 'search.openUrl')).length).toBe(1);
  expect((await calls(page, 'search.openUrl'))[0].params).toEqual({ url: 'https://example.com/page' });
  await input.fill('你好世界');
  const web = page.getByRole('option', { name: '在线搜索「你好世界」' });
  await expect(web).toBeVisible();
  await expect(page.locator('.search-empty')).toContainText('当前范围没有匹配结果');
  await input.press('ArrowDown');
  await input.press('Enter');
  await expect.poll(async () => (await calls(page, 'search.openUrl')).length).toBe(2);
  expect((await calls(page, 'search.openUrl'))[1].params.url).toBe(`https://www.bing.com/search?q=${encodeURIComponent('你好世界')}`);
});
