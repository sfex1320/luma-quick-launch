import { test, expect } from '@playwright/test';
import { launchTab, preferenceTab } from './settings-navigation';

test('search is an independent page with scopes and keyboard selection', async ({ page }) => {
  await page.goto('/?view=search');
  const input = page.getByRole('combobox');
  await expect(input).toBeFocused();
  await input.fill('设计');
  await expect(page.locator('[role="option"]:not(.search-online-row)').first()).toBeVisible();
  await input.press('ArrowDown');
  await expect(page.getByRole('option').nth(1)).toHaveAttribute('aria-selected', 'true');
  await input.press('Enter');
  await expect(page.getByRole('alert')).toContainText('未访问真实文件');
  await page.getByRole('button', { name: '文件内容', exact: true }).click();
  await input.fill('');
  await expect(page.locator('.search-empty')).toContainText('输入文档内的关键词');
  await expect(page.getByRole('navigation', { name: '设置主导航' })).toHaveCount(0);
});

test('generic shortcut editor supports apps and files; system entry is unique', async ({ page }) => {
  await page.goto('/');
  await preferenceTab(page, '系统与备份');
  await expect(page.getByRole('button', { name: '系统与备份', exact: true })).toHaveCount(1);
  await expect(page.getByText('内核状态', { exact: true })).toHaveCount(0);
  await launchTab(page, '快捷项');
  await page.getByRole('button', { name: '新建项目', exact: true }).click();
  await page.getByLabel('项目名称', { exact: true }).fill('编辑器');
  await page.getByLabel('入口 1 类型').selectOption('app');
  await page.getByLabel('入口 1 名称').fill('Code');
  await page.getByLabel('入口 1 路径').fill('C:\\Apps\\Code.exe');
  await page.getByRole('button', { name: '创建项目', exact: true }).click();
  await expect.poll(() => page.evaluate(() => JSON.parse(localStorage.getItem('luma.state.v1') || '{}').projects?.at(-1)?.items[0].kind)).toBe('app');
});
