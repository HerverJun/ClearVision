import {
  normalizePointSequenceGeometry, parsePointPairs,
  type PointSequenceGeometry, type PointSequencePoint, type RoiImageBounds,
} from '@/engine/features/flow-editor/roiGeometry.mjs';
import { apiClient, ApiError, describeApiError, type RequestOptions } from '@/lib/apiClient';
import { readNodeParameterValues } from '@/lib/roiEditorModel';
import { createClientUuid } from '@/lib/utils';
import type {
  NPointCalibrationMode, NPointInitialConfig, NPointSample, NPointSampleSource,
  NPointSaveAssetRequest, NPointSaveAssetResponse, NPointSolveRequest, NPointSolveRequestSample,
  NPointSolveResponse, NPointSolverOptions, UpstreamPointCandidate,
} from '@/types/npointCalibration';
import type { FlowOperatorNode, OperatorMetadata } from '@/types/studio';

export const NPOINT_WORKBENCH_FEATURE_FLAG = 'Studio:NPointCalibrationWorkbenchEnabled';
export const EMPTY_GUID = '00000000-0000-0000-0000-000000000000';
const VALID_SOURCES = new Set<NPointSampleSource>(['ManualClick', 'UpstreamPoint', 'UpstreamCircleCenter', 'Template', 'Imported']);
const UPSTREAM_KEYS = ['Point', 'point', 'Points', 'points', 'PointList', 'pointList', 'Circle', 'circle', 'Circles', 'circles', 'CircleDataList', 'circleDataList'];

export const NPOINT_SOLVER_FIELDS: Array<{ key: keyof NPointSolverOptions; label: string; step: string }> = [
  { key: 'ransacReprojectionThreshold', label: 'RANSAC 阈值(px)', step: '0.1' }, { key: 'ransacMaxIterations', label: '最大迭代', step: '100' },
  { key: 'ransacConfidence', label: '置信度', step: '0.001' }, { key: 'maxAcceptedReprojectionError', label: '允许最大误差', step: '0.1' },
  { key: 'minInlierCount', label: '最少内点', step: '1' }, { key: 'minInlierRatio', label: '最低内点率', step: '0.05' },
];

export function isNPointWorkbenchEnabled(): boolean {
  const flags = (globalThis as { window?: { __CLEARVISION_STARTUP__?: { featureFlags?: Record<string, unknown> } } }).window?.__CLEARVISION_STARTUP__?.featureFlags;
  return flags && Object.prototype.hasOwnProperty.call(flags, NPOINT_WORKBENCH_FEATURE_FLAG) ? flags[NPOINT_WORKBENCH_FEATURE_FLAG] !== false : true;
}

export const isNPointCalibrationNode = (node: FlowOperatorNode | null | undefined): boolean => Boolean(node && String(node.type || '').trim() === 'NPointCalibration');
export const createNPointSessionId = (): string => `calibration-draft-${createClientUuid()}`;
export const createDefaultSolverOptions = (): NPointSolverOptions => ({
  ransacReprojectionThreshold: 3, ransacMaxIterations: 3000, ransacConfidence: 0.995,
  maxAcceptedReprojectionError: 3, minInlierCount: 0, minInlierRatio: 0.5,
});

function readOwn(obj: Record<string, unknown>, ...keys: string[]): unknown {
  for (const key of keys) if (Object.prototype.hasOwnProperty.call(obj, key) && obj[key] !== undefined) return obj[key];
  return undefined;
}
const roundCoord = (value: number, digits = 3): number => Math.round(value * 10 ** digits) / 10 ** digits;

export function readFiniteNumber(value: unknown, fallback: number | null = null): number | null {
  if (value === '' || value === null || value === undefined) return fallback;
  const num = Number(value);
  return Number.isFinite(num) ? num : fallback;
}

export function formatNPointNumber(value: number | null | undefined, digits = 4): string {
  if (value === null || value === undefined || !Number.isFinite(Number(value))) return '-';
  return Number(value).toFixed(digits).replace(/\.?0+$/u, '');
}

