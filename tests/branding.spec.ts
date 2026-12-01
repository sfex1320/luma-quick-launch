import { test, expect } from '@playwright/test';

test('settings and favicon load the same graphical product identity', async ({ page }) => {
  await page.goto('/');
  const brand = page.getByRole('button', { name: 'Luma 快捷启动', exact: true });
  await expect(brand.locator('.cp-brand-name')).toHaveText('LUMA');
  const logo = brand.locator('.luma-brand-image');
  await expect(logo).toBeVisible();
  await expect.poll(() => logo.evaluate((image: HTMLImageElement) => image.naturalWidth)).toBe(256);
  await expect(page.locator('.cp-brand-mark')).toHaveCount(0);
  await page.getByRole('navigation', { name: '设置主导航' }).getByRole('button', { name: '偏好设置', exact: true }).click();
  await brand.click();
  await expect(page.getByRole('heading', { name: '快捷启动', exact: true })).toBeVisible();
  const iconPath = await page.locator('link[rel="icon"]').getAttribute('href');
  const response = await page.request.get(iconPath!);
  expect(response.ok()).toBeTruthy();
  const bytes = await response.body();
  expect(bytes.readUInt16LE(2)).toBe(1);
  expect(bytes.readUInt16LE(4)).toBe(9);
});
