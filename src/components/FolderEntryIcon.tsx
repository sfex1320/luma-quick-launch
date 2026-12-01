import { useEffect, useRef, useState } from 'react';
import type { Color, FolderEntry } from '../contracts';
import { ItemIcon } from './ItemIcon';
import { loadFolderThumbnail } from './folder-thumbnail-cache';
import './folder-thumbnail.css';

type VisibilityListener = (visible: boolean) => void;
const listeners = new Map<Element, VisibilityListener>();
let sharedObserver: IntersectionObserver | undefined;

function observeThumbnail(element: Element, listener: VisibilityListener) {
  sharedObserver ??= new IntersectionObserver(records => {
    for (const record of records) listeners.get(record.target)?.(record.isIntersecting);
  });
  listeners.set(element, listener);
  sharedObserver.observe(element);
  return () => {
    listeners.delete(element);
    sharedObserver?.unobserve(element);
    if (!listeners.size) { sharedObserver?.disconnect(); sharedObserver = undefined; }
  };
}

export function FolderEntryIcon({ projectId, itemId, entry, color, size = 38 }: { projectId: string; itemId: string; entry: FolderEntry; color: Color; size?: number }) {
  const container = useRef<HTMLSpanElement>(null);
  const [image, setImage] = useState<string | null>(null);
  useEffect(() => {
    const element = container.current;
    setImage(null);
    if (!element || entry.kind !== 'file') return;
    let generation = 0, visible = false;
    const stop = observeThumbnail(element, intersects => {
      if (intersects === visible) return;
      visible = intersects; const current = ++generation;
      if (!visible) { setImage(null); return; }
      void loadFolderThumbnail(projectId, itemId, entry.id).then(result => { if (generation === current) setImage(result); });
    });
    return () => { generation++; stop(); };
  }, [projectId, itemId, entry.id, entry.kind]);
  return <span ref={container} className="folder-entry-icon" style={{ width: size, height: size }}>
    {image ? <img className="file-thumbnail" src={image} alt="" draggable={false} onError={() => setImage(null)}/> : <ItemIcon kind={entry.kind} color={color} size={size}/>}
  </span>;
}
