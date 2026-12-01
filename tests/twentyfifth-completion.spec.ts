import { test, expect } from '@playwright/test';
import { defaults } from '../src/data';

test('recent projects has a discoverable settings page and folder choices', async ({ page }) => {
  await page.goto('/');
  await page.getByRole('button', { name: '最近项目', exact: true }).click();
  await expect(page.getByRole('navigation', { name: '快捷启动栏目' }).getByRole('button', { name: '最近项目', exact: true })).toHaveAttribute('aria-current', 'page');
  await expect(page.getByText('最多选择 8 个文件夹，保留最近 10 条编辑记录。')).toBeVisible();
  const choices = page.locator('.history-source-list input[type=checkbox]');
  await expect(choices.first()).toBeVisible();
  await choices.first().check();
  await expect.poll(() => page.evaluate(() => JSON.parse(localStorage.getItem('luma.state.v1') || '{}').preferences?.historySources?.length)).toBe(1);
});

test('search context actions and keyboard navigation work outside input without resetting query', async ({ page }) => {
  await page.addInitScript(preferences => {
    const host = window as any, listeners: any[] = [];
    host.__calls = [];
    host.chrome = { webview: { addEventListener: (_: string, cb: any) => listeners.push(cb), postMessage: (req: any) => {
      host.__calls.push(req);
      const result = req.method === 'app.getState' ? { schemaVersion: 1, revision: 0, projects: [], preferences }
        : req.method === 'search.query' ? { results: [{ id: 'r1', title: '报告.docx', subtitle: 'C:\\Docs\\报告.docx', kind: 'file', source: 'index' }, { id: 'r2', title: '项目', subtitle: 'C:\\Docs', kind: 'folder', source: 'index' }], indexAvailable: true, note: '' }
        : { accepted: true };
      setTimeout(() => listeners.forEach(cb => cb({ data: { protocol: 1, type: 'response', id: req.id, ok: true, result } })), 1);
    } } };
  }, defaults);
  await page.goto('/?view=search&mode=native');
  const first = page.getByRole('option').first();
  await first.click({ button: 'right' });
  await expect(page.getByRole('menuitem', { name: '复制', exact: true })).toBeVisible();
  await expect(page.getByRole('menuitem', { name: '剪切', exact: true })).toBeVisible();
  await page.getByRole('menuitem', { name: '打开所在位置', exact: true }).click();
  await expect.poll(() => page.evaluate(() => (window as any).__calls.filter((c: any) => c.method === 'search.open').at(-1)?.params)).toEqual({ resultId: 'r1', target: 'folder' });
  await expect(page.getByRole('listbox', { name: '搜索结果' })).toHaveAttribute('aria-busy', 'false');
  await expect(page.getByRole('menu')).toHaveCount(0);
  await first.focus();
  await first.press('ArrowDown');
  await expect(page.getByRole('option').nth(1)).toHaveAttribute('aria-selected', 'true');
  await first.press('Enter');
  await expect.poll(() => page.evaluate(() => (window as any).__calls.filter((c: any) => c.method === 'search.open').at(-1)?.params.resultId)).toBe('r2');
});
