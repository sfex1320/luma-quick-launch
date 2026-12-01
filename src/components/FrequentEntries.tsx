import { useEffect, useState } from 'react';
import type { LaunchItem, Project } from '../contracts';
import { frequentEntries, subscribeLaunches, type LaunchUse } from '../core/frequentEntries';
import { ItemIcon } from './ItemIcon';

export function FrequentEntries({ projects, onOpen }: { projects: Project[]; onOpen: (p: Project, item: LaunchItem) => void }) {
  const [rows, setRows] = useState<LaunchUse[]>([]);
  useEffect(() => {
    let sequence = 0;
    const refresh = () => {
      const id = ++sequence;
      void frequentEntries().then(result => { if (id === sequence) setRows(result); });
    };
    refresh();
    const unsubscribe = subscribeLaunches(refresh);
    return () => { sequence++; unsubscribe(); };
  }, []);
  const entries = rows.flatMap(row => {
    const project = projects.find(p => p.id === row.projectId);
    const item = project?.items.find(entry => entry.id === row.itemId);
    return project && item ? [{ project, item }] : [];
  }).slice(0, 4);

  return <section className="frequent-entries" aria-label="常用入口"><h3>常用入口</h3>{entries.length === 0 && <p>打开过的快捷项会出现在这里。</p>}<div>
    {entries.map(({ project, item }) => <button key={JSON.stringify([project.id, item.id])} title={item.name}
      onClick={() => onOpen(project, item)}><ItemIcon kind={item.kind} size={22} color={project.color}
        projectId={project.id} itemId={item.id} pathKey={item.path}/><span>{item.name}</span></button>)}
  </div></section>;
}
