import webMessageBridge from '@/engine/core/messaging/webMessageBridge.js';
import { WEB_MESSAGE_REJECTED, isWebView2HostAvailable, unwrapBridgePayload } from '@/lib/filePicker';
import {
  PLANAR_ACCEPTANCE_THRESHOLDS,
  PLANAR_SAVE_COMMAND,
  PLANAR_SAVE_RESULT_EVENT,
  PLANAR_SOLVE_COMMAND,
  PLANAR_SOLVE_RESULT_EVENT,
  type PlanarAcceptanceCheck,
  type PlanarPreviewArtifactRef,
  type PlanarSaveRequest,
  type PlanarSaveResult,
  type PlanarSolveRequest,
  type PlanarSolveResult,
  type ProjectCalibrationAsset,
} from '@/types/planarCalibration';

export const NON_WEBVIEW2_PLANAR_MESSAGE =
  '需要 ClearVision 桌面宿主（WebView2）才能执行平面标定求解与保存';

const DEFAULT_WEBMESSAGE_TIMEOUT_MS = 30_000;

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
  return isWebView2HostAvailable(webMessageBridge.mockMode);
}

export function isPlanarConflictCodeOrMessage(code?: string, message?: string): boolean {
  return code?.trim().toLowerCase() === 'conflict' || /PSV011/i.test(message ?? '');
}

export function describePlanarRejectedMessage(code: string, rawMessage: string): string {
  const normalized = code.trim().toLowerCase();
  if (normalized === 'auth-required') return '登录状态已失效，请重新登录后再试。';
  if (normalized === 'forbidden') return rawMessage || '当前账号无权执行此标定操作。';
  return rawMessage || '桌面宿主拒绝了标定消息请求。';
}

