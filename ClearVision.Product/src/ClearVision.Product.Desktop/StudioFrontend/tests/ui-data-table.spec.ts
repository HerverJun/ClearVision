import { describe, it, expect, beforeEach } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { h } from 'vue';
import UiDataTable, { type UiDataTableColumn } from '@/components/ui/UiDataTable.vue';
import ResultsTable from '@/components/results/ResultsTable.vue';
import type { ResultListRow } from '@/types/results';

interface SampleItem {
  id: string;
  name: string;
  costMs: number;
  note: string;
}

const POPOVER_STUBS = {
  PopoverPortal: { template: '<div><slot /></div>' },
  PopoverContent: { template: '<div data-testid="table-columns-popover"><slot /></div>' },
};

describe('UiDataTable & ResultsTable (TanStack Table v9)', () => {
  beforeEach(() => {
    if (typeof globalThis.ResizeObserver === 'undefined') {
      globalThis.ResizeObserver = class {
        observe() {}
        unobserve() {}
        disconnect() {}
      } as unknown as typeof ResizeObserver;
    }
  });

  const columns: UiDataTableColumn<SampleItem>[] = [
    { id: 'name', header: '名称', sortable: true, accessor: (r) => r.name },
    { id: 'costMs', header: '耗时', align: 'right', sortable: true, accessor: (r) => r.costMs },
    { id: 'note', header: '备注', hideable: true, accessor: (r) => r.note },
  ];

  const rows: SampleItem[] = [
    { id: 'r1', name: 'B-产线', costMs: 42, note: '正常' },
    { id: 'r2', name: 'A-产线', costMs: 18, note: '高速' },
    { id: 'r3', name: 'C-产线', costMs: 95, note: '告警' },
  ];

  it('sorts rows on sortable column header click and toggles hideable columns', async () => {
    const wrapper = mount(UiDataTable<SampleItem>, {
      props: {
        rows,
        columns,
        rowKey: (r) => r.id,
        rowTestId: (r) => `sample-row-${r.id}`,
        activeRowKey: 'r2',
        showColumnToggle: true,
        testId: 'sample-table',
      },
      slots: {
        'cell-name': ({ row }: { row: SampleItem }) => h('span', { class: 'cell-name' }, row.name),
      },
      global: { stubs: POPOVER_STUBS },
    });

    const getOrder = () => wrapper.findAll('tbody tr').map((tr) => tr.attributes('data-testid'));
    expect(getOrder()).toEqual(['sample-row-r1', 'sample-row-r2', 'sample-row-r3']);
    expect(wrapper.get('[data-testid="sample-row-r2"]').classes()).toContain('bg-action-soft/50');

    // Numeric sorting defaults to descending first in TanStack Table, then ascending, then reset
    await wrapper.get('[data-testid="sort-col-costMs"]').trigger('click');
    expect(getOrder()).toEqual(['sample-row-r3', 'sample-row-r1', 'sample-row-r2']);
    await wrapper.get('[data-testid="sort-col-costMs"]').trigger('click');
    expect(getOrder()).toEqual(['sample-row-r2', 'sample-row-r1', 'sample-row-r3']);
    await wrapper.get('[data-testid="sort-col-costMs"]').trigger('click');
    expect(getOrder()).toEqual(['sample-row-r1', 'sample-row-r2', 'sample-row-r3']);

    // Toggle visibility of hideable column "note"
    await wrapper.get('[data-testid="btn-table-columns"]').trigger('click');
    await flushPromises();
    const noteToggle = wrapper.get('[data-testid="toggle-col-note"]');
    expect(wrapper.findAll('thead th')).toHaveLength(3);
    await noteToggle.setValue(false);
    expect(wrapper.findAll('thead th')).toHaveLength(2);
    await noteToggle.setValue(true);
    expect(wrapper.findAll('thead th')).toHaveLength(3);
    wrapper.unmount();
  });

  it('renders empty state and supports current-page sorting in ResultsTable while keeping pagination contracts', async () => {
    const emptyWrapper = mount(ResultsTable, {
      props: {
        items: [],
        source: 'project',
        totalCount: 0,
        pageIndex: 0,
        pageSize: 20,
        loading: false,
        activeRowKey: null,
      },
    });
    expect(emptyWrapper.get('[data-testid="results-table-empty"]').text()).toContain('暂无符合筛选条件');
    emptyWrapper.unmount();

    const makeRow = (id: string, ms: number): ResultListRow => ({
      key: `project:${id}`,
      source: 'project',
      id,
      projectId: 'p1',
      timestamp: '2026-12-20T08:00:00Z',
      status: 'OK',
      executionOutcome: 'Succeeded',
      decisionOutcome: 'Ok',
      outcomeCategory: 'ok',
      outcomeLabel: 'OK',
      outcomeTone: 'ok',
      processingTimeMs: ms,
      defectCount: 0,
      flowVersionHash: 'abcdef123456',
      hasImage: false,
      hasOutputData: false,
      hasAnalysisData: false,
      raw: { id, projectId: 'p1', status: 'OK', defectCount: 0, timestamp: '2026-12-20T08:00:00Z' },
    });

    const tableWrapper = mount(ResultsTable, {
      props: {
        items: [makeRow('a', 35), makeRow('b', 12), makeRow('c', 80)],
        source: 'project',
        totalCount: 3,
        pageIndex: 0,
        pageSize: 20,
        loading: false,
        activeRowKey: null,
      },
    });

    await tableWrapper.get('[data-testid="sort-col-processingTimeMs"]').trigger('click');
    const sortedIds = tableWrapper.findAll('tbody tr').map((tr) => tr.attributes('data-testid'));
    expect(sortedIds).toEqual(['result-row-c', 'result-row-a', 'result-row-b']);
    expect(tableWrapper.find('[data-testid="results-pagination"]').exists()).toBe(true);
    tableWrapper.unmount();
  });
});
