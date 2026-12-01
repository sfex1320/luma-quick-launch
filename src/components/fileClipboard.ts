import { request } from '../bridge';
import type { ClipboardSource } from '../contracts';
import type { MenuAction } from './ContextMenu';

export type PasteTarget = { projectId: string; itemId: string; folderId?: string; name: string };
export function fileClipboardActions(source: ClipboardSource, notify: (message: string) => void, target?: PasteTarget): MenuAction[] {
  return [
    ...(source.type === 'saved' || source.type === 'folder' ? [{ label: '打开文件目录', action: () => {
      void request('shell.openLocation', { source }).then(result => { if (!result.accepted) notify('系统未接受打开请求'); }).catch(e => notify(e.message));
    } }] : []),
    ...(['copy', 'move'] as const).map(operation => ({ label: operation === 'copy' ? '复制' : '剪切', action: () => {
      void request('clipboard.write', { source, operation }).then(result => {
        if (!result.accepted) throw new Error('剪贴板未接受文件');
        notify(operation === 'copy' ? '已复制文件，可在目标文件夹粘贴' : '已剪切文件，粘贴时才移动');
      }).catch(e => notify(e.message));
    } })),
    ...(target ? [pasteAction(target)] : []),
  ];
}
export function pasteAction(target: PasteTarget): MenuAction {
  return { label: '粘贴', action: () => window.dispatchEvent(new CustomEvent('luma:paste-files', { detail: target })) };
}
