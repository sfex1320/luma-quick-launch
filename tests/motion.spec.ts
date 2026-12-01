import { test, expect, type Page } from '@playwright/test';
import { initialState } from '../src/data';

async function loadDock(page: Page, reducedMotion = false, width = 640, motionSpeed?: 'relaxed' | 'standard' | 'brisk') {
  const initial = structuredClone(initialState);
  initial.preferences.reducedMotion = reducedMotion;
  initial.preferences.width = width;
  if (motionSpeed) (initial.preferences as any).motionSpeed = motionSpeed;
  if (width === 320) initial.projects = initial.projects.slice(0, 1);
  await page.addInitScript(({ initial }) => {
    const listeners: Array<(event: { data: unknown }) => void> = [];
    let visibilityId = 0;
    const host = window as any;
    host.__motionCalls = [];
    host.__motionShow = (visible: boolean, stateRevision?: number) => listeners.forEach(listener => listener({ data: {
      protocol: 1, type: 'event', event: 'window.visibility', data: { visible, visibilityId: ++visibilityId, stateRevision },
    } }));
    host.__motionState = initial;
    host.chrome = host.chrome || {};
    host.chrome.webview = {
      addEventListener: (_: string, listener: typeof listeners[number]) => listeners.push(listener),
      postMessage: (req: any) => {
        host.__motionCalls.push(req);
        // Hold a fresh expanded layout until the test explicitly acknowledges it.
        const respond = () => listeners.forEach(listener => listener({ data: { protocol: 1,
          type: 'response', id: req.id, ok: true,
          result: req.method === 'app.getState' ? host.__motionState : { applied: true },
        } }));
        if (req.method === 'window.sync' && req.params.expanded && host.__holdMotionLayout) host.__motionAcks.push(respond);
        else setTimeout(respond, 0);
      },
    };
    host.__motionAcks = [];
  }, { initial });
  await page.goto('/?view=dock&mode=native');
  await expect(page.locator('.dock-handle')).toBeAttached();
}

test('each wake reports its viewport scale, hit rectangles and fresh acknowledgement id', async ({ browser }) => {
  const context = await browser.newContext({ baseURL: test.info().project.use.baseURL, deviceScaleFactor: 1.75 });
  try {
    const page = await context.newPage();
    await loadDock(page, true);
    const lastLayout = () => page.evaluate(() => (window as any).__motionCalls.filter((c: any) => c.method === 'window.sync').at(-1)?.params);
    for (const id of [1, 3]) {
      await page.evaluate(() => (window as any).__motionShow(true));
      await expect.poll(lastLayout).toMatchObject({ expanded: true, devicePixelRatio: 1.75, visibilityId: id, idleReleaseEligible: false });
      const { rects } = await lastLayout();
      const box = await page.locator('.dock').boundingBox();
      expect(box).toBeTruthy();
      const x = box!.x + box!.width / 2, y = box!.y + box!.height / 2;
      expect(rects.some((r: DOMRect) => x >= r.x && x <= r.x + r.width && y >= r.y && y <= r.y + r.height)).toBe(true);
      await page.evaluate(() => (window as any).__motionShow(false));
      await expect.poll(lastLayout).toMatchObject({ expanded: false, visibilityId: id + 1 });
    }
  } finally { await context.close(); }
});

test('warm shows read workspace data again only after a missed edit or from an older host', async ({ page }) => {
  await loadDock(page, true);
  const reads = () => page.evaluate(() => (window as any).__motionCalls.filter((c: any) => c.method === 'app.getState').length);
  const initialReads = await reads();
  await page.evaluate(() => (window as any).__motionShow(true, 0));
  await expect(page.locator('.dock-wrap')).toBeVisible();
  expect(await reads()).toBe(initialReads);
  await page.evaluate(() => {
    const host = window as any;
    host.__motionState.revision++;
    host.__motionState.projects[0].name = '另一窗口保存的项目';
    host.__motionShow(true, 1);
  });
  await expect(page.locator('.dock-project').first()).toContainText('另一窗口保存的项目');
  expect(await reads()).toBe(initialReads + 1);
  await page.evaluate(() => (window as any).__motionShow(true));
  await expect.poll(reads).toBe(initialReads + 2);
});

