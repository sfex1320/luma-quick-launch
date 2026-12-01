import { expect, test } from '@playwright/test';
import { enterSavedAction, fixtureState, nativeFixture } from './action-fixture';

const mixed = [
  { name: '编辑器', kind: 'app', path: 'G:\\Fixture\\Editor.exe' },
  { name: '说明', kind: 'file', path: 'G:\\Fixture\\readme.txt' },
  { name: '素材目录', kind: 'folder', path: 'G:\\Fixture\\Assets' },
];

test('simple mode appends a mixed file-object drop, reorders, removes, pins, saves, and explicitly runs', async ({ page }) => {
  await nativeFixture(page);
  const loaded: string[] = [];
  page.on('request', req => loaded.push(req.url()));
  await page.goto('/?section=actions&mode=native');
  await page.getByRole('button', { name: '新建动作', exact: true }).click();
  await expect(page.getByRole('button', { name: '简单', exact: true })).toHaveAttribute('aria-pressed', 'true');
  await expect(page.getByLabel('动作画布')).toHaveCount(0);
  await page.getByLabel('动作名称').fill('打开项目');
  await page.getByLabel('固定到浮岛').check();
  await page.evaluate(entries => {
    (window as any).__pickedFiles = entries;
    const transferred = new DataTransfer();
    entries.forEach(entry => transferred.items.add(new File(['fixture'], entry.name)));
    document.querySelector('.action-sequence-box')!.dispatchEvent(new DragEvent('drop', { bubbles: true, cancelable: true, dataTransfer: transferred }));
  }, mixed);
  const rows = page.locator('.action-sequence-list li');
  await expect(rows).toHaveCount(3);
  await expect(rows.nth(1)).toContainText('说明');
  await expect(rows.nth(2)).toContainText('素材目录');
  await page.getByRole('button', { name: '上移第 3 步' }).click();
  await expect(rows.nth(1)).toContainText('素材目录');
  await page.getByRole('button', { name: '移除第 3 步' }).click();
  await page.getByLabel('从快捷项添加').selectOption({ label: '设计工具 / 设计稿' });
  await expect(rows.nth(2)).toContainText('设计稿');
  await expect(page.getByRole('button', { name: '试运行', exact: true })).toBeDisabled();
  await page.getByRole('button', { name: '保存动作', exact: true }).click();
  await expect(page.getByRole('button', { name: '试运行', exact: true })).toBeEnabled();
  const calls = await page.evaluate(() => (window as any).__calls);
  const saved = calls.findLast((c: any) => c.method === 'app.saveState').params.state.actions.at(-1);
  expect(saved.name).toBe('打开项目');
  expect(saved.pinned).toBe(true);
  expect(saved.nodes.map((n: any) => n.kind)).toEqual(['start', 'openApp', 'openFolder', 'openFile', 'end']);
  expect(saved.customTargets.map((t: any) => t.name)).toEqual(['编辑器', '素材目录']);
  expect(saved.nodes[3].target).toEqual({ projectId: 'apps', itemId: 'f' });
  expect(calls.filter((c: any) => c.method === 'action.run')).toHaveLength(0);
  await expect.poll(() => page.evaluate(() => (window as any).__calls.filter((c: any) => c.method === 'shell.getIcon' && c.params.actionId).map((c: any) => c.params))).toContainEqual({
    actionId: saved.id, targetId: saved.customTargets[0].id, size: 32,
  });
  expect(loaded.some(url => url.includes('@xyflow') || url.includes('ActionCanvas'))).toBe(false);
  await page.getByRole('button', { name: '试运行', exact: true }).click();
  await expect.poll(() => page.evaluate(() => (window as any).__calls.filter((c: any) => c.method === 'action.run').map((c: any) => c.params))).toEqual([{ id: saved.id }]);
});

test('multi-select adds all selected files once and reopens a saved straight-line action in simple mode', async ({ page }) => {
  await nativeFixture(page);
  await page.goto('/?section=actions&mode=native');
  await page.getByRole('button', { name: '新建动作', exact: true }).click();
  await page.evaluate(entries => (window as any).__pickedFiles = entries, mixed.slice(0, 2));
  await page.getByRole('button', { name: '添加软件或文件' }).click();
  await expect(page.locator('.action-sequence-list li')).toHaveCount(2);
  await page.evaluate(entries => (window as any).__pickedFiles = entries, [mixed[2], { ...mixed[2], name: '归档', path: 'G:\\Fixture\\Archive' }]);
  await page.getByRole('button', { name: '添加文件夹', exact: true }).click();
  await expect(page.locator('.action-sequence-list li')).toHaveCount(4);
  await expect(page.locator('.action-sequence-list li').last()).toContainText('归档');
  expect(await page.evaluate(() => (window as any).__calls.filter((c: any) => c.method === 'action.pickFiles').map((c: any) => c.params))).toEqual([{ mode: 'mixed' }, { mode: 'folders' }]);
  await page.getByRole('button', { name: '保存动作', exact: true }).click();
  await expect(page.getByRole('button', { name: '试运行', exact: true })).toBeEnabled();
  await page.getByRole('button', { name: '进阶', exact: true }).click();
  await expect(page.getByLabel('动作画布')).toBeVisible();
  await page.getByRole('button', { name: '简单', exact: true }).click();
  await page.getByRole('button', { name: '返回动作列表' }).click();
  await enterSavedAction(page, '新动作');
  await expect(page.locator('.action-sequence-list li')).toHaveCount(4);
  await expect(page.getByRole('button', { name: '保存动作', exact: true })).toBeDisabled();
});

