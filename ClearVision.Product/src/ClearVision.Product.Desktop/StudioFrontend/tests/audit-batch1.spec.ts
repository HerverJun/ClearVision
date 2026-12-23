import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { flushPromises } from '@vue/test-utils';
import { apiClient } from '@/lib/apiClient';
import { useResultsStore } from '@/stores/results';
import type { InspectionHistoryDetail, ResultListRow } from '@/types/results';

function deferred<T>() {
  let resolve!: (val: T) => void;
  const promise = new Promise<T>((res) => {
    resolve = res;
  });
  return { promise, resolve };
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

describe('Results store detail ObjectURL lifecycle contract', () => {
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

  it('skips image blob allocation when detail drawer closes before loadDetail resolves', async () => {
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

  it('skips stale image blob fetch when switching detail rows before previous loadDetail resolves', async () => {
    const store = useResultsStore();
    const detailA = deferred<InspectionHistoryDetail>();
    const detailB = deferred<InspectionHistoryDetail>();
    vi.spyOn(apiClient, 'get').mockImplementation((path: string) =>
      path.includes('row-a') ? detailA.promise : detailB.promise
    );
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
    expect(getBlobSpy).toHaveBeenCalledTimes(1);
    expect(getBlobSpy).toHaveBeenCalledWith('/projects/proj-1/inspection-results/row-b/image');
  });
});
