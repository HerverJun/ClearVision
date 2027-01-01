import {
  normalizeCanonicalOutcome,
  type CanonicalOutcomeCategory,
  type CanonicalOutcomeTone,
} from '@/engine/features/inspection/canonicalOutcome.mjs';
import { normalizeAnalysisCard, type ResultCard } from '@/engine/features/results/portDataTypeRenderer.mjs';
import { ApiError } from '@/lib/apiClient';
import type { GlobalVariableValueType } from '@/types/globalVariables';
import type { ProjectFlowData } from '@/types/studio';

export const MAX_SELECTED_INSPECTION_IMAGE_BYTES = 20 * 1024 * 1024;
export const INSPECTION_RESULT_DEDUPE_WINDOW_MS = 5000;
export const INSPECTION_RECENT_RESULTS_LIMIT = 20;
export const INSPECTION_EVENT_LOG_LIMIT = 50;

export type InspectionRunMode = 'camera' | 'flow';
export type InspectionStreamState = 'disconnected' | 'connecting' | 'connected' | 'reconnecting' | 'error';

export interface DraftExecutionAuthorityFields {
  expectedProjectRevision?: number | null;
  confirmationId?: string; auditId?: string;
}

export interface InspectionExecutionBase extends DraftExecutionAuthorityFields {
  projectId: string; cameraId?: string | null; flowData?: ProjectFlowData | Record<string, unknown> | null;
}

export interface ExecuteInspectionPayload extends InspectionExecutionBase {
  imageBase64?: string | null; imageSizeBytes?: number;
}

export interface StartRealtimeInspectionPayload extends InspectionExecutionBase { runMode: InspectionRunMode; }

export interface StartRealtimeInspectionResponse {
  message: string; projectId: string; runMode: InspectionRunMode; cameraId?: string | null;
}

export interface StopRealtimeInspectionResponse {
  message: string; projectId: string;
}

export interface InspectionDefectItem {
  id: string; type: string; x: number; y: number; width: number; height: number;
  confidenceScore: number | null; description: string; annotationData?: string | null;
}

export interface InspectionAnalysisData {
  version: number; cards: ResultCard[]; summary?: Record<string, unknown> | null;
}

export interface InspectionResultRecord {
  id: string; projectId: string; sessionId: string | null; status: string;
  executionOutcome: string; decisionOutcome: string;
  outcomeCategory: CanonicalOutcomeCategory; outcomeLabel: string; outcomeTone: CanonicalOutcomeTone;
  decisionSource: string | null; reasonCode: string | null; hasJudgmentSignal: boolean;
  defects: InspectionDefectItem[]; defectCount: number; processingTimeMs: number | null;
  timestamp: string; confidenceScore: number | null; imageId: string | null;
  imageReference: string | null; inlineImageBase64: string | null;
  outputData: Record<string, unknown> | null; analysisData: InspectionAnalysisData | null;
  errorMessage: string | null;
}

export interface InspectionRuntimeStateDto {
  projectId: string | null; status: string; isBusy: boolean; sessionId: string | null;
  startedAt: string | null; stoppedAt: string | null; errorMessage: string | null;
  stopReasonCode?: string | null; stopReasonMessage?: string | null; recoveryAction?: string | null;
  consecutiveNgCount?: number; missingMaterialElapsedSeconds?: number;
  protectionStopOutputStatus?: string | null; protectionStopOutputMessage?: string | null;
  autoRunLastMessage?: string | null;
}

export interface InspectionProgressState {
  processedCount: number; totalCount: number; progressPercentage: number;
  currentOperator: string | null; timestamp: string | null;
}

export interface InspectionEventLogItem {
  id: string; eventType: 'stateChanged' | 'faulted'; projectId: string | null;
  sessionId: string | null; oldState: string | null; newState: string | null;
  errorMessage: string | null; timestamp: string; isSnapshot: boolean;
  stopReasonCode?: string | null; stopReasonMessage?: string | null; recoveryAction?: string | null;
  protectionStopOutputStatus?: string | null; protectionStopOutputMessage?: string | null;
}

export interface RuntimeGlobalVariableValueDto {
  variableId: string; name: string; displayName: string; valueType: GlobalVariableValueType | string;
  value: unknown; version: number; updatedAtUtc: string | null; updatedBy: string;
  runId: string | null; operatorId: string | null;
  manualWriteAllowed: boolean; includeInResultMetadata: boolean;
}

