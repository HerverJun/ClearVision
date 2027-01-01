import { defineStore } from 'pinia';
import { computed, ref, type Ref } from 'vue';
import { calculateCanonicalStatistics } from '@/engine/features/inspection/canonicalOutcome.mjs';
import type { ParsedSseFrame } from '@/engine/features/inspection/inspectionSseClient.mjs';
import { apiClient, ApiError, describeApiError, isNotFoundError, isStaleSessionError } from '@/lib/apiClient';
import { createSseClient, type SseClientHandle } from '@/lib/sseClient';
import { createDraftExecutionAuthority, toUpdateFlowRequest } from '@/lib/utils';
import {
  createIdleRuntimeState, estimateBase64ByteLength, extractConfigureFinalDecisionPrompt,
  INSPECTION_EVENT_LOG_LIMIT, INSPECTION_RECENT_RESULTS_LIMIT, INSPECTION_RESULT_DEDUPE_WINDOW_MS,
  MAX_SELECTED_INSPECTION_IMAGE_BYTES, normalizeInspectionResult, normalizeRuntimeState, normalizeRuntimeVariable,
  type ExecuteInspectionPayload, type FinalDecisionActionPrompt, type InspectionEventLogItem,
  type InspectionExecutionBase, type InspectionProgressState, type InspectionResultRecord,
  type InspectionRuntimeStateDto, type InspectionStreamState, type RuntimeGlobalVariableValueDto,
  type StartRealtimeInspectionPayload, type StartRealtimeInspectionResponse, type StopRealtimeInspectionResponse,
} from '@/types/inspection';

const RESULT_IMAGE_NOT_FOUND_MESSAGE = '检测结果图像暂不可用或已被清理';
const TRANSIENT_IMAGE_404_RETRY_DELAY_MS = 150;

function waitForRetry(delayMs: number, signal: AbortSignal): Promise<void> {
  return new Promise((resolve, reject) => {
    if (signal.aborted) {
      reject(new DOMException('Aborted', 'AbortError'));
      return;
    }
    const timer = setTimeout(() => {
      signal.removeEventListener('abort', onAbort);
      resolve();
    }, delayMs);
    const onAbort = () => {
      clearTimeout(timer);
      reject(new DOMException('Aborted', 'AbortError'));
    };
    signal.addEventListener('abort', onAbort, { once: true });
  });
}

async function runWithFlag<T>(flag: Ref<boolean>, task: () => Promise<T>): Promise<T> {
  flag.value = true;
  try { return await task(); } finally { flag.value = false; }
}

function readOptStr(src: Record<string, unknown>, ...keys: string[]): string | null {
  for (const k of keys) {
    if (src[k] !== undefined && src[k] !== null) return String(src[k]);
  }
  return null;
}

function buildExecutionBody(
  source: InspectionExecutionBase & { imageBase64?: string | null; runMode?: string }
): Record<string, unknown> {
  const normalizedFlow = source.flowData ? toUpdateFlowRequest(source.flowData) : undefined;
  const generated = normalizedFlow ? createDraftExecutionAuthority(source.expectedProjectRevision ?? null) : null;
  const rev = source.expectedProjectRevision ?? generated?.expectedProjectRevision;
  const confirmationId = source.confirmationId ?? generated?.confirmationId;
  const auditId = source.auditId ?? generated?.auditId;
  return {
    projectId: source.projectId,
    ...(rev !== undefined && rev !== null ? { expectedProjectRevision: rev } : {}),
    ...(confirmationId ? { confirmationId } : {}),
    ...(auditId ? { auditId } : {}),
    ...(source.runMode ? { runMode: source.runMode } : {}),
    ...(source.imageBase64 ? { imageBase64: source.imageBase64 } : {}),
    ...(source.cameraId ? { cameraId: source.cameraId } : {}),
    ...(normalizedFlow ? { flowData: normalizedFlow } : {}),
  };
}