test('a branching legacy action opens directly in advanced mode without rewriting its graph', async ({ page }) => {
  await nativeFixture(page);
  await page.goto('/?section=actions&mode=native');
  await enterSavedAction(page);
  await expect(page.getByRole('button', { name: '简单', exact: true })).toBeDisabled();
  await expect(page.getByRole('button', { name: '进阶', exact: true })).toHaveAttribute('aria-pressed', 'true');
  await expect(page.getByLabel('动作画布')).toBeVisible();
  expect(await page.evaluate(() => (window as any).__calls.filter((c: any) => c.method === 'app.saveState').length)).toBe(0);
});

test('a conflicting action can be recovered as an independent draft', async ({ page }) => {
  await nativeFixture(page);
  await page.goto('/?section=actions&mode=native');
  await enterSavedAction(page);
  await page.getByLabel('动作名称').fill('我的草稿');
  await page.evaluate(s => (window as any).__state({ ...s, revision: 2, actions: [{ ...s.actions[0], name: '另一个编辑器' }] }), fixtureState);
  await page.getByRole('button', { name: '保留草稿为副本' }).click();
  await expect(page.getByLabel('动作名称')).toHaveValue('我的草稿 · 副本');
  await page.getByRole('button', { name: '保存动作', exact: true }).click();
  await expect.poll(() => page.evaluate(() => (window as any).__calls.filter((c: any) => c.method === 'app.saveState').at(-1)?.params.state.actions?.map((a: any) => a.name))).toEqual(['另一个编辑器', '我的草稿 · 副本']);
});

test('a draft whose original was removed stays available after going back to the list', async ({ page }) => {
  await nativeFixture(page);
  await page.goto('/?section=actions&mode=native');
  await enterSavedAction(page);
  await page.getByLabel('动作名称').fill('待恢复的动作');
  await page.evaluate(s => (window as any).__state({
    ...s, revision: 2, actions: [], projects: s.projects.map(({ workflowId: _removed, ...project }) => project),
  }), fixtureState);
  await expect(page.getByRole('button', { name: '保留草稿为副本' })).toBeVisible();
  await page.getByRole('button', { name: '返回动作列表' }).click();
  await enterSavedAction(page, '待恢复的动作');
  await page.getByRole('button', { name: '保留草稿为副本' }).click();
  await page.getByRole('button', { name: '保存动作', exact: true }).click();
  const saved = () => page.evaluate(() => (window as any).__calls.filter((c: any) => c.method === 'app.saveState').at(-1)?.params.state.actions);
  await expect.poll(saved).toHaveLength(1);
  const [copy] = await saved();
  expect(copy.name).toBe('待恢复的动作 · 副本');
  expect(copy.id).not.toBe('flow');
});


test('reopening an unchanged cached action uses the saved name and closes a clean externally deleted action', async ({ page }) => {
  await nativeFixture(page);
  await page.goto('/?section=actions&mode=native');
  await enterSavedAction(page);
  await page.getByRole('button', { name: '返回动作列表' }).click();
  await page.getByRole('button', { name: '新建动作', exact: true }).click();
  await page.getByRole('button', { name: '返回动作列表' }).click();
  await page.evaluate(s => (window as any).__state({ ...s, revision: 2, actions: [{ ...s.actions[0], name: '最新名称' }] }), fixtureState);
  await enterSavedAction(page, '最新名称');
  await expect(page.getByLabel('动作名称')).toHaveValue('最新名称');
  await page.evaluate(s => (window as any).__state({
    ...s, revision: 3, actions: [], projects: s.projects.map(({ workflowId: _removed, ...project }) => project),
  }), fixtureState);
  await expect(page.getByLabel('动作列表')).toBeVisible();
  await expect(page.getByRole('button', { name: '编辑动作 最新名称' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: '编辑动作 新动作' })).toBeVisible();
});
