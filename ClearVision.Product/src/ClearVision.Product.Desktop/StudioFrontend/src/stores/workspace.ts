import { defineStore } from 'pinia';
import { ref, computed } from 'vue';
import {
  getOperatorPreviewCostPolicy,
  type OperatorPreviewCostPolicy,
} from '@legacy/features/flow-editor/previewCoordinator.js';
import {
  apiClient,
  ApiError,
  captureApiSessionSnapshot,
  describeApiError,
  isPersistenceConflictError,
  isStaleSessionError,
} from '@/lib/apiClient';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import {
  createClientUuid,
  createDraftExecutionAuthority,
  mergeFlowWithBaseMetadata,
  readPersistenceRevision,
  toUpdateFlowRequest,
} from '@/lib/utils';
import type {
  FlowOperatorNode,
  NodePreviewResult,
  OperatorMetadata,
  ProjectDetail,
  ProjectFlowData,
} from '@/types/studio';

export const AUTO_PREVIEW_DEBOUNCE_MS = 350;

export interface SaveProjectOptions {
  /** 仅用于测试或显式验证过期版本冲突，默认使用当前工程权威版本 */
  expectedRevisionOverride?: number;
}

export interface SaveProjectResult {
  revision: number | null;
}

export type PreviewImageSourceKind = 'output' | 'input-fallback' | 'summary-only';

