import { ApiError, describeApiError } from '@/lib/apiClient';
import type {
  CanonicalOutcomeCategory,
  CanonicalOutcomeTone,
  NormalizedCanonicalStatistics,
} from '@/engine/features/inspection/canonicalOutcome.mjs';

export type ResultsDataSource = 'project' | 'station';
export type ResultsTimePreset = '24h' | '3d' | '7d' | 'custom';

export const DEFAULT_RESULTS_WINDOW_DAYS = 7;
export const DEFAULT_RESULTS_PAGE_SIZE = 20;
export const RESULTS_PAGE_SIZE_OPTIONS = [10, 20, 50] as const;

export const RESULTS_STATUS_OPTIONS = [
  { value: 'all', label: '全部状态' },
  { value: 'ok', label: 'OK' },
  { value: 'ng', label: 'NG' },
  { value: 'undetermined', label: '未判定' },
  { value: 'invalid', label: '判定无效' },
  { value: 'failed', label: '执行失败' },
  { value: 'timedOut', label: '执行超时' },
  { value: 'cancelled', label: '已取消' },
  { value: 'skipped', label: '未检测' },
] as const;

export const RESULTS_DEFECT_TYPE_OPTIONS = [
  { value: 'all', label: '全部缺陷' },
  { value: 'Scratch', label: '划伤 (Scratch)' },
  { value: 'Stain', label: '脏污 (Stain)' },
  { value: 'ForeignObject', label: '异物 (ForeignObject)' },
  { value: 'Missing', label: '缺失 (Missing)' },
  { value: 'Deformation', label: '变形 (Deformation)' },
  { value: 'DimensionalDeviation', label: '尺寸偏差 (DimensionalDeviation)' },
  { value: 'ColorAbnormality', label: '色差 (ColorAbnormality)' },
  { value: 'Other', label: '其他 (Other)' },
] as const;

export interface ResultsQueryFilters {
  source: ResultsDataSource;
  projectId: string;
  stationId: string;
  status: string;
  defectType: string;
  diagnosticCode: string;
  flowVersionHash: string;
  startTime: string;
  endTime: string;
  timePreset: ResultsTimePreset;
  pageIndex: number;
  pageSize: number;
}

export interface StationOption {
  stationId: string;
  stationName: string;
  lineName?: string | null;
  isOnline: boolean;
}

export interface InspectionHistoryListItem {
  id: string; resultId?: string; projectId: string; status: string;
  executionOutcome?: string | null; decisionOutcome?: string | null;
  decisionSource?: string | null; reasonCode?: string | null;
  defectCount: number; processingTimeMs?: number; processingTime?: number; executionTimeMs?: number;
  timestamp?: string; inspectionTime?: string; completedAt?: string;
  confidenceScore?: number | null; flowVersionHash?: string | null;
  calibrationBundleId?: string | null; sessionId?: string | null; runId?: string | null;
  hasImage?: boolean; imageReference?: string | null;
  hasOutputData?: boolean; hasAnalysisData?: boolean;
  diagnosticCode?: string | null; diagnosticMessage?: string | null; errorMessage?: string | null;
}

export interface StationResultItem {
  stationId: string; lineName?: string | null; sequenceId: number;
  messageId?: string; runId?: string; packageId?: string; packageName?: string; packageVersion?: string;
  flowHash?: string; executionFlowHash?: string;
  outcome?: string | number; inspectionStatus?: string | number | null;
  executionOutcome?: string | number | null; decisionOutcome?: string | number | null;
  reasonCode?: string | null; executionTimeMs: number;
  diagnosticCode?: string; diagnosticMessage?: string | null;
  primaryOutputsPreview?: Record<string, string | null>;
  startedAtUtc?: string; completedAtUtc?: string; createdAtUtc?: string;
}

export interface ResultListRow {
  key: string; source: ResultsDataSource; id: string;
  projectId?: string; stationId?: string; lineName?: string | null; sequenceId?: number;
  timestamp: string; status: string;
  executionOutcome?: string | null; decisionOutcome?: string | null;
  outcomeCategory: CanonicalOutcomeCategory; outcomeLabel: string; outcomeTone: CanonicalOutcomeTone;
  processingTimeMs: number; defectCount: number; confidenceScore?: number | null;
  diagnosticCode?: string | null; diagnosticMessage?: string | null; flowVersionHash?: string | null;
  hasImage: boolean; imageReference?: string | null; hasOutputData: boolean; hasAnalysisData: boolean;
  raw: InspectionHistoryListItem | StationResultItem;
}

export interface PagedResponse<T> {
  items: T[]; totalCount: number; pageIndex: number; pageSize: number;
}

export interface SafeJsonPreview {
  isPresent: boolean; isJson: boolean; value: unknown;
  wasTruncated: boolean; wasRedacted: boolean;
  message?: string | null; error?: string | null;
}

export interface InspectionDefectItem {
  id: string; type: string; x: number; y: number; width: number; height: number;
  confidenceScore: number; description?: string | null;
}

export interface InspectionHistoryDetail extends InspectionHistoryListItem {
  defects: InspectionDefectItem[];
  traceability?: { flowVersionHash?: string | null; calibrationBundleId?: string | null; sessionId?: string | null; runId?: string | null };
  imageMissing?: boolean; imageMissingMessage?: string | null;
  hasEvidenceManifest?: boolean; evidenceStatus?: string; evidenceTotalBytes?: number | null;
  retentionExpiresAtUtc?: string | null; evidenceMessage?: string | null;
  outputDataPreview?: SafeJsonPreview | null; analysisDataPreview?: SafeJsonPreview | null;
}

