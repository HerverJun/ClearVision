import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { nextTick } from 'vue';
import { createPinia, setActivePinia } from 'pinia';
import { flushPromises, mount } from '@vue/test-utils';
import { apiClient } from '@/lib/apiClient';
import { useResultsStore } from '@/stores/results';
import FlowCanvasOverlayControls from '@/components/workspace/FlowCanvasOverlayControls.vue';
import ResultCompareDialog from '@/components/results/ResultCompareDialog.vue';
import type { InspectionHistoryDetail, PreviousSuccessResult, ResultListRow } from '@/types/results';

function deferred<T>() {
  let resolve!: (val: T) => void;
  let reject!: (err: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

function makeProjectRow(id: string): ResultListRow {
  return {
    key: `project:${id}`,
    source: 'project',
    id,
    projectId: 'proj-1',
    timestamp: '2026-12-24T00:00:00Z',
    status: 'OK',
    executionOutcome: 'Succeeded',
    decisionOutcome: 'OK',
    outcomeCategory: 'ok',
    outcomeLabel: 'OK',
    outcomeTone: 'ok',
    processingTimeMs: 12,
    defectCount: 0,
    confidenceScore: 0.99,
    diagnosticCode: null,
    diagnosticMessage: null,
    flowVersionHash: 'abc123',
    hasImage: true,
    imageReference: `/api/projects/proj-1/inspection-results/${id}/image`,
    hasOutputData: true,
    hasAnalysisData: false,
    raw: { id, projectId: 'proj-1', status: 'OK', defectCount: 0, timestamp: '2026-12-24T00:00:00Z' },
  };
}

function makeDetail(id: string): InspectionHistoryDetail {
  return {
    id,
    projectId: 'proj-1',
    status: 'OK',
    defectCount: 0,
    defects: [],
    timestamp: '2026-12-24T00:00:00Z',
    hasImage: true,
    imageMissing: false,
    imageReference: `/api/projects/proj-1/inspection-results/${id}/image`,
    hasEvidenceManifest: false,
  };
}

function makeSummary(resultId: string, status = 'OK', defectCount = 0) {
  return { resultId, projectId: 'proj-1', status, processingTimeMs: 10, defectCount, timestamp: '2026-12-24T00:00:00Z' };
}

describe('Audit Batch 1 P1 regression guards', () => {
  const origCreateObjectURL = URL.createObjectURL;
  const origRevokeObjectURL = URL.revokeObjectURL;

  beforeEach(() => {
    setActivePinia(createPinia());
  });

  afterEach(() => {
    vi.restoreAllMocks();
    Object.defineProperty(URL, 'createObjectURL', { value: origCreateObjectURL, configurable: true, writable: true });
    Object.defineProperty(URL, 'revokeObjectURL', { value: origRevokeObjectURL, configurable: true, writable: true });
  });

  it('aborts image fetch & prevents orphan ObjectURL when detail drawer closes before loadDetail resolves', async () => {
    const store = useResultsStore();
    const d1 = deferred<InspectionHistoryDetail>();
    vi.spyOn(apiClient, 'get').mockImplementation(() => d1.promise);
    const getBlobSpy = vi.spyOn(apiClient, 'getBlob');

    const openTask = store.openRowDetail(makeProjectRow('row-a'));
    store.closeDetail();
    d1.resolve(makeDetail('row-a'));
    await openTask;
    await flushPromises();

    expect(store.detailOpen).toBe(false);
    expect(store.detail).toBeNull();
    expect(store.detailImageUrl).toBeNull();
    expect(getBlobSpy).not.toHaveBeenCalled();
  });

  it('ignores out-of-order detail & compare responses when switching rows rapidly', async () => {
    const store = useResultsStore();
    const detailA = deferred<InspectionHistoryDetail>();
    const detailB = deferred<InspectionHistoryDetail>();
    const prevA = deferred<PreviousSuccessResult>();
    const prevB = deferred<PreviousSuccessResult>();

    vi.spyOn(apiClient, 'get').mockImplementation((path: string) => {
      if (path.includes('row-a/previous-success')) return prevA.promise;
      if (path.includes('row-b/previous-success')) return prevB.promise;
      if (path.includes('row-a')) return detailA.promise;
      return detailB.promise;
    });
    const getBlobSpy = vi.spyOn(apiClient, 'getBlob').mockResolvedValue({
      blob: new Blob(['img'], { type: 'image/png' }),
      headers: new Headers(),
    });
    Object.defineProperty(URL, 'createObjectURL', { value: vi.fn(() => 'blob:mock-row-b'), configurable: true, writable: true });
    Object.defineProperty(URL, 'revokeObjectURL', { value: vi.fn(), configurable: true, writable: true });

    const taskA = store.openRowDetail(makeProjectRow('row-a'));
    const taskB = store.openRowDetail(makeProjectRow('row-b'));

    detailB.resolve(makeDetail('row-b'));
    await taskB;
    detailA.resolve(makeDetail('row-a'));
    await taskA;
    await flushPromises();

    expect(store.activeRow?.id).toBe('row-b');
    expect(store.detail?.id).toBe('row-b');
    expect(getBlobSpy).toHaveBeenCalledTimes(1);
    expect(getBlobSpy).toHaveBeenCalledWith('/projects/proj-1/inspection-results/row-b/image');

    const pA = store.findPreviousSuccess('proj-1', 'row-a');
    const pB = store.findPreviousSuccess('proj-1', 'row-b');
    prevB.resolve({
      found: true, isFlowVersionFallback: false, queryLimit: 50, warnings: [],
      currentSummary: makeSummary('row-b'), referenceSummary: makeSummary('ref-b'),
    });
    await pB;
    prevA.resolve({
      found: true, isFlowVersionFallback: false, queryLimit: 50, warnings: [],
      currentSummary: makeSummary('row-a'), referenceSummary: makeSummary('ref-a'),
    });
    await pA;

    expect(store.previousSuccess?.referenceSummary?.resultId).toBe('ref-b');
  });

  it('FlowCanvasOverlayControls keeps zoom controls below operator flyout and reserves minimap space', async () => {
    const wrapper = mount(FlowCanvasOverlayControls, {
      props: {
        readOnly: true,
        canUndo: true,
        canRedo: false,
        canPaste: false,
        boxSelectMode: false,
        zoomPercent: 100,
        showMinimap: false,
        minimapUserVisible: false,
        incompatibleEdges: [{
          edgeId: 'e1', sourceNodeId: 'n1', targetNodeId: 'n2',
          sourcePortId: 'p1', targetPortId: 'p2', sourcePortName: 'Out', targetPortName: 'In',
          sourceType: 'Image', targetType: 'Int', message: 'Image -> Int 不兼容',
        }],
        selectedEdgeId: null,
        contextMenu: { open: false, kind: 'pane', x: 0, y: 0, nodeId: null },
        contextNode: null,
        helpOpen: false,
        helpTitle: '',
        helpSubtitle: '',
        helpContent: '',
      },
      global: { stubs: { UiTooltip: { template: '<slot />' }, UiDialog: { template: '<div />' } } },
    });

    const zoomBar = wrapper.get('[data-testid="canvas-zoom-controls"]');
    expect(zoomBar.classes()).toContain('z-30');
    expect(zoomBar.classes()).not.toContain('z-[110]');
    expect(zoomBar.classes()).toContain('max-w-[calc(100%-28px)]');

    await wrapper.setProps({ showMinimap: true });
    await nextTick();
    expect(zoomBar.classes()).toContain('max-w-[calc(100%-214px)]');

    // 只读徽标与不兼容告警条位于同一 flex 顶部容器，防止重叠
    const readonlyBadge = wrapper.get('[data-testid="canvas-readonly-badge"]');
    const banner = wrapper.get('[data-testid="canvas-incompatible-edges-banner"]');
    expect(readonlyBadge.element.parentElement).toBe(banner.element.parentElement);
    wrapper.unmount();
  });

  it('ResultCompareDialog wraps diff tables in horizontal scroll containers', () => {
    const wrapper = mount(ResultCompareDialog, {
      props: {
        open: true,
        target: makeProjectRow('row-a'),
        candidates: [makeProjectRow('row-b')],
        previousSuccess: null,
        comparison: {
          leftSummary: makeSummary('row-b', 'OK', 0),
          rightSummary: makeSummary('row-a', 'NG', 1),
          compatibility: {
            flowVersionCompatible: true, calibrationBundleCompatible: true,
            onlySafePreviewComparison: false, hasUnknownFields: false,
          },
          warnings: [],
          fieldDiffs: [{ path: 'outputs.veryLongNestedFieldPath.subKey', label: '宽度', diffType: 'Changed', severity: 'high', leftValuePreview: '10', rightValuePreview: '20' }],
          traceabilityDiff: [{ path: 'flowVersionHash', label: '流程哈希', diffType: 'Changed', severity: 'medium', leftValuePreview: 'aaa', rightValuePreview: 'bbb' }],
        },
        loadingPreviousSuccess: false,
        loadingComparison: false,
        errorMessage: '',
      },
      global: { stubs: { DialogPortal: { template: '<div><slot /></div>' } } },
    });

    const tables = wrapper.findAll('table');
    expect(tables).toHaveLength(2);
    for (const t of tables) {
      expect(t.element.parentElement?.classList.contains('overflow-x-auto')).toBe(true);
    }
    wrapper.unmount();
  });
});
