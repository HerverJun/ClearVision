import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { syncApiSessionBinding } from '@/lib/apiClient';
import {
  buildCurrentPageCsv,
  buildProjectHistoryQueryPath,
  buildStationResultsQueryPath,
  buildStationStatisticsQueryPath,
  useResultsStore,
} from '@/stores/results';
import { createDefaultResultsFilters, DEFAULT_RESULTS_WINDOW_DAYS, resolveTrendInterval } from '@/types/results';

const jsonRes = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('M3-1 Results traceability store & pure contracts', () => {
  let blobSeq = 0;
  let createObjectUrlSpy: ReturnType<typeof vi.fn>;
  let revokeObjectUrlSpy: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-results');
    syncApiSessionBinding('tok-results');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    blobSeq = 0;
    createObjectUrlSpy = vi.fn(() => `blob:res-${++blobSeq}`);
    revokeObjectUrlSpy = vi.fn();
    URL.createObjectURL = createObjectUrlSpy as unknown as typeof URL.createObjectURL;
    URL.revokeObjectURL = revokeObjectUrlSpy as unknown as typeof URL.revokeObjectURL;
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('builds default <=7d window, project/station query params, and surfaces 400 budget errors', async () => {
    const fixedNow = new Date('2026-12-05T08:00:00.000Z');
    const defaults = createDefaultResultsFilters(fixedNow);
    const spanDays = (Date.parse(defaults.endTime) - Date.parse(defaults.startTime)) / 86_400_000;
    expect(spanDays).toBeLessThanOrEqual(DEFAULT_RESULTS_WINDOW_DAYS);
    expect(spanDays).toBe(7);
    expect(resolveTrendInterval(defaults.startTime, defaults.endTime)).toBe('Day');
    expect(resolveTrendInterval('2026-12-04T08:00:00.000Z', '2026-12-05T08:00:00.000Z')).toBe('Hour');

    const projPath = buildProjectHistoryQueryPath('proj-1', { ...defaults, status: 'ng', defectType: 'Scratch', pageIndex: 2, pageSize: 50 });
    expect(projPath).toContain('/inspection/history/proj-1?');
    expect(projPath).toContain('status=ng');
    expect(projPath).toContain('defectType=Scratch');
    expect(projPath).toContain('pageIndex=2');
    expect(projPath).toContain('pageSize=50');

    const stPath = buildStationResultsQueryPath({ ...defaults, source: 'station', stationId: 'ST-01', diagnosticCode: 'CAM_ERR', pageIndex: 1, pageSize: 20 });
    expect(stPath).toContain('/stations/results?');
    expect(stPath).toContain('stationId=ST-01');
    expect(stPath).toContain('diagnosticCode=CAM_ERR');
    expect(stPath).toContain('from=');
    expect(stPath).toContain('to=');
    expect(buildStationStatisticsQueryPath({ ...defaults, source: 'station', stationId: 'ST-01' })).toContain('/stations/statistics?');

    const urls: string[] = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      urls.push(url);
      if (url.includes('/inspection/history/proj-1?')) {
        return jsonRes({ items: [{ id: 'r-1', projectId: 'proj-1', status: 'NG', executionOutcome: 'Succeeded', decisionOutcome: 'Ng', defectCount: 2, processingTimeMs: 42, timestamp: '2026-12-05T07:00:00Z', hasImage: true }], totalCount: 1, pageIndex: 0, pageSize: 20 });
      }
      if (url.includes('/analysis/statistics/proj-1')) return jsonRes({ totalCount: 10, okCount: 8, ngCount: 2, validDecisionCount: 10, yieldRate: 0.8, averageProcessingTimeMs: 35, totalDefects: 3 });
      if (url.includes('/analysis/defect-distribution/proj-1')) return jsonRes({ items: [{ defectType: 'Scratch', count: 3, percentage: 100 }] });
      if (url.includes('/analysis/trend/proj-1')) return jsonRes({ error: 'ANALYSIS_TIME_RANGE_LIMIT', message: 'Analysis requests may span at most 31 days.', maximumWindowDays: 31, maximumTrendRows: 25000 }, 400);
      if (url.includes('/stations/results?')) return jsonRes({ items: [{ stationId: 'ST-01', lineName: 'L1', sequenceId: 9, executionOutcome: 'Succeeded', decisionOutcome: 'Ok', executionTimeMs: 18, diagnosticCode: 'OK', completedAtUtc: '2026-12-05T07:30:00Z' }], totalCount: 1, pageIndex: 0, pageSize: 20 });
      if (url.includes('/stations/statistics?')) return jsonRes({ totalAttemptCount: 5, okCount: 5, ngCount: 0, validDecisionCount: 5, yieldRate: 1, averageExecutionTimeMs: 18, byDiagnosticCode: [{ diagnosticCode: 'OK', count: 5 }], hourlyTrend: [{ hourUtc: '2026-12-05T07:00:00Z', totalCount: 5, okCount: 5, ngCount: 0, yieldRate: 1 }] });
      return jsonRes({}, 404);
    }));

    const store = useResultsStore();
    store.filters.projectId = 'proj-1';
    await store.query(0);
    expect(store.items).toHaveLength(1);
    expect(store.statistics.yieldRate).toBe(0.8);
    expect(store.defectDistribution[0]?.label).toBe('Scratch');
    expect(store.budgetError).toContain('31 天');
    expect(store.budgetError).toContain('25,000 行');

    store.setSource('station');
    store.filters.stationId = 'ST-01';
    await store.query(0);
    expect(store.items[0]?.source).toBe('station');
    expect(store.items[0]?.stationId).toBe('ST-01');
    expect(store.trendPoints).toHaveLength(1);
    expect(urls.some((u) => u.includes('/stations/results?'))).toBe(true);
    expect(urls.some((u) => u.includes('/stations/statistics?'))).toBe(true);
  });

  it('loads detail, authenticated getBlob image with ObjectURL revocation, comparison and evidence export SHA-256', async () => {
    const authHeaders: string[] = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const auth = (init?.headers as Record<string, string> | undefined)?.Authorization ?? '';
      authHeaders.push(auth);
      if (url.endsWith('/inspection/history/p-1/r-ng')) {
        return jsonRes({ id: 'r-ng', projectId: 'p-1', status: 'NG', defectCount: 1, defects: [{ id: 'd-1', type: 'Scratch', x: 1, y: 2, width: 10, height: 12, confidenceScore: 0.91 }], hasImage: true, imageReference: '/api/projects/p-1/inspection-results/r-ng/image', hasEvidenceManifest: true, evidenceStatus: 'ready' });
      }
      if (url.endsWith('/projects/p-1/inspection-results/r-ng/image')) {
        return new Response(new Uint8Array([137, 80, 78, 71]), { status: 200, headers: { 'Content-Type': 'image/png' } });
      }
      if (url.endsWith('/inspection/history/p-1/r-ng/evidence/manifest')) {
        return jsonRes({ found: true, status: 'ready', warnings: [], manifest: { manifestId: 'm-1', retentionClass: 'long', totalBytes: 2048, items: [{ id: 'i-1', role: 'image', contentType: 'image/png', sizeBytes: 1024, redacted: false, available: true }] } });
      }
      if (url.endsWith('/inspection/history/p-1/r-ng/evidence/export')) {
        return new Response(new Uint8Array([80, 75, 3, 4]), {
          status: 200,
          headers: { 'Content-Type': 'application/zip', 'Content-Disposition': 'attachment; filename="ev-rng.zip"', 'X-Evidence-Export-Sha256': 'abc123sha256deadbeef' },
        });
      }
      if (url.includes('/inspection/history/p-1/r-ng/previous-success?limit=50')) {
        return jsonRes({ found: true, isFlowVersionFallback: false, queryLimit: 50, warnings: [], currentSummary: { resultId: 'r-ng', projectId: 'p-1', status: 'NG', timestamp: '2026-12-05T07:00:00Z', defectCount: 1, processingTimeMs: 40 }, referenceSummary: { resultId: 'r-ok', projectId: 'p-1', status: 'OK', timestamp: '2026-12-05T06:50:00Z', defectCount: 0, processingTimeMs: 30 } });
      }
      if (url.includes('/inspection/history/p-1/compare?leftId=r-ok&rightId=r-ng')) {
        return jsonRes({
          leftSummary: { resultId: 'r-ok', projectId: 'p-1', status: 'OK', timestamp: '2026-12-05T06:50:00Z', defectCount: 0, processingTimeMs: 30 },
          rightSummary: { resultId: 'r-ng', projectId: 'p-1', status: 'NG', timestamp: '2026-12-05T07:00:00Z', defectCount: 1, processingTimeMs: 40 },
          compatibility: { flowVersionCompatible: true, calibrationBundleCompatible: true, onlySafePreviewComparison: true, hasUnknownFields: false },
          warnings: [], fieldDiffs: [{ path: 'defectCount', label: '缺陷数', leftValuePreview: '0', rightValuePreview: '1', diffType: 'Modified', severity: 'high' }], traceabilityDiff: [],
        });
      }
      return jsonRes({}, 404);
    }));

    const store = useResultsStore();
    await store.loadDetail('p-1', 'r-ng');
    expect(store.detail?.defects).toHaveLength(1);

    const firstUrl = await store.loadDetailImage('p-1', 'r-ng', store.detail?.imageReference);
    expect(firstUrl).toBe('blob:res-1');
    const secondUrl = await store.loadDetailImage('p-1', 'r-ng');
    expect(secondUrl).toBe('blob:res-2');
    expect(revokeObjectUrlSpy).toHaveBeenCalledWith('blob:res-1');

    await store.loadEvidenceManifest('p-1', 'r-ng');
    expect(store.evidenceManifest?.manifest?.items).toHaveLength(1);
    const exported = await store.downloadEvidenceZip('p-1', 'r-ng');
    expect(exported).toEqual({ fileName: 'ev-rng.zip', sha256: 'abc123sha256deadbeef', sizeBytes: 4 });
    expect(revokeObjectUrlSpy).toHaveBeenCalledWith('blob:res-3');

    const prev = await store.findPreviousSuccess('p-1', 'r-ng');
    expect(prev.referenceSummary?.resultId).toBe('r-ok');
    const cmp = await store.compareResults('p-1', 'r-ok', 'r-ng');
    expect(cmp.fieldDiffs[0]?.path).toBe('defectCount');
    expect(authHeaders.every((h) => h === 'Bearer tok-results')).toBe(true);

    store.closeDetail();
    expect(store.detailImageUrl).toBeNull();
    expect(revokeObjectUrlSpy).toHaveBeenCalledWith('blob:res-2');
  });

  it('sanitizes formula injection in current-page CSV export and cleans state on reset()', () => {
    const store = useResultsStore();
    store.filters.projectId = 'p-1';
    store.totalCount = 120;
    store.items = [{
      key: 'project:r-inj', source: 'project', id: '=CMD|"/C calc"!A0', projectId: 'p-1',
      timestamp: '2026-12-05T07:00:00Z', status: 'NG', executionOutcome: 'Succeeded', decisionOutcome: 'Ng',
      outcomeCategory: 'ng', outcomeLabel: 'NG', outcomeTone: 'ng', processingTimeMs: 25, defectCount: 1,
      diagnosticCode: '@SUM(A1:A2)', diagnosticMessage: '  +HYPERLINK("http://evil")', flowVersionHash: '-v1',
      hasImage: false, hasOutputData: false, hasAnalysisData: false,
      raw: { id: 'r-inj', projectId: 'p-1', status: 'NG', defectCount: 1 },
    }];

    const csv = buildCurrentPageCsv(store.items, {
      source: 'project', pageIndex: 0, totalCount: 120,
      startTime: store.filters.startTime, endTime: store.filters.endTime,
    });
    expect(csv).toContain('当前页范围（第 1 页，本页 1 条 / 总计 120 条）');
    expect(csv).toContain(`"'=CMD|""/C calc""!A0"`);
    expect(csv).toContain("'@SUM(A1:A2)");
    expect(csv).toContain(`"'  +HYPERLINK(""http://evil"")"`);
    expect(csv).toContain("'-v1");

    const csvRes = store.exportCurrentPage('csv');
    const jsonResObj = store.exportCurrentPage('json');
    expect(csvRes.fileName).toContain('current-page-p1');
    expect(csvRes.scopeLabel).toContain('当前页范围');
    expect(jsonResObj.fileName).toContain('current-page-p1');

    store.detailImageUrl = 'blob:res-pending';
    store.budgetError = 'limit exceeded';
    store.reset();
    expect(store.items).toEqual([]);
    expect(store.totalCount).toBe(0);
    expect(store.budgetError).toBe('');
    expect(store.detailImageUrl).toBeNull();
    expect(revokeObjectUrlSpy).toHaveBeenCalledWith('blob:res-pending');
  });
});
