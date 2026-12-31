import { apiClient, ApiError, describeApiError } from '@/lib/apiClient';
import {
  PLANAR_ACCEPTANCE_THRESHOLDS,
  type PlanarAcceptanceCheck,
  type PlanarPreviewArtifactRef,
  type PlanarSaveRequest,
  type PlanarSaveResult,
  type PlanarSolveRequest,
  type PlanarSolveResult,
  type ProjectCalibrationAsset,
} from '@/types/planarCalibration';

export const NON_WEBVIEW2_PLANAR_MESSAGE =
  '已通过 HTTP 接口连接标定服务，可在任意浏览器与桌面窗口中使用';

const ZERO_GUID = '00000000-0000-0000-0000-000000000000';

export interface PlanarCommandOptions {
  timeoutMs?: number;
  signal?: AbortSignal;
}

export class PlanarCalibrationBridgeError extends Error {
  readonly code: string;
  readonly isHostUnavailable: boolean;

  constructor(message: string, options?: { code?: string; isHostUnavailable?: boolean }) {
    super(message);
    this.name = 'PlanarCalibrationBridgeError';
    this.code = options?.code ?? '';
    this.isHostUnavailable = Boolean(options?.isHostUnavailable);
  }
}

export function isPlanarHostAvailable(): boolean {
  return true;
}

export function isPlanarConflictCodeOrMessage(code?: string, message?: string): boolean {
  const low = (code ?? '').trim().toLowerCase();
  return low === 'conflict' || low === 'gv031' || /PSV011|GV031/i.test(message ?? '');
}

export function describePlanarRejectedMessage(code: string, rawMessage: string): string {
  const normalized = code.trim().toLowerCase();
  if (normalized === 'auth-required') return '登录状态已失效，请重新登录后再试。';
  if (normalized === 'forbidden') return rawMessage || '当前账号无权执行此标定操作。';
  return rawMessage || '标定请求未通过校验。';
}

export function describePlanarSaveFailure(code?: string, rawMessage?: string): string {
  const msg = (rawMessage ?? '').trim();
  const normalized = (code ?? '').trim().toLowerCase();
  if (isPlanarConflictCodeOrMessage(code, msg)) {
    return /running/i.test(msg)
      ? '当前工程正在运行检测，请先停止运行后再保存标定资产。'
      : '工程修订版本冲突：工程已在其他位置更新，请刷新工程后重试，当前标定结果已保留。';
  }
  if (normalized === 'not-found') return '服务端解算凭据不存在、已过期或与当前工程/资产不匹配，请重新求解。';
  return msg || '保存工程标定资产失败。';
}

export function evaluatePlanarAcceptance(result: PlanarSolveResult): PlanarAcceptanceCheck {
  const pointCountOk = result.pointCount >= PLANAR_ACCEPTANCE_THRESHOLDS.minPoints;
  const rmseOk = result.rmse <= PLANAR_ACCEPTANCE_THRESHOLDS.maxRmseMm;
  const meanErrorXOk = result.meanErrorX <= PLANAR_ACCEPTANCE_THRESHOLDS.maxAxisMeanErrorMm;
  const meanErrorYOk = result.meanErrorY <= PLANAR_ACCEPTANCE_THRESHOLDS.maxAxisMeanErrorMm;
  const reasons: string[] = [];
  if (!pointCountOk) reasons.push(`有效点数不足 ${PLANAR_ACCEPTANCE_THRESHOLDS.minPoints} 个`);
  if (!rmseOk) reasons.push(`RMSE 超过 ${PLANAR_ACCEPTANCE_THRESHOLDS.maxRmseMm} mm`);
  if (!meanErrorXOk || !meanErrorYOk) reasons.push(`单轴平均误差超过 ${PLANAR_ACCEPTANCE_THRESHOLDS.maxAxisMeanErrorMm} mm`);
  return { pointCountOk, rmseOk, meanErrorXOk, meanErrorYOk, reasons };
}

const toFinite = (value: unknown, fallback = 0): number => (Number.isFinite(Number(value)) ? Number(value) : fallback);

