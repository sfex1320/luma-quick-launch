import type { Page } from '@playwright/test';

export async function launchTab(page: Page, tab: '快捷项' | '浮岛预览' | '最近项目') {
  await page.getByRole('navigation', { name: '设置主导航' }).getByRole('button', { name: '快捷启动', exact: true }).click();
  if (tab !== '快捷项') await page.getByRole('navigation', { name: '快捷启动栏目' }).getByRole('button', { name: tab, exact: true }).click();
}

export async function preferenceTab(page: Page, tab: '打开与唤出' | '外观' | '快捷键' | '系统与备份') {
  await page.getByRole('navigation', { name: '设置主导航' }).getByRole('button', { name: '偏好设置', exact: true }).click();
  if (tab !== '打开与唤出') await page.getByRole('navigation', { name: '偏好设置栏目' }).getByRole('button', { name: tab, exact: true }).click();
}