test('native exit is not reversed by renderer pointer movement or focus changes from other windows', async ({ page }) => {
  await loadDock(page);
  await page.evaluate(() => (window as any).__motionShow(true));
  const wrap = page.locator('.dock-wrap');
  await expect(wrap).toBeVisible();
  await expect.poll(() => wrap.evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  const viewport = await page.evaluate(() => ({ width: document.documentElement.scrollWidth, height: document.documentElement.scrollHeight, innerWidth, innerHeight }));
  expect(viewport.width).toBeLessThanOrEqual(viewport.innerWidth);
  expect(viewport.height).toBeLessThanOrEqual(viewport.innerHeight);
  await page.evaluate(() => (window as any).__motionShow(false));
  await expect(wrap).toHaveClass(/dock-closing/);
  await wrap.evaluate(el => {
    el.getAnimations()[0].pause();
    window.dispatchEvent(new Event('blur'));
    el.dispatchEvent(new PointerEvent('pointermove', { bubbles: true, movementX: 1, movementY: 1 }));
    window.dispatchEvent(new Event('focus'));
  });
  await expect(wrap).toHaveClass(/dock-closing/);
  await wrap.evaluate(el => el.getAnimations()[0].finish());
  await expect(wrap).toHaveCount(0);
  expect(await page.evaluate(() => (window as any).__motionCalls.filter((c: any) => c.method === 'window.sync').at(-1).params.expanded)).toBe(false);
});

test('entrance starts above the edge and waits for expanded layout before a continuous slide', async ({ page }) => {
  await loadDock(page);
  await page.evaluate(() => { (window as any).__holdMotionLayout = true; (window as any).__motionShow(true); });
  const wrap = page.locator('.dock-wrap');
  await expect(wrap).toBeAttached();
  const pending = await wrap.evaluate(el => {
    const a = el.getAnimations()[0];
    return { bottom: el.getBoundingClientRect().bottom, state: a.playState, time: Number(a.currentTime) };
  });
  expect(pending.bottom).toBeLessThan(0);
  expect(pending.state).toBe('paused');
  expect(pending.time).toBe(0);
  await page.evaluate(() => { (window as any).__holdMotionLayout = false; (window as any).__motionAcks.splice(0).forEach((ack: () => void) => ack()); });
  const samples = await wrap.evaluate(el => {
    const a = el.getAnimations()[0]; a.pause();
    const duration = Number(a.effect!.getTiming().duration);
    return { duration, frames: [0, .2, .4, .6, .8, 1].map(part => {
      a.currentTime = duration * part;
      const m = new DOMMatrixReadOnly(getComputedStyle(el).transform);
      return { y: m.m42, scaleX: m.m11, scaleY: m.m22, opacity: Number(getComputedStyle(el).opacity) };
    }) };
  });
  expect(samples.duration).toBe(150);
  samples.frames.forEach((frame, i) => {
    expect(frame.scaleX).toBe(1); expect(frame.scaleY).toBe(1);
    expect(frame.opacity).toBe(1);
    expect(frame.y).toBeLessThanOrEqual(0);
    if (i) expect(frame.y).toBeGreaterThan(samples.frames[i - 1].y);
  });
  expect(samples.frames.at(-1)!.y).toBe(0);
  // Symmetric slow start/end keeps the travel distributed across the duration.
  expect(samples.frames[1].y + samples.frames[4].y).toBeCloseTo(samples.frames[0].y, 3);
});

test('exit remains mounted, reverses at the current frame, and does not sync every animation frame', async ({ page }) => {
  await loadDock(page);
  await page.evaluate(() => (window as any).__motionShow(true));
  const wrap = page.locator('.dock-wrap');
  await expect(wrap).toBeVisible();
  await expect.poll(() => wrap.evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  await page.evaluate(() => { (window as any).__motionCalls = []; (window as any).__motionShow(false); });
  await expect(wrap).toHaveClass(/dock-closing/);
  const before = await wrap.evaluate(el => {
    const a = el.getAnimations()[0]; a.pause(); a.currentTime = 200;
    const bottomMid = el.getBoundingClientRect().bottom;
    a.currentTime = 120;
    const style = getComputedStyle(el);
    return { transform: style.transform, opacity: style.opacity, duration: a.effect!.getTiming().duration, bottomMid };
  });
  expect(before.duration).toBe(260);
  expect(Number(before.opacity)).toBe(1);
  expect(before.bottomMid).toBeGreaterThan(0);
  await page.evaluate(() => (window as any).__motionShow(true));
  await expect(wrap).not.toHaveClass(/dock-closing/);
  const first = await wrap.evaluate(el => (el.getAnimations()[0].effect as KeyframeEffect).getKeyframes()[0]);
  expect(first.transform).toBe(before.transform);
  expect(Number(first.opacity)).toBeCloseTo(Number(before.opacity), 4);
  await expect.poll(() => wrap.evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  await page.evaluate(() => { (window as any).__motionCalls = []; (window as any).__motionShow(false); });
  await expect(wrap).toHaveCount(0);
  const calls = await page.evaluate(() => (window as any).__motionCalls.filter((call: any) => call.method === 'window.sync'));
  expect(calls.length).toBeLessThanOrEqual(4);
  expect(calls.at(-1).params.expanded).toBe(false);
});

test('reduced motion exits immediately without retaining an invisible dock', async ({ page }) => {
  await loadDock(page, true);
  await page.evaluate(() => (window as any).__motionShow(true));
  await expect(page.locator('.dock-wrap')).toBeVisible();
  await page.evaluate(() => (window as any).__motionShow(false));
  await expect(page.locator('.dock-wrap')).toHaveCount(0);
  await expect.poll(() => page.evaluate(() => (window as any).__motionCalls.filter((call: any) => call.method === 'window.sync').at(-1).params.expanded)).toBe(false);
});

test('a settled dock drops its entrance effect and releases the detached bar on close', async ({ page }) => {
  await loadDock(page, false, 640, 'relaxed');
  await page.evaluate(() => (window as any).__motionShow(true));
  const wrap = page.locator('.dock-wrap');
  await expect(wrap).toBeVisible();
  await expect.poll(() => wrap.evaluate(el => el.getAnimations().length)).toBe(0);
  await page.evaluate(() => (window as any).__motionShow(false));
  await expect(wrap).toHaveClass(/dock-closing/);
  const exit = await wrap.evaluateHandle(el => {
    const animation = el.getAnimations()[0];
    animation.finish();
    return animation;
  });
  try {
    await expect(wrap).toHaveCount(0);
    await expect.poll(() => exit.evaluate(animation => animation.playState)).toBe('idle');
  } finally {
    await exit.dispose();
  }
});

test('closing the dock also cleans up a completed width animation on its removed nav', async ({ page }) => {
  await loadDock(page);
  await page.evaluate(() => (window as any).__motionShow(true, 0));
  const wrap = page.locator('.dock-wrap');
  await expect(wrap).toBeVisible();
  await page.evaluate(() => {
    const host = window as any;
    host.__motionState.preferences.width = 1040;
    host.__motionShow(true, ++host.__motionState.revision);
  });
  const widthEffect = await page.waitForFunction(() =>
    document.querySelector('.dock[data-width-animating]')?.getAnimations()
      .find(a => (a.effect as KeyframeEffect).getKeyframes().some(frame => String(frame.transform).includes('scaleX'))));
  try {
    await widthEffect.evaluate(animation => animation!.finish());
    await page.evaluate(() => (window as any).__motionShow(false));
    await expect(wrap).toHaveCount(0);
    await expect.poll(() => widthEffect.evaluate(animation => animation!.playState)).toBe('idle');
  } finally {
    await widthEffect.dispose();
  }
});

test('explicit software animation remains enabled when Windows requests reduced motion', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await loadDock(page, false);
  await page.evaluate(() => { (window as any).__holdMotionLayout = true; (window as any).__motionShow(true); });
  const wrap = page.locator('.dock-wrap');
  await expect(wrap).toBeAttached();
  const animation = await wrap.evaluate(el => ({
    reducedMedia: matchMedia('(prefers-reduced-motion: reduce)').matches,
    duration: el.getAnimations()[0].effect!.getTiming().duration,
    bottom: el.getBoundingClientRect().bottom,
    state: el.getAnimations()[0].playState,
  }));
  expect(animation.reducedMedia).toBe(true);
  expect(animation.duration).toBe(150);
  expect(animation.bottom).toBeLessThan(0);
  expect(animation.state).toBe('paused');
});

test('a wider stack keeps its whole painted width inside the native exit region', async ({ page }) => {
  await loadDock(page, false, 320);
  await page.evaluate(() => (window as any).__motionShow(true));
  const wrap = page.locator('.dock-wrap');
  await expect(wrap).toBeVisible();
  await expect.poll(() => wrap.evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  await page.getByRole('button', { name: '打开 品牌设计 主目录，长按展开堆叠', exact: true }).press('ArrowDown');
  await expect(page.locator('.stack-panel')).toBeVisible();
  await page.mouse.move(20, 650);
  await page.evaluate(() => (window as any).__motionShow(false));
  await expect(wrap).toHaveClass(/dock-closing/);
  const coverageAt = (time: number) => wrap.evaluate((el, time) => {
    const a = el.getAnimations()[0]; a.pause(); a.currentTime = time;
    const stack = el.parentElement!.querySelector('.stack-panel')!.getBoundingClientRect();
    const dock = el.querySelector('.dock')!.getBoundingClientRect();
    const rects = (window as any).__motionCalls.filter((call: any) => call.method === 'window.sync').at(-1).params.rects;
    // These points are in the wide stack's painted shadow, above its resting
    // position. Even the bounding boxes of native rounded ShadowBounds must
    // contain them; a stationary-only region cannot cover this trajectory.
    const points = [stack.left - 20, stack.right + 20].map(x => ({ x, y: 20 }));
    return { wider: stack.width > dock.width, covers: points.map(point => rects.some((r: any) =>
      point.x >= r.x - 28 && point.x <= r.x + r.width + 28 &&
      point.y >= r.y - 28 && point.y <= r.y + r.height + 36)),
    stackBottom: stack.bottom };
  }, time);
  const coverage = await coverageAt(120);
  expect(coverage.wider).toBe(true);
  expect(coverage.stackBottom).toBeGreaterThan(20);
  expect(coverage.covers).toEqual([true, true]);
  await page.evaluate(() => (window as any).__motionShow(true));
  await expect(wrap).not.toHaveClass(/dock-closing/);
  expect((await coverageAt(0)).covers).toEqual([true, true]);
});

test('the faster stack retracts completely before the bar follows', async ({ page }) => {
  await loadDock(page, false, 640, 'relaxed');
  await page.evaluate(() => (window as any).__motionShow(true));
  const wrap = page.locator('.dock-wrap');
  await expect(wrap).toBeVisible();
  await expect.poll(() => wrap.evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  await page.getByRole('button', { name: '打开 品牌设计 主目录，长按展开堆叠', exact: true }).press('ArrowDown');
  const panel = page.locator('.stack-panel');
  await expect(panel).toBeVisible();
  const enterTiming = await panel.evaluate(el => { const a = el.getAnimations().at(-1)!; return { duration: Number(a.effect!.getTiming().duration), delay: Number(a.effect!.getTiming().delay) }; });
  expect(enterTiming.duration).toBe(200);
  await expect.poll(() => panel.evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  await page.evaluate(() => (window as any).__motionShow(false));
  // Secondary first on exit; primary first on entrance.
  await expect(wrap).toHaveClass(/dock-closing/);
  await expect(panel).toHaveClass(/stack-leaving/);
  const exitTiming = await panel.evaluate(el => { const a = el.getAnimations().at(-1)!; return { duration: Number(a.effect!.getTiming().duration), delay: Number(a.effect!.getTiming().delay) }; });
  expect(exitTiming).toEqual({ duration: 200, delay: 0 });
  const primary = await wrap.evaluate(el => {
    const a = el.getAnimations()[0]; a.pause(); a.currentTime = 199;
    return { delay: a.effect!.getTiming().delay, y: new DOMMatrixReadOnly(getComputedStyle(el).transform).m42 };
  });
  expect(primary).toEqual({ delay: 200, y: 0 });
  await wrap.evaluate(el => el.getAnimations()[0].play());
  expect(await wrap.evaluate(el => Number(el.getAnimations()[0].effect!.getTiming().duration))).toBe(600);
  await expect(panel).toHaveCount(0);
});

test('switching open groups changes content immediately without replaying the submenu entrance', async ({ page }) => {
  await loadDock(page);
  await page.evaluate(() => (window as any).__motionShow(true));
  await expect.poll(() => page.locator('.dock-wrap').evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  await page.locator('.dock-project').nth(0).press('ArrowDown');
  const panel = page.locator('.stack-panel');
  await expect.poll(() => panel.evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  for (const index of [1, 2, 0, 2, 1]) {
    await page.locator('.dock-project').nth(index).press('ArrowDown');
    const state = await panel.evaluate(el => ({ y: new DOMMatrixReadOnly(getComputedStyle(el).transform).m42,
      slides: el.getAnimations().filter(a => a.playState !== 'finished' && Number(a.effect!.getTiming().duration) > 0).length }));
    expect(state).toEqual({ y: 0, slides: 0 });
  }
});

test('submenu exit completion never shrinks its native reentry region', async ({ page }) => {
  await loadDock(page, false, 640, 'relaxed');
  await page.evaluate(() => (window as any).__motionShow(true));
  await expect.poll(() => page.locator('.dock-wrap').evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  await page.getByRole('button', { name: '打开 品牌设计 主目录，长按展开堆叠', exact: true }).press('ArrowDown');
  const panel = page.locator('.stack-panel');
  await expect.poll(() => panel.evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  const resting = await panel.boundingBox();
  await page.evaluate(() => (window as any).__motionShow(false));
  await page.locator('.dock-wrap').evaluate(el => el.getAnimations()[0].pause());
  await panel.evaluate(el => {
    el.getAnimations().forEach(a => a.finish());
    el.dispatchEvent(new AnimationEvent('animationend', { bubbles: true }));
  });
  const rects = await page.evaluate(() => (window as any).__motionCalls.filter((c: any) => c.method === 'window.sync').at(-1).params.rects);
  expect(rects.some((r: any) => resting!.x + 10 >= r.x && resting!.x + 10 <= r.x + r.width && resting!.y + resting!.height - 10 >= r.y && resting!.y + resting!.height - 10 <= r.y + r.height)).toBe(true);
  await page.evaluate(() => (window as any).__motionShow(true));
  await expect(page.locator('.dock-wrap')).not.toHaveClass(/dock-closing/);
  await expect.poll(() => panel.evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  await expect(panel).toBeVisible();
});

test('a returning submenu reverses from its current frame and waits for the bar on reveal', async ({ page }) => {
  await loadDock(page);
  await page.evaluate(() => (window as any).__motionShow(true));
  const wrap = page.locator('.dock-wrap'), panel = page.locator('.stack-panel');
  await expect.poll(() => wrap.evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  await page.getByRole('button', { name: '打开 品牌设计 主目录，长按展开堆叠', exact: true }).press('ArrowDown');
  await expect.poll(() => panel.evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  await page.evaluate(() => (window as any).__motionShow(false));
  await wrap.evaluate(el => el.getAnimations()[0].pause());
  const before = await panel.evaluate(el => {
    const a = el.getAnimations()[0]; a.pause();
    a.currentTime = Number(a.effect!.getTiming().delay) + Number(a.effect!.getTiming().duration) / 2;
    return getComputedStyle(el).transform;
  });
  await page.evaluate(() => (window as any).__motionShow(true));
  const after = await panel.evaluate(el => {
    const a = el.getAnimations()[0]; a.pause(); a.currentTime = 0;
    return { transform: getComputedStyle(el).transform, delay: a.effect!.getTiming().delay };
  });
  expect(after.transform).toBe(before);
  expect(after.delay).toBe(150);
  await panel.evaluate(el => el.getAnimations()[0].play());
  await expect.poll(() => panel.evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  await page.evaluate(() => (window as any).__motionShow(false));
  await expect(wrap).toHaveCount(0);
  await page.evaluate(() => (window as any).__motionShow(true));
  const history = page.locator('.history-strip');
  await expect(history).toBeAttached();
  await expect(panel).toHaveCount(0);
  expect(await history.evaluate(el => el.getAnimations()[0].effect!.getTiming().delay)).toBe(150);
  await expect.poll(() => history.evaluate(el => el.getAnimations().every(a => a.playState === 'finished'))).toBe(true);
  await expect(history).toBeVisible();
});