export interface ResultsStatisticsSummary extends NormalizedCanonicalStatistics {
  totalDefects: number;
}

export interface DefectDistributionItem {
  label: string; count: number; percentage: number;
}

export interface TrendPointItem {
  timestamp: string; totalCount: number; okCount: number; ngCount: number;
  failureCount: number; yieldRate: number; defectCount: number; avgTimeMs: number;
}

export interface ResultComparisonSummary {
  resultId: string; id?: string; projectId: string; status: string;
  executionOutcome?: string; decisionOutcome?: string; timestamp: string;
  defectCount: number; processingTimeMs: number; confidenceScore?: number | null;
  flowVersionHash?: string | null; calibrationBundleId?: string | null;
}

export interface ResultFieldDiff {
  path: string; label: string; leftValuePreview?: string | null; rightValuePreview?: string | null;
  diffType: string; severity: string; message?: string | null;
}

export interface ResultReplayAvailability {
  kind: string; mode: string; isAvailable: boolean;
  leftAvailable: boolean; rightAvailable: boolean; message?: string | null;
}

export interface ResultComparisonResult {
  leftSummary: ResultComparisonSummary; rightSummary: ResultComparisonSummary;
  compatibility: { flowVersionCompatible: boolean; calibrationBundleCompatible: boolean; onlySafePreviewComparison: boolean; hasUnknownFields: boolean };
  warnings: string[]; fieldDiffs: ResultFieldDiff[]; traceabilityDiff: ResultFieldDiff[];
  sceneReplayAvailability?: ResultReplayAvailability | null;
  imageReplayAvailability?: ResultReplayAvailability | null;
}

export interface PreviousSuccessResult {
  currentSummary: ResultComparisonSummary; referenceSummary: ResultComparisonSummary | null;
  found: boolean; isFlowVersionFallback: boolean; queryLimit: number;
  warnings: string[]; message?: string | null;
}

export interface EvidenceItemDto {
  id: string; role: string; contentType: string; relativePath?: string | null;
  sizeBytes: number; sha256?: string | null; redacted: boolean; available: boolean; missingReason?: string | null;
}

export interface EvidenceManifestResponse {
  found: boolean; status: string; errorCode?: string | null; message?: string | null;
  summary?: {
    hasEvidenceManifest: boolean; evidenceStatus: string; evidenceTotalBytes?: number | null;
    retentionExpiresAtUtc?: string | null; retentionClass?: string | null; message?: string | null; checksum?: string | null;
  } | null;
  manifest?: {
    manifestId: string; retentionClass: string; retentionExpiresAtUtc?: string | null;
    totalBytes: number; checksum?: string | null; items: EvidenceItemDto[];
    redaction?: { applied: boolean; rules: string[]; sensitiveFieldsRemoved: string[] };
  } | null;
  warnings: string[];
}

export interface EvidenceExportResult { fileName: string; sha256: string | null; sizeBytes: number; }
export interface CurrentPageExportResult { fileName: string; format: 'csv' | 'json'; rowCount: number; scopeLabel: string; }

export function createDefaultTimeWindow(days = DEFAULT_RESULTS_WINDOW_DAYS, now = new Date()): { startTime: string; endTime: string } {
  const safeDays = Math.min(Math.max(days, 1), 31);
  const end = new Date(now.getTime());
  return { startTime: new Date(end.getTime() - safeDays * 86_400_000).toISOString(), endTime: end.toISOString() };
}

export function createDefaultResultsFilters(now = new Date()): ResultsQueryFilters {
  const { startTime, endTime } = createDefaultTimeWindow(DEFAULT_RESULTS_WINDOW_DAYS, now);
  return {
    source: 'project', projectId: '', stationId: '', status: 'all', defectType: 'all',
    diagnosticCode: '', flowVersionHash: '', startTime, endTime, timePreset: '7d',
    pageIndex: 0, pageSize: DEFAULT_RESULTS_PAGE_SIZE,
  };
}

export function resolveTrendInterval(startTime: string, endTime: string): 'Hour' | 'Day' {
  const diff = Date.parse(endTime) - Date.parse(startTime);
  return Number.isFinite(diff) && diff <= 48 * 3_600_000 ? 'Hour' : 'Day';
}

export function isResultsBudgetError(error: unknown): boolean {
  if (!(error instanceof ApiError) || error.status !== 400 || !error.payload) return false;
  const code = String(error.payload.error ?? error.payload.code ?? '').toUpperCase();
  return (
    'maximumWindowDays' in error.payload || 'maximumTrendRows' in error.payload ||
    'maximumTrendPoints' in error.payload || code.startsWith('ANALYSIS_') || code.startsWith('STATION_TIME_RANGE_')
  );
}

export function describeResultsError(error: unknown, fallback = '加载追溯数据失败'): string {
  if (isResultsBudgetError(error) && error instanceof ApiError && error.payload) {
    const p = error.payload;
    const detail = String(p.message ?? p.Message ?? '').trim() || error.message;
    const limits = [
      typeof p.maximumWindowDays === 'number' ? `时间跨度上限 ${p.maximumWindowDays} 天` : '',
      typeof p.maximumTrendRows === 'number' ? `单次分析上限 ${p.maximumTrendRows.toLocaleString()} 行` : '',
    ].filter(Boolean);
    return limits.length ? `查询超出后端预算限制（${limits.join('，')}）：${detail}` : `查询超出后端预算限制：${detail}`;
  }
  return describeApiError(error, fallback);
}