export const isNPointSampleValid = (s: NPointSample): boolean => [s.pixelX, s.pixelY, s.worldX, s.worldY].every((v) => v !== null && Number.isFinite(v));

export function clampImageCoordinate(x: number, y: number, bounds?: RoiImageBounds | null): { pixelX: number; pixelY: number } {
  if (!bounds || bounds.width <= 0 || bounds.height <= 0) return { pixelX: roundCoord(x), pixelY: roundCoord(y) };
  return { pixelX: roundCoord(Math.max(0, Math.min(bounds.width - 1, x))), pixelY: roundCoord(Math.max(0, Math.min(bounds.height - 1, y))) };
}

export function normalizeNPointSample(raw: Record<string, unknown>, index = 0, fallbackSource: NPointSampleSource = 'Imported'): NPointSample {
  const nestedImg = readOwn(raw, 'imagePoint', 'ImagePoint');
  const nestedWld = readOwn(raw, 'worldPoint', 'WorldPoint');
  const imgPt = nestedImg && typeof nestedImg === 'object' ? (nestedImg as Record<string, unknown>) : raw;
  const wldPt = nestedWld && typeof nestedWld === 'object' ? (nestedWld as Record<string, unknown>) : null;
  const rawSrc = String(readOwn(raw, 'source', 'Source') ?? '') as NPointSampleSource;
  const rawInlier = readOwn(raw, 'inlier', 'Inlier');
  return {
    sampleId: String(readOwn(raw, 'sampleId', 'SampleId') || `sample-${createClientUuid().slice(0, 8)}`),
    order: Math.max(1, Math.round(readFiniteNumber(readOwn(raw, 'order', 'Order'), index + 1) ?? index + 1)),
    pixelX: readFiniteNumber(readOwn(imgPt, 'pixelX', 'PixelX', 'imageX', 'ImageX', 'x', 'X')),
    pixelY: readFiniteNumber(readOwn(imgPt, 'pixelY', 'PixelY', 'imageY', 'ImageY', 'y', 'Y')),
    worldX: readFiniteNumber(wldPt ? readOwn(wldPt, 'x', 'X', 'worldX', 'WorldX') : readOwn(raw, 'worldX', 'WorldX', 'physicalX', 'PhysicalX')),
    worldY: readFiniteNumber(wldPt ? readOwn(wldPt, 'y', 'Y', 'worldY', 'WorldY') : readOwn(raw, 'worldY', 'WorldY', 'physicalY', 'PhysicalY')),
    source: VALID_SOURCES.has(rawSrc) ? rawSrc : fallbackSource,
    enabled: readOwn(raw, 'enabled', 'Enabled') !== false,
    valid: typeof raw.valid === 'boolean' ? raw.valid : undefined,
    validationMessage: (readOwn(raw, 'validationMessage', 'ValidationMessage') as string | null | undefined) ?? null,
    inlier: typeof rawInlier === 'boolean' ? rawInlier : null,
    reprojectionX: readFiniteNumber(readOwn(raw, 'reprojectionX', 'ReprojectionX')),
    reprojectionY: readFiniteNumber(readOwn(raw, 'reprojectionY', 'ReprojectionY')),
    error: readFiniteNumber(readOwn(raw, 'error', 'Error')),
    note: String(readOwn(raw, 'note', 'Note') ?? ''),
    createdAtUtc: String(readOwn(raw, 'createdAtUtc', 'CreatedAtUtc') || new Date().toISOString()),
  };
}

export const reindexNPointSamples = (samples: NPointSample[]): NPointSample[] => samples.map((s, i) => ({ ...s, order: i + 1 }));
export const clearSampleSolveFields = (samples: NPointSample[]): NPointSample[] =>
  samples.map((s) => ({ ...s, inlier: null, reprojectionX: null, reprojectionY: null, error: null, validationMessage: null }));

