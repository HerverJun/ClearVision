import { defineStore } from 'pinia';
import { ref, type Ref } from 'vue';
import { apiClient, isStaleSessionError } from '@/lib/apiClient';
import { formatCsvRow } from '@/engine/shared/csvSanitizer.js';
import { normalizeCanonicalOutcome, normalizeCanonicalStatistics } from '@/engine/features/inspection/canonicalOutcome.mjs';
import {
  createDefaultResultsFilters, createDefaultTimeWindow, describeResultsError, isResultsBudgetError, resolveTrendInterval,
  type CurrentPageExportResult, type DefectDistributionItem, type EvidenceExportResult, type EvidenceManifestResponse,
  type InspectionHistoryDetail, type InspectionHistoryListItem, type PagedResponse, type PreviousSuccessResult,
  type ResultComparisonResult, type ResultListRow, type ResultsDataSource, type ResultsQueryFilters,
  type ResultsStatisticsSummary, type ResultsTimePreset, type StationOption, type StationResultItem, type TrendPointItem,
} from '@/types/results';

const emptyStatistics = (): ResultsStatisticsSummary => ({
  total: 0, executionSucceeded: 0, validDecisions: 0, ok: 0, ng: 0, undetermined: 0, notApplicable: 0,
  invalid: 0, failed: 0, cancelled: 0, timedOut: 0, skipped: 0, executionFailures: 0,
  yieldRate: 0, decisionCoverageRate: 0, avgTime: 0, totalDefects: 0,
});

function buildQuery(entries: Record<string, string | number | undefined | null>): string {
  const params = new URLSearchParams();
  for (const [k, v] of Object.entries(entries)) {
    const text = v == null ? '' : String(v).trim();
    if (text) params.set(k, text);
  }
  return params.toString();
}

const optFilter = (v: string): string => (v !== 'all' ? v : '');

export const buildProjectHistoryQueryPath = (projectId: string, f: ResultsQueryFilters): string =>
  `/inspection/history/${encodeURIComponent(projectId)}?${buildQuery({
    startTime: f.startTime, endTime: f.endTime, status: optFilter(f.status), defectType: optFilter(f.defectType),
    flowVersionHash: f.flowVersionHash, pageIndex: Math.max(0, f.pageIndex), pageSize: Math.max(1, f.pageSize),
  })}`;

export const buildProjectAnalysisQuery = (f: ResultsQueryFilters, includeInterval = false): string =>
  buildQuery({
    interval: includeInterval ? resolveTrendInterval(f.startTime, f.endTime) : '',
    startTime: f.startTime, endTime: f.endTime, status: optFilter(f.status), defectType: optFilter(f.defectType),
  });

export const buildStationResultsQueryPath = (f: ResultsQueryFilters): string =>
  `/stations/results?${buildQuery({
    stationId: f.stationId, from: f.startTime, to: f.endTime, status: optFilter(f.status),
    diagnosticCode: f.diagnosticCode, pageIndex: Math.max(0, f.pageIndex), pageSize: Math.max(1, f.pageSize),
  })}`;

export const buildStationStatisticsQueryPath = (f: ResultsQueryFilters): string =>
  `/stations/statistics?${buildQuery({
    from: f.startTime, to: f.endTime, stationId: f.stationId, status: optFilter(f.status), diagnosticCode: f.diagnosticCode,
  })}`;

function normalizeProjectRow(item: InspectionHistoryListItem): ResultListRow {
  const id = String(item.id ?? item.resultId ?? '');
  const o = normalizeCanonicalOutcome(item as unknown as Record<string, unknown>);
  return {
    key: `project:${id}`, source: 'project', id, projectId: item.projectId,
    timestamp: String(item.timestamp ?? item.inspectionTime ?? item.completedAt ?? ''),
    status: String(item.status ?? ''), executionOutcome: o.executionOutcome, decisionOutcome: o.decisionOutcome,
    outcomeCategory: o.category, outcomeLabel: o.label, outcomeTone: o.tone,
    processingTimeMs: Number(item.processingTimeMs ?? item.processingTime ?? item.executionTimeMs ?? 0) || 0,
    defectCount: Number(item.defectCount ?? 0) || 0, confidenceScore: item.confidenceScore ?? null,
    diagnosticCode: item.diagnosticCode ?? item.reasonCode ?? null,
    diagnosticMessage: item.diagnosticMessage ?? item.errorMessage ?? null,
    flowVersionHash: item.flowVersionHash ?? null,
    hasImage: Boolean(item.hasImage || item.imageReference), imageReference: item.imageReference ?? null,
    hasOutputData: Boolean(item.hasOutputData), hasAnalysisData: Boolean(item.hasAnalysisData), raw: item,
  };
}

