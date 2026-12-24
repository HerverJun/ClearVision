import { afterEach, describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import ResultsFilterBar from '@/components/results/ResultsFilterBar.vue';
import ResultsKpiStrip from '@/components/results/ResultsKpiStrip.vue';
import ResultsTrendCharts from '@/components/results/ResultsTrendCharts.vue';
import type { ResultsQueryFilters, ResultsStatisticsSummary } from '@/types/results';

const emptyStats: ResultsStatisticsSummary = {
  total: 0, executionSucceeded: 0, validDecisions: 0, ok: 0, ng: 0, undetermined: 0, notApplicable: 0,
  invalid: 0, failed: 0, cancelled: 0, timedOut: 0, skipped: 0, executionFailures: 0,
  yieldRate: 0, decisionCoverageRate: 0, avgTime: 0, totalDefects: 0,
};
const sampleStats: ResultsStatisticsSummary = {
  total: 1280, executionSucceeded: 1268, validDecisions: 1260, ok: 1228, ng: 32, undetermined: 0, notApplicable: 0,
  invalid: 8, failed: 12, cancelled: 0, timedOut: 0, skipped: 0, executionFailures: 12,
  yieldRate: 0.9746, decisionCoverageRate: 0.984, avgTime: 19, totalDefects: 32,
};
const baseFilters = (overrides: Partial<ResultsQueryFilters> = {}): ResultsQueryFilters => ({
  source: 'project', projectId: 'p-1', stationId: '', status: 'all', defectType: 'all', diagnosticCode: '',
  flowVersionHash: '', startTime: '2026-12-17T00:00:00Z', endTime: '2026-12-24T00:00:00Z', timePreset: '7d',
  pageIndex: 0, pageSize: 20,
  ...overrides,
});

describe('Results page polish & motion batch 3', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('renders unified KPI strip with valid yield badge and handles zero-data gracefully', async () => {
    const wrapper = mount(ResultsKpiStrip, { props: { statistics: emptyStats, loading: false } });
    expect(wrapper.get('[data-testid="results-kpi-strip"]').text()).toContain('--');
    await wrapper.setProps({ statistics: sampleStats, loading: true });
    expect(wrapper.find('.cv-results-loading-bar').exists()).toBe(true);
    expect(wrapper.text()).toContain('达标');
    wrapper.unmount();
  });

  it('hides chips on default "all" filters, shows chips for active filters, and resets to "all"', async () => {
    const wrapper = mount(ResultsFilterBar, {
      props: {
        filters: baseFilters(),
        projects: [{ id: 'p-1', name: '工程 A', description: '', version: '1.0', createdAt: '', modifiedAt: '' }],
        stations: [],
        loading: false,
        hasItems: true,
        totalCount: 32,
        currentPageCount: 20,
      },
      global: {
        stubs: { PopoverPortal: { template: '<div><slot /></div>' }, DropdownMenuPortal: { template: '<div><slot /></div>' } },
      },
    });
    expect(wrapper.findAll('button[aria-label^="清除"]')).toHaveLength(0);

    await wrapper.setProps({ filters: baseFilters({ status: 'ng', defectType: 'Scratch', timePreset: 'custom' }) });
    expect(wrapper.text()).toContain('判定：NG');
    expect(wrapper.text()).toContain('自定义时间窗');
    const clearBtn = wrapper.findAll('button[aria-label^="清除"]')[0]!;
    await clearBtn.trigger('click');
    await flushPromises();
    expect(wrapper.emitted('update:status')?.[0]).toEqual(['all']);
    wrapper.unmount();
  });

  it('collapses trend charts panel smoothly via accordion toggle and stays compact when empty', async () => {
    const wrapper = mount(ResultsTrendCharts, {
      props: { source: 'project', statistics: emptyStats, trendPoints: [], defectDistribution: [], loading: false },
    });
    const toggle = wrapper.get('[data-testid="btn-toggle-results-charts"]');
    expect(toggle.attributes('aria-expanded')).toBe('true');
    expect(wrapper.find('[data-testid="trend-chart-empty"]').exists()).toBe(true);
    await toggle.trigger('click');
    expect(toggle.attributes('aria-expanded')).toBe('false');
    wrapper.unmount();
  });
});