export const useWorkspaceStore = defineStore('workspace', () => {
  const currentProject = ref<ProjectDetail | null>(null);
  const persistenceRevision = ref<number | null>(null);
  const savedGlobalVariablesSignature = ref('');
  const dirty = ref(false);
  const saving = ref(false);
  const saveError = ref<string | null>(null);
  const conflictMessage = ref<string | null>(null);

  const operators = ref<OperatorMetadata[]>([]);
  const loadingOperators = ref(false);

  const selectedNode = ref<FlowOperatorNode | null>(null);
  const flowRevision = ref(0);

  const autoPreviewEnabled = ref(true);
  const previewLoading = ref(false);
  const previewPendingDebounce = ref(false);
  const previewStale = ref(false);
  const previewResult = ref<NodePreviewResult | null>(null);
  const previewError = ref<string | null>(null);
  const previewLastUpdatedAt = ref<string | null>(null);
  const previewInputImageBase64 = ref<string | null>(null);
  const previewInputImageName = ref<string | null>(null);

  let debugSessionId = createClientUuid();
  let openRequestSequence = 0;
  let previewSequence = 0;
  let previewAbort: AbortController | null = null;
  let previewDebounceTimer: ReturnType<typeof setTimeout> | null = null;
  let flowSnapshotProvider: (() => ProjectFlowData | null) | null = null;

  const operatorMap = computed(() => {
    const map = new Map<string, OperatorMetadata>();
    for (const op of operators.value) {
      map.set(op.type, op);
    }
    return map;
  });

  const selectedMetadata = computed<OperatorMetadata | undefined>(() =>
    selectedNode.value ? operatorMap.value.get(selectedNode.value.type) : undefined
  );

  const selectedPreviewPolicy = computed<OperatorPreviewCostPolicy>(() =>
    getOperatorPreviewCostPolicy(
      selectedNode.value as Record<string, unknown> | null,
      (selectedMetadata.value as Record<string, unknown> | undefined) ?? null
    )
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

  function setFlowSnapshotProvider(provider: (() => ProjectFlowData | null) | null): void {
    flowSnapshotProvider = provider;
  }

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
  }

  function clearCurrentProject(): void {
    openRequestSequence += 1;
    invalidatePendingPreview();
    currentProject.value = null;
    persistenceRevision.value = null;
    savedGlobalVariablesSignature.value = '';
    dirty.value = false;
    saving.value = false;
    saveError.value = null;
    conflictMessage.value = null;
    selectedNode.value = null;
    flowRevision.value = 0;
    previewStale.value = false;
    previewResult.value = null;
    previewError.value = null;
    previewLastUpdatedAt.value = null;
    previewInputImageBase64.value = null;
    previewInputImageName.value = null;
    debugSessionId = createClientUuid();
  }

  function discardUnsavedChanges(): void {
    dirty.value = false;
    saveError.value = null;
    conflictMessage.value = null;
  }

  function syncCurrentProjectDetail(detail: ProjectDetail): void {
    if (currentProject.value?.id !== detail.id) return;
    currentProject.value = detail;
    persistenceRevision.value = readPersistenceRevision(detail as unknown as Record<string, unknown>);
    savedGlobalVariablesSignature.value = detail.globalVariables
      ? JSON.stringify(detail.globalVariables)
      : '';
  }

  function syncRenamedProject(
    projectId: string,
    name: string,
    modifiedAt: string,
    rev: number | null
  ): void {
    if (currentProject.value?.id !== projectId) return;
    currentProject.value = {
      ...currentProject.value,
      name,
      modifiedAt,
      ...(rev !== null ? { persistenceRevision: rev } : {}),
    };
    if (rev !== null) {
      persistenceRevision.value = rev;
    }
  }

  function getDraftExportSnapshot(): {
    project: ProjectDetail;
    flow: ProjectFlowData | null;
    dirty: boolean;
  } | null {
    if (!currentProject.value) return null;
    return {
      project: currentProject.value,
      flow: mergeFlowWithBaseMetadata(flowSnapshotProvider?.(), currentProject.value.flow),
      dirty: dirty.value,
    };
  }

  function resetWorkspaceSession(): { wasDirty: boolean } {
    const wasDirty = dirty.value;
    clearCurrentProject();
    useProjectsStore().resetProjectsSession();
    flowSnapshotProvider = null;
    return { wasDirty };
  }

  async function fetchOperatorLibrary(): Promise<OperatorMetadata[]> {
    if (operators.value.length > 0) return operators.value;
    loadingOperators.value = true;
    try {
      const data = await apiClient.get<OperatorMetadata[]>('/operators/library');
      operators.value = Array.isArray(data) ? data : [];
      return operators.value;
    } catch (error) {
      if (isStaleSessionError(error)) {
        return operators.value;
      }
      throw error;
    } finally {
      loadingOperators.value = false;
    }
  }

  async function openProject(projectId: string): Promise<ProjectDetail | null> {
    const requestSeq = ++openRequestSequence;
    invalidatePendingPreview();
    conflictMessage.value = null;
    saveError.value = null;
    selectedNode.value = null;
    previewResult.value = null;
    previewError.value = null;
    previewStale.value = false;
    previewLastUpdatedAt.value = null;

    try {
      const detail = await apiClient.get<ProjectDetail>(`/projects/${projectId}`);
      if (requestSeq !== openRequestSequence) {
        return null;
      }
      currentProject.value = detail;
      persistenceRevision.value = readPersistenceRevision(detail as unknown as Record<string, unknown>);
      savedGlobalVariablesSignature.value = detail.globalVariables
        ? JSON.stringify(detail.globalVariables)
        : '';
      dirty.value = false;
      debugSessionId = createClientUuid();
      useProjectsStore().upsertProjectSummary(detail);
      return detail;
    } catch (error) {
      if (isStaleSessionError(error) || requestSeq !== openRequestSequence) {
        return null;
      }
      throw error;
    }
  }

  function markDirty(nextFlowRevision?: number): void {
    const auth = useAuthStore();
    if (auth.isAuthenticated && !auth.canEditProject) {
      return;
    }
    dirty.value = true;
    if (typeof nextFlowRevision === 'number') {
      flowRevision.value = nextFlowRevision;
    }
    if (previewResult.value) {
      previewStale.value = true;
    }
  }

  function setSelectedNode(node: FlowOperatorNode | null): void {
    const previousId = selectedNode.value?.id ?? null;
    const nextId = node?.id ?? null;
    selectedNode.value = node ? (JSON.parse(JSON.stringify(node)) as FlowOperatorNode) : null;
    if (previousId !== nextId) {
      invalidatePendingPreview();
      previewError.value = null;
      previewResult.value = null;
      previewStale.value = false;
      previewLastUpdatedAt.value = null;
    }
  }

  function setAutoPreviewEnabled(enabled: boolean): void {
    autoPreviewEnabled.value = enabled;
    if (!enabled) {
      clearPreviewDebounce();
    }
  }

  function setPreviewInputImage(base64: string | null, fileName?: string | null): void {
    invalidatePendingPreview();
    previewInputImageBase64.value = base64 && base64.trim() ? base64.trim() : null;
    previewInputImageName.value = previewInputImageBase64.value ? (fileName ?? '测试图像') : null;
    if (previewResult.value) {
      previewStale.value = true;
    }
  }

  function notifyParameterEdited(nodeId: string): void {
    invalidatePendingPreview();
    if (previewResult.value) {
      previewStale.value = true;
    }

    const auth = useAuthStore();
    if (auth.isAuthenticated && !auth.canPreviewDraft) {
      return;
    }

    const activeProject = currentProject.value;
    const activeNode = selectedNode.value;
    if (!autoPreviewEnabled.value || !activeProject || !activeNode || activeNode.id !== nodeId) {
      return;
    }

    const policy = getOperatorPreviewCostPolicy(
      activeNode as Record<string, unknown>,
      (operatorMap.value.get(activeNode.type) as Record<string, unknown> | undefined) ?? null
    );
    if (!policy.autoPreviewAllowed) {
      return;
    }

    const scheduledSeq = previewSequence;
    const scheduledProjectId = activeProject.id;
    previewPendingDebounce.value = true;
    previewDebounceTimer = setTimeout(() => {
      previewDebounceTimer = null;
      previewPendingDebounce.value = false;
      if (
        scheduledSeq !== previewSequence ||
        currentProject.value?.id !== scheduledProjectId ||
        selectedNode.value?.id !== nodeId
      ) {
        return;
      }
      void previewNode(nodeId);
    }, AUTO_PREVIEW_DEBOUNCE_MS);
  }

  async function saveProject(options: SaveProjectOptions = {}): Promise<SaveProjectResult> {
    const project = currentProject.value;
    if (!project) {
      throw new ApiError('当前未打开工程');
    }

    const auth = useAuthStore();
    const saveSnap = captureApiSessionSnapshot();
    const stepOpts = {
      sessionEpoch: saveSnap.sessionEpoch,
      authToken: saveSnap.authToken,
      suppressUnauthorizedHandler: true,
    };

    saving.value = true;
    saveError.value = null;
    conflictMessage.value = null;

    const liveFlow = mergeFlowWithBaseMetadata(flowSnapshotProvider?.(), project.flow);
    const expectedRevision =
      options.expectedRevisionOverride !== undefined
        ? options.expectedRevisionOverride
        : persistenceRevision.value;

    let completedSteps = 0;

    try {
      const projectPayload: Record<string, unknown> = {
        name: project.name,
        description: project.description ?? '',
      };
      if (expectedRevision !== null && Number.isFinite(expectedRevision)) {
        projectPayload.expectedPersistenceRevision = expectedRevision;
      }

      const savedMeta = await apiClient.put<Record<string, unknown>>(
        `/projects/${project.id}`,
        projectPayload,
        stepOpts
      );
      completedSteps = 1;
      let nextRevision = readPersistenceRevision(savedMeta) ?? expectedRevision;

      let savedFlowResponse: Record<string, unknown> | null = null;
      if (liveFlow) {
        savedFlowResponse = await apiClient.put<Record<string, unknown>>(
          `/projects/${project.id}/flow`,
          toUpdateFlowRequest(liveFlow, nextRevision),
          stepOpts
        );
        completedSteps = 2;
        const flowRev = readPersistenceRevision(savedFlowResponse);
        if (flowRev !== null) {
          nextRevision = flowRev;
        }
      }

      const currentGvSig = project.globalVariables ? JSON.stringify(project.globalVariables) : '';
      if (project.globalVariables && currentGvSig !== savedGlobalVariablesSignature.value) {
        const gvPayload: Record<string, unknown> = {
          schema: project.globalVariables,
        };
        if (nextRevision !== null && Number.isFinite(nextRevision)) {
          gvPayload.expectedPersistenceRevision = nextRevision;
        }
        const savedGv = await apiClient.put<Record<string, unknown>>(
          `/projects/${project.id}/global-variables`,
          gvPayload,
          stepOpts
        );
        completedSteps = 3;
        const gvRev = readPersistenceRevision(savedGv);
        if (gvRev !== null) {
          nextRevision = gvRev;
        }
        savedGlobalVariablesSignature.value = currentGvSig;
      }

      const mergedFlow =
        (savedFlowResponse?.flow as ProjectFlowData | undefined) ??
        (savedFlowResponse?.Flow as ProjectFlowData | undefined) ??
        liveFlow ??
        project.flow;

      currentProject.value = {
        ...project,
        name: String(savedMeta?.name ?? savedMeta?.Name ?? project.name),
        description: String(savedMeta?.description ?? savedMeta?.Description ?? project.description ?? ''),
        modifiedAt: String(savedMeta?.modifiedAt ?? savedMeta?.ModifiedAt ?? new Date().toISOString()),
        persistenceRevision: nextRevision ?? undefined,
        flow: mergedFlow,
      };
      persistenceRevision.value = nextRevision;
      dirty.value = false;
      useProjectsStore().upsertProjectSummary(currentProject.value);

      return { revision: nextRevision };
    } catch (error) {
      if (isStaleSessionError(error)) {
        throw error;
      }

      if (error instanceof ApiError && error.status === 401) {
        const notice =
          completedSteps > 0
            ? '保存中途登录状态失效，部分修改可能已写入，请重新登录后打开工程核对保存结果。'
            : undefined;
        auth.handleUnauthorized({
          sessionEpoch: saveSnap.sessionEpoch,
          notice,
        });
        throw error;
      }

      const message = describeApiError(error, '保存工程失败');
      if (isPersistenceConflictError(error)) {
        conflictMessage.value = message;
      }
      saveError.value = message;
      throw error;
    } finally {
      saving.value = false;
    }
  }

  function cancelPreview(): void {
    invalidatePendingPreview();
  }

  async function previewNode(targetNodeId?: string): Promise<NodePreviewResult | null> {
    const auth = useAuthStore();
    if (auth.isAuthenticated && !auth.canPreviewDraft) {
      return null;
    }

    const project = currentProject.value;
    const nodeId = targetNodeId ?? selectedNode.value?.id;
    if (!project || !nodeId) {
      return null;
    }

    invalidatePendingPreview();
    const seq = previewSequence;
    const projectId = project.id;
    const controller = new AbortController();
    previewAbort = controller;
    previewLoading.value = true;
    previewError.value = null;

    const liveFlow = mergeFlowWithBaseMetadata(flowSnapshotProvider?.(), project.flow);
    const targetNode =
      selectedNode.value && selectedNode.value.id === nodeId ? selectedNode.value : null;
    const targetMeta = targetNode ? operatorMap.value.get(targetNode.type) : undefined;
    const policy = getOperatorPreviewCostPolicy(
      targetNode as Record<string, unknown> | null,
      (targetMeta as Record<string, unknown> | undefined) ?? null
    );

    const parameters: Record<string, unknown> = {};
    if (Array.isArray(targetNode?.parameters)) {
      for (const param of targetNode.parameters) {
        const key = String(param.name ?? param.Name ?? '');
        if (key) {
          parameters[key] = param.value ?? param.Value ?? param.defaultValue;
        }
      }
    }

    const normalizedFlow = liveFlow ? toUpdateFlowRequest(liveFlow) : undefined;
    const draftAuthority = createDraftExecutionAuthority(
      normalizedFlow ?? liveFlow,
      persistenceRevision.value
    );

    const isStillCurrent = (): boolean =>
      seq === previewSequence &&
      currentProject.value?.id === projectId &&
      selectedNode.value?.id === nodeId;

    try {
      const response = await apiClient.post<NodePreviewResult>(
        '/flows/preview-node',
        {
          ...draftAuthority,
          projectId,
          targetNodeId: nodeId,
          debugSessionId,
          clientRequestSequence: seq,
          flowRevision: flowRevision.value,
          flowData: normalizedFlow,
          inputImageBase64: previewInputImageBase64.value ?? undefined,
          parameters,
          timeoutMs: policy.timeoutMs,
        },
        { signal: controller.signal }
      );

      if (!isStillCurrent()) {
        return null;
      }

      previewResult.value = response;
      previewStale.value = false;
      previewLastUpdatedAt.value = new Date().toLocaleTimeString('zh-CN', { hour12: false });
      if (!response.success && response.errorMessage) {
        previewError.value = response.errorMessage;
      }
      return response;
    } catch (error) {
      if (isStaleSessionError(error) || !isStillCurrent()) {
        return null;
      }
      if (error instanceof DOMException && error.name === 'AbortError') {
        return null;
      }
      previewError.value = describeApiError(error, '节点预览失败');
      return null;
    } finally {
      if (previewAbort === controller) {
        previewAbort = null;
      }
      if (seq === previewSequence) {
        previewLoading.value = false;
      }
    }
  }

  return {
    currentProject, persistenceRevision, dirty, saving, saveError, conflictMessage,
    operators, loadingOperators, operatorMap, selectedNode, selectedMetadata, selectedPreviewPolicy,
    flowRevision, autoPreviewEnabled, previewLoading, previewPendingDebounce, previewStale,
    previewResult, previewError, previewLastUpdatedAt, previewInputImageBase64, previewInputImageName,
    previewWarning, previewImageSourceKind,
    setFlowSnapshotProvider, invalidatePendingPreview, clearCurrentProject, discardUnsavedChanges,
    syncCurrentProjectDetail, syncRenamedProject, getDraftExportSnapshot, resetWorkspaceSession,
    fetchOperatorLibrary, openProject, markDirty, setSelectedNode, setAutoPreviewEnabled,
    setPreviewInputImage, notifyParameterEdited, saveProject, cancelPreview, previewNode,
  };
});