function normalizeStationRow(item: StationResultItem): ResultListRow {
  const id = item.messageId || `${item.stationId}#${item.sequenceId}`;
  const o = normalizeCanonicalOutcome(item as unknown as Record<string, unknown>);
  return {
    key: `station:${item.stationId}:${item.sequenceId}`, source: 'station', id,
    stationId: item.stationId, lineName: item.lineName ?? null, sequenceId: item.sequenceId,
    timestamp: String(item.completedAtUtc ?? item.createdAtUtc ?? item.startedAtUtc ?? ''),
    status: String(item.inspectionStatus ?? item.outcome ?? o.label),
    executionOutcome: o.executionOutcome, decisionOutcome: o.decisionOutcome,
    outcomeCategory: o.category, outcomeLabel: o.label, outcomeTone: o.tone,
    processingTimeMs: Number(item.executionTimeMs ?? 0) || 0, defectCount: 0,
    diagnosticCode: item.diagnosticCode || item.reasonCode || null, diagnosticMessage: item.diagnosticMessage ?? null,
    flowVersionHash: item.executionFlowHash || item.flowHash || null,
    hasImage: false, imageReference: null,
    hasOutputData: Boolean(item.primaryOutputsPreview && Object.keys(item.primaryOutputsPreview).length > 0),
    hasAnalysisData: false, raw: item,
  };
}

function normalizeDefectItems(raw: unknown): DefectDistributionItem[] {
  const obj = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
  const list = Array.isArray(raw) ? raw : ((obj.items ?? obj.Items ?? obj.byDiagnosticCode ?? obj.ByDiagnosticCode ?? []) as unknown[]);
  const parsed = list.map((e) => {
    const r = (e && typeof e === 'object' ? e : {}) as Record<string, unknown>;
    return { label: String(r.defectType ?? r.DefectType ?? r.diagnosticCode ?? r.DiagnosticCode ?? '未知'), count: Number(r.count ?? r.Count ?? 0) || 0, percentage: Number(r.percentage ?? r.Percentage ?? 0) || 0 };
  });
  const total = parsed.reduce((sum, i) => sum + i.count, 0);
  return parsed.map((i) => ({ ...i, percentage: i.percentage > 0 ? i.percentage : total > 0 ? (i.count / total) * 100 : 0 })).sort((a, b) => b.count - a.count);
}

function normalizeTrendPoints(raw: unknown): TrendPointItem[] {
  const obj = (raw && typeof raw === 'object' ? raw : {}) as Record<string, unknown>;
  const list = Array.isArray(raw) ? raw : ((obj.dataPoints ?? obj.DataPoints ?? obj.hourlyTrend ?? obj.HourlyTrend ?? []) as unknown[]);
  return list.map((e) => {
    const r = (e && typeof e === 'object' ? e : {}) as Record<string, unknown>;
    const okCount = Number(r.okCount ?? r.OKCount ?? r.ok ?? 0) || 0;
    const ngCount = Number(r.ngCount ?? r.NGCount ?? r.ng ?? 0) || 0;
    const valid = Number(r.validDecisionCount ?? r.ValidDecisionCount ?? okCount + ngCount) || 0;
    const rawYield = r.yieldRate ?? r.YieldRate ?? r.okRate ?? r.OKRate;
    return {
      timestamp: String(r.timestamp ?? r.Timestamp ?? r.hourUtc ?? r.HourUtc ?? ''),
      totalCount: Number(r.totalCount ?? r.TotalCount ?? r.totalAttemptCount ?? 0) || 0, okCount, ngCount,
      failureCount: Number(r.executionFailureCount ?? r.ExecutionFailureCount ?? r.errorCount ?? 0) || 0,
      yieldRate: typeof rawYield === 'number' && Number.isFinite(rawYield) ? rawYield : valid > 0 ? okCount / valid : 0,
      defectCount: Number(r.defectCount ?? r.DefectCount ?? 0) || 0,
      avgTimeMs: Number(r.averageProcessingTime ?? r.AverageProcessingTime ?? 0) || 0,
    };
  });
}