export function readNPointInitialConfig(node: FlowOperatorNode | null | undefined, metadata?: OperatorMetadata | null): NPointInitialConfig {
  const values = readNodeParameterValues(node, metadata);
  const mode: NPointCalibrationMode = String(values.CalibrationMode ?? 'Affine').trim().toLowerCase() === 'perspective' ? 'Perspective' : 'Affine';
  const unit = String(values.CalibrationUnit ?? 'mm').trim() || 'mm';
  const d = createDefaultSolverOptions();
  const solverOptions: NPointSolverOptions = {
    ransacReprojectionThreshold: readFiniteNumber(values.RansacReprojectionThreshold, d.ransacReprojectionThreshold)!,
    ransacMaxIterations: Math.max(1, Math.round(readFiniteNumber(values.RansacMaxIterations, d.ransacMaxIterations)!)),
    ransacConfidence: readFiniteNumber(values.RansacConfidence, d.ransacConfidence)!,
    maxAcceptedReprojectionError: readFiniteNumber(values.MaxAcceptedReprojectionError, d.maxAcceptedReprojectionError)!,
    minInlierCount: Math.max(0, Math.round(readFiniteNumber(values.MinInlierCount, d.minInlierCount)!)),
    minInlierRatio: readFiniteNumber(values.MinInlierRatio, d.minInlierRatio)!,
  };
  const samples = (parsePointPairs(values.PointPairs ?? '[]')?.points ?? []).map((pt, idx) =>
    normalizeNPointSample({ pixelX: pt.x, pixelY: pt.y, worldX: pt.worldX, worldY: pt.worldY, enabled: pt.enabled !== false }, idx, 'Imported')
  );
  return { mode, unit, solverOptions, samples };
}

export function generateNinePointTemplate(bounds?: RoiImageBounds | null): NPointSample[] {
  const width = bounds && bounds.width > 1 ? bounds.width : 300;
  const height = bounds && bounds.height > 1 ? bounds.height : 300;
  const samples: NPointSample[] = [];
  for (const ry of [0.2, 0.5, 0.8]) {
    for (const rx of [0.2, 0.5, 0.8]) {
      samples.push(normalizeNPointSample({ pixelX: roundCoord((width - 1) * rx), pixelY: roundCoord((height - 1) * ry) }, samples.length, 'Template'));
    }
  }
  return samples;
}

export function extractUpstreamPointCandidates(
  outputData: Record<string, unknown> | null | undefined, bounds?: RoiImageBounds | null
): UpstreamPointCandidate[] {
  if (!outputData || typeof outputData !== 'object') return [];
  const results: UpstreamPointCandidate[] = [];
  const visit = (value: unknown, source: 'UpstreamPoint' | 'UpstreamCircleCenter', depth: number): void => {
    if (!value || depth > 3 || results.length >= 64) return;
    if (Array.isArray(value)) { value.slice(0, 128).forEach((item) => visit(item, source, depth + 1)); return; }
    if (typeof value !== 'object') return;
    const rec = value as Record<string, unknown>;
    const x = readFiniteNumber(readOwn(rec, 'x', 'X', 'imageX', 'ImageX', 'pixelX', 'PixelX', 'centerX', 'CenterX'));
    const y = readFiniteNumber(readOwn(rec, 'y', 'Y', 'imageY', 'ImageY', 'pixelY', 'PixelY', 'centerY', 'CenterY'));
    if (x !== null && y !== null) { results.push({ ...clampImageCoordinate(x, y, bounds), source }); return; }
    const center = readOwn(rec, 'center', 'Center');
    if (center) visit(center, 'UpstreamCircleCenter', depth + 1);
    for (const key of UPSTREAM_KEYS) {
      const child = readOwn(rec, key);
      if (child) visit(child, key.toLowerCase().includes('circle') ? 'UpstreamCircleCenter' : 'UpstreamPoint', depth + 1);
    }
  };
  visit(outputData, 'UpstreamPoint', 0);
  return results.slice(0, 64);
}

