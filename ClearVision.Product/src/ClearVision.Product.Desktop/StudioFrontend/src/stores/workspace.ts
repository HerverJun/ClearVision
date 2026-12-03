import { defineStore } from 'pinia';
import { ref, computed } from 'vue';
import { apiClient, ApiError, isPersistenceConflictError } from '@/lib/apiClient';
import {
  createClientUuid,
  createDraftExecutionAuthority,
  readPersistenceRevision,
  toUpdateFlowRequest,
} from '@/lib/utils';
import type {
  FlowOperatorNode,
  NodePreviewResult,
  OperatorMetadata,
  ProjectDetail,
  ProjectFlowData,
  ProjectSummary,
} from '@/types/studio';

export interface SaveProjectOptions {
  /** 仅用于测试或显式验证过期版本冲突，默认使用当前工程权威版本 */
  expectedRevisionOverride?: number;
}

export interface SaveProjectOutcome {
  saved: boolean;
  conflict: boolean;
  revision: number | null;
  errorMessage?: string;
}

export const useWorkspaceStore = defineStore('workspace', () => {
  const projects = ref<ProjectSummary[]>([]);
  const loadingProjects = ref(false);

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

  const previewLoading = ref(false);
  const previewResult = ref<NodePreviewResult | null>(null);
  const previewError = ref<string | null>(null);
  const previewInputImageBase64 = ref<string | null>(null);
  const previewInputImageName = ref<string | null>(null);

  let debugSessionId = createClientUuid();
  let previewSequence = 0;
  let previewAbort: AbortController | null = null;
  let flowSnapshotProvider: (() => ProjectFlowData | null) | null = null;

  const operatorMap = computed(() => {
    const map = new Map<string, OperatorMetadata>();
    for (const op of operators.value) {
      map.set(op.type, op);
    }
    return map;
  });

  function setFlowSnapshotProvider(provider: (() => ProjectFlowData | null) | null): void {
    flowSnapshotProvider = provider;
  }

  async function fetchProjects(): Promise<ProjectSummary[]> {
    loadingProjects.value = true;
    try {
      const data = await apiClient.get<ProjectSummary[]>('/projects');
      projects.value = Array.isArray(data) ? data : [];
      return projects.value;
    } finally {
      loadingProjects.value = false;
    }
  }

  async function fetchOperatorLibrary(): Promise<OperatorMetadata[]> {
    if (operators.value.length > 0) return operators.value;
    loadingOperators.value = true;
    try {
      const data = await apiClient.get<OperatorMetadata[]>('/operators/library');
      operators.value = Array.isArray(data) ? data : [];
      return operators.value;
    } finally {
      loadingOperators.value = false;
    }
  }

  async function openProject(projectId: string): Promise<ProjectDetail> {
    cancelPreview();
    conflictMessage.value = null;
    saveError.value = null;
    selectedNode.value = null;
    previewResult.value = null;
    previewError.value = null;

    const detail = await apiClient.get<ProjectDetail>(`/projects/${projectId}`);
    currentProject.value = detail;
    persistenceRevision.value = readPersistenceRevision(detail as unknown as Record<string, unknown>);
    savedGlobalVariablesSignature.value = detail.globalVariables
      ? JSON.stringify(detail.globalVariables)
      : '';
    dirty.value = false;
    debugSessionId = createClientUuid();
    return detail;
  }

  function markDirty(nextFlowRevision?: number): void {
    dirty.value = true;
    if (typeof nextFlowRevision === 'number') {
      flowRevision.value = nextFlowRevision;
    }
  }

  function setSelectedNode(node: FlowOperatorNode | null): void {
    const previousId = selectedNode.value?.id ?? null;
    selectedNode.value = node ? (JSON.parse(JSON.stringify(node)) as FlowOperatorNode) : null;
    if (previousId !== (node?.id ?? null)) {
      previewError.value = null;
      previewResult.value = null;
    }
  }

  async function saveProject(options: SaveProjectOptions = {}): Promise<SaveProjectOutcome> {
    const project = currentProject.value;
    if (!project) {
      return { saved: false, conflict: false, revision: null, errorMessage: '当前未打开工程' };
    }

    saving.value = true;
    saveError.value = null;
    conflictMessage.value = null;

    const liveFlow = flowSnapshotProvider?.() ?? project.flow ?? null;
    const expectedRevision =
      options.expectedRevisionOverride !== undefined
        ? options.expectedRevisionOverride
        : persistenceRevision.value;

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
        projectPayload
      );
      let nextRevision = readPersistenceRevision(savedMeta) ?? expectedRevision;

      let savedFlowResponse: Record<string, unknown> | null = null;
      if (liveFlow) {
        savedFlowResponse = await apiClient.put<Record<string, unknown>>(
          `/projects/${project.id}/flow`,
          toUpdateFlowRequest(liveFlow, nextRevision)
        );
        const flowRev = readPersistenceRevision(savedFlowResponse);
        if (flowRev !== null) {
          nextRevision = flowRev;
        }
      }

      const currentGvSig = project.globalVariables ? JSON.stringify(project.globalVariables) : '';
      if (project.globalVariables && currentGvSig !== savedGlobalVariablesSignature.value) {
        const gvPayload: Record<string, unknown> = {
          ...(project.globalVariables as Record<string, unknown>),
        };
        if (nextRevision !== null && Number.isFinite(nextRevision)) {
          gvPayload.expectedPersistenceRevision = nextRevision;
        }
        const savedGv = await apiClient.put<Record<string, unknown>>(
          `/projects/${project.id}/global-variables`,
          gvPayload
        );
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
        persistenceRevision: nextRevision ?? undefined,
        flow: mergedFlow,
      };
      persistenceRevision.value = nextRevision;
      dirty.value = false;

      return { saved: true, conflict: false, revision: nextRevision };
    } catch (error) {
      const message = error instanceof Error ? error.message : '保存工程失败';
      if (isPersistenceConflictError(error)) {
        conflictMessage.value = `保存被拒绝（版本冲突 ${error instanceof ApiError && error.code ? error.code : '409'}）：工程已被更新，当前修改未覆盖服务端内容。`;
        saveError.value = conflictMessage.value;
        return {
          saved: false,
          conflict: true,
          revision: persistenceRevision.value,
          errorMessage: conflictMessage.value,
        };
      }
      saveError.value = message;
      return {
        saved: false,
        conflict: false,
        revision: persistenceRevision.value,
        errorMessage: message,
      };
    } finally {
      saving.value = false;
    }
  }

  function setPreviewInputImage(base64: string | null, fileName?: string | null): void {
    previewInputImageBase64.value = base64 && base64.trim() ? base64.trim() : null;
    previewInputImageName.value = previewInputImageBase64.value ? (fileName ?? '测试图像') : null;
  }

  function cancelPreview(): void {
    if (previewAbort) {
      previewAbort.abort();
      previewAbort = null;
    }
    previewLoading.value = false;
  }

  async function previewNode(targetNodeId?: string): Promise<NodePreviewResult | null> {
    const project = currentProject.value;
    const nodeId = targetNodeId ?? selectedNode.value?.id;
    if (!project || !nodeId) {
      return null;
    }

    cancelPreview();
    const controller = new AbortController();
    previewAbort = controller;
    const seq = ++previewSequence;
    previewLoading.value = true;
    previewError.value = null;

    const liveFlow = flowSnapshotProvider?.() ?? project.flow ?? null;
    const targetNode =
      selectedNode.value && selectedNode.value.id === nodeId ? selectedNode.value : null;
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
    const draftAuthority = createDraftExecutionAuthority(normalizedFlow ?? liveFlow, persistenceRevision.value);

    try {
      const response = await apiClient.post<NodePreviewResult>(
        '/flows/preview-node',
        {
          ...draftAuthority,
          projectId: project.id,
          targetNodeId: nodeId,
          debugSessionId,
          clientRequestSequence: seq,
          flowRevision: flowRevision.value,
          flowData: normalizedFlow,
          inputImageBase64: previewInputImageBase64.value ?? undefined,
          parameters: Object.keys(parameters).length > 0 ? parameters : undefined,
          imageFormat: '.png',
          timeoutMs: 30000,
        },
        { signal: controller.signal }
      );

      if (seq !== previewSequence) {
        return null;
      }

      previewResult.value = response;
      if (!response.success) {
        previewError.value = response.errorMessage || '节点预览执行失败';
      }
      return response;
    } catch (error) {
      if (error instanceof DOMException && error.name === 'AbortError') {
        return null;
      }
      if (seq !== previewSequence) {
        return null;
      }
      previewError.value = error instanceof Error ? error.message : '节点预览请求失败';
      return null;
    } finally {
      if (seq === previewSequence) {
        previewLoading.value = false;
        previewAbort = null;
      }
    }
  }

  return {
    projects,
    loadingProjects,
    currentProject,
    persistenceRevision,
    dirty,
    saving,
    saveError,
    conflictMessage,
    operators,
    operatorMap,
    loadingOperators,
    selectedNode,
    flowRevision,
    previewLoading,
    previewResult,
    previewError,
    previewInputImageBase64,
    previewInputImageName,
    setFlowSnapshotProvider,
    fetchProjects,
    fetchOperatorLibrary,
    openProject,
    markDirty,
    setSelectedNode,
    setPreviewInputImage,
    saveProject,
    previewNode,
    cancelPreview,
  };
});
