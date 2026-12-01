import { StateSchema, type AppState, type Method, type Methods } from './contracts';
import { initialState } from './data';
import { shortcutMatches } from './core/searchMatch';

let demoState = structuredClone(initialState);

export function previewRequest<M extends Method>(method: M, params: Methods[M]['params']): Methods[M]['result'] {
  let result: unknown;
  switch (method) {
    case 'desktop.preview': case 'desktop.getStatus': case 'desktop.organize': case 'desktop.restore': case 'desktop.saveCategories': case 'desktop.saveOptions': throw new Error('桌面整理仅适用于 Luma 桌面程序；浏览器预览无法读取或修改桌面图标。');
    case 'action.beginDrag': throw new Error('请在桌面版拖动，浏览器预览使用页面内添加区');
    case 'action.run': case 'action.cancel': case 'action.getRun': throw new Error('动作执行仅适用于 Luma 桌面程序；浏览器预览可以编辑和保存。');
    case 'action.getCapabilities': result = {apps: [], tabs:false, note:'浏览器预览无法检测桌面软件能力，保存后请在桌面版运行。'}; break;
    case 'shell.getAppCapabilities': result = { recentSupported: false }; break;
    case 'clipboard.write': case 'clipboard.prepare': case 'folder.paste':
    case 'folder.transfer': throw new Error('请在 Luma 桌面程序中复制、移动文件或创建快捷方式。');
    case 'shortcut.getStatus': result = { bindings: (demoState.preferences.shortcuts ?? []).map(binding => ({ id: binding.id, registered: binding.scope === 'panel', message: binding.scope === 'panel' ? '面板有焦点时生效' : '全局快捷键需在桌面版生效' })) }; break;
    case 'shortcut.setRecording': result = { accepted: true }; break;
    case 'shortcut.execute': throw new Error('原生快捷键执行仅适用于桌面程序。');
    case 'website.inspect': { const url = new URL((params as Methods['website.inspect']['params']).url); result = { url: url.href, title: url.hostname, dataUrl: null }; break; }
    case 'shell.getRecent': result = { entries: [], note: '桌面程序读取 Windows 最近项目；浏览器预览不读取本机历史。' }; break;
    case 'shell.openLocation': case 'shell.openRecent': case 'folder.getPath': case 'folder.createFolder': case 'folder.rename': case 'folder.move': throw new Error('此操作仅适用于 Luma 桌面程序中的真实目录。');
    case 'system.getIntegration': case 'system.setAutoStart': case 'system.createDesktopShortcut':
      throw new Error('请在 Luma 桌面程序中管理开机启动和桌面快捷方式。');
    case 'app.getState': {
      const stored = localStorage.getItem('luma.state.v1');
      if (stored) { try { demoState = StateSchema.parse(JSON.parse(stored)); } catch { throw new Error('预览配置损坏。请在设置中恢复默认配置。'); } }
      result = structuredClone(demoState); break;
    }
    case 'app.saveState': {
      const { state, expectedRevision } = params as Methods['app.saveState']['params'];
      if (expectedRevision !== demoState.revision) throw new Error('配置版本冲突，请刷新后重试');
      const next: AppState = StateSchema.parse({ ...state, revision: expectedRevision + 1 });
      localStorage.setItem('luma.state.v1', JSON.stringify(next)); demoState = next; result = structuredClone(next); break;
    }
    case 'shell.openItem': { const p = params as Methods['shell.openItem']['params']; if(!p.original && demoState.projects.find(project => project.id === p.projectId)?.workflowId) throw new Error('动作执行仅适用于 Luma 桌面程序。'); result = { accepted: true }; break; }
    case 'shell.getIcon': result = { dataUrl: null }; break;
    case 'folder.getThumbnail': result = { dataUrl: null }; break;
    case 'shell.pickFolder': throw new Error('浏览器无法读取完整 Windows 路径，请手动填写；原生内核接入后可直接选择。');
    case 'action.pickFiles': case 'action.resolveDrop': throw new Error('请在 Luma 桌面程序中选择或拖入软件、文件或文件夹。');
    case 'shell.pickFiles': case 'shell.resolveDrop': throw new Error('请在 Luma 桌面程序中选择或拖入文件、软件和文件夹。');
    case 'folder.resolveReference': case 'folder.list': case 'folder.open': throw new Error('请在 Luma 桌面程序中浏览真实目录；浏览器预览不读取本机文件。');
    case 'project.detectTest': case 'project.runTest': throw new Error('请在 Luma 桌面程序中识别并运行项目测试。');
    case 'search.query': {
      const { query, scope, appAliases, fuzzyNames } = params as Methods['search.query']['params'];
      result = { results: scope === 'settings' || scope === 'content' ? [] : demoState.projects.flatMap(p => p.items.filter(i => shortcutMatches(query, `${p.name} ${i.name}`, i.path, i.kind, appAliases, fuzzyNames)).map(i => ({ id: `${p.id}/${i.id}`, title: i.name, subtitle: `${p.name} · ${i.path}`, kind: i.kind, source: 'shortcut' }))).slice(0, 60), indexAvailable: false, note: '浏览器仅预览已保存入口；桌面程序支持 Windows 索引和设置搜索。' }; break;
    }
    case 'search.open': result = { accepted: true }; break;
    case 'search.window': result = { accepted: true }; break;
    case 'search.openUrl': { const url = new URL((params as Methods['search.openUrl']['params']).url); if (!['https:', 'http:'].includes(url.protocol)) throw new Error('只支持 HTTP(S) 网址'); window.open(url.href, '_blank', 'noopener,noreferrer'); result = { accepted: true }; break; }
    case 'history.list': result = { entries: [] }; break;
    case 'history.open': case 'history.remove': case 'history.clear': result = { accepted: true }; break;
    case 'window.closeSearch': result = { accepted: true }; break;
    case 'window.sync': result = { applied: true }; break;
    case 'window.openSettings': result = { accepted: true }; break;
  }
  return result as Methods[M]['result'];
}
