import { expect, test, type Page } from '@playwright/test';
import { defaults } from '../src/data';

async function setup(page: Page) {
  await page.addInitScript(preferences => {
    const host = window as any, listeners: ((event: any) => void)[] = [];
    host.__calls = [];
    const state = { schemaVersion: 1, revision: 1, preferences, projects: ['source', 'target'].map(id => ({
      id, name: id, description: '', color: 'mint', pinned: true,
      items: [{ id: 'main', name: id, path: `C:\\Fixture\\${id}`, kind: 'folder' }],
    })) };
    const respond = (req: any, result: unknown) => setTimeout(() => listeners.forEach(callback => callback({ data: { protocol: 1, type: 'response', id: req.id, ok: true, result } })), 1);
    const handle = (req: any) => {
      host.__calls.push(req);
      if (req.method === 'app.getState') {
        respond(req, state);
        setTimeout(() => listeners.forEach(callback => callback({ data: { protocol: 1, type: 'event', event: 'window.visibility', data: { visible: true, visibilityId: 1 } } })), 80);
      } else if (req.method === 'folder.list') {
        respond(req, { folderId: `${req.params.projectId}-root`, name: req.params.projectId, parentId: null, truncated: false, entries: [
          { id: `${req.params.projectId}-child`, name: '子目录', kind: 'folder' },
          { id: `${req.params.projectId}-file`, name: 'report.txt', kind: 'file' },
        ] });
      } else if (req.method === 'folder.move' || req.method === 'folder.transfer' || req.method === 'folder.paste') {
        respond(req, { changedCount: 1, completed: true, errorCode: null, message: null });
      } else if (req.method === 'clipboard.prepare') {
        respond(req, { token: 'paste-ticket', operation: 'move', count: 1, names: ['report.txt'] });
      } else if (req.method === 'history.list') {
        respond(req, { entries: [] });
      } else {
        respond(req, req.method === 'window.sync' ? { applied: true } : req.method === 'shell.getIcon' || req.method === 'folder.getThumbnail' ? { dataUrl: null } : { accepted: true });
      }
    };
    host.chrome ||= {};
    host.chrome.webview = { addEventListener: (_: string, callback: (event: any) => void) => listeners.push(callback), postMessage: handle, postMessageWithAdditionalObjects: handle };
  }, { ...defaults, reducedMotion: true });
  await page.goto('/?view=dock&mode=native');
  await expect(page.locator('.dock')).toBeVisible();
}

const calls = (page: Page, method: string) => page.evaluate(method => (window as any).__calls.filter((call: any) => call.method === method), method);
async function enter(page: Page, id: string) {
  await page.locator(`.dock-slot[data-drop-project="${id}"] .dock-project`).press('ArrowDown');
  await expect(page.locator('.directory-row').first()).toBeVisible();
}

test('prepared real file moves between saved roots after switching folders', async ({ page }) => {
  await setup(page);
  await enter(page, 'source');
  await page.locator('.stack-item[data-item-id="source-file"]').click({ button: 'right' });
  await page.getByRole('menuitem', { name: '准备移动此实际目录项' }).click();
  await enter(page, 'target');
  await page.getByRole('button', { name: '移动到当前实际目录 target' }).click();
  await expect(page.getByRole('form', { name: '确认实际移动' })).toContainText('report.txt');
  await page.getByRole('button', { name: '确认移动', exact: true }).click();
  await expect.poll(() => calls(page, 'folder.move')).toHaveLength(1);
  expect((await calls(page, 'folder.move'))[0].params).toEqual({ sourceProject: 'source', sourceItem: 'main', sourceEntryIds: ['source-file'], targetProject: 'target', targetItem: 'main', targetFolderId: 'target-root' });
});