function parseFileName(header: string | null, fallback: string): string {
  if (!header) return fallback;
  const utf8 = /filename\*=UTF-8''([^;\r\n]+)/i.exec(header);
  if (utf8?.[1]) { try { return decodeURIComponent(utf8[1].trim()); } catch { return utf8[1].trim(); } }
  return /filename="?([^";\r\n]+)"?/i.exec(header)?.[1]?.trim() || fallback;
}

function triggerBlobDownload(blob: Blob, fileName: string): void {
  if (typeof document === 'undefined' || typeof URL === 'undefined') return;
  const url = URL.createObjectURL(blob);
  try {
    const a = document.createElement('a');
    a.href = url; a.download = fileName;
    document.body.appendChild(a); a.click(); document.body.removeChild(a);
  } finally { URL.revokeObjectURL(url); }
}

export function buildCurrentPageCsv(
  rows: ReadonlyArray<ResultListRow>,
  meta: { source: ResultsDataSource; pageIndex: number; totalCount: number; startTime: string; endTime: string }
): string {
  const scope = `当前页范围（第 ${meta.pageIndex + 1} 页，本页 ${rows.length} 条 / 总计 ${meta.totalCount} 条）`;
  return `\uFEFF${[
    formatCsvRow(['导出范围', scope, '来源', meta.source === 'project' ? '工程来源' : '工站来源', '起止时间', `${meta.startTime} ~ ${meta.endTime}`]),
    formatCsvRow(['记录ID', '来源', '工站/工程', '检测时间', '判定结果', '执行结果', '耗时(ms)', '缺陷数', '诊断/原因码', '诊断信息', '流程版本']),
    ...rows.map((r) => formatCsvRow([
      r.id, r.source === 'project' ? '工程' : '工站',
      r.source === 'project' ? (r.projectId ?? '') : `${r.stationId ?? ''}${r.lineName ? ` / ${r.lineName}` : ''}`,
      r.timestamp, r.outcomeLabel, r.executionOutcome ?? '', r.processingTimeMs, r.defectCount,
      r.diagnosticCode ?? '', r.diagnosticMessage ?? '', r.flowVersionHash ?? '',
    ])),
  ].join('\r\n')}`;
}

export function buildCurrentPageJson(
  rows: ReadonlyArray<ResultListRow>,
  meta: { source: ResultsDataSource; pageIndex: number; pageSize: number; totalCount: number; startTime: string; endTime: string }
): string {
  return JSON.stringify({
    scope: 'current-page',
    scopeDescription: `当前页范围（第 ${meta.pageIndex + 1} 页，本页 ${rows.length} 条 / 总计 ${meta.totalCount} 条）`,
    exportedAt: new Date().toISOString(),
    source: meta.source, pageIndex: meta.pageIndex, pageSize: meta.pageSize, totalCount: meta.totalCount,
    window: { startTime: meta.startTime, endTime: meta.endTime },
    items: rows.map(({ raw: _raw, key: _key, ...item }) => item),
  }, null, 2);
}

async function runTracked<T>(
  loading: Ref<boolean>,
  errorRef: Ref<string>,
  fallback: string,
  fn: () => Promise<T>,
  isCurrent: () => boolean = () => true
): Promise<T> {
  loading.value = true;
  errorRef.value = '';
  try {
    return await fn();
  } catch (err) {
    if (isCurrent() && !isStaleSessionError(err)) {
      errorRef.value = describeResultsError(err, fallback);
    }
    throw err;
  } finally {
    if (isCurrent()) {
      loading.value = false;
    }
  }
}

