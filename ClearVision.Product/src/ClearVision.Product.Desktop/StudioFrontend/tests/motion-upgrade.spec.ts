import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { nextTick, ref, type Component } from 'vue';
import { mount } from '@vue/test-utils';
import { Position } from '@vue-flow/core';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';

vi.mock('@/engine/core/canvas/imageCanvas.js', () => ({
  default: class MockImageCanvas {
    clear() {}
    destroy() {}
    fitToScreen() {}
    resetView() {}
    zoomBy() {}
    getViewState() { return { scale: 1, offsetX: 0, offsetY: 0 }; }
    async loadImage() { return null; }
  },
}));

import FlowEdge from '@/components/workspace/FlowEdge.vue';
import OperatorFlowNode from '@/components/workspace/OperatorFlowNode.vue';
import InspectionCanvas from '@/components/inspection/InspectionCanvas.vue';
import AppShell from '@/components/shell/AppShell.vue';
import { STUDIO_CANVAS_OVERLAY_KEY, type StudioCanvasOverlayContext } from '@/lib/flowGraphBridge';
import type { NodeRuntimeStatus } from '@/lib/flowNodeVisuals';
import { applyStudioTheme, toggleStudioTheme } from '@/lib/theme';

const noop = () => {};
const mockMatchMedia = (matches: boolean): MediaQueryList => ({
  matches, media: '(prefers-reduced-motion: reduce)', onchange: null,
  addEventListener: noop, removeEventListener: noop, addListener: noop, removeListener: noop, dispatchEvent: () => false,
});

function createOverlayMock(statuses: Map<string, NodeRuntimeStatus>) {
  const runtimeMap = ref(statuses);
  const context: StudioCanvasOverlayContext = {
    decisionSourceNodeId: ref(null), globalVarBadges: ref(new Map()), readOnly: ref(false),
    connectedPortIndex: ref(new Map()), expandedNodeIds: ref(new Set<string>()),
    activeConnection: ref(null), hoveredNodeId: ref(null), nodeRuntimeStatuses: runtimeMap,
    onToggleExpand: noop, onRefreshNodeInternals: noop, onRunNode: noop,
    onToggleDisabled: noop, onDuplicateNode: noop, onDeleteNode: noop, onOpenHelp: noop, onDeleteEdge: noop,
  };
  return { runtimeMap, context };
}