function mapSolveResponseToPlanarResult(raw: Record<string, unknown>, pointCount: number): PlanarSolveResult {
  const lastSolve = (raw.lastSolveResult ?? raw.LastSolveResult ?? {}) as Record<string, unknown>;
  const artifacts = Array.isArray(raw.artifacts ?? raw.Artifacts)
    ? ((raw.artifacts ?? raw.Artifacts) as PlanarPreviewArtifactRef[])
    : [];
  const solveArtifact = artifacts[0] ?? null;
  const matrix = Array.isArray(lastSolve.matrix ?? lastSolve.Matrix)
    ? ((lastSolve.matrix ?? lastSolve.Matrix) as number[][])
    : [];
  const row0 = Array.isArray(matrix[0]) ? matrix[0] : [1, 0, 0];
  const row1 = Array.isArray(matrix[1]) ? matrix[1] : [0, 1, 0];
  const scaleX = Math.hypot(toFinite(row0[0], 1), toFinite(row1[0], 0));
  const scaleY = Math.hypot(toFinite(row0[1], 0), toFinite(row1[1], 1));
  const originX = toFinite(row0[2], 0);
  const originY = toFinite(row1[2], 0);
  const meanError = toFinite(lastSolve.meanError ?? lastSolve.MeanError, 0);
  const maxError = toFinite(lastSolve.maxError ?? lastSolve.MaxError, 0);
  const success = Boolean(raw.success ?? raw.Success ?? false) && Boolean(lastSolve.success ?? lastSolve.Success ?? true);
  const accepted = success && (
    lastSolve.accepted !== undefined
      ? Boolean(lastSolve.accepted)
      : pointCount >= PLANAR_ACCEPTANCE_THRESHOLDS.minPoints &&
        meanError <= PLANAR_ACCEPTANCE_THRESHOLDS.maxRmseMm
  );
  const errorMessage = String(raw.errorMessage ?? raw.ErrorMessage ?? '').trim();

  return {
    success,
    accepted,
    message: errorMessage || (accepted ? '求解达标' : '求解未达标'),
    originX,
    originY,
    scaleX,
    scaleY,
    meanErrorX: meanError,
    meanErrorY: maxError > 0 ? Math.min(meanError, maxError) : meanError,
    rmse: meanError,
    pointCount,
    solveArtifact,
    canFormalSave: Boolean(success && accepted && solveArtifact?.artifactId),
  };
}

export async function solvePlanarCalibration(
  request: PlanarSolveRequest,
  options?: PlanarCommandOptions
): Promise<PlanarSolveResult> {
  const payload = {
    sessionId: request.sessionId,
    projectId: request.projectId || ZERO_GUID,
    targetNodeId: ZERO_GUID,
    imageIdentity: request.cameraBindingId || 'planar-wizard',
    mode: 'Affine',
    unit: 'mm',
    solverOptions: {
      ransacReprojectionThreshold: 3.0,
      ransacMaxIterations: 3000,
      ransacConfidence: 0.995,
      maxAcceptedReprojectionError: PLANAR_ACCEPTANCE_THRESHOLDS.maxRmseMm,
      minInlierCount: Math.max(PLANAR_ACCEPTANCE_THRESHOLDS.minPoints, request.points.length),
      minInlierRatio: 0.5,
    },
    samples: request.points.map((pt, idx) => ({
      sampleId: `pt-${idx + 1}`,
      order: idx + 1,
      pixelX: pt.pixelX,
      pixelY: pt.pixelY,
      worldX: pt.physicalX,
      worldY: pt.physicalY,
      source: 'ManualClick',
      enabled: true,
    })),
  };

  try {
    const res = await apiClient.post<Record<string, unknown>>(
      '/calibration/npoint-draft/solve',
      payload,
      { signal: options?.signal }
    );
    return mapSolveResponseToPlanarResult(res, request.points.length);
  } catch (err) {
    const message = describeApiError(err, '标定求解请求失败');
    const code = err instanceof ApiError ? err.code : '';
    throw new PlanarCalibrationBridgeError(message, { code });
  }
}

export async function savePlanarCalibration(
  request: PlanarSaveRequest,
  options?: PlanarCommandOptions
): Promise<PlanarSaveResult> {
  if (!request.projectId) {
    return { success: false, message: '缺少工程 ID，无法保存标定资产' };
  }
  try {
    const res = await apiClient.post<Record<string, unknown>>(
      `/projects/${encodeURIComponent(request.projectId)}/calibration-assets/from-draft`,
      {
        expectedPersistenceRevision: request.expectedPersistenceRevision,
        assetId: request.assetId,
        sessionId: request.sessionId,
        targetNodeId: ZERO_GUID,
        imageIdentity: request.cameraBindingId || 'planar-wizard',
        solveArtifactId: request.solveArtifactId,
      },
      { signal: options?.signal }
    );
    const revRaw = res.persistenceRevision ?? res.PersistenceRevision;
    return {
      success: true,
      message: String(res.message ?? res.Message ?? '已保存工程标定资产'),
      projectId: String(res.projectId ?? request.projectId),
      persistenceRevision: revRaw != null && Number.isFinite(Number(revRaw)) ? Number(revRaw) : undefined,
      asset: (res.asset ?? res.Asset ?? null) as ProjectCalibrationAsset | null,
    };
  } catch (err) {
    const code = err instanceof ApiError ? err.code : '';
    const rawMsg = describeApiError(err, '保存工程标定资产失败');
    return {
      success: false,
      code: err instanceof ApiError && err.status === 409 ? 'conflict' : code,
      message: rawMsg,
    };
  }
}
