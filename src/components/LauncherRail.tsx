import { useLayoutEffect, useRef, useState, type ComponentProps } from 'react';
import { ChevronLeft, ChevronRight } from 'lucide-react';
import { useRightPan } from './useRightPan';

/** Keep launchers scrollable while the tools and edge controls remain stationary. */
export function LauncherRail({ children, reducedMotion, ...props }: ComponentProps<'div'> & { reducedMotion: boolean }) {
  const wrapper = useRef<HTMLDivElement>(null), viewport = useRef<HTMLDivElement>(null);
  const pan = useRightPan('x');
  const [edges, setEdges] = useState({ overflow: false, left: false, right: false });
  const measure = () => {
    const rail = viewport.current, frame = wrapper.current;
    if (!rail || !frame) return;
    // Compare against the whole frame, so reserving arrow space cannot make
    // the overflow decision oscillate near the threshold.
    const next = { overflow: rail.scrollWidth > frame.clientWidth + 1, left: rail.scrollLeft > 1, right: rail.scrollWidth - rail.clientWidth - rail.scrollLeft > 1 };
    setEdges(previous => previous.overflow === next.overflow && previous.left === next.left && previous.right === next.right ? previous : next);
  };
  useLayoutEffect(() => {
    const rail = viewport.current, frame = wrapper.current;
    if (!rail || !frame) return;
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(frame); observer.observe(rail);
    for (const child of rail.children) observer.observe(child);
    const childrenChanged = new MutationObserver(changes => {
      for (const change of changes) {
        change.removedNodes.forEach(node => { if (node instanceof Element) observer.unobserve(node); });
        change.addedNodes.forEach(node => { if (node instanceof Element) observer.observe(node); });
      }
      measure();
    });
    childrenChanged.observe(rail, { childList: true });
    return () => { childrenChanged.disconnect(); observer.disconnect(); };
  }, []);
  const scroll = (direction: number) => {
    const rail = viewport.current;
    if (rail) rail.scrollBy({ left: direction * Math.max(64, rail.clientWidth * .8), behavior: reducedMotion ? 'instant' : 'smooth' });
  };
  return <div className="dock-launcher-frame" ref={wrapper}>
    {edges.overflow && <button className="dock-scroll-arrow" aria-label="向左浏览快捷项" title="向左浏览快捷项" disabled={!edges.left} onClick={() => scroll(-1)}><ChevronLeft size={18}/></button>}
    <div {...props} {...pan} ref={viewport} className={`dock-launchers${edges.overflow ? ' has-overflow' : ''}`} onScroll={measure} onWheel={event => { if (event.currentTarget.scrollWidth > event.currentTarget.clientWidth) event.currentTarget.scrollLeft += event.deltaY || event.deltaX; }}>{children}</div>
    {edges.overflow && <button className="dock-scroll-arrow" aria-label="向右浏览快捷项" title="向右浏览快捷项" disabled={!edges.right} onClick={() => scroll(1)}><ChevronRight size={18}/></button>}
  </div>;
}