export function describePlanarSaveFailure(code?: string, rawMessage?: string): string {
  const msg = (rawMessage ?? '').trim();
  const normalized = (code ?? '').trim().toLowerCase();
  if (isPlanarConflictCodeOrMessage(code, msg)) {
    return /running/i.test(msg)
      ? '当前工程正在运行检测，请先停止运行后再保存标定资产。'
      : '工程修订版本冲突（PSV011）：工程已在其他位置更新，请刷新工程后重试，当前标定结果已保留。';
  }
  if (normalized === 'not-found') return '服务端解算凭据不存在、已过期或与当前工程/资产 ID 不匹配，请重新求解。';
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

function normalizeSolveResult(raw: Record<string, unknown>): PlanarSolveResult {
  const solveArtifact = raw.solveArtifact && typeof raw.solveArtifact === 'object'
    ? (raw.solveArtifact as PlanarPreviewArtifactRef)
    : null;
  const accepted = Boolean(raw.accepted);
  return {
    success: Boolean(raw.success),
    accepted,
    message: String(raw.message ?? ''),
    code: typeof raw.code === 'string' ? raw.code : undefined,
    originX: toFinite(raw.originX),
    originY: toFinite(raw.originY),
    scaleX: toFinite(raw.scaleX),
    scaleY: toFinite(raw.scaleY),
    meanErrorX: toFinite(raw.meanErrorX),
    meanErrorY: toFinite(raw.meanErrorY),
    rmse: toFinite(raw.rmse),
    pointCount: toFinite(raw.pointCount),
    solveArtifact,
    canFormalSave: Boolean(raw.canFormalSave ?? (accepted && solveArtifact?.artifactId)),
  };
}

function normalizeSaveResult(raw: Record<string, unknown>): PlanarSaveResult {
  const revRaw = raw.persistenceRevision;
  return {
    success: Boolean(raw.success),
    message: String(raw.message ?? ''),
    code: typeof raw.code === 'string' ? raw.code : undefined,
    projectId: typeof raw.projectId === 'string' ? raw.projectId : undefined,
    persistenceRevision: revRaw != null && Number.isFinite(Number(revRaw)) ? Number(revRaw) : undefined,
    asset: raw.asset && typeof raw.asset === 'object' ? (raw.asset as ProjectCalibrationAsset) : null,
  };
}

function sendPlanarCommand(
  commandType: string,
  resultEventType: string,
  payload: Record<string, unknown>,
  options?: PlanarCommandOptions
): Promise<Record<string, unknown>> {
  if (!isPlanarHostAvailable()) {
    return Promise.reject(new PlanarCalibrationBridgeError(NON_WEBVIEW2_PLANAR_MESSAGE, { code: 'host-unavailable', isHostUnavailable: true }));
  }
  const signal = options?.signal;
  if (signal?.aborted) {
    return Promise.reject(new PlanarCalibrationBridgeError('标定请求已取消。', { code: 'aborted' }));
  }

  return new Promise<Record<string, unknown>>((resolve, reject) => {
    let settled = false;
    let timer: ReturnType<typeof setTimeout> | null = null;
    const cleanup = (): void => {
      if (timer !== null) { clearTimeout(timer); timer = null; }
      offResult();
      offRejected();
      signal?.removeEventListener('abort', onAbort);
    };
    const finishResolve = (data: Record<string, unknown>): void => { if (!settled) { settled = true; cleanup(); resolve(data); } };
    const finishReject = (err: Error): void => { if (!settled) { settled = true; cleanup(); reject(err); } };
    const onAbort = (): void => finishReject(new PlanarCalibrationBridgeError('标定请求已取消。', { code: 'aborted' }));

    const offResult = webMessageBridge.on(resultEventType, (event) => finishResolve(unwrapBridgePayload(event)));
    const offRejected = webMessageBridge.on(WEB_MESSAGE_REJECTED, (event) => {
      const rejected = unwrapBridgePayload(event);
      if (String(rejected.messageType ?? rejected.MessageType ?? '').trim() !== commandType) return;
      const code = String(rejected.code ?? rejected.Code ?? '').trim();
      const rawMsg = String(rejected.errorMessage ?? rejected.ErrorMessage ?? rejected.message ?? '').trim();
      finishReject(new PlanarCalibrationBridgeError(describePlanarRejectedMessage(code, rawMsg), { code }));
    });

    signal?.addEventListener('abort', onAbort, { once: true });
    timer = setTimeout(() => {
      finishReject(new PlanarCalibrationBridgeError('等待桌面宿主响应超时，请稍后重试。', { code: 'timeout' }));
    }, options?.timeoutMs ?? DEFAULT_WEBMESSAGE_TIMEOUT_MS);

    Promise.resolve()
      .then(() => webMessageBridge.sendMessage(commandType, { payload }))
      .catch((err) => finishReject(err instanceof Error ? err : new PlanarCalibrationBridgeError(String(err))));
  });
}

export async function solvePlanarCalibration(
  request: PlanarSolveRequest,
  options?: PlanarCommandOptions
): Promise<PlanarSolveResult> {
  return normalizeSolveResult(
    await sendPlanarCommand(PLANAR_SOLVE_COMMAND, PLANAR_SOLVE_RESULT_EVENT, {
      points: request.points,
      projectId: request.projectId,
      sessionId: request.sessionId,
      assetId: request.assetId,
      cameraBindingId: request.cameraBindingId,
    }, options)
  );
}

export async function savePlanarCalibration(
  request: PlanarSaveRequest,
  options?: PlanarCommandOptions
): Promise<PlanarSaveResult> {
  return normalizeSaveResult(
    await sendPlanarCommand(PLANAR_SAVE_COMMAND, PLANAR_SAVE_RESULT_EVENT, {
      solveArtifactId: request.solveArtifactId,
      projectId: request.projectId,
      expectedPersistenceRevision: request.expectedPersistenceRevision,
      assetId: request.assetId,
      sessionId: request.sessionId,
      cameraBindingId: request.cameraBindingId,
    }, options)
  );
}
