import { defineStore } from 'pinia';
import { ref, computed } from 'vue';
import { getOperatorPreviewCostPolicy, type OperatorPreviewCostPolicy } from '@/lib/previewCostPolicy';
import {
  apiClient, ApiError, captureApiSessionSnapshot, describeApiError,
  isPersistenceConflictError, isStaleSessionError,
} from '@/lib/apiClient';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import { createProjectDraftController, LOCAL_DRAFT_DEBOUNCE_MS, type LocalProjectDraft } from '@/lib/localDraft';
import {
  createClientUuid, createDraftExecutionAuthority, mergeFlowWithBaseMetadata,
  readPersistenceRevision, toUpdateFlowRequest,
} from '@/lib/utils';
import type { FlowOperatorNode, NodePreviewResult, OperatorMetadata, ProjectDetail, ProjectFlowData } from '@/types/studio';

export const AUTO_PREVIEW_DEBOUNCE_MS = 350;
export { LOCAL_DRAFT_DEBOUNCE_MS, type LocalProjectDraft };

export interface SaveProjectOptions {
  /** 仅用于测试或显式验证过期版本冲突，默认使用当前工程权威版本 */
  expectedRevisionOverride?: number;
}
export interface SaveProjectResult { revision: number | null; }
export type PreviewImageSourceKind = 'output' | 'input-fallback' | 'summary-only';