export function parsePastedPointSamples(text: string): NPointSample[] {
  const trimmed = text.trim();
  if (!trimmed) return [];
  try {
    const parsed = JSON.parse(trimmed) as unknown;
    const list = Array.isArray(parsed)
      ? parsed
      : parsed && typeof parsed === 'object'
        ? (readOwn(parsed as Record<string, unknown>, 'samples', 'Samples', 'points', 'Points', 'pointPairs', 'PointPairs') as unknown[])
        : null;
    if (Array.isArray(list)) {
      return list
        .filter((item): item is Record<string, unknown> => Boolean(item && typeof item === 'object'))
        .map((item, idx) => normalizeNPointSample(item, idx, 'Imported'))
        .filter((s) => s.pixelX !== null || s.pixelY !== null || s.worldX !== null || s.worldY !== null);
    }
  } catch { /* fallback to CSV/TSV lines */ }
  const samples: NPointSample[] = [];
  for (const line of trimmed.split(/\r?\n/u)) {
    const parts = line.trim().split(/[,\t;]/u).map((p) => p.trim());
    if (parts.length < 4) continue;
    const [px, py, wx, wy] = parts.slice(0, 4).map((p) => readFiniteNumber(p));
    if (px !== null && py !== null && wx !== null && wy !== null) {
      samples.push(normalizeNPointSample({ pixelX: px, pixelY: py, worldX: wx, worldY: wy }, samples.length, 'Imported'));
    }
  }
  return samples;
}

export function buildMappedPointSequence(samples: NPointSample[]): { geometry: PointSequenceGeometry; mappedIndices: number[] } {
  const mappedIndices: number[] = [];
  const points: PointSequencePoint[] = [];
  samples.forEach((s, idx) => {
    if (s.pixelX === null || s.pixelY === null || !Number.isFinite(s.pixelX) || !Number.isFinite(s.pixelY)) return;
    mappedIndices.push(idx);
    points.push({ x: s.pixelX, y: s.pixelY, worldX: s.worldX ?? 0, worldY: s.worldY ?? 0, enabled: s.enabled !== false });
  });
  return { geometry: normalizePointSequenceGeometry({ kind: 'pointSequence', points }), mappedIndices };
}

const sameSeqPt = (a: PointSequencePoint | undefined, b: PointSequencePoint | undefined): boolean =>
  Boolean(a && b && Math.abs(a.x - b.x) <= 1e-6 && Math.abs(a.y - b.y) <= 1e-6 && Math.abs(a.worldX - b.worldX) <= 1e-6 && Math.abs(a.worldY - b.worldY) <= 1e-6 && (a.enabled !== false) === (b.enabled !== false));

export function applyPointSequenceCommit(
  samples: NPointSample[], mappedIndices: number[], prevPoints: PointSequencePoint[],
  nextPoints: PointSequencePoint[], selectedMappedIndex: number | null
): { changed: boolean; samples: NPointSample[]; selectedSampleId?: string | null } {
  if (prevPoints.length === nextPoints.length && prevPoints.every((p, i) => sameSeqPt(p, nextPoints[i]))) return { changed: false, samples };
  if (nextPoints.length === prevPoints.length - 1) {
    const del = prevPoints.findIndex((p, i) => i >= nextPoints.length || !sameSeqPt(p, nextPoints[i]));
    if (del >= 0 && prevPoints.filter((_, i) => i !== del).every((p, i) => sameSeqPt(p, nextPoints[i]))) {
      const targetRow = mappedIndices[del]!;
      const next = samples.filter((_, i) => i !== targetRow);
      const nextMapped = mappedIndices.filter((_, i) => i !== del).map((r) => (r > targetRow ? r - 1 : r));
      const selIdx = selectedMappedIndex !== null ? nextMapped[selectedMappedIndex] : undefined;
      return { changed: true, samples: next, selectedSampleId: selIdx !== undefined ? (next[selIdx]?.sampleId ?? null) : (next[0]?.sampleId ?? null) };
    }
  }
  if (nextPoints.length === prevPoints.length) {
    const diff = prevPoints.reduce<number[]>((acc, p, i) => (sameSeqPt(p, nextPoints[i]) ? acc : [...acc, i]), []);
    if (diff.length === 2 && diff[1] === diff[0]! + 1 && sameSeqPt(prevPoints[diff[0]!], nextPoints[diff[1]!]) && sameSeqPt(prevPoints[diff[1]!], nextPoints[diff[0]!])) {
      const [a, b] = [mappedIndices[diff[0]!]!, mappedIndices[diff[1]!]!];
      const next = [...samples];
      [next[a], next[b]] = [next[b]!, next[a]!];
      const selRow = selectedMappedIndex !== null ? mappedIndices[selectedMappedIndex] : undefined;
      return { changed: true, samples: next, selectedSampleId: selRow !== undefined ? (next[selRow]?.sampleId ?? null) : undefined };
    }
    const next = [...samples];
    for (const i of diff) next[mappedIndices[i]!] = { ...next[mappedIndices[i]!]!, pixelX: nextPoints[i]!.x, pixelY: nextPoints[i]!.y, enabled: nextPoints[i]!.enabled !== false };
    return { changed: true, samples: next };
  }
  const unmapped = samples.filter((_, i) => !mappedIndices.includes(i));
  const rebuilt = nextPoints.map((pt, i) => normalizeNPointSample({ pixelX: pt.x, pixelY: pt.y, worldX: pt.worldX, worldY: pt.worldY, enabled: pt.enabled !== false }, i, 'Imported'));
  return { changed: true, samples: [...rebuilt, ...unmapped], selectedSampleId: rebuilt[selectedMappedIndex ?? 0]?.sampleId ?? null };
}

