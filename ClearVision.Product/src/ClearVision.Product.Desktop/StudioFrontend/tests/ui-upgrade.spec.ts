import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { mount, flushPromises } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { nextTick } from 'vue';
import UiSelect from '@/components/ui/UiSelect.vue';
import UiTabs from '@/components/ui/UiTabs.vue';
import ParameterPanel from '@/components/workspace/ParameterPanel.vue';
import CommandPalette from '@/components/shell/CommandPalette.vue';
import ResultsTrendCharts from '@/components/results/ResultsTrendCharts.vue';
import { useWorkspaceStore } from '@/stores/workspace';
import { useAuthStore } from '@/stores/auth';
import { Capabilities } from '@/lib/permissions';
import type { FlowOperatorNode, OperatorMetadata } from '@/types/studio';

describe('StudioFrontend UI Upgrade (Phase 1-3 contracts)', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    if (typeof globalThis.ResizeObserver === 'undefined') {
      globalThis.ResizeObserver = class {
        observe() {}
        unobserve() {}
        disconnect() {}
      } as unknown as typeof ResizeObserver;
    }
  });

  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('UiSelect maps empty-string option cleanly without throwing and renders selected label', () => {
    const wrapper = mount(UiSelect, {
      props: {
        modelValue: '',
        testId: 'test-select',
        options: [
          { value: '', label: '全部工站' },
          { value: 'st-1', label: '1号视觉站', badge: '在线' },
        ],
      },
    });
    expect(wrapper.get('[data-testid="test-select"]').text()).toContain('全部工站');
  });

  it('UiTabs emits updated tab value and renders optional count', async () => {
    const wrapper = mount(UiTabs, {
      props: {
        modelValue: 'all',
        items: [
          { value: 'all', label: '全部', count: 5, testId: 't-all' },
          { value: 'online', label: '在线', count: 3, testId: 't-online' },
        ],
      },
    });
    expect(wrapper.get('[data-testid="t-all"]').text()).toContain('全部');
    expect(wrapper.get('[data-testid="t-all"]').text()).toContain('(5)');
    await wrapper.get('[data-testid="t-online"]').trigger('click');
    await nextTick();
    expect(wrapper.emitted('update:modelValue')?.at(-1)).toEqual(['online']);
  });

  it('ParameterPanel deduplicates basic info, filters complex parameter sets, and collapses groups', async () => {
    const params = Array.from({ length: 7 }, (_, i) => ({
      name: `Param${i}`,
      displayName: i === 0 ? '曝光时间' : `参数${i}`,
      dataType: 'int',
      defaultValue: i * 10,
      group: i < 4 ? '基础参数' : '高级参数',
      description: `参数${i}详细说明`,
    }));
    const node: FlowOperatorNode = {
      id: 'node-12345678',
      name: '相机采集',
      type: 'ImageAcquisition',
      x: 100,
      y: 100,
      parameters: params.map((p) => ({ name: p.name, value: p.defaultValue })),
    };
    const metadata: OperatorMetadata = {
      type: 'ImageAcquisition',
      displayName: '图像采集',
      category: '采集',
      parameters: params,
    };

    const wrapper = mount(ParameterPanel, {
      props: { node, metadata },
    });

    // Duplicate "基础信息" section removed
    expect(wrapper.text()).not.toContain('基础信息');
    // Filter bar appears when >= 6 parameters
    const filterInput = wrapper.get('[data-testid="param-filter-input"]');
    await filterInput.setValue('曝光');
    expect(wrapper.findAll('[data-param-name]').length).toBe(1);
    expect(wrapper.find('[data-param-name="Param0"]').exists()).toBe(true);

    // Clear filter -> 2 collapsible groups visible
    await filterInput.setValue('');
    expect(wrapper.findAll('[data-param-group]').length).toBe(2);
  });

  it('CommandPalette searches settings and dispatches workspace add-operator event on Enter', async () => {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/projects', name: 'projects', component: { template: '<div />' } },
        { path: '/projects/:id/workspace', name: 'workspace', component: { template: '<div />' } },
        { path: '/settings', name: 'settings', component: { template: '<div />' } },
      ],
    });
    await router.push('/projects/p1/workspace');
    await router.isReady();

    const auth = useAuthStore();
    auth.token = 't';
    auth.user = { id: 'u1', userId: 'u1', username: 'admin', role: 'Admin', capabilities: [Capabilities.PROJECT_EDIT] };

    const workspace = useWorkspaceStore();
    workspace.currentProject = { id: 'p1', name: '测试工程', flow: { operators: [], connections: [] } };
    workspace.operators = [
      { type: 'Thresholding', displayName: '全局阈值二值化', category: '分割与区域', parameters: [] },
    ];

    const addedOps: OperatorMetadata[] = [];
    const listener = (e: Event) => addedOps.push((e as CustomEvent<OperatorMetadata>).detail);
    window.addEventListener('cv:workspace-add-operator', listener);

    const wrapper = mount(CommandPalette, {
      attachTo: document.body,
      props: { open: true },
      global: { plugins: [router] },
    });
    await flushPromises();
    await nextTick();

    const input = document.querySelector<HTMLInputElement>('[data-testid="command-palette-input"]');
    expect(input).not.toBeNull();
    input!.value = '二值化';
    input!.dispatchEvent(new Event('input'));
    await nextTick();

    input!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    await nextTick();
    expect(addedOps.length).toBe(1);
    expect(addedOps[0]?.type).toBe('Thresholding');

    window.removeEventListener('cv:workspace-add-operator', listener);
    wrapper.unmount();
  });

  it('ResultsTrendCharts omits false 0% red dots on empty time buckets', () => {
    const wrapper = mount(ResultsTrendCharts, {
      props: {
        source: 'project',
        loading: false,
        statistics: {
          total: 5,
          executionSucceeded: 5,
          validDecisions: 5,
          ok: 5,
          ng: 0,
          undetermined: 0,
          notApplicable: 0,
          invalid: 0,
          failed: 0,
          cancelled: 0,
          timedOut: 0,
          skipped: 0,
          executionFailures: 0,
          yieldRate: 1,
          decisionCoverageRate: 1,
          avgTime: 11,
          totalDefects: 0,
        },
        trendPoints: [
          { timestamp: '2026-12-08T01:00:00Z', totalCount: 0, okCount: 0, ngCount: 0, failureCount: 0, yieldRate: 0, defectCount: 0, avgTimeMs: 0 },
          { timestamp: '2026-12-08T02:00:00Z', totalCount: 3, okCount: 3, ngCount: 0, failureCount: 0, yieldRate: 1, defectCount: 0, avgTimeMs: 12 },
          { timestamp: '2026-12-08T03:00:00Z', totalCount: 0, okCount: 0, ngCount: 0, failureCount: 0, yieldRate: 0, defectCount: 0, avgTimeMs: 0 },
          { timestamp: '2026-12-08T04:00:00Z', totalCount: 2, okCount: 2, ngCount: 0, failureCount: 0, yieldRate: 1, defectCount: 0, avgTimeMs: 10 },
        ],
        defectDistribution: [],
      },
    });
    expect(wrapper.findAll('[data-testid="trend-valid-dot"]').length).toBe(2);
  });
});
