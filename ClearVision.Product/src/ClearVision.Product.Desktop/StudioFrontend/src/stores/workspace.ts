import { defineStore } from 'pinia';
import { ref, computed } from 'vue';
import {
  apiClient, ApiError, captureApiSessionSnapshot, describeApiError,
  isPersistenceConflictError, isStaleSessionError,
} from '@/lib/apiClient';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import { createProjectDraftController, LOCAL_DRAFT_DEBOUNCE_MS, type LocalProjectDraft } from '@/lib/localDraft';
import {
  AUTO_PREVIEW_DEBOUNCE_MS,
  useWorkspacePreview,
  type PreviewImageSourceKind,
} from '@/lib/useWorkspacePreview';
import {
  createClientUuid, mergeFlowWithBaseMetadata,
  readPersistenceRevision, toUpdateFlowRequest,
} from '@/lib/utils';
import type { FlowOperatorNode, OperatorMetadata, ProjectDetail, ProjectFlowData } from '@/types/studio';

export { AUTO_PREVIEW_DEBOUNCE_MS, LOCAL_DRAFT_DEBOUNCE_MS, type LocalProjectDraft, type PreviewImageSourceKind };

export interface SaveProjectOptions {
  /** 仅用于测试或显式验证过期版本冲突，默认使用当前工程权威版本 */
  expectedRevisionOverride?: number;
}
export interface SaveProjectResult { revision: number | null; }