export const toSolveRequestSamples = (samples: NPointSample[]): NPointSolveRequestSample[] =>
  samples.map((s, idx) => ({
    sampleId: s.sampleId, order: idx + 1, pixelX: s.pixelX, pixelY: s.pixelY,
    worldX: s.worldX, worldY: s.worldY, source: s.source, enabled: s.enabled, note: s.note, createdAtUtc: s.createdAtUtc,
  }));

export const findSolveArtifactId = (response: NPointSolveResponse | null | undefined): string | null =>
  response?.artifacts?.find((item) => item?.kind === 'calibrationSolveBundle')?.artifactId?.trim() || null;

export const solveNPointDraft = (payload: NPointSolveRequest, options?: RequestOptions): Promise<NPointSolveResponse> =>
  apiClient.post<NPointSolveResponse>('/calibration/npoint-draft/solve', payload, options);

export const saveNPointCalibrationAsset = (projectId: string, payload: NPointSaveAssetRequest, options?: RequestOptions): Promise<NPointSaveAssetResponse> =>
  apiClient.post<NPointSaveAssetResponse>(`/projects/${projectId}/calibration-assets/from-draft`, payload, options);

export function describeNPointSaveError(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.status === 422) return `未达标或校验失败（422）：${error.message}`;
    if (error.status === 404) {
      return error.code === 'not-found' || /artifact/i.test(error.message)
        ? '草稿求解产物已失效或上下文不一致，请重新求解后再保存（404）。'
        : error.message || 'N 点标定工作台接口不可用（404）。';
    }
  }
  return describeApiError(error, '正式保存标定资产失败');
}

export function downloadCandidateBundleJson(params: { projectId: string; targetNodeId: string; sessionId: string; candidateBundleJson: string }): string {
  const project = params.projectId || 'no-project';
  const node = params.targetNodeId || 'no-node';
  const filename = `calibration-candidate-${project}-${node}-${params.sessionId}-${new Date().toISOString().replace(/[:.]/gu, '-')}.json`;
  const envelope = {
    draftNotice: 'Draft candidate only / 未正式保存到工程资产', schemaVersion: 'calibration-candidate-bundle.v1',
    sessionId: params.sessionId, projectId: project, targetNodeId: node, candidateBundle: JSON.parse(params.candidateBundleJson) as unknown,
  };
  const url = URL.createObjectURL(new Blob([JSON.stringify(envelope, null, 2)], { type: 'application/json' }));
  const link = document.createElement('a');
  link.href = url; link.download = filename; link.click(); URL.revokeObjectURL(url);
  return filename;
}