describe('Phase 4 Quiet Precision motion upgrades', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-12-23T12:00:00Z'));
    setActivePinia(createPinia());
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    Reflect.deleteProperty(document, 'startViewTransition');
  });

  it('FlowEdge renders active stream overlay only when source/target is running and compatible', async () => {
    const { runtimeMap, context } = createOverlayMock(new Map());
    const wrapper = mount(FlowEdge as Component, {
      props: {
        id: 'e1', source: 'n1', target: 'n2',
        sourceX: 0, sourceY: 0, targetX: 200, targetY: 80,
        sourcePosition: Position.Right, targetPosition: Position.Left,
        data: { sourcePortName: 'Out', targetPortName: 'In', dataType: 'Image', isCompatible: true },
      },
      global: {
        provide: { [STUDIO_CANVAS_OVERLAY_KEY as symbol]: context },
        stubs: { BaseEdge: { template: '<path class="stub-base-edge" />' }, EdgeLabelRenderer: { template: '<div />' } },
      },
    });

    expect(wrapper.find('[data-testid="flow-edge-active-stream"]').exists()).toBe(false);
    runtimeMap.value = new Map([['n1', { state: 'running' }]]);
    await nextTick();
    expect(wrapper.find('[data-testid="flow-edge-active-stream"]').exists()).toBe(true);

    await wrapper.setProps({ data: { sourcePortName: 'Out', targetPortName: 'In', dataType: 'Image', isCompatible: false } });
    expect(wrapper.find('[data-testid="flow-edge-active-stream"]').exists()).toBe(false);
    wrapper.unmount();
  });

  it('OperatorFlowNode applies running pulse and transient completion flash on state transition', async () => {
    const { runtimeMap, context } = createOverlayMock(new Map([['n1', { state: 'running' }]]));
    const wrapper = mount(OperatorFlowNode as Component, {
      props: {
        id: 'n1', type: 'operator', selected: false,
        data: {
          title: '边缘检测', operatorType: 'EdgeDetection', category: '特征提取',
          color: '#47738f', disabled: false, inputs: [], outputs: [], parameters: [],
        },
      },
      global: {
        provide: { [STUDIO_CANVAS_OVERLAY_KEY as symbol]: context },
        stubs: { Handle: { template: '<span />' } },
      },
    });

    const nodeEl = wrapper.find('[data-testid="flow-node-n1"]');
    expect(nodeEl.classes()).toContain('cv-node-running');

    runtimeMap.value = new Map([['n1', { state: 'success', executionTimeMs: 12 }]]);
    await nextTick();
    expect(nodeEl.classes()).not.toContain('cv-node-running');
    expect(nodeEl.classes()).toContain('cv-node-flash-ok');

    vi.advanceTimersByTime(430);
    await nextTick();
    expect(nodeEl.classes()).not.toContain('cv-node-flash-ok');
    wrapper.unmount();
  });

  it('InspectionCanvas triggers NG verdict pulse and throttles rapid consecutive frames', async () => {
    const wrapper = mount(InspectionCanvas, {
      props: { imageUrl: null, outcomeLabel: 'OK', outcomeTone: 'ok', resultKey: null },
    });

    await wrapper.setProps({ outcomeLabel: 'NG', outcomeTone: 'ng', resultKey: 'r1:t1' });
    await nextTick();
    expect(wrapper.find('[data-testid="canvas-outcome-badge"]').classes()).toContain('cv-verdict-pop');
    expect(wrapper.find('[data-testid="canvas-ng-pulse"]').exists()).toBe(true);

    vi.advanceTimersByTime(390);
    await nextTick();
    expect(wrapper.find('[data-testid="canvas-ng-pulse"]').exists()).toBe(false);

    // 450ms 节流窗口内的新帧不触发重复频闪
    await wrapper.setProps({ outcomeLabel: 'NG', outcomeTone: 'ng', resultKey: 'r2:t2' });
    await nextTick();
    expect(wrapper.find('[data-testid="canvas-ng-pulse"]').exists()).toBe(false);

    vi.advanceTimersByTime(100);
    await wrapper.setProps({ outcomeLabel: 'NG', outcomeTone: 'ng', resultKey: 'r3:t3' });
    await nextTick();
    expect(wrapper.find('[data-testid="canvas-ng-pulse"]').exists()).toBe(true);
    wrapper.unmount();
  });

  it('toggleStudioTheme uses startViewTransition progressively, handles rapid double-toggle, and respects reduced-motion', () => {
    applyStudioTheme('light', { persist: false });
    const queued: Array<() => void> = [];
    const startMock = vi.fn((cb: () => void) => { queued.push(cb); });
    Object.defineProperty(document, 'startViewTransition', { value: startMock, configurable: true, writable: true });

    const matchMediaSpy = vi.spyOn(window, 'matchMedia').mockReturnValue(mockMatchMedia(false));
    expect(toggleStudioTheme()).toBe('dark');
    expect(toggleStudioTheme()).toBe('light');
    expect(startMock).toHaveBeenCalledTimes(2);
    // 乱序/先后执行两个队列回调时，过期的第一次切换被忽略，最终保留第二次切换结果
    queued[0]?.();
    expect(document.documentElement.dataset.theme).toBe('light');
    queued[1]?.();
    expect(document.documentElement.dataset.theme).toBe('light');

    matchMediaSpy.mockReturnValue(mockMatchMedia(true));
    expect(toggleStudioTheme()).toBe('dark');
    expect(startMock).toHaveBeenCalledTimes(2);
    expect(document.documentElement.dataset.theme).toBe('dark');
  });

  it('AppShell renders a single sliding active pill bound to the current route', async () => {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: ['projects', 'results', 'inspection', 'stations', 'ai', 'settings'].map((name) => ({
        path: `/${name}`, name, component: { template: '<div />' },
      })),
    });
    await router.push('/projects');
    await router.isReady();

    const wrapper = mount(AppShell, {
      global: {
        plugins: [router],
        stubs: { AccountMenu: true, CommandPalette: true, UiTooltip: { template: '<slot />' } },
      },
    });
    expect(wrapper.findAll('[data-testid="nav-active-pill"]')).toHaveLength(1);

    await router.push('/results');
    await nextTick();
    expect(wrapper.findAll('[data-testid="nav-active-pill"]')).toHaveLength(1);
    expect(wrapper.find('[data-testid="nav-results"] [data-testid="nav-active-pill"]').exists()).toBe(true);
    wrapper.unmount();
  });
});