function collectFlowIdentitySignature(flow: ProjectFlowData | null | undefined): string {
  const ops = Array.isArray(flow?.operators) ? flow.operators : [];
  const readIds = (list: unknown): string =>
    Array.isArray(list)
      ? list.map((item) => String((item as Record<string, unknown>)?.id ?? (item as Record<string, unknown>)?.Id ?? '').toLowerCase()).join(',')
      : '';
  return ops.map((raw) => {
    const op = (raw ?? {}) as Record<string, unknown>;
    const id = String(op.id ?? op.Id ?? '').toLowerCase();
    return `${id}[${readIds(op.inputPorts ?? op.InputPorts)}|${readIds(op.outputPorts ?? op.OutputPorts)}|${readIds(op.parameters ?? op.Parameters)}]`;
  }).join(';');
}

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
  const flowIdentitySyncVersion = ref(0);

  let openRequestSequence = 0;
  let flowSnapshotProvider: (() => ProjectFlowData | null) | null = null;
  const inflightSaveCounts = new Map<string, number>();
  const syncSavingState = (): void => {
    const id = currentProject.value?.id;
    saving.value = Boolean(id && (inflightSaveCounts.get(id) ?? 0) > 0);
  };
  const getLiveFlow = (): ProjectFlowData | null =>
    currentProject.value
      ? mergeFlowWithBaseMetadata(flowSnapshotProvider?.(), currentProject.value.flow)
      : null;

  const projectDraft = createProjectDraftController({
    userProvider: () => useAuthStore().user,
    getProject: () => currentProject.value,
    getLiveFlow,
    getGlobalVariables: () => currentProject.value?.globalVariables ?? null,
    getBaseRevision: () => persistenceRevision.value,
    isDirty: () => dirty.value,
  });

  const operatorMap = computed(() => new Map(operators.value.map((op) => [op.type, op])));
  const selectedMetadata = computed<OperatorMetadata | undefined>(() =>
    selectedNode.value ? operatorMap.value.get(selectedNode.value.type) : undefined
  );

  const preview = useWorkspacePreview({
    currentProject,
    persistenceRevision,
    operatorMap,
    selectedNode,
    flowRevision,
    getLiveFlow,
  });

  function setFlowSnapshotProvider(provider: (() => ProjectFlowData | null) | null): void {
    flowSnapshotProvider = provider;
  }

  function clearCurrentProject(): void {
    openRequestSequence += 1;
    projectDraft.cancel();
    preview.resetPreviewSession();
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
    preview.previewInputImageBase64.value = null;
    preview.previewInputImageName.value = null;
    preview.debugSessionId.value = createClientUuid();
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
    preview.resetPreviewSession();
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
      flow: getLiveFlow(),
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
    preview.resetPreviewSession();
    conflictMessage.value = null;
    saveError.value = null;
    pendingLocalDraft.value = null;
    selectedNode.value = null;

    try {
      const detail = await apiClient.get<ProjectDetail>(`/projects/${projectId}`);
      if (requestSeq !== openRequestSequence) return null;
      applyProjectDetail(detail);
      syncSavingState();
      dirty.value = false;
      flowRevision.value = 0;
      const auth = useAuthStore();
      pendingLocalDraft.value = !auth.isAuthenticated || auth.canEditProject ? projectDraft.read(detail.id) : null;
      preview.debugSessionId.value = createClientUuid();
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
    preview.markPreviewStale();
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
      preview.handleSelectedNodeChanged(nextId);
    }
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

    const resumePreviewNodeId =
      preview.previewPendingDebounce.value || preview.previewLoading.value
        ? (preview.previewTargetNodeId.value ?? selectedNode.value?.id ?? null)
        : null;
    preview.invalidatePendingPreview();

    const startFlowRevision = flowRevision.value;
    const startProjectName = project.name;
    const startProjectDescription = project.description ?? '';
    const liveFlow = getLiveFlow();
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
        const responseGv =
          (savedFlowResponse?.globalVariables as Record<string, unknown> | undefined) ??
          (savedFlowResponse?.GlobalVariables as Record<string, unknown> | undefined);
        if (responseGv && typeof responseGv === 'object') {
          savedGlobalVariables = responseGv;
          if (currentProject.value?.id === project.id) {
            savedGlobalVariablesSignature.value = JSON.stringify(responseGv);
          }
        } else if (hasGvChange) {
          savedGlobalVariables = project.globalVariables;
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
        const flowRemapped =
          !hasConcurrentEdit &&
          Boolean(liveFlow && mergedFlow) &&
          collectFlowIdentitySignature(liveFlow) !== collectFlowIdentitySignature(mergedFlow);
        currentProject.value = savedProject;
        persistenceRevision.value = nextRevision;
        if (!hasConcurrentEdit) {
          dirty.value = false;
          pendingLocalDraft.value = null;
          projectDraft.clear(project.id);
          if (flowRemapped) {
            selectedNode.value = null;
            flowIdentitySyncVersion.value += 1;
          }
        }
      } else {
        projectDraft.clear(project.id);
      }
      useProjectsStore().upsertProjectSummary(savedProject);

      if (
        resumePreviewNodeId &&
        isSameProject &&
        !hasConcurrentEdit &&
        preview.autoPreviewEnabled.value &&
        selectedNode.value?.id === resumePreviewNodeId
      ) {
        void preview.previewNode(resumePreviewNodeId);
      }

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

  return {
    currentProject, persistenceRevision, dirty, saving, saveError, conflictMessage, pendingLocalDraft,
    operators, loadingOperators, operatorMap, selectedNode, selectedMetadata, flowRevision, flowIdentitySyncVersion,
    selectedPreviewPolicy: preview.selectedPreviewPolicy,
    autoPreviewEnabled: preview.autoPreviewEnabled,
    previewLoading: preview.previewLoading,
    previewTargetNodeId: preview.previewTargetNodeId,
    previewPendingDebounce: preview.previewPendingDebounce,
    previewStale: preview.previewStale,
    previewResult: preview.previewResult,
    previewError: preview.previewError,
    previewLastUpdatedAt: preview.previewLastUpdatedAt,
    previewInputImageBase64: preview.previewInputImageBase64,
    previewInputImageName: preview.previewInputImageName,
    previewWarning: preview.previewWarning,
    previewImageSourceKind: preview.previewImageSourceKind,
    nodeExecutionStatuses: preview.nodeExecutionStatuses,
    debugSessionId: preview.debugSessionId,
    setFlowSnapshotProvider,
    invalidatePendingPreview: preview.invalidatePendingPreview,
    resetPreviewSession: preview.resetPreviewSession,
    clearCurrentProject, discardUnsavedChanges, restoreLocalDraft, discardLocalDraft,
    syncCurrentProjectDetail, syncRenamedProject, syncCalibrationAssetSaved,
    getDraftExportSnapshot, resetWorkspaceSession, fetchOperatorLibrary, openProject, markDirty,
    setGlobalVariables, setDecisionConfiguration, setSelectedNode,
    setAutoPreviewEnabled: preview.setAutoPreviewEnabled,
    setPreviewInputImage: preview.setPreviewInputImage,
    notifyParameterEdited: preview.notifyParameterEdited,
    saveProject,
    cancelPreview: preview.cancelPreview,
    previewNode: preview.previewNode,
  };
});