for (const [modifier, operation, label] of [
  ['Shift', 'move', '移动'], ['Control', 'copy', '复制'], ['Alt', 'link', '创建快捷方式'],
] as const) test(`${modifier} held before pointer-down transfers a real file across saved roots`, async ({ page }) => {
  await setup(page);
  await enter(page, 'source');
  const source = page.locator('.directory-row').filter({ has: page.locator('[data-item-id="source-file"]') });
  const target = page.locator('.dock-slot[data-drop-project="target"]');
  const start = (await source.boundingBox())!, end = (await target.boundingBox())!;
  await page.mouse.move(start.x + start.width / 2, start.y + start.height / 2);
  await page.keyboard.down(modifier);
  await page.mouse.down();
  await page.mouse.move(end.x + end.width / 2, end.y + end.height / 2, { steps: 5 });
  await page.mouse.up();
  await page.keyboard.up(modifier);
  await expect(page.getByRole('dialog', { name: '确认文件操作' })).toBeVisible();
  await page.getByRole('button', { name: `确认${label}`, exact: true }).click();
  await expect.poll(() => calls(page, 'folder.transfer')).toHaveLength(1);
  expect((await calls(page, 'folder.transfer'))[0].params).toEqual({ operation, sourceProject: 'source', sourceItem: 'main', sourceEntryId: 'source-file', targetProject: 'target', targetItem: 'main', targetFolderId: 'target-root' });
});

test('Shift applied after drag begins still transfers once', async ({ page }) => {
  await setup(page); await enter(page, 'source');
  const source = page.locator('.directory-row').filter({ has: page.locator('[data-item-id="source-file"]') });
  const target = page.locator('.dock-slot[data-drop-project="target"]');
  const start = (await source.boundingBox())!, end = (await target.boundingBox())!;
  await page.mouse.move(start.x + start.width / 2, start.y + start.height / 2);
  await page.mouse.down();
  await page.mouse.move(end.x + end.width / 2, end.y + end.height / 2, { steps: 5 });
  await page.keyboard.down('Shift'); await page.mouse.up(); await page.keyboard.up('Shift');
  await expect(page.getByRole('dialog', { name: '确认文件操作' })).toBeVisible();
  await page.getByRole('button', { name: '确认移动', exact: true }).click();
  await expect.poll(() => calls(page, 'folder.transfer')).toHaveLength(1);
});

test('held press and release outside the dock do not propose a disk move', async ({ page }) => {
  await setup(page); await enter(page, 'source');
  const source = page.locator('.directory-row').filter({ has: page.locator('[data-item-id="source-file"]') });
  const start = (await source.boundingBox())!;
  await page.mouse.move(start.x + start.width / 2, start.y + start.height / 2);
  await page.keyboard.down('Shift'); await page.mouse.down();
  await page.waitForTimeout(350);
  await page.mouse.move(1000, 900, { steps: 5 }); await page.mouse.up(); await page.keyboard.up('Shift');
  await expect(page.getByRole('dialog', { name: '确认文件操作' })).toHaveCount(0);
  expect(await calls(page, 'folder.transfer')).toHaveLength(0);
});

test('cut then paste between saved roots commits only after confirmation', async ({ page }) => {
  await setup(page);
  await enter(page, 'source');
  await page.locator('.stack-item[data-item-id="source-file"]').click({ button: 'right' });
  await page.getByRole('menuitem', { name: '剪切', exact: true }).click();
  await expect.poll(() => calls(page, 'clipboard.write')).toHaveLength(1);
  await page.locator('.dock-slot[data-drop-project="target"] .dock-project').click({ button: 'right' });
  await page.getByRole('menuitem', { name: '粘贴', exact: true }).click();
  await expect(page.getByRole('dialog', { name: '确认文件操作' })).toBeVisible();
  expect(await calls(page, 'folder.paste')).toHaveLength(0);
  await page.getByRole('button', { name: '确认移动', exact: true }).click();
  await expect.poll(() => calls(page, 'folder.paste')).toHaveLength(1);
  expect((await calls(page, 'folder.paste'))[0].params).toEqual({ token: 'paste-ticket', targetProject: 'target', targetItem: 'main', targetFolderId: 'target-root' });
});