export interface FinalDecisionActionPrompt {
  required: boolean; code: string; message: string; violations: string[];
}

const BUSY_STATES = new Set(['starting', 'running', 'stopping']);
const asRec = (v: unknown): Record<string, unknown> =>
  v && typeof v === 'object' && !Array.isArray(v) ? (v as Record<string, unknown>) : {};

function readStr(src: Record<string, unknown>, ...keys: string[]): string | null {
  for (const k of keys) {
    const v = src[k];
    if (v !== undefined && v !== null && String(v).trim() !== '') return String(v).trim();
  }
  return null;
}

function readNum(src: Record<string, unknown>, ...keys: string[]): number | null {
  for (const k of keys) {
    const v = src[k];
    if (v !== undefined && v !== null && v !== '') { const n = Number(v); if (Number.isFinite(n)) return n; }
  }
  return null;
}

function parseJsonObj(raw: unknown): Record<string, unknown> | null {
  if (raw && typeof raw === 'object' && !Array.isArray(raw)) return raw as Record<string, unknown>;
  if (typeof raw !== 'string' || !raw.trim()) return null;
  try { const p = JSON.parse(raw); return p && typeof p === 'object' && !Array.isArray(p) ? (p as Record<string, unknown>) : null; }
  catch { return null; }
}

export function createIdleRuntimeState(projectId: string | null = null): InspectionRuntimeStateDto {
  return {
    projectId,
    status: 'Idle',
    isBusy: false,
    sessionId: null,
    startedAt: null,
    stoppedAt: null,
    errorMessage: null,
    stopReasonCode: null,
    stopReasonMessage: null,
    recoveryAction: null,
    consecutiveNgCount: 0,
    missingMaterialElapsedSeconds: 0,
    protectionStopOutputStatus: null,
    protectionStopOutputMessage: null,
    autoRunLastMessage: null,
  };
}

export function normalizeRuntimeState(raw: unknown, fallbackProjectId: string | null = null): InspectionRuntimeStateDto {
  const src = asRec(raw);
  const status = readStr(src, 'status', 'Status', 'newState', 'NewState') ?? 'Idle';
  const rawBusy = src.isBusy ?? src.IsBusy;
  return {
    projectId: readStr(src, 'projectId', 'ProjectId') ?? fallbackProjectId,
    status,
    isBusy: typeof rawBusy === 'boolean' ? rawBusy : BUSY_STATES.has(status.toLowerCase()),
    sessionId: readStr(src, 'sessionId', 'SessionId'),
    startedAt: readStr(src, 'startedAt', 'StartedAt'),
    stoppedAt: readStr(src, 'stoppedAt', 'StoppedAt'),
    errorMessage: readStr(src, 'errorMessage', 'ErrorMessage'),
    stopReasonCode: readStr(src, 'stopReasonCode', 'StopReasonCode'),
    stopReasonMessage: readStr(src, 'stopReasonMessage', 'StopReasonMessage'),
    recoveryAction: readStr(src, 'recoveryAction', 'RecoveryAction'),
    consecutiveNgCount: readNum(src, 'consecutiveNgCount', 'ConsecutiveNgCount') ?? 0,
    missingMaterialElapsedSeconds: readNum(src, 'missingMaterialElapsedSeconds', 'MissingMaterialElapsedSeconds') ?? 0,
    protectionStopOutputStatus: readStr(src, 'protectionStopOutputStatus', 'ProtectionStopOutputStatus'),
    protectionStopOutputMessage: readStr(src, 'protectionStopOutputMessage', 'ProtectionStopOutputMessage'),
    autoRunLastMessage: readStr(src, 'autoRunLastMessage', 'AutoRunLastMessage'),
  };
}