export const useWorkspaceStore = defineStore('workspace', () => {
  const currentProject = ref<ProjectDetail | null>(null);
  const persistenceRevision = ref<number | null>(null);
  const savedGlobalVariablesSignature = ref('');
  const dirty = ref(false);
  const saving = ref(false);
  const saveError = ref<string | null>(null);
  const conflictMessage = ref<string | null>(null);
  const pendingLocalDraft = ref<LocalProjectDraft | null>(null);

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

  const debugSessionId = ref(createClientUuid());
  let openRequestSequence = 0;
  let previewSequence = 0;
  let previewAbort: AbortController | null = null;
  let previewDebounceTimer: ReturnType<typeof setTimeout> | null = null;
  let flowSnapshotProvider: (() => ProjectFlowData | null) | null = null;
  const inflightSaveCounts = new Map<string, number>();
  const syncSavingState = (): void => {
    const id = currentProject.value?.id;
    saving.value = Boolean(id && (inflightSaveCounts.get(id) ?? 0) > 0);
  };
  const projectDraft = createProjectDraftController({
    userProvider: () => useAuthStore().user,
    getProject: () => currentProject.value,
    getLiveFlow: () =>
      currentProject.value
        ? mergeFlowWithBaseMetadata(flowSnapshotProvider?.(), currentProject.value.flow)
        : null,
    getGlobalVariables: () => currentProject.value?.globalVariables ?? null,
    getBaseRevision: () => persistenceRevision.value,
    isDirty: () => dirty.value,
  });

  const operatorMap = computed(() => new Map(operators.value.map((op) => [op.type, op])));

  const selectedMetadata = computed<OperatorMetadata | undefined>(() =>
    selectedNode.value ? operatorMap.value.get(selectedNode.value.type) : undefined
  );

  function getPreviewPolicyFor(node: FlowOperatorNode | null): OperatorPreviewCostPolicy {
    const meta = node ? operatorMap.value.get(node.type) : undefined;
    return getOperatorPreviewCostPolicy(
      node as Record<string, unknown> | null,
      (meta as Record<string, unknown> | undefined) ?? null
    );
  }

  const selectedPreviewPolicy = computed<OperatorPreviewCostPolicy>(() => getPreviewPolicyFor(selectedNode.value));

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

  function resetPreviewState(): void {
    previewStale.value = false;
    previewResult.value = null;
    previewError.value = null;
    previewLastUpdatedAt.value = null;
  }

  function clearCurrentProject(): void {
    openRequestSequence += 1;
    projectDraft.cancel();
    invalidatePendingPreview();
    currentProject.value = null;
    persistenceRevision.value = null;
    savedGlobalVariablesSignature.value = '';
    dirty.value = false;
    saving.value = false;
    saveError.value = null;
    conflictMessage.value = null;
    pendingLocalDraft.value = null;
    selectedNode.value = null;
    flowRevision.value = 0;
    resetPreviewState();
    previewInputImageBase64.value = null;
    previewInputImageName.value = null;
    debugSessionId.value = createClientUuid();
  }

  function discardLocalDraft(): void {
    projectDraft.cancel();
    const targetProjectId = pendingLocalDraft.value?.projectId ?? currentProject.value?.id;
    if (targetProjectId) {
      projectDraft.clear(targetProjectId);
    }
    pendingLocalDraft.value = null;
  }

  function restoreLocalDraft(): ProjectFlowData | null {
    const draft = pendingLocalDraft.value;
    const project = currentProject.value;
    if (!draft || !project || draft.projectId !== project.id) {
      pendingLocalDraft.value = null;
      return null;
    }
    const clonedFlow = JSON.parse(JSON.stringify(draft.flow)) as ProjectFlowData;
    const restoredFlow = mergeFlowWithBaseMetadata(clonedFlow, project.flow);
    if (!restoredFlow) {
      pendingLocalDraft.value = null;
      return null;
    }
    invalidatePendingPreview();
    resetPreviewState();
    selectedNode.value = null;
    const restoredGlobalVariables =
      draft.globalVariables && typeof draft.globalVariables === 'object'
        ? (JSON.parse(JSON.stringify(draft.globalVariables)) as Record<string, unknown>)
        : project.globalVariables;
    currentProject.value = { ...project, flow: restoredFlow, globalVariables: restoredGlobalVariables };
    pendingLocalDraft.value = null;
    dirty.value = true;
    flowRevision.value += 1;
    return restoredFlow;
  }

  function discardUnsavedChanges(): void {
    discardLocalDraft();
    dirty.value = false;
    saveError.value = null;
    conflictMessage.value = null;
  }

  function applyProjectDetail(detail: ProjectDetail): void {
    currentProject.value = detail;
    persistenceRevision.value = readPersistenceRevision(detail as unknown as Record<string, unknown>);
    savedGlobalVariablesSignature.value = detail.globalVariables ? JSON.stringify(detail.globalVariables) : '';
  }

  function syncCurrentProjectDetail(detail: ProjectDetail): void {
    if (currentProject.value?.id !== detail.id) return;
    applyProjectDetail(detail);
  }

  function syncRenamedProject(projectId: string, name: string, modifiedAt: string, rev: number | null): void {
    if (currentProject.value?.id !== projectId) return;
    currentProject.value = {
      ...currentProject.value,
      name,
      modifiedAt,
      ...(rev !== null ? { persistenceRevision: rev } : {}),
    };
    if (rev !== null) persistenceRevision.value = rev;
  }

  function syncCalibrationAssetSaved(projectId: string, nextRevision: number | null | undefined, nextAssets?: Record<string, unknown> | null): void {
    if (currentProject.value?.id !== projectId) return;
    const rev = typeof nextRevision === 'number' && Number.isFinite(nextRevision) ? nextRevision : null;
    currentProject.value = {
      ...currentProject.value,
      ...(rev !== null ? { persistenceRevision: rev } : {}),
      ...(nextAssets ? { assets: nextAssets as ProjectDetail['assets'] } : {}),
    };
    if (rev !== null) persistenceRevision.value = rev;
  }

  function getDraftExportSnapshot(): { project: ProjectDetail; flow: ProjectFlowData | null; dirty: boolean } | null {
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
      if (isStaleSessionError(error)) return operators.value;
      throw error;
    } finally {
      loadingOperators.value = false;
    }
  }

  async function openProject(projectId: string): Promise<ProjectDetail | null> {
    const requestSeq = ++openRequestSequence;
    projectDraft.cancel();
    invalidatePendingPreview();
    conflictMessage.value = null;
    saveError.value = null;
    pendingLocalDraft.value = null;
    selectedNode.value = null;
    resetPreviewState();

    try {
      const detail = await apiClient.get<ProjectDetail>(`/projects/${projectId}`);
      if (requestSeq !== openRequestSequence) return null;
      applyProjectDetail(detail);
      syncSavingState();
      dirty.value = false;
      flowRevision.value = 0;
      const auth = useAuthStore();
      pendingLocalDraft.value = !auth.isAuthenticated || auth.canEditProject ? projectDraft.read(detail.id) : null;
      debugSessionId.value = createClientUuid();
      useProjectsStore().upsertProjectSummary(detail);
      return detail;
    } catch (error) {
      if (isStaleSessionError(error) || requestSeq !== openRequestSequence) return null;
      throw error;
    }
  }

  function markDirty(nextFlowRevision?: number): void {
    const auth = useAuthStore();
    if (auth.isAuthenticated && !auth.canEditProject) return;
    dirty.value = true;
    pendingLocalDraft.value = null;
    flowRevision.value =
      typeof nextFlowRevision === 'number' && Number.isFinite(nextFlowRevision)
        ? Math.max(flowRevision.value + 1, nextFlowRevision)
        : flowRevision.value + 1;
    if (previewResult.value) previewStale.value = true;
    projectDraft.scheduleWrite();
  }

  function setGlobalVariables(schema: Record<string, unknown>): void {
    if (!currentProject.value) return;
    currentProject.value = {
      ...currentProject.value,
      globalVariables: JSON.parse(JSON.stringify(schema)) as Record<string, unknown>,
    };
    markDirty();
  }

  function setDecisionConfiguration(config: Record<string, unknown> | null): void {
    if (!currentProject.value) return;
    const nextConfig = config ? (JSON.parse(JSON.stringify(config)) as Record<string, unknown>) : null;
    currentProject.value = {
      ...currentProject.value,
      flow: {
        ...(currentProject.value.flow ?? { operators: [], connections: [] }),
        decisionConfiguration: nextConfig,
      },
    };
    markDirty();
  }

  function setSelectedNode(node: FlowOperatorNode | null): void {
    const previousId = selectedNode.value?.id ?? null;
    const nextId = node?.id ?? null;
    selectedNode.value = node ? (JSON.parse(JSON.stringify(node)) as FlowOperatorNode) : null;
    if (previousId !== nextId) {
      invalidatePendingPreview();
      resetPreviewState();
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
    const auth = useAuthStore();
    if (
      previewInputImageBase64.value &&
      currentProject.value &&
      selectedNode.value &&
      (!auth.isAuthenticated || auth.canPreviewDraft)
    ) {
      void previewNode(selectedNode.value.id);
    }
  }

  function notifyParameterEdited(nodeId: string): void {
    invalidatePendingPreview();
    if (previewResult.value) previewStale.value = true;

    const auth = useAuthStore();
    if (auth.isAuthenticated && !auth.canPreviewDraft) return;

    const activeProject = currentProject.value;
    const activeNode = selectedNode.value;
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
    if (!project) throw new ApiError('当前未打开工程');

    const auth = useAuthStore();
    const saveSnap = captureApiSessionSnapshot();
    const stepOpts = { sessionEpoch: saveSnap.sessionEpoch, authToken: saveSnap.authToken, suppressUnauthorizedHandler: true };

    inflightSaveCounts.set(project.id, (inflightSaveCounts.get(project.id) ?? 0) + 1);
    syncSavingState();
    saveError.value = null;
    conflictMessage.value = null;

    const startFlowRevision = flowRevision.value;
    const startProjectName = project.name;
    const startProjectDescription = project.description ?? '';
    const liveFlow = mergeFlowWithBaseMetadata(flowSnapshotProvider?.(), project.flow);
    const expectedRevision = options.expectedRevisionOverride !== undefined ? options.expectedRevisionOverride : persistenceRevision.value;
    let completedSteps = 0;
    const syncRevision = (rev: number) => {
      const cur = currentProject.value;
      if (!cur || cur.id !== project.id || !Number.isFinite(rev)) return;
      persistenceRevision.value = rev;
      currentProject.value = { ...cur, persistenceRevision: rev };
    };

    try {
      const projectPayload: Record<string, unknown> = {
        name: project.name,
        description: project.description ?? '',
        ...(expectedRevision !== null && Number.isFinite(expectedRevision) ? { expectedPersistenceRevision: expectedRevision } : {}),
      };
      const savedMeta = await apiClient.put<Record<string, unknown>>(`/projects/${project.id}`, projectPayload, stepOpts);
      completedSteps = 1;
      let nextRevision = expectedRevision;
      const metaRev = readPersistenceRevision(savedMeta);
      if (metaRev !== null) { nextRevision = metaRev; syncRevision(metaRev); }

      let savedFlowResponse: Record<string, unknown> | null = null;
      const currentGvSig = project.globalVariables ? JSON.stringify(project.globalVariables) : '';
      const hasGvChange = Boolean(project.globalVariables && currentGvSig !== savedGlobalVariablesSignature.value);
      let savedGlobalVariables: Record<string, unknown> | undefined;

      if (liveFlow) {
        savedFlowResponse = await apiClient.put<Record<string, unknown>>(
          `/projects/${project.id}/flow`,
          toUpdateFlowRequest(liveFlow, nextRevision, hasGvChange ? project.globalVariables : null),
          stepOpts
        );
        completedSteps = 2;
        const flowRev = readPersistenceRevision(savedFlowResponse);
        if (flowRev !== null) { nextRevision = flowRev; syncRevision(flowRev); }
        if (hasGvChange) {
          savedGlobalVariables =
            (savedFlowResponse?.globalVariables as Record<string, unknown> | undefined) ??
            (savedFlowResponse?.GlobalVariables as Record<string, unknown> | undefined) ??
            project.globalVariables;
          if (currentProject.value?.id === project.id) {
            savedGlobalVariablesSignature.value = currentGvSig;
          }
        }
      } else if (hasGvChange && project.globalVariables) {
        const gvPayload: Record<string, unknown> = {
          schema: project.globalVariables,
          ...(nextRevision !== null && Number.isFinite(nextRevision) ? { expectedPersistenceRevision: nextRevision } : {}),
        };
        const savedGv = await apiClient.put<Record<string, unknown>>(`/projects/${project.id}/global-variables`, gvPayload, stepOpts);
        completedSteps = 3;
        const gvRev = readPersistenceRevision(savedGv);
        if (gvRev !== null) { nextRevision = gvRev; syncRevision(gvRev); }
        savedGlobalVariables =
          (savedGv?.globalVariables as Record<string, unknown> | undefined) ??
          (savedGv?.GlobalVariables as Record<string, unknown> | undefined) ??
          (savedGv?.schema as Record<string, unknown> | undefined) ??
          project.globalVariables;
        if (currentProject.value?.id === project.id) savedGlobalVariablesSignature.value = currentGvSig;
      }

      const mergedFlow =
        (savedFlowResponse?.flow as ProjectFlowData | undefined) ??
        (savedFlowResponse?.Flow as ProjectFlowData | undefined) ??
        liveFlow ??
        project.flow;
      const isSameProject = currentProject.value?.id === project.id;
      const baseProject = isSameProject && currentProject.value ? currentProject.value : project;
      const hasConcurrentEdit = isSameProject && flowRevision.value !== startFlowRevision;
      const hasConcurrentRename = isSameProject && baseProject.name !== startProjectName;
      const hasConcurrentDescEdit = isSameProject && (baseProject.description ?? '') !== startProjectDescription;
      const savedProject: ProjectDetail = {
        ...baseProject,
        name: hasConcurrentRename ? baseProject.name : String(savedMeta?.name ?? savedMeta?.Name ?? baseProject.name),
        description: hasConcurrentDescEdit ? (baseProject.description ?? '') : String(savedMeta?.description ?? savedMeta?.Description ?? baseProject.description ?? ''),
        modifiedAt: String(savedMeta?.modifiedAt ?? savedMeta?.ModifiedAt ?? new Date().toISOString()),
        persistenceRevision: nextRevision ?? undefined,
        flow: hasConcurrentEdit ? baseProject.flow : mergedFlow,
        ...(savedGlobalVariables && !hasConcurrentEdit ? { globalVariables: savedGlobalVariables } : {}),
      };
      if (isSameProject) {
        currentProject.value = savedProject;
        persistenceRevision.value = nextRevision;
        if (!hasConcurrentEdit) {
          dirty.value = false;
          pendingLocalDraft.value = null;
          projectDraft.clear(project.id);
        }
      } else {
        projectDraft.clear(project.id);
      }
      useProjectsStore().upsertProjectSummary(savedProject);

      return { revision: nextRevision };
    } catch (error) {
      if (isStaleSessionError(error)) throw error;
      if (error instanceof ApiError && error.status === 401) {
        const notice = completedSteps > 0 ? '保存中途登录状态失效，部分修改可能已写入，请重新登录后打开工程核对保存结果。' : undefined;
        auth.handleUnauthorized({ sessionEpoch: saveSnap.sessionEpoch, notice });
        throw error;
      }
      const message = describeApiError(error, '保存工程失败');
      if (currentProject.value?.id === project.id) {
        if (isPersistenceConflictError(error)) conflictMessage.value = message;
        saveError.value = message;
      }
      throw error;
    } finally {
      const remaining = (inflightSaveCounts.get(project.id) ?? 1) - 1;
      if (remaining > 0) inflightSaveCounts.set(project.id, remaining);
      else inflightSaveCounts.delete(project.id);
      syncSavingState();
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
    const targetNode = selectedNode.value?.id === nodeId ? selectedNode.value : null;
    const policy = getPreviewPolicyFor(targetNode);

    const parameters: Record<string, unknown> = {};
    for (const param of Array.isArray(targetNode?.parameters) ? targetNode.parameters : []) {
      const key = String(param.name ?? param.Name ?? '');
      if (key) parameters[key] = param.value ?? param.Value ?? param.defaultValue;
    }

    const normalizedFlow = liveFlow ? toUpdateFlowRequest(liveFlow) : undefined;
    const draftAuthority = createDraftExecutionAuthority(persistenceRevision.value);

    const isStillCurrent = (): boolean =>
      seq === previewSequence && currentProject.value?.id === projectId && selectedNode.value?.id === nodeId;

    try {
      const response = await apiClient.post<NodePreviewResult>(
        '/flows/preview-node',
        {
          ...draftAuthority,
          projectId,
          targetNodeId: nodeId,
          debugSessionId: debugSessionId.value,
          clientRequestSequence: seq,
          flowRevision: flowRevision.value,
          flowData: normalizedFlow,
          inputImageBase64: previewInputImageBase64.value ?? undefined,
          parameters,
          timeoutMs: policy.timeoutMs,
        },
        { signal: controller.signal }
      );

      if (!isStillCurrent()) return null;

      previewResult.value = response;
      previewStale.value = false;
      previewLastUpdatedAt.value = new Date().toLocaleTimeString('zh-CN', { hour12: false });
      if (!response.success && response.errorMessage) previewError.value = response.errorMessage;
      return response;
    } catch (error) {
      if (isStaleSessionError(error) || !isStillCurrent()) return null;
      if (error instanceof DOMException && error.name === 'AbortError') return null;
      previewError.value = describeApiError(error, '节点预览失败');
      return null;
    } finally {
      if (previewAbort === controller) previewAbort = null;
      if (seq === previewSequence) previewLoading.value = false;
    }
  }

  return {
    currentProject, persistenceRevision, dirty, saving, saveError, conflictMessage, pendingLocalDraft,
    operators, loadingOperators, operatorMap, selectedNode, selectedMetadata, selectedPreviewPolicy,
    flowRevision, autoPreviewEnabled, previewLoading, previewPendingDebounce, previewStale,
    previewResult, previewError, previewLastUpdatedAt, previewInputImageBase64, previewInputImageName,
    previewWarning, previewImageSourceKind, debugSessionId,
    setFlowSnapshotProvider, invalidatePendingPreview, clearCurrentProject, discardUnsavedChanges,
    restoreLocalDraft, discardLocalDraft, syncCurrentProjectDetail, syncRenamedProject, syncCalibrationAssetSaved,
    getDraftExportSnapshot, resetWorkspaceSession, fetchOperatorLibrary, openProject, markDirty,
    setGlobalVariables, setDecisionConfiguration,
    setSelectedNode, setAutoPreviewEnabled, setPreviewInputImage, notifyParameterEdited,
    saveProject, cancelPreview, previewNode,
  };
});