export const useResultsStore = defineStore('results', () => {
  const filters = ref<ResultsQueryFilters>(createDefaultResultsFilters());
  const stations = ref<StationOption[]>([]);
  const items = ref<ResultListRow[]>([]);
  const totalCount = ref(0);
  const statistics = ref<ResultsStatisticsSummary>(emptyStatistics());
  const defectDistribution = ref<DefectDistributionItem[]>([]);
  const trendPoints = ref<TrendPointItem[]>([]);

  const loadingStations = ref(false), loadingList = ref(false), loadingAnalytics = ref(false);
  const listError = ref(''), analyticsError = ref(''), budgetError = ref('');

  const detailOpen = ref(false);
  const activeRow = ref<ResultListRow | null>(null);
  const detail = ref<InspectionHistoryDetail | null>(null);
  const loadingDetail = ref(false), detailError = ref('');
  const detailImageUrl = ref<string | null>(null);
  const loadingImage = ref(false), imageError = ref('');
  let imageRequestSeq = 0;
  let detailSessionSeq = 0;
  let detailRequestSeq = 0;
  let evidenceRequestSeq = 0;
  let prevSuccessRequestSeq = 0;
  let compareRequestSeq = 0;

  const evidenceManifest = ref<EvidenceManifestResponse | null>(null);
  const lastEvidenceExport = ref<EvidenceExportResult | null>(null);
  const loadingEvidence = ref(false), exportingEvidence = ref(false), evidenceError = ref('');

  const compareOpen = ref(false);
  const compareTarget = ref<ResultListRow | null>(null);
  const previousSuccess = ref<PreviousSuccessResult | null>(null);
  const comparison = ref<ResultComparisonResult | null>(null);
  const loadingPreviousSuccess = ref(false), loadingComparison = ref(false), compareError = ref('');

  function revokeDetailImageUrl(): void {
    const url = detailImageUrl.value;
    detailImageUrl.value = null;
    if (url && typeof URL !== 'undefined' && typeof URL.revokeObjectURL === 'function') URL.revokeObjectURL(url);
  }

  function clearDetailImage(): void {
    imageRequestSeq += 1; revokeDetailImageUrl(); loadingImage.value = false; imageError.value = '';
  }

  function applyTimePreset(preset: ResultsTimePreset, now = new Date()): void {
    filters.value.timePreset = preset;
    if (preset === 'custom') return;
    const { startTime, endTime } = createDefaultTimeWindow(preset === '24h' ? 1 : preset === '3d' ? 3 : 7, now);
    filters.value.startTime = startTime; filters.value.endTime = endTime;
  }

  function clearListAndAnalytics(): void {
    items.value = []; totalCount.value = 0; statistics.value = emptyStatistics();
    defectDistribution.value = []; trendPoints.value = [];
    listError.value = ''; analyticsError.value = ''; budgetError.value = '';
  }

  function setSource(source: ResultsDataSource): void {
    if (filters.value.source === source) return;
    filters.value.source = source; filters.value.pageIndex = 0;
    clearListAndAnalytics(); closeDetail(); closeCompareDialog();
  }

  async function loadStations(): Promise<StationOption[]> {
    loadingStations.value = true;
    try {
      const raw = await apiClient.get<Array<Record<string, unknown>>>('/stations');
      stations.value = (Array.isArray(raw) ? raw : []).map((s) => ({
        stationId: String(s.stationId ?? s.StationId ?? ''),
        stationName: String(s.stationName ?? s.StationName ?? s.stationId ?? ''),
        lineName: (s.lineName ?? s.LineName ?? null) as string | null,
        isOnline: Boolean(s.isOnline ?? s.IsOnline),
      }));
      return stations.value;
    } finally { loadingStations.value = false; }
  }

  function recordError(err: unknown, fallback: string, target: 'list' | 'analytics'): void {
    const msg = describeResultsError(err, fallback);
    if (isResultsBudgetError(err)) { if (!budgetError.value) budgetError.value = msg; }
    else if (target === 'list') listError.value = msg;
    else if (!analyticsError.value) analyticsError.value = msg;
  }

  function applyPage<T>(res: PromiseSettledResult<PagedResponse<T>>, mapRow: (i: T) => ResultListRow, errMsg: string): void {
    if (res.status === 'fulfilled') {
      items.value = (Array.isArray(res.value?.items) ? res.value.items : []).map(mapRow);
      totalCount.value = Number(res.value?.totalCount ?? 0) || 0;
      filters.value.pageIndex = Number(res.value?.pageIndex ?? filters.value.pageIndex) || 0;
    } else { items.value = []; totalCount.value = 0; recordError(res.reason, errMsg, 'list'); }
  }

  async function query(nextPageIndex?: number): Promise<void> {
    if (typeof nextPageIndex === 'number') filters.value.pageIndex = Math.max(0, nextPageIndex);
    listError.value = ''; analyticsError.value = ''; budgetError.value = '';
    if (filters.value.source === 'station') {
      loadingList.value = true; loadingAnalytics.value = true;
      const [listRes, statsRes] = await Promise.allSettled([
        apiClient.get<PagedResponse<StationResultItem>>(buildStationResultsQueryPath(filters.value)),
        apiClient.get<Record<string, unknown>>(buildStationStatisticsQueryPath(filters.value)),
      ]);
      loadingList.value = false; loadingAnalytics.value = false;
      if ([listRes, statsRes].some((r) => r.status === 'rejected' && isStaleSessionError(r.reason))) return;
      applyPage(listRes, normalizeStationRow, '加载工站结果列表失败');
      if (statsRes.status === 'fulfilled') {
        const raw = statsRes.value ?? {};
        const norm = normalizeCanonicalStatistics(raw);
        statistics.value = { ...norm, totalDefects: norm.ng };
        defectDistribution.value = normalizeDefectItems(raw.byDiagnosticCode ?? raw.defectDistribution);
        trendPoints.value = normalizeTrendPoints(raw.hourlyTrend ?? raw.trend);
      } else { statistics.value = emptyStatistics(); defectDistribution.value = []; trendPoints.value = []; recordError(statsRes.reason, '加载工站统计失败', 'analytics'); }
      return;
    }
    const projectId = filters.value.projectId.trim();
    if (!projectId) { loadingList.value = false; loadingAnalytics.value = false; clearListAndAnalytics(); return; }
    loadingList.value = true; loadingAnalytics.value = true;
    const pid = encodeURIComponent(projectId);
    const aq = buildProjectAnalysisQuery(filters.value, false);
    const tq = buildProjectAnalysisQuery(filters.value, true);
    const [histRes, statsRes, defRes, trendRes] = await Promise.allSettled([
      apiClient.get<PagedResponse<InspectionHistoryListItem>>(buildProjectHistoryQueryPath(projectId, filters.value)),
      apiClient.get<Record<string, unknown>>(`/analysis/statistics/${pid}?${aq}`),
      apiClient.get<Record<string, unknown>>(`/analysis/defect-distribution/${pid}?${aq}`),
      apiClient.get<Record<string, unknown>>(`/analysis/trend/${pid}?${tq}`),
    ]);
    loadingList.value = false; loadingAnalytics.value = false;
    if ([histRes, statsRes, defRes, trendRes].some((r) => r.status === 'rejected' && isStaleSessionError(r.reason))) return;
    applyPage(histRes, normalizeProjectRow, '加载工程历史列表失败');
    if (statsRes.status === 'fulfilled') {
      const raw = statsRes.value ?? {};
      statistics.value = { ...normalizeCanonicalStatistics(raw), totalDefects: Number(raw.totalDefects ?? raw.TotalDefects ?? 0) || 0 };
    } else { statistics.value = emptyStatistics(); recordError(statsRes.reason, '加载统计概览失败', 'analytics'); }
    if (defRes.status === 'fulfilled') defectDistribution.value = normalizeDefectItems(defRes.value);
    else { defectDistribution.value = []; recordError(defRes.reason, '加载缺陷分布失败', 'analytics'); }
    if (trendRes.status === 'fulfilled') trendPoints.value = normalizeTrendPoints(trendRes.value);
    else { trendPoints.value = []; recordError(trendRes.reason, '加载良率趋势失败', 'analytics'); }
  }

  const historyPath = (projectId: string, suffix = '') => `/inspection/history/${encodeURIComponent(projectId)}${suffix}`;

  const loadDetail = (projectId: string, resultId: string) => {
    const seq = ++detailRequestSeq;
    const isCurrent = () => seq === detailRequestSeq;
    return runTracked(loadingDetail, detailError, '加载检测详情失败', async () => {
      const loaded = await apiClient.get<InspectionHistoryDetail>(historyPath(projectId, `/${encodeURIComponent(resultId)}`));
      if (isCurrent()) detail.value = loaded;
      return loaded;
    }, isCurrent);
  };

  async function loadDetailImage(projectId: string, resultId: string, imageReference?: string | null): Promise<string | null> {
    const seq = ++imageRequestSeq;
    revokeDetailImageUrl(); loadingImage.value = true; imageError.value = '';
    const refPath = imageReference?.trim()
      ? imageReference.trim().replace(/^\/api(?=\/)/i, '')
      : `/projects/${encodeURIComponent(projectId)}/inspection-results/${encodeURIComponent(resultId)}/image`;
    try {
      const { blob } = await apiClient.getBlob(refPath);
      const url = URL.createObjectURL(blob);
      if (seq !== imageRequestSeq) { URL.revokeObjectURL(url); return null; }
      return (detailImageUrl.value = url);
    } catch (err) {
      if (seq === imageRequestSeq && !isStaleSessionError(err)) imageError.value = describeResultsError(err, '加载检测图像失败');
      throw err;
    } finally { if (seq === imageRequestSeq) loadingImage.value = false; }
  }

  const loadEvidenceManifest = (projectId: string, resultId: string) => {
    const seq = ++evidenceRequestSeq;
    const isCurrent = () => seq === evidenceRequestSeq;
    return runTracked(loadingEvidence, evidenceError, '加载证据清单失败', async () => {
      const manifest = await apiClient.get<EvidenceManifestResponse>(historyPath(projectId, `/${encodeURIComponent(resultId)}/evidence/manifest`));
      if (isCurrent()) evidenceManifest.value = manifest;
      return manifest;
    }, isCurrent);
  };

  const downloadEvidenceZip = (projectId: string, resultId: string) =>
    runTracked(exportingEvidence, evidenceError, '导出证据包失败', async () => {
      const { blob, headers } = await apiClient.getBlob(historyPath(projectId, `/${encodeURIComponent(resultId)}/evidence/export`));
      const res: EvidenceExportResult = {
        fileName: parseFileName(headers.get('Content-Disposition'), `evidence-${resultId.slice(0, 8)}.zip`),
        sha256: headers.get('X-Evidence-Export-Sha256'), sizeBytes: blob.size,
      };
      triggerBlobDownload(blob, res.fileName);
      return (lastEvidenceExport.value = res);
    });

  function closeDetail(): void {
    detailSessionSeq += 1; detailRequestSeq += 1; evidenceRequestSeq += 1;
    detailOpen.value = false; activeRow.value = null; detail.value = null; loadingDetail.value = false; detailError.value = '';
    evidenceManifest.value = null; lastEvidenceExport.value = null; loadingEvidence.value = false; evidenceError.value = '';
    clearDetailImage();
  }

  async function openRowDetail(row: ResultListRow): Promise<void> {
    closeDetail();
    const sessionSeq = ++detailSessionSeq;
    activeRow.value = row; detailOpen.value = true;
    if (row.source !== 'project' || !row.projectId) return;
    try {
      const loaded = await loadDetail(row.projectId, row.id);
      if (sessionSeq !== detailSessionSeq || !detailOpen.value || activeRow.value?.key !== row.key) return;
      if (loaded.hasImage && !loaded.imageMissing) void loadDetailImage(row.projectId, row.id, loaded.imageReference).catch(() => {});
      if (loaded.hasEvidenceManifest) void loadEvidenceManifest(row.projectId, row.id).catch(() => {});
    } catch { /* detailError already populated when current */ }
  }

  const findPreviousSuccess = (projectId: string, resultId: string, limit = 50) => {
    const seq = ++prevSuccessRequestSeq;
    const isCurrent = () => seq === prevSuccessRequestSeq;
    return runTracked(loadingPreviousSuccess, compareError, '查找上一条成功基线失败', async () => {
      const res = await apiClient.get<PreviousSuccessResult>(
        historyPath(projectId, `/${encodeURIComponent(resultId)}/previous-success?limit=${Math.max(1, limit)}`)
      );
      if (isCurrent()) previousSuccess.value = res;
      return res;
    }, isCurrent);
  };

  const compareResults = (projectId: string, leftId: string, rightId: string) => {
    const seq = ++compareRequestSeq;
    const isCurrent = () => seq === compareRequestSeq;
    return runTracked(loadingComparison, compareError, '加载结果对比失败', async () => {
      const res = await apiClient.get<ResultComparisonResult>(historyPath(projectId, `/compare?${buildQuery({ leftId, rightId })}`));
      if (isCurrent()) comparison.value = res;
      return res;
    }, isCurrent);
  };

  function closeCompareDialog(): void {
    prevSuccessRequestSeq += 1; compareRequestSeq += 1;
    compareOpen.value = false; compareTarget.value = null; previousSuccess.value = null; comparison.value = null;
    loadingPreviousSuccess.value = false; loadingComparison.value = false; compareError.value = '';
  }

  const openCompareDialog = (row: ResultListRow): void => { closeCompareDialog(); compareTarget.value = row; compareOpen.value = true; };

  function exportCurrentPage(format: 'csv' | 'json'): CurrentPageExportResult {
    const pageNo = filters.value.pageIndex + 1;
    const fileName = `results-${filters.value.source}-current-page-p${pageNo}-${new Date().toISOString().replace(/[:.]/g, '-').slice(0, 19)}.${format}`;
    const scopeLabel = `当前页范围（第 ${pageNo} 页，共 ${items.value.length}/${totalCount.value} 条）`;
    const meta = {
      source: filters.value.source, pageIndex: filters.value.pageIndex, pageSize: filters.value.pageSize,
      totalCount: totalCount.value, startTime: filters.value.startTime, endTime: filters.value.endTime,
    };
    const content = format === 'csv' ? buildCurrentPageCsv(items.value, meta) : buildCurrentPageJson(items.value, meta);
    triggerBlobDownload(new Blob([content], { type: format === 'csv' ? 'text/csv;charset=utf-8' : 'application/json;charset=utf-8' }), fileName);
    return { fileName, format, rowCount: items.value.length, scopeLabel };
  }

  function reset(): void {
    filters.value = createDefaultResultsFilters();
    stations.value = []; loadingStations.value = false; loadingList.value = false; loadingAnalytics.value = false;
    clearListAndAnalytics(); closeDetail(); closeCompareDialog();
    loadingDetail.value = false; loadingEvidence.value = false; exportingEvidence.value = false;
    loadingPreviousSuccess.value = false; loadingComparison.value = false;
  }

  return {
    filters, stations, loadingStations, items, totalCount, loadingList, loadingAnalytics,
    listError, analyticsError, budgetError, statistics, defectDistribution, trendPoints,
    detailOpen, activeRow, detail, loadingDetail, detailError, detailImageUrl, loadingImage, imageError,
    evidenceManifest, loadingEvidence, exportingEvidence, lastEvidenceExport, evidenceError,
    compareOpen, compareTarget, previousSuccess, comparison, loadingPreviousSuccess, loadingComparison, compareError,
    applyTimePreset, setSource, loadStations, query, openRowDetail, closeDetail, clearDetailImage,
    loadDetail, loadDetailImage, loadEvidenceManifest, downloadEvidenceZip,
    findPreviousSuccess, compareResults, openCompareDialog, closeCompareDialog, exportCurrentPage, reset,
  };
});
