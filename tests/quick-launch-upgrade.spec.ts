import { test, expect } from '@playwright/test';
import { nativeFixture, fixtureState } from './action-fixture';

test('new settings open without scanning the desktop or running actions', async ({ page }) => {
  await nativeFixture(page);
  await page.goto('/?mode=native');
  const nav = page.getByRole('navigation', { name: '设置主导航' });
  await expect(nav.getByRole('button')).toHaveText(['快捷启动', '动作', '桌面整理', '偏好设置']);
  await expect(page.getByRole('button', { name: '添加文件夹', exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: '移除 设计工具', exact: true })).toHaveCount(0);
  await page.getByRole('button', { name: '管理快捷项' }).click();
  await expect(page.getByRole('button', { name: '移除 设计工具', exact: true })).toBeVisible();
  await page.getByRole('button', { name: '完成管理' }).click();
  await nav.getByRole('button', { name: '偏好设置' }).click();
  await expect(page.getByLabel('文件夹打开容器')).toBeVisible();
  expect(await page.evaluate(() => (window as any).__calls.some((r: any) => r.method.startsWith('desktop.') || r.method === 'action.run'))).toBe(false);
  await nav.getByRole('button', { name: '桌面整理' }).click();
  await expect.poll(() => page.evaluate(() => (window as any).__calls.filter((r: any) => r.method === 'desktop.preview').length)).toBeGreaterThan(0);
  expect(await page.evaluate(() => (window as any).__calls.some((r: any) => ['desktop.organize','desktop.restore'].includes(r.method)))).toBe(false);
});

test('common entries follow successful launches across renderer reloads and respect saved IDs', async ({ page }) => {
  await nativeFixture(page);
  await page.goto('/?mode=native&view=dock');
  const common = page.getByRole('button', {name: '常用入口', exact: true});
  await expect(common).toBeVisible();
  await page.evaluate(state => (window as any).__state({ ...state, revision: 2, preferences: { ...state.preferences, keepOpenAfterLaunch: true } }), fixtureState);
  await common.click();
  const panel = page.getByRole('region', {name:'常用快捷项'});
  await expect(panel.getByText('打开过的快捷项会出现在这里。')).toBeVisible();
  await common.click();
  await page.locator('.dock-project').first().press('ArrowDown');
  const item = page.locator('.stack-item[data-item-id="ps"]');
  await page.evaluate(() => (window as any).__openResult = { accepted: false, openingResult: null, verified: false });
  await item.click();
  await common.click();
  await expect(panel.getByRole('button')).toHaveCount(0);
  await common.click();
  await page.locator('.dock-project').first().press('ArrowDown');
  await page.evaluate(() => (window as any).__openResult = { accepted: true, openingResult: null, verified: false });
  await item.click();
  await common.click();
  await expect(panel.getByRole('button', {name: 'Photoshop'})).toBeVisible();
  await page.reload();
  await common.click();
  await panel.getByRole('button', {name: 'Photoshop'}).click();
  await expect.poll(() => page.evaluate(() => (window as any).__calls.filter((r:any) => r.method === 'shell.openItem').at(-1)?.params.itemId)).toBe('ps');
});

test('folders expose an immediate browse control and actions show their target icon', async ({ page }) => {
  await nativeFixture(page);
  await page.goto('/?mode=native&view=dock');
  await expect(page.getByRole('button',{name:'运行动作 设计工作区'}).locator('.action-symbol')).toBeVisible();
  await page.locator('.dock-project').filter({hasText:'素材'}).press('ArrowDown');
  await page.getByRole('region', {name: '素材 文件夹堆叠'}).getByRole('button',{name:'展开 素材', exact:true}).click();
  await expect.poll(() => page.evaluate(() => (window as any).__calls.filter((r:any) => r.method === 'folder.list').length)).toBeGreaterThan(0);
  expect(await page.evaluate(() => (window as any).__calls.some((r:any) => r.method === 'shell.openItem'))).toBe(false);
});

test('rapid reopens share recent history and a change received while hidden wins', async ({ page }) => {
  await nativeFixture(page);
  await page.goto('/?mode=native&view=dock');
  const strip = page.locator('.history-strip');
  await expect(strip).toBeVisible();
  await expect.poll(() => page.evaluate(() => (window as any).__calls.filter((r: any) => r.method === 'history.list').length)).toBe(1);
  await page.evaluate(() => (window as any).__emit('window.visibility', {visible: false, visibilityId: 2}));
  await expect(strip).toHaveCount(0);
  await page.evaluate(() => {
    const emit = (window as any).__emit;
    emit('history.changed', {entries: [{id:'doc', name:'新文件', directory:'文档', change:'modified', time:'2026-11-30T12:00:00Z', sourceKey:'folders/root'}]});
    emit('window.visibility', {visible:true, visibilityId:3});
  });
  await expect(strip.getByText('新文件')).toBeVisible();
  expect(await page.evaluate(() => (window as any).__calls.filter((r: any) => r.method === 'history.list').length)).toBe(1);
});