export function resolveProtectionStopOutputMeta(
  status: string | null | undefined,
  message?: string | null
): { status: 'NotConfigured' | 'Succeeded' | 'Failed' | 'Unknown'; label: string; detail: string; tone: 'neutral' | 'warn' | 'danger' } | null {
  const normalized = String(status ?? '').trim().toLowerCase();
  if (!normalized) return null;
  if (normalized === 'failed') {
    return {
      status: 'Failed',
      label: 'PLC停机输出失败 · 实际设备未确认停机',
      detail: message?.trim() || '仅软件已停机，PLC 停机输出写入失败，请立即人工确认设备状态。',
      tone: 'danger',
    };
  }
  if (normalized === 'unknown') {
    return {
      status: 'Unknown',
      label: '实际设备停机状态未知 · 请立即现场确认',
      detail: message?.trim() || 'PLC 停机输出超时或通讯异常，实际设备是否已停机未知，请立即现场确认。',
      tone: 'danger',
    };
  }
  if (normalized === 'succeeded') {
    return {
      status: 'Succeeded',
      label: '已发送PLC停机请求（实际停机以现场联锁为准）',
      detail: message?.trim() || '软件已停机并发送 PLC 停机请求，实际设备停机状态请以现场联锁为准。',
      tone: 'warn',
    };
  }
  return {
    status: 'NotConfigured',
    label: '仅软件停机（未配置PLC停机输出）',
    detail: message?.trim() || '仅软件已停机，未配置保护停机 PLC 输出。',
    tone: 'neutral',
  };
}

export function translateInspectionStatus(status: string | null | undefined): string {
  switch (String(status ?? '').trim().toLowerCase()) {
    case 'idle': return '待机';
    case 'starting': return '启动中';
    case 'running': return '运行中';
    case 'stopping': return '停止中';
    case 'stopped': return '已停止';
    case 'faulted': return '故障停机';
    case 'error': return '异常';
    default: return status ? String(status) : '未知';
  }
}

export function resolveRecoveryActionMeta(
  recoveryAction: string | null | undefined,
  stopReasonCode?: string | null
): { kind: 'restart' | 'settings'; label: string } | null {
  const act = String(recoveryAction ?? '').trim().toLowerCase();
  const code = String(stopReasonCode ?? '').trim().toLowerCase();
  if (!act && !code) return null;
  if (act.includes('setting') || act.includes('protection') || code.includes('ng') || code.includes('missing')) {
    return { kind: 'settings', label: '前往保护设置' };
  }
  if (act.includes('restart') || act.includes('reset') || act.includes('retry')) {
    return { kind: 'restart', label: '复位并重启' };
  }
  return { kind: 'restart', label: '复位并重启' };
}

export function normalizeInspectionResult(raw: unknown, fallbackProjectId = ''): InspectionResultRecord {
  const src = asRec(raw);
  const outcome = normalizeCanonicalOutcome(src);
  const rawDefects = Array.isArray(src.defects) ? src.defects : Array.isArray(src.Defects) ? src.Defects : [];
  const defects: InspectionDefectItem[] = rawDefects.map((item, idx) => {
    const d = asRec(item);
    return {
      id: readStr(d, 'id', 'Id') ?? `defect-${idx}`, type: readStr(d, 'type', 'Type') ?? 'Unknown',
      x: readNum(d, 'x', 'X') ?? 0, y: readNum(d, 'y', 'Y') ?? 0,
      width: readNum(d, 'width', 'Width') ?? 0, height: readNum(d, 'height', 'Height') ?? 0,
      confidenceScore: readNum(d, 'confidenceScore', 'ConfidenceScore'),
      description: readStr(d, 'description', 'Description') ?? '', annotationData: readStr(d, 'annotationData', 'AnnotationData'),
    };
  });
  const rawAnalysis = parseJsonObj(src.analysisData ?? src.AnalysisData ?? src.analysisDataJson ?? src.AnalysisDataJson);
  const rawCards = rawAnalysis && (Array.isArray(rawAnalysis.cards) ? rawAnalysis.cards : Array.isArray(rawAnalysis.Cards) ? rawAnalysis.Cards : null);
  return {
    id: readStr(src, 'id', 'Id', 'resultId', 'ResultId') ?? '',
    projectId: readStr(src, 'projectId', 'ProjectId') ?? fallbackProjectId,
    sessionId: readStr(src, 'sessionId', 'SessionId'),
    status: readStr(src, 'status', 'Status') ?? outcome.label,
    executionOutcome: outcome.executionOutcome, decisionOutcome: outcome.decisionOutcome,
    outcomeCategory: outcome.category, outcomeLabel: outcome.label, outcomeTone: outcome.tone,
    decisionSource: readStr(src, 'decisionSource', 'DecisionSource'), reasonCode: readStr(src, 'reasonCode', 'ReasonCode'),
    hasJudgmentSignal: Boolean(src.hasJudgmentSignal ?? src.HasJudgmentSignal ?? false),
    defects, defectCount: readNum(src, 'defectCount', 'DefectCount') ?? defects.length,
    processingTimeMs: readNum(src, 'processingTimeMs', 'ProcessingTimeMs', 'processingTime', 'executionTimeMs'),
    timestamp: readStr(src, 'timestamp', 'Timestamp', 'inspectionTime', 'InspectionTime') ?? new Date().toISOString(),
    confidenceScore: readNum(src, 'confidenceScore', 'ConfidenceScore'),
    imageId: readStr(src, 'imageId', 'ImageId'), imageReference: readStr(src, 'imageReference', 'ImageReference'),
    inlineImageBase64: readStr(src, 'outputImageBase64', 'OutputImageBase64', 'outputImage', 'OutputImage', 'imageData', 'ImageData'),
    outputData: parseJsonObj(src.outputData ?? src.OutputData ?? src.outputDataJson ?? src.OutputDataJson),
    analysisData: rawCards ? {
      version: readNum(rawAnalysis!, 'version', 'Version') ?? 1,
      cards: rawCards.map((c) => normalizeAnalysisCard(asRec(c), outcome.label)),
      summary: parseJsonObj(rawAnalysis!.summary ?? rawAnalysis!.Summary),
    } : null,
    errorMessage: readStr(src, 'errorMessage', 'ErrorMessage'),
  };
}