export const useInspectionStore = defineStore('inspection', () => {
  const projectId = ref<string | null>(null);
  const runtimeState = ref<InspectionRuntimeStateDto>(createIdleRuntimeState());
  const streamState = ref<InspectionStreamState>('disconnected');
  const streamError = ref<string | null>(null);
  const progress = ref<InspectionProgressState | null>(null);
  const latestResult = ref<InspectionResultRecord | null>(null);
  const recentResults = ref<InspectionResultRecord[]>([]);
  const eventLogs = ref<InspectionEventLogItem[]>([]);

  const resultImageUrl = ref<string | null>(null);
  const resultImageLoading = ref(false);
  const resultImageError = ref<string | null>(null);

  const loadingState = ref(false);
  const executingSingle = ref(false);
  const startingRealtime = ref(false);
  const stoppingRealtime = ref(false);
  const lastError = ref<string | null>(null);
  const configureFinalDecisionPrompt = ref<FinalDecisionActionPrompt | null>(null);

  const runtimeVariables = ref<RuntimeGlobalVariableValueDto[]>([]);
  const loadingRuntimeVariables = ref(false);
  const mutatingRuntimeVariables = ref(false);

  const projectRunPrefs = ref<Record<string, { runMode: 'camera' | 'flow'; selectedCameraId: string }>>({});

  function getProjectRunPreferences(targetProjectId: string | null): { runMode: 'camera' | 'flow'; selectedCameraId: string } {
    if (!targetProjectId) return { runMode: 'camera', selectedCameraId: '' };
    const stored = projectRunPrefs.value[targetProjectId];
    if (stored) return stored;
    try {
      const raw = window.localStorage.getItem(`cv_insp_pref_${targetProjectId}`);
      if (raw) {
        const parsed = JSON.parse(raw) as { runMode?: string; selectedCameraId?: string };
        const pref = {
          runMode: parsed.runMode === 'flow' ? ('flow' as const) : ('camera' as const),
          selectedCameraId: typeof parsed.selectedCameraId === 'string' ? parsed.selectedCameraId : '',
        };
        projectRunPrefs.value = { ...projectRunPrefs.value, [targetProjectId]: pref };
        return pref;
      }
    } catch {
      // ignore storage failure
    }
    return { runMode: 'camera', selectedCameraId: '' };
  }

  function setProjectRunPreferences(
    targetProjectId: string | null,
    patch: Partial<{ runMode: 'camera' | 'flow'; selectedCameraId: string }>
  ): void {
    if (!targetProjectId) return;
    const current = getProjectRunPreferences(targetProjectId);
    const next = { ...current, ...patch };
    projectRunPrefs.value = { ...projectRunPrefs.value, [targetProjectId]: next };
    try {
      window.localStorage.setItem(`cv_insp_pref_${targetProjectId}`, JSON.stringify(next));
    } catch {
      // ignore storage failure
    }
  }

  let sseHandle: SseClientHandle | null = null;
  let sseProjectId: string | null = null;
  let ownedObjectUrl: string | null = null;
  let imageLoadSeq = 0;
  let imageAbortController: AbortController | null = null;
  let runtimeVarsSeq = 0;
  let eventLogSeq = 0;
  const seenResultTimestamps = new Map<string, number>();

  const isRealtimeRunning = computed(() => ['starting', 'running', 'stopping'].includes(runtimeState.value.status.toLowerCase()));
  const isBusy = computed(() => runtimeState.value.isBusy || executingSingle.value || startingRealtime.value || stoppingRealtime.value);
  const sessionStats = computed(() => calculateCanonicalStatistics(recentResults.value as unknown as Record<string, unknown>[]));
  const latestStatusEvent = computed(() => eventLogs.value[0] ?? null);

  function revokeOwnedObjectUrl(): void {
    if (ownedObjectUrl && typeof URL !== 'undefined' && typeof URL.revokeObjectURL === 'function') URL.revokeObjectURL(ownedObjectUrl);
    ownedObjectUrl = null;
  }

  function clearResultImage(): void {
    imageLoadSeq += 1;
    imageAbortController?.abort();
    imageAbortController = null;
    revokeOwnedObjectUrl();
    resultImageUrl.value = null; resultImageLoading.value = false; resultImageError.value = null;
  }

  function stopStream(): void {
    sseHandle?.stop();
    sseHandle = null; sseProjectId = null;
    streamState.value = 'disconnected'; streamError.value = null;
  }

  function markResultHandled(resultId: string): boolean {
    if (!resultId) return true;
    const now = Date.now();
    for (const [id, ts] of seenResultTimestamps.entries()) {
      if (now - ts >= INSPECTION_RESULT_DEDUPE_WINDOW_MS) seenResultTimestamps.delete(id);
    }
    if (seenResultTimestamps.has(resultId)) return false;
    seenResultTimestamps.set(resultId, now);
    return true;
  }

  function appendEventLog(entry: Omit<InspectionEventLogItem, 'id'>): void {
    eventLogSeq += 1;
    eventLogs.value = [{ id: `evt-${eventLogSeq}`, ...entry }, ...eventLogs.value].slice(0, INSPECTION_EVENT_LOG_LIMIT);
  }

  function syncResultImage(record: InspectionResultRecord): void {
    if (record.inlineImageBase64) {
      clearResultImage();
      const raw = record.inlineImageBase64.trim();
      resultImageUrl.value = raw.startsWith('data:') ? raw : `data:image/png;base64,${raw}`;
      return;
    }
    const targetPid = record.projectId || projectId.value;
    if (targetPid && record.id && (record.imageId || record.imageReference)) {
      void loadResultImage(targetPid, record.id);
      return;
    }
    clearResultImage();
  }

  function applyIncomingResult(record: InspectionResultRecord): boolean {
    if (!markResultHandled(record.id)) return false;
    latestResult.value = record;
    recentResults.value = [record, ...recentResults.value.filter((r) => !record.id || r.id !== record.id)].slice(0, INSPECTION_RECENT_RESULTS_LIMIT);
    syncResultImage(record);
    return true;
  }

  function selectRecentResult(resultId: string): void {
    const target = recentResults.value.find((r) => r.id === resultId);
    if (target) { latestResult.value = target; syncResultImage(target); }
  }

  function captureExecutionError(error: unknown, fallback: string): void {
    const prompt = extractConfigureFinalDecisionPrompt(error);
    if (prompt) { configureFinalDecisionPrompt.value = prompt; lastError.value = prompt.message; }
    else if (!isStaleSessionError(error)) { lastError.value = describeApiError(error, fallback); }
  }

  function applyRuntimeVariables(raw: unknown): RuntimeGlobalVariableValueDto[] {
    runtimeVariables.value = Array.isArray(raw) ? raw.map(normalizeRuntimeVariable) : [];
    return runtimeVariables.value;
  }

  function resolveVarVersion(varId: string, explicit?: number | null): number | undefined {
    const v = explicit !== undefined ? explicit : runtimeVariables.value.find((i) => i.variableId === varId)?.version;
    return v !== undefined && v !== null ? v : undefined;
  }

  function handleSseFrame(targetProjectId: string, frame: ParsedSseFrame<unknown>): void {
    const payload = frame.payload && typeof frame.payload === 'object' && !Array.isArray(frame.payload)
      ? (frame.payload as Record<string, unknown>) : {};
    const evtProjectId = readOptStr(payload, 'projectId', 'ProjectId') ?? targetProjectId;
    if (projectId.value && evtProjectId && evtProjectId !== projectId.value) return;
    const timestamp = readOptStr(payload, 'timestamp', 'Timestamp') ?? new Date().toISOString();

    if (frame.eventName === 'stateChanged' || frame.eventName === 'initialState') {
      const nextState = normalizeRuntimeState(payload, targetProjectId);
      runtimeState.value = nextState;
      if (frame.eventName === 'stateChanged') {
        appendEventLog({
          eventType: 'stateChanged', projectId: nextState.projectId, sessionId: nextState.sessionId,
          oldState: readOptStr(payload, 'oldState', 'OldState'), newState: nextState.status,
          errorMessage: nextState.errorMessage, timestamp,
          isSnapshot: Boolean(payload.isSnapshot ?? payload.IsSnapshot ?? false),
          stopReasonCode: nextState.stopReasonCode ?? null,
          stopReasonMessage: nextState.stopReasonMessage ?? null,
          recoveryAction: nextState.recoveryAction ?? null,
          protectionStopOutputStatus: nextState.protectionStopOutputStatus ?? null,
          protectionStopOutputMessage: nextState.protectionStopOutputMessage ?? null,
        });
      }
      return;
    }
    if (frame.eventName === 'faulted') {
      const nextFault = normalizeRuntimeState({ ...payload, status: 'Faulted', isBusy: false }, targetProjectId);
      const errMsg = nextFault.errorMessage;
      const sessionId = nextFault.sessionId ?? runtimeState.value.sessionId;
      runtimeState.value = { ...runtimeState.value, ...nextFault, projectId: targetProjectId, status: 'Faulted', isBusy: false, sessionId };
      appendEventLog({
        eventType: 'faulted', projectId: targetProjectId, sessionId, oldState: null, newState: 'Faulted',
        errorMessage: errMsg, timestamp, isSnapshot: false,
        stopReasonCode: nextFault.stopReasonCode ?? null,
        stopReasonMessage: nextFault.stopReasonMessage ?? null,
        recoveryAction: nextFault.recoveryAction ?? null,
        protectionStopOutputStatus: nextFault.protectionStopOutputStatus ?? null,
        protectionStopOutputMessage: nextFault.protectionStopOutputMessage ?? null,
      });
      return;
    }
    if (frame.eventName === 'resultProduced') {
      applyIncomingResult(normalizeInspectionResult(payload, targetProjectId));
      return;
    }
    if (frame.eventName === 'progressChanged') {
      progress.value = {
        processedCount: Number(payload.processedCount ?? payload.ProcessedCount ?? 0) || 0,
        totalCount: Number(payload.totalCount ?? payload.TotalCount ?? 0) || 0,
        progressPercentage: Number(payload.progressPercentage ?? payload.ProgressPercentage ?? 0) || 0,
        currentOperator: readOptStr(payload, 'currentOperator', 'CurrentOperator'),
        timestamp,
      };
    }
  }

  function connectEvents(targetProjectId: string): void {
    if (!targetProjectId || (sseHandle?.isActive() && sseProjectId === targetProjectId)) return;
    stopStream();
    projectId.value = targetProjectId;
    sseProjectId = targetProjectId;
    streamState.value = 'connecting';
    streamError.value = null;

    const client = createSseClient({
      url: `/inspection/realtime/${encodeURIComponent(targetProjectId)}/events`,
      onOpen: () => { if (sseHandle === client) { streamState.value = 'connected'; streamError.value = null; } },
      onEvent: (frame) => { if (sseHandle === client) handleSseFrame(targetProjectId, frame); },
      onReconnectScheduled: () => { if (sseHandle === client) streamState.value = 'reconnecting'; },
      onAuthError: (err) => {
        if (sseHandle !== client) return;
        streamState.value = 'error';
        streamError.value = describeApiError(err, '实时事件流鉴权失败');
        sseHandle = null;
        sseProjectId = null;
      },
      onError: (err) => { if (sseHandle === client) streamError.value = describeApiError(err, '实时事件流连接异常'); },
    });
    sseHandle = client;
    client.start();
  }

  function loadState(targetProjectId: string): Promise<InspectionRuntimeStateDto> {
    return runWithFlag(loadingState, async () => {
      const raw = await apiClient.get<Record<string, unknown>>(`/inspection/realtime/${encodeURIComponent(targetProjectId)}/state`);
      projectId.value = targetProjectId;
      runtimeState.value = normalizeRuntimeState(raw, targetProjectId);
      return runtimeState.value;
    });
  }

  async function loadResultImage(targetProjectId: string, resultId: string): Promise<string | null> {
    if (!targetProjectId || !resultId) return null;
    const seq = ++imageLoadSeq;
    imageAbortController?.abort();
    const controller = new AbortController();
    imageAbortController = controller;
    resultImageLoading.value = true;
    resultImageError.value = null;
    const path = `/projects/${encodeURIComponent(targetProjectId)}/inspection-results/${encodeURIComponent(resultId)}/image`;
    try {
      let blob: Blob;
      try {
        ({ blob } = await apiClient.getBlob(path, { signal: controller.signal }));
      } catch (firstErr) {
        if (seq !== imageLoadSeq || !isNotFoundError(firstErr) || controller.signal.aborted) throw firstErr;
        await waitForRetry(TRANSIENT_IMAGE_404_RETRY_DELAY_MS, controller.signal);
        if (seq !== imageLoadSeq) return null;
        ({ blob } = await apiClient.getBlob(path, { signal: controller.signal }));
      }
      if (seq !== imageLoadSeq) return null;
      const objectUrl = URL.createObjectURL(blob);
      revokeOwnedObjectUrl();
      ownedObjectUrl = objectUrl;
      resultImageUrl.value = objectUrl;
      return objectUrl;
    } catch (error) {
      if (seq !== imageLoadSeq || isStaleSessionError(error) || (error instanceof DOMException && error.name === 'AbortError')) return null;
      resultImageError.value = describeApiError(error, '检测结果图像加载失败', {
        notFoundMessage: RESULT_IMAGE_NOT_FOUND_MESSAGE,
      });
      return null;
    } finally {
      if (imageAbortController === controller) imageAbortController = null;
      if (seq === imageLoadSeq) resultImageLoading.value = false;
    }
  }

  function executeSingle(payload: ExecuteInspectionPayload): Promise<InspectionResultRecord> {
    if (!payload.projectId) return Promise.reject(new ApiError('请先选择检测工程', { status: 400, code: 'PROJECT_REQUIRED' }));
    if (payload.imageBase64 !== undefined && payload.imageBase64 !== null) {
      const byteSize = payload.imageSizeBytes !== undefined ? payload.imageSizeBytes : estimateBase64ByteLength(payload.imageBase64);
      if (!Number.isFinite(byteSize) || byteSize <= 0 || byteSize > MAX_SELECTED_INSPECTION_IMAGE_BYTES) {
        return Promise.reject(new ApiError('请选择不超过 20 MB 的非空图片', { status: 400, code: 'IMAGE_SIZE_INVALID' }));
      }
    }
    return runWithFlag(executingSingle, async () => {
      lastError.value = null;
      configureFinalDecisionPrompt.value = null;
      projectId.value = payload.projectId;
      try {
        const raw = await apiClient.post<Record<string, unknown>>('/inspection/execute', buildExecutionBody(payload));
        const record = normalizeInspectionResult(raw, payload.projectId);
        applyIncomingResult(record);
        return record;
      } catch (error) {
        captureExecutionError(error, '单次检测执行失败');
        throw error;
      }
    });
  }

  function startRealtime(payload: StartRealtimeInspectionPayload): Promise<StartRealtimeInspectionResponse> {
    if (!payload.projectId) return Promise.reject(new ApiError('请先选择检测工程', { status: 400, code: 'PROJECT_REQUIRED' }));
    return runWithFlag(startingRealtime, async () => {
      lastError.value = null;
      configureFinalDecisionPrompt.value = null;
      const hadActiveStream = Boolean(sseHandle?.isActive() && sseProjectId === payload.projectId);
      connectEvents(payload.projectId);
      try {
        const raw = await apiClient.post<Record<string, unknown>>('/inspection/realtime/start', buildExecutionBody(payload));
        if (!runtimeState.value.isBusy) {
          runtimeState.value = {
            ...runtimeState.value,
            projectId: payload.projectId,
            status: 'Running',
            isBusy: true,
            errorMessage: null,
            stopReasonCode: null,
            stopReasonMessage: null,
            recoveryAction: null,
            protectionStopOutputStatus: null,
            protectionStopOutputMessage: null,
          };
        }
        return {
          message: readOptStr(raw, 'message', 'Message') ?? '实时检测已启动',
          projectId: readOptStr(raw, 'projectId', 'ProjectId') ?? payload.projectId,
          runMode: (readOptStr(raw, 'runMode', 'RunMode') ?? payload.runMode).toLowerCase() === 'flow' ? 'flow' : 'camera',
          cameraId: readOptStr(raw, 'cameraId', 'CameraId'),
        };
      } catch (error) {
        if (!hadActiveStream) stopStream();
        captureExecutionError(error, '启动连续检测失败');
        throw error;
      }
    });
  }

  function stopRealtime(targetProjectId: string): Promise<StopRealtimeInspectionResponse> {
    if (!targetProjectId) return Promise.reject(new ApiError('请先选择检测工程', { status: 400, code: 'PROJECT_REQUIRED' }));
    return runWithFlag(stoppingRealtime, async () => {
      lastError.value = null;
      try {
        const raw = await apiClient.post<Record<string, unknown>>('/inspection/realtime/stop', { projectId: targetProjectId });
        runtimeState.value = { ...runtimeState.value, projectId: targetProjectId, status: 'Stopped', isBusy: false, stoppedAt: new Date().toISOString() };
        return {
          message: readOptStr(raw, 'message', 'Message') ?? '实时检测已停止',
          projectId: readOptStr(raw, 'projectId', 'ProjectId') ?? targetProjectId,
        };
      } catch (error) {
        if (!isStaleSessionError(error)) lastError.value = describeApiError(error, '停止连续检测失败');
        throw error;
      }
    });
  }

  const isActiveRuntimeVarsRequest = (seq: number, targetProjectId: string): boolean =>
    seq === runtimeVarsSeq && (projectId.value === null || projectId.value === targetProjectId);

  const loadRuntimeVariables = (targetProjectId: string) =>
    runWithFlag(loadingRuntimeVariables, async () => {
      const seq = ++runtimeVarsSeq;
      const raw = await apiClient.get<unknown[]>(`/projects/${encodeURIComponent(targetProjectId)}/global-variable-values`);
      return isActiveRuntimeVarsRequest(seq, targetProjectId) ? applyRuntimeVariables(raw) : runtimeVariables.value;
    });

  const updateRuntimeVariable = (targetProjectId: string, varId: string, value: unknown, expectedVersion?: number | null) =>
    runWithFlag(mutatingRuntimeVariables, async () => {
      const seq = ++runtimeVarsSeq;
      const ver = resolveVarVersion(varId, expectedVersion);
      const raw = await apiClient.put<unknown[]>(
        `/projects/${encodeURIComponent(targetProjectId)}/global-variable-values/${encodeURIComponent(varId)}`,
        { value, ...(ver !== undefined ? { expectedVersion: ver } : {}) }
      );
      return isActiveRuntimeVarsRequest(seq, targetProjectId) ? applyRuntimeVariables(raw) : runtimeVariables.value;
    });

  const resetRuntimeVariables = (targetProjectId: string, varId?: string, expectedVersion?: number | null) =>
    runWithFlag(mutatingRuntimeVariables, async () => {
      const seq = ++runtimeVarsSeq;
      const pid = encodeURIComponent(targetProjectId);
      const raw = varId
        ? await apiClient.post<unknown[]>(
            `/projects/${pid}/global-variable-values/${encodeURIComponent(varId)}/reset`,
            (() => { const v = resolveVarVersion(varId, expectedVersion); return v !== undefined ? { expectedVersion: v } : {}; })()
          )
        : await apiClient.post<unknown[]>(
            `/projects/${pid}/global-variable-values/reset`,
            (() => {
              const expectedVersions: Record<string, number> = {};
              for (const item of runtimeVariables.value) {
                if (Number.isFinite(item.version)) expectedVersions[item.variableId] = item.version;
              }
              return Object.keys(expectedVersions).length > 0 ? { expectedVersions } : {};
            })()
          );
      return isActiveRuntimeVarsRequest(seq, targetProjectId) ? applyRuntimeVariables(raw) : runtimeVariables.value;
    });

  function reset(): void {
    stopStream();
    clearResultImage();
    runtimeVarsSeq += 1;
    seenResultTimestamps.clear();
    projectId.value = null; runtimeState.value = createIdleRuntimeState(); progress.value = null;
    latestResult.value = null; recentResults.value = []; eventLogs.value = []; runtimeVariables.value = [];
    lastError.value = null; configureFinalDecisionPrompt.value = null;
    [loadingState, executingSingle, startingRealtime, stoppingRealtime, loadingRuntimeVariables, mutatingRuntimeVariables].forEach((f) => { f.value = false; });
  }

  function clearErrors(): void {
    lastError.value = null;
    configureFinalDecisionPrompt.value = null;
  }

  function switchProject(nextProjectId: string | null): void {
    if (projectId.value === nextProjectId) return;
    reset();
    projectId.value = nextProjectId;
  }

  return {
    projectId, runtimeState, streamState, streamError, progress, latestResult, recentResults, eventLogs,
    resultImageUrl, resultImageLoading, resultImageError, loadingState, executingSingle, startingRealtime,
    stoppingRealtime, lastError, configureFinalDecisionPrompt, runtimeVariables, loadingRuntimeVariables,
    mutatingRuntimeVariables, isRealtimeRunning, isBusy, sessionStats, latestStatusEvent,
    loadState, executeSingle, startRealtime, stopRealtime, connectEvents, stopStream, loadResultImage,
    clearResultImage, clearErrors, selectRecentResult, loadRuntimeVariables, updateRuntimeVariable, resetRuntimeVariables,
    getProjectRunPreferences, setProjectRunPreferences,
    switchProject, reset,
  };
});
