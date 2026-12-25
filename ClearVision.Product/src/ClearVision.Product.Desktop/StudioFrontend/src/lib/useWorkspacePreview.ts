import { ref, computed, type ComputedRef, type Ref } from 'vue';
import {
  isEmptyParameterValue,
  normalizeAcquisitionSourceType,
} from '@/engine/shared/parameterDependencyRules.js';
import {
  getOperatorPreviewCostPolicy,
  isUpstreamChainAutoPreviewSafe,
  type OperatorPreviewCostPolicy,
} from '@/lib/previewCostPolicy';
import type { NodeRuntimeStatus } from '@/lib/flowNodeVisuals';
import { apiClient, describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { useAuthStore } from '@/stores/auth';
import {
  createClientUuid,
  createDraftExecutionAuthority,
  toUpdateFlowRequest,
} from '@/lib/utils';
import {
  extractPreviewParameters,
  isCachedPreviewFresh,
  mergeExecutedNodeStatuses,
  resolveFlowOperatorNode,
  setLruNodePreview,
  touchLruNodePreview,
  type CachedNodePreview,
} from '@/lib/workspacePreviewState';
import type {
  FlowOperatorNode,
  NodePreviewResult,
  OperatorMetadata,
  ProjectDetail,
  ProjectFlowData,
} from '@/types/studio';

export const AUTO_PREVIEW_DEBOUNCE_MS = 350;
export type PreviewImageSourceKind = 'output' | 'input-fallback' | 'summary-only';

export interface PreviewCameraSourceInfo {
  nodeId: string;
  cameraBindingId: string | null;
}

type FlowLike = {
  operators?: Record<string, unknown>[];
  connections?: Record<string, unknown>[];
};

function readOperatorParamValue(parameters: unknown, ...candidateNames: string[]): unknown {
  if (!Array.isArray(parameters)) return undefined;
  const normalized = candidateNames.map((name) => name.toLowerCase());
  for (const param of parameters) {
    if (!param || typeof param !== 'object') continue;
    const record = param as Record<string, unknown>;
    const name = String(record.name ?? record.Name ?? '').toLowerCase();
    if (normalized.includes(name)) {
      return record.value ?? record.Value ?? record.defaultValue ?? record.DefaultValue;
    }
  }
  return undefined;
}

function readCameraBindingId(parameters: unknown): string | null {
  const raw = readOperatorParamValue(
    parameters,
    'CameraId',
    'cameraId',
    'CameraBindingId',
    'cameraBindingId'
  );
  if (isEmptyParameterValue(raw)) return null;
  const text = String(raw).trim();
  return text || null;
}

function isCameraAcquisitionOperator(op: Record<string, unknown>): boolean {
  const type = String(op.type ?? op.Type ?? '').trim();
  if (type !== 'ImageAcquisition') return false;
  const parameters = op.parameters ?? op.Parameters;
  const sourceTypeRaw = readOperatorParamValue(parameters, 'SourceType', 'sourceType');
  if (!isEmptyParameterValue(sourceTypeRaw)) {
    return normalizeAcquisitionSourceType(sourceTypeRaw) === 'camera';
  }
  return Boolean(readCameraBindingId(parameters));
}

/**
 * 从 targetNodeId 沿 connections 反向追溯（含自身），定位唯一的启用中相机采集根节点。
 * 对齐后端 PrepareCapturedFramePreviewFlow 校验（启用、ImageAcquisition 相机源、无上游连接）。
 */
export function resolvePreviewCameraSource(
  flow: FlowLike | null | undefined,
  targetNodeId: string | null | undefined
): PreviewCameraSourceInfo | null {
  const normalizedTargetId = String(targetNodeId ?? '').trim();
  const operators = Array.isArray(flow?.operators) ? flow.operators : [];
  if (!normalizedTargetId || operators.length === 0) return null;

  const opById = new Map<string, Record<string, unknown>>();
  for (const op of operators) {
    const id = String(op?.id ?? op?.Id ?? '').trim();
    if (id) opById.set(id, op);
  }
  if (!opById.has(normalizedTargetId)) return null;

  const incomingByTarget = new Map<string, string[]>();
  const connections = Array.isArray(flow?.connections) ? flow.connections : [];
  for (const conn of connections) {
    const src = String(conn?.sourceOperatorId ?? conn?.SourceOperatorId ?? conn?.source ?? '').trim();
    const tgt = String(conn?.targetOperatorId ?? conn?.TargetOperatorId ?? conn?.target ?? '').trim();
    if (!src || !tgt) continue;
    const list = incomingByTarget.get(tgt);
    if (list) list.push(src);
    else incomingByTarget.set(tgt, [src]);
  }

  const visited = new Set<string>();
  const queue = [normalizedTargetId];
  const matches: PreviewCameraSourceInfo[] = [];

  while (queue.length > 0) {
    const currentId = queue.shift()!;
    if (visited.has(currentId)) continue;
    visited.add(currentId);

    const op = opById.get(currentId);
    const sources = incomingByTarget.get(currentId);
    const hasIncoming = Boolean(sources && sources.length > 0);
    if (op) {
      const isEnabled = op.isEnabled ?? op.IsEnabled;
      const disabled = isEnabled === false || op.disabled === true;
      if (!disabled && !hasIncoming && isCameraAcquisitionOperator(op)) {
        matches.push({
          nodeId: currentId,
          cameraBindingId: readCameraBindingId(op.parameters ?? op.Parameters),
        });
      }
    }

    if (sources) {
      for (const srcId of sources) {
        if (!visited.has(srcId)) queue.push(srcId);
      }
    }
  }

  return matches.length === 1 ? matches[0]! : null;
}

export function resolvePreviewCameraSourceNodeId(
  flow: FlowLike | null | undefined,
  targetNodeId: string | null | undefined
): string | null {
  return resolvePreviewCameraSource(flow, targetNodeId)?.nodeId ?? null;
}

export interface UseWorkspacePreviewOptions {
  currentProject: Ref<ProjectDetail | null>;
  persistenceRevision: Ref<number | null>;
  operatorMap: ComputedRef<Map<string, OperatorMetadata>>;
  selectedNode: Ref<FlowOperatorNode | null>;
  flowRevision: Ref<number>;
  getLiveFlow: () => ProjectFlowData | null;
}

export function useWorkspacePreview(opts: UseWorkspacePreviewOptions) {
  const autoPreviewEnabled = ref(true);
  const previewLoading = ref(false);
  const previewTargetNodeId = ref<string | null>(null);
  const previewPendingDebounce = ref(false);
  const previewStale = ref(false);
  const previewResult = ref<NodePreviewResult | null>(null);
  const previewError = ref<string | null>(null);
  const previewLastUpdatedAt = ref<string | null>(null);
  const previewInputImageBase64 = ref<string | null>(null);
  const previewInputImageName = ref<string | null>(null);
  const nodeExecutionStatuses = ref<Map<string, NodeRuntimeStatus>>(new Map());
  const debugSessionId = ref(createClientUuid());

  const nodePreviewCache = new Map<string, CachedNodePreview>();
  let hasSuccessfulPreviewInSession = false;
  let previewSequence = 0;
  let previewAbort: AbortController | null = null;
  let previewDebounceTimer: ReturnType<typeof setTimeout> | null = null;

  function getPreviewPolicyFor(node: FlowOperatorNode | null): OperatorPreviewCostPolicy {
    const meta = node ? opts.operatorMap.value.get(node.type) : undefined;
    return getOperatorPreviewCostPolicy(
      node as Record<string, unknown> | null,
      (meta as Record<string, unknown> | undefined) ?? null
    );
  }

  const selectedPreviewPolicy = computed<OperatorPreviewCostPolicy>(() =>
    getPreviewPolicyFor(opts.selectedNode.value)
  );

  const previewWarning = computed<string | null>(() => {
    const data = previewResult.value?.outputData;
    if (!data || typeof data !== 'object') return null;
    const raw = (data as Record<string, unknown>)._previewWarning;
    return typeof raw === 'string' && raw.trim() ? raw.trim() : null;
  });

  const previewImageSourceKind = computed<PreviewImageSourceKind>(() => {
    if (previewResult.value?.outputImageBase64) return 'output';
    if (previewResult.value?.inputImageBase64) return 'input-fallback';
    return 'summary-only';
  });

  function clearPreviewDebounce(): void {
    if (previewDebounceTimer !== null) {
      clearTimeout(previewDebounceTimer);
      previewDebounceTimer = null;
    }
    previewPendingDebounce.value = false;
  }

  function invalidatePendingPreview(): void {
    clearPreviewDebounce();
    previewSequence += 1;
    if (previewAbort) {
      previewAbort.abort();
      previewAbort = null;
    }
    previewLoading.value = false;
    previewTargetNodeId.value = null;
  }

  function resetPreviewState(): void {
    previewStale.value = false;
    previewResult.value = null;
    previewError.value = null;
    previewLastUpdatedAt.value = null;
  }

  function resetPreviewSession(): void {
    invalidatePendingPreview();
    resetPreviewState();
    nodePreviewCache.clear();
    nodeExecutionStatuses.value = new Map();
    hasSuccessfulPreviewInSession = false;
  }

  function markPreviewStale(): void {
    if (previewResult.value) previewStale.value = true;
  }

  function scheduleSelectionFollowPreview(nodeId: string): void {
    if (!hasSuccessfulPreviewInSession || !autoPreviewEnabled.value) return;
    const project = opts.currentProject.value;
    const activeNode = opts.selectedNode.value;
    if (!project || !activeNode || activeNode.id !== nodeId) return;
    const auth = useAuthStore();
    if (auth.isAuthenticated && !auth.canPreviewDraft) return;
    if (
      !isUpstreamChainAutoPreviewSafe(
        nodeId,
        opts.getLiveFlow(),
        opts.operatorMap.value as unknown as ReadonlyMap<string, Record<string, unknown>>,
        activeNode as unknown as Record<string, unknown>
      )
    ) {
      return;
    }

    const scheduledSeq = previewSequence;
    const scheduledProjectId = project.id;
    queueMicrotask(() => {
      if (
        scheduledSeq !== previewSequence ||
        opts.currentProject.value?.id !== scheduledProjectId ||
        opts.selectedNode.value?.id !== nodeId ||
        !autoPreviewEnabled.value
      ) {
        return;
      }
      void previewNode(nodeId);
    });
  }

  function handleSelectedNodeChanged(nextId: string | null): void {
    invalidatePendingPreview();
    if (!nextId) {
      resetPreviewState();
      return;
    }
    const cached = touchLruNodePreview(nodePreviewCache, nextId);
    if (cached) {
      previewResult.value = cached.result;
      previewError.value = cached.error;
      previewLastUpdatedAt.value = cached.lastUpdatedAt;
      const fresh = isCachedPreviewFresh(
        cached,
        opts.flowRevision.value,
        previewInputImageBase64.value
      );
      previewStale.value = !fresh;
      if (!fresh) scheduleSelectionFollowPreview(nextId);
      return;
    }
    resetPreviewState();
    scheduleSelectionFollowPreview(nextId);
  }

  function setAutoPreviewEnabled(enabled: boolean): void {
    autoPreviewEnabled.value = enabled;
    if (!enabled) clearPreviewDebounce();
  }

  function setPreviewInputImage(base64: string | null, fileName?: string | null): void {
    invalidatePendingPreview();
    previewInputImageBase64.value = base64 && base64.trim() ? base64.trim() : null;
    previewInputImageName.value = previewInputImageBase64.value ? (fileName ?? '测试图像') : null;
    markPreviewStale();
    const auth = useAuthStore();
    if (
      previewInputImageBase64.value &&
      opts.currentProject.value &&
      opts.selectedNode.value &&
      (!auth.isAuthenticated || auth.canPreviewDraft)
    ) {
      void previewNode(opts.selectedNode.value.id);
    }
  }

  function notifyParameterEdited(nodeId: string): void {
    invalidatePendingPreview();
    markPreviewStale();

    const auth = useAuthStore();
    if (auth.isAuthenticated && !auth.canPreviewDraft) return;

    const activeProject = opts.currentProject.value;
    const activeNode = opts.selectedNode.value;
    if (!autoPreviewEnabled.value || !activeProject || !activeNode || activeNode.id !== nodeId) return;
    if (!getPreviewPolicyFor(activeNode).autoPreviewAllowed) return;

    const scheduledSeq = previewSequence;
    const scheduledProjectId = activeProject.id;
    previewPendingDebounce.value = true;
    previewDebounceTimer = setTimeout(() => {
      previewDebounceTimer = null;
      previewPendingDebounce.value = false;
      if (
        scheduledSeq !== previewSequence ||
        opts.currentProject.value?.id !== scheduledProjectId ||
        opts.selectedNode.value?.id !== nodeId
      ) {
        return;
      }
      void previewNode(nodeId);
    }, AUTO_PREVIEW_DEBOUNCE_MS);
  }

  function cancelPreview(): void {
    invalidatePendingPreview();
  }

  async function previewNode(targetNodeId?: string): Promise<NodePreviewResult | null> {
    const auth = useAuthStore();
    if (auth.isAuthenticated && !auth.canPreviewDraft) return null;

    const project = opts.currentProject.value;
    const nodeId = targetNodeId ?? opts.selectedNode.value?.id;
    if (!project || !nodeId) return null;

    invalidatePendingPreview();
    const seq = previewSequence;
    const projectId = project.id;
    const requestFlowRevision = opts.flowRevision.value;
    const requestInputImage = previewInputImageBase64.value;
    const controller = new AbortController();
    previewAbort = controller;
    previewTargetNodeId.value = nodeId;
    previewLoading.value = true;
    previewError.value = null;

    const liveFlow = opts.getLiveFlow();
    const targetNode =
      opts.selectedNode.value?.id === nodeId
        ? opts.selectedNode.value
        : resolveFlowOperatorNode(liveFlow, nodeId);
    const policy = getPreviewPolicyFor(targetNode);
    const parameters = extractPreviewParameters(targetNode);
    const normalizedFlow = liveFlow ? toUpdateFlowRequest(liveFlow) : undefined;
    const cameraSourceNodeId = requestInputImage
      ? resolvePreviewCameraSourceNodeId(liveFlow, nodeId)
      : null;
    const draftAuthority = createDraftExecutionAuthority(opts.persistenceRevision.value);

    const isStillCurrent = (): boolean =>
      seq === previewSequence &&
      opts.currentProject.value?.id === projectId &&
      opts.selectedNode.value?.id === nodeId;

    try {
      const response = await apiClient.post<NodePreviewResult>(
        '/flows/preview-node',
        {
          ...draftAuthority,
          projectId,
          targetNodeId: nodeId,
          debugSessionId: debugSessionId.value,
          clientRequestSequence: seq,
          flowRevision: requestFlowRevision,
          flowData: normalizedFlow,
          inputImageBase64: requestInputImage ?? undefined,
          ...(cameraSourceNodeId ? { inputImageSourceNodeId: cameraSourceNodeId } : {}),
          parameters,
          timeoutMs: policy.timeoutMs,
        },
        { signal: controller.signal }
      );

      if (!isStillCurrent()) return null;

      const updatedAt = new Date().toLocaleTimeString('zh-CN', { hour12: false });
      const responseError = !response.success && response.errorMessage ? response.errorMessage : null;
      const entry: CachedNodePreview = {
        nodeId,
        result: response,
        error: responseError,
        lastUpdatedAt: updatedAt,
        flowRevision: requestFlowRevision,
        inputImage: requestInputImage,
      };
      setLruNodePreview(nodePreviewCache, entry);
      nodeExecutionStatuses.value = mergeExecutedNodeStatuses(nodeExecutionStatuses.value, response);
      if (response.success) hasSuccessfulPreviewInSession = true;

      previewResult.value = response;
      previewStale.value = !isCachedPreviewFresh(
        entry,
        opts.flowRevision.value,
        previewInputImageBase64.value
      );
      previewLastUpdatedAt.value = updatedAt;
      if (responseError) previewError.value = responseError;
      return response;
    } catch (error) {
      if (isStaleSessionError(error) || !isStillCurrent()) return null;
      if (error instanceof DOMException && error.name === 'AbortError') return null;
      const message = describeApiError(error, '节点预览失败');
      previewError.value = message;
      const nextStatuses = new Map(nodeExecutionStatuses.value);
      nextStatuses.set(nodeId, { state: 'error', errorMessage: message });
      nodeExecutionStatuses.value = nextStatuses;
      return null;
    } finally {
      if (previewAbort === controller) previewAbort = null;
      if (seq === previewSequence) {
        previewLoading.value = false;
        previewTargetNodeId.value = null;
      }
    }
  }

  return {
    autoPreviewEnabled,
    previewLoading,
    previewTargetNodeId,
    previewPendingDebounce,
    previewStale,
    previewResult,
    previewError,
    previewLastUpdatedAt,
    previewInputImageBase64,
    previewInputImageName,
    nodeExecutionStatuses,
    debugSessionId,
    selectedPreviewPolicy,
    previewWarning,
    previewImageSourceKind,
    invalidatePendingPreview,
    resetPreviewSession,
    markPreviewStale,
    handleSelectedNodeChanged,
    setAutoPreviewEnabled,
    setPreviewInputImage,
    notifyParameterEdited,
    cancelPreview,
    previewNode,
  };
}