export function normalizeRuntimeVariable(raw: unknown): RuntimeGlobalVariableValueDto {
  const src = asRec(raw);
  const name = readStr(src, 'name', 'Name') ?? '';
  return {
    variableId: readStr(src, 'variableId', 'VariableId', 'id', 'Id') ?? '',
    name, displayName: readStr(src, 'displayName', 'DisplayName') ?? name,
    valueType: readStr(src, 'valueType', 'ValueType') ?? 'String',
    value: src.value !== undefined ? src.value : src.Value,
    version: readNum(src, 'version', 'Version') ?? 0,
    updatedAtUtc: readStr(src, 'updatedAtUtc', 'UpdatedAtUtc'), updatedBy: readStr(src, 'updatedBy', 'UpdatedBy') ?? '',
    runId: readStr(src, 'runId', 'RunId'), operatorId: readStr(src, 'operatorId', 'OperatorId'),
    manualWriteAllowed: Boolean(src.manualWriteAllowed ?? src.ManualWriteAllowed ?? false),
    includeInResultMetadata: Boolean(src.includeInResultMetadata ?? src.IncludeInResultMetadata ?? false),
  };
}

export function estimateBase64ByteLength(rawBase64: string): number {
  const trimmed = rawBase64.trim();
  const payload = (trimmed.includes(',') ? trimmed.slice(trimmed.indexOf(',') + 1) : trimmed).replace(/\s+/g, '');
  if (!payload) return 0;
  return Math.max(0, Math.floor((payload.length * 3) / 4) - (payload.endsWith('==') ? 2 : payload.endsWith('=') ? 1 : 0));
}

function formatAdmissionViolation(raw: unknown): string | null {
  if (typeof raw === 'string') {
    const trimmed = raw.trim();
    return trimmed || null;
  }
  if (!raw || typeof raw !== 'object') {
    return raw === null || raw === undefined ? null : String(raw);
  }
  const rec = raw as Record<string, unknown>;
  const reason = readStr(rec, 'reason', 'Reason', 'message', 'Message');
  const code = readStr(rec, 'code', 'Code');
  const operatorName = readStr(rec, 'operatorName', 'OperatorName');
  const prefix = operatorName ? `[${operatorName}] ` : '';
  if (reason) return `${prefix}${reason}`;
  if (code) return `${prefix}${code}`;
  return null;
}

export function extractConfigureFinalDecisionPrompt(error: unknown): FinalDecisionActionPrompt | null {
  if (!(error instanceof ApiError) || error.status !== 400) return null;
  const payload = asRec(error.payload);
  if ((readStr(payload, 'action', 'Action') ?? '') !== 'ConfigureFinalDecision') return null;
  const rawViolations = payload.violations ?? payload.Violations;
  const violations = Array.isArray(rawViolations)
    ? rawViolations.map(formatAdmissionViolation).filter((item): item is string => Boolean(item))
    : [];
  return {
    required: true,
    code: readStr(payload, 'code', 'Code') ?? error.code,
    message: readStr(payload, 'error', 'Error') ?? error.message ?? '请在流程的「最终判定」中设置 OK / NG 条件后再运行',
    violations,
  };
}
