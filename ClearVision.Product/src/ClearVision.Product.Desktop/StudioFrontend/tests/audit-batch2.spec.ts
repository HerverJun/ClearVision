import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { nextTick } from 'vue';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { flushPromises, mount } from '@vue/test-utils';
import { getOperatorTypeDisplayName } from '@/engine/shared/operatorDisplayNames.js';
import { applyStudioTheme } from '@/lib/theme';
import { useProjectsStore } from '@/stores/projects';
import { useResultsStore } from '@/stores/results';
import CommandPalette from '@/components/shell/CommandPalette.vue';
import ResultsView from '@/views/ResultsView.vue';

describe('Audit Batch 2 pure logic & cross-view routing contracts', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('getOperatorTypeDisplayName supports both string fallback and options object', () => {
    expect(getOperatorTypeDisplayName('', '未命名算子')).toBe('未命名算子');
    expect(getOperatorTypeDisplayName('UnknownCustomOp', '自定义算子')).toBe('自定义算子');
    expect(getOperatorTypeDisplayName('UnknownCustomOp', { fallback: '回退名' })).toBe('回退名');
    expect(getOperatorTypeDisplayName('UnknownCustomOp')).toBe('UnknownCustomOp');
    expect(getOperatorTypeDisplayName('Thresholding', { includeType: true })).toContain('Thresholding');
  });

  it('CommandPalette uses unified communication deep links and updates theme label reactively', async () => {
    applyStudioTheme('light', { persist: false });
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/projects', name: 'projects', component: { template: '<div />' } },
        { path: '/settings', name: 'settings', component: { template: '<div />' } },
      ],
    });
    await router.push('/projects');
    await router.isReady();

    const projectsStore = useProjectsStore();
    vi.spyOn(projectsStore, 'fetchProjects').mockResolvedValue([]);

    const wrapper = mount(CommandPalette, {
      props: { open: true },
      global: {
        plugins: [router],
        stubs: { DialogPortal: { template: '<div><slot /></div>' } },
      },
    });
    await flushPromises();

    // 搜索串口 / 资源：命中真实设备通讯子页签而非失效旧路由
    const input = wrapper.get('[data-testid="command-palette-input"]');
    await input.setValue('串口');
    await nextTick();
    expect(wrapper.text()).toContain('设置 · 串口通讯 Profile');
    await wrapper.get('[data-testid="cmd-item-settings-communication-serial"]').trigger('click');
    await flushPromises();
    expect(router.currentRoute.value.fullPath).toBe('/settings?tab=communication&section=serial');

    // 搜索主题并验证切换后文案实时响应
    await input.setValue('主题');
    await nextTick();
    expect(wrapper.text()).toContain('切换为深色主题');

    applyStudioTheme('dark', { persist: false });
    await nextTick();
    expect(wrapper.text()).toContain('切换为浅色主题');
    wrapper.unmount();
  });

  it('ResultsView heals stale deleted projectId and honors ?stationId deep link', async () => {
    const projectsStore = useProjectsStore();
    projectsStore.projects = [
      { id: 'proj-live', name: '在线工程', description: '', version: '1.0', createdAt: '', modifiedAt: '', persistenceRevision: 1 },
    ];
    const resultsStore = useResultsStore();
    resultsStore.filters.projectId = 'proj-deleted';
    vi.spyOn(resultsStore, 'loadStations').mockResolvedValue([]);
    const querySpy = vi.spyOn(resultsStore, 'query').mockResolvedValue();

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [{ path: '/results', name: 'results', component: ResultsView }],
    });
    await router.push('/results');
    await router.isReady();

    const wrapper1 = mount(ResultsView, {
      global: {
        plugins: [router],
        stubs: { ResultsTrendCharts: true, ResultsTable: true, ResultDetailDrawer: true, ResultCompareDialog: true },
      },
    });
    await flushPromises();
    expect(resultsStore.filters.projectId).toBe('proj-live');
    expect(querySpy).toHaveBeenCalledWith(0);
    wrapper1.unmount();

    await router.push('/results?stationId=ST-09');
    const wrapper2 = mount(ResultsView, {
      global: {
        plugins: [router],
        stubs: { ResultsTrendCharts: true, ResultsTable: true, ResultDetailDrawer: true, ResultCompareDialog: true },
      },
    });
    await flushPromises();
    expect(resultsStore.filters.source).toBe('station');
    expect(resultsStore.filters.stationId).toBe('ST-09');
    wrapper2.unmount();
  });
});
