import { Search, Grid2X2, Layers3, Settings2, Workflow } from 'lucide-react';
import { BrandMark } from './BrandMark';

export type SettingsPage = 'projects' | 'overview' | 'history' | 'actions' | 'desktop' | 'opening' | 'appearance' | 'shortcuts' | 'system';

const sections = [
  { page: 'projects', title: '快捷启动', icon: Layers3, pages: ['projects', 'overview', 'history'] },
  { page: 'actions', title: '动作', icon: Workflow, pages: ['actions'] },
  { page: 'desktop', title: '桌面整理', icon: Grid2X2, pages: ['desktop'] },
  { page: 'opening', title: '偏好设置', icon: Settings2, pages: ['opening', 'appearance', 'shortcuts', 'system'] },
] as const;

const labels: Record<SettingsPage, string> = {
  projects: '快捷项', overview: '浮岛预览', history: '最近项目',
  actions: '动作', desktop: '桌面整理', opening: '打开与唤出',
  appearance: '外观', shortcuts: '快捷键', system: '系统与备份',
};

function sectionFor(page: SettingsPage) {
  return sections.find(section => section.pages.some(child => child === page))!;
}

export function settingsPage(section: string | null): SettingsPage {
  return section && Object.hasOwn(labels, section) ? section as SettingsPage : 'projects';
}

type Props = { page: SettingsPage; onSelect: (page: SettingsPage) => void };

export function SettingsSidebar({ page, onSelect, onSearch, onHelp }: Props & { onSearch: () => void; onHelp: () => void }) {
  const active = sectionFor(page);
  return <aside className="cp-sidebar">
    <button className="cp-brand" aria-label="Luma 快捷启动" onClick={() => onSelect('projects')}><BrandMark/><span className="cp-brand-name">LUMA</span></button>
    <nav className="cp-nav" aria-label="设置主导航">{sections.map(section =>
      <button key={section.page} className={section === active ? 'active' : undefined}
        aria-current={active === section ? 'page' : undefined} onClick={() => onSelect(section.page)}>
        <section.icon size={18}/>{section.title}
      </button>
    )}</nav>
    <div className="cp-sidebar-bottom">
      <button onClick={onSearch} aria-label="搜索全部入口"><Search size={16}/>搜索入口<kbd>Ctrl K</kbd></button>
      <button onClick={onHelp}>使用指南</button>
    </div>
  </aside>;
}

export function SettingsTabs({ page, onSelect }: Props) {
  const section = sectionFor(page);
  return section.pages.length > 1 ? <nav className="settings-tabs" aria-label={section.title + '栏目'}>
    {section.pages.map(child => <button key={child} aria-current={child === page ? 'page' : undefined}
      onClick={() => onSelect(child)}>{labels[child]}</button>)}
  </nav> : null;
}

export function settingsHeading(page: SettingsPage) { return sectionFor(page).title; }
