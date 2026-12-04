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
  getApiSessionEpoch,
  isDuplicateProjectNameError,
  isPersistenceConflictError,
  isProjectRunningConflictError,
  isStaleSessionError,
  isUncertainDeleteError,
} from '@/lib/apiClient';
import { useAuthStore } from '@/stores/auth';
import {
  buildProjectExportEnvelope,
  createProjectExportFilename,
  triggerJsonFileDownload,
  type CreateProjectImportPayload,
} from '@/lib/projectTransfer';
import {
  createClientUuid,
  createDraftExecutionAuthority,
  readPersistenceRevision,
  toUpdateFlowRequest,
} from '@/lib/utils';
import type {
  DemoGuideDto,
  FlowOperatorNode,
  NodePreviewResult,
  OperatorMetadata,
  ProjectDetail,
  ProjectFlowData,
  ProjectSummary,
} from '@/types/studio';

export const AUTO_PREVIEW_DEBOUNCE_MS = 350;

export interface SaveProjectOptions {
  /** 仅用于测试或显式验证过期版本冲突，默认使用当前工程权威版本 */
  expectedRevisionOverride?: number;
}

export interface SaveProjectOutcome {
  saved: boolean;
  conflict: boolean;
  staleSession?: boolean;
  revision: number | null;
  errorMessage?: string;
}

export interface CreateProjectOutcome {
  ok: boolean;
  project?: ProjectDetail;
  duplicateName?: boolean;
  staleSession?: boolean;
  errorMessage?: string;
}

export interface RenameProjectOutcome {
  ok: boolean;
  project?: ProjectDetail;
  conflict?: boolean;
  notFound?: boolean;
  staleSession?: boolean;
  errorMessage?: string;
}

export interface RefreshProjectDetailOutcome {
  found: boolean;
  notFound?: boolean;
  project: ProjectDetail | null;
  staleSession?: boolean;
  errorMessage?: string;
}

export interface DeleteProjectOutcome {
  deleted: boolean;
  wasCurrent?: boolean;
  alreadyGone?: boolean;
  runningConflict?: boolean;
  uncertain?: boolean;
  staleSession?: boolean;
  errorMessage?: string;
}

export interface VerifyProjectPresenceOutcome {
  status: 'deleted' | 'exists' | 'unreachable' | 'stale';
  wasCurrent?: boolean;
  project?: ProjectDetail;
  errorMessage?: string;
}

export interface ExportProjectOutcome {
  exported: boolean;
  filename?: string;
  includedUnsavedDraft?: boolean;
  staleSession?: boolean;
  errorMessage?: string;
}

export type PreviewImageSourceKind = 'output' | 'input-fallback' | 'summary-only';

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

  /**
   * 统一使待执行的防抖任务与在途预览请求失效（并递增代次，杜绝迟到响应回写）。
   */
  function invalidatePendingPreview(): void {
    clearPreviewDebounce();
    previewSequence += 1;
    if (previewAbort) {
      previewAbort.abort();
      previewAbort = null;
    }
    previewLoading.value = false;
  }

  /**
   * 仅清理当前已打开工程及其工作台上下文（保留工程列表与算子库缓存）。
   * 用于删除当前工程、切工程目标 404 等场景。
   */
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

  /**
   * 用户在离开守卫中显式选择“放弃修改”时清零未保存标记。
   */
  function discardUnsavedChanges(): void {
    dirty.value = false;
    saveError.value = null;
    conflictMessage.value = null;
  }

  function upsertProjectSummary(item: ProjectSummary | ProjectDetail): void {
    if (!item?.id) return;
    const rev = readPersistenceRevision(item as unknown as Record<string, unknown>);
    const nextSummary: ProjectSummary = {
      id: item.id,
      name: item.name,
      description: item.description ?? '',
      version: item.version ?? '1.0.0',
      createdAt: item.createdAt,
      modifiedAt: item.modifiedAt ?? item.createdAt,
      persistenceRevision: rev ?? item.persistenceRevision,
    };
    const idx = projects.value.findIndex((p) => p.id === item.id);
    if (idx >= 0) {
      const nextList = [...projects.value];
      nextList[idx] = { ...nextList[idx], ...nextSummary };
      projects.value = nextList;
    } else {
      projects.value = [nextSummary, ...projects.value];
    }
  }

  function removeProjectFromList(projectId: string): void {
    projects.value = projects.value.filter((p) => p.id !== projectId);
  }

  /**
   * 登出、401 失效、修改密码或切换账号时彻底重置工作台全部会话态内存，杜绝跨账号串数据。
   */
  function resetWorkspaceSession(): { wasDirty: boolean } {
    const wasDirty = dirty.value;
    clearCurrentProject();
    projects.value = [];
    loadingProjects.value = false;
    flowSnapshotProvider = null;
    return { wasDirty };
  }

  async function fetchProjects(): Promise<ProjectSummary[]> {
    const snap = captureApiSessionSnapshot();
    loadingProjects.value = true;
    try {
      const data = await apiClient.get<ProjectSummary[]>('/projects', {
        sessionEpoch: snap.sessionEpoch,
        authToken: snap.authToken,
      });
      if (getApiSessionEpoch() !== snap.sessionEpoch) {
        return projects.value;
      }
      projects.value = Array.isArray(data) ? data : [];
      return projects.value;
    } catch (error) {
      if (isStaleSessionError(error) || getApiSessionEpoch() !== snap.sessionEpoch) {
        return projects.value;
      }
      throw error;
    } finally {
      if (getApiSessionEpoch() === snap.sessionEpoch) {
        loadingProjects.value = false;
      }
    }
  }

  async function fetchOperatorLibrary(): Promise<OperatorMetadata[]> {
    if (operators.value.length > 0) return operators.value;
    const snap = captureApiSessionSnapshot();
    loadingOperators.value = true;
    try {
      const data = await apiClient.get<OperatorMetadata[]>('/operators/library', {
        sessionEpoch: snap.sessionEpoch,
        authToken: snap.authToken,
      });
      if (getApiSessionEpoch() !== snap.sessionEpoch) {
        return operators.value;
      }
      operators.value = Array.isArray(data) ? data : [];
      return operators.value;
    } catch (error) {
      if (isStaleSessionError(error) || getApiSessionEpoch() !== snap.sessionEpoch) {
        return operators.value;
      }
      throw error;
    } finally {
      if (getApiSessionEpoch() === snap.sessionEpoch) {
        loadingOperators.value = false;
      }
    }
  }

  async function openProject(projectId: string): Promise<ProjectDetail | null> {
    const snap = captureApiSessionSnapshot();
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
      const detail = await apiClient.get<ProjectDetail>(`/projects/${projectId}`, {
        sessionEpoch: snap.sessionEpoch,
        authToken: snap.authToken,
      });
      if (getApiSessionEpoch() !== snap.sessionEpoch || requestSeq !== openRequestSequence) {
        return null;
      }
      currentProject.value = detail;
      persistenceRevision.value = readPersistenceRevision(detail as unknown as Record<string, unknown>);
      savedGlobalVariablesSignature.value = detail.globalVariables
        ? JSON.stringify(detail.globalVariables)
        : '';
      dirty.value = false;
      debugSessionId = createClientUuid();
      upsertProjectSummary(detail);
      return detail;
    } catch (error) {
      if (
        isStaleSessionError(error) ||
        getApiSessionEpoch() !== snap.sessionEpoch ||
        requestSeq !== openRequestSequence
      ) {
        return null;
      }
      throw error;
    }
  }

  async function createProject(input: {
    name: string;
    description?: string;
  }): Promise<CreateProjectOutcome> {
    const auth = useAuthStore();
    if (auth.isAuthenticated && !auth.canEditProject) {
      return {
        ok: false,
        errorMessage: '当前账号没有新建工程的权限（需要工程师或管理员权限）',
      };
    }

    const name = input.name.trim();
    if (!name) {
      return { ok: false, errorMessage: '请输入工程名称' };
    }

    const snap = captureApiSessionSnapshot();
    try {
      const created = await apiClient.post<ProjectDetail>(
        '/projects',
        {
          name,
          description: (input.description ?? '').trim(),
        },
        {
          sessionEpoch: snap.sessionEpoch,
          authToken: snap.authToken,
        }
      );
      if (getApiSessionEpoch() !== snap.sessionEpoch) {
        return { ok: false, staleSession: true };
      }
      upsertProjectSummary(created);
      return { ok: true, project: created };
    } catch (error) {
      if (isStaleSessionError(error) || getApiSessionEpoch() !== snap.sessionEpoch) {
        return { ok: false, staleSession: true };
      }
      if (isDuplicateProjectNameError(error)) {
        return {
          ok: false,
          duplicateName: true,
          errorMessage: `已存在名为“${name}”的工程，请更换名称后重试。`,
        };
      }
      return {
        ok: false,
        errorMessage: error instanceof Error ? error.message : '新建工程失败',
      };
    }
  }

  async function importProject(
    payload: CreateProjectImportPayload
  ): Promise<CreateProjectOutcome> {
    const auth = useAuthStore();
    if (auth.isAuthenticated && !auth.canEditProject) {
      return {
        ok: false,
        errorMessage: '当前账号没有导入工程的权限（需要工程师或管理员权限）',
      };
    }

    const name = payload.name.trim();
    if (!name) {
      return { ok: false, errorMessage: '请输入导入后的工程名称' };
    }

    const snap = captureApiSessionSnapshot();
    try {
      const created = await apiClient.post<ProjectDetail>(
        '/projects',
        {
          name,
          description: payload.description ?? '',
          flow: payload.flow,
          ...(payload.globalVariables ? { globalVariables: payload.globalVariables } : {}),
        },
        {
          sessionEpoch: snap.sessionEpoch,
          authToken: snap.authToken,
        }
      );
      if (getApiSessionEpoch() !== snap.sessionEpoch) {
        return { ok: false, staleSession: true };
      }
      upsertProjectSummary(created);
      return { ok: true, project: created };
    } catch (error) {
      if (isStaleSessionError(error) || getApiSessionEpoch() !== snap.sessionEpoch) {
        return { ok: false, staleSession: true };
      }
      if (isDuplicateProjectNameError(error)) {
        return {
          ok: false,
          duplicateName: true,
          errorMessage: `已存在名为“${name}”的工程，请修改导入名称后重试。`,
        };
      }
      return {
        ok: false,
        errorMessage: error instanceof Error ? error.message : '导入工程失败',
      };
    }
  }

  async function createDemoProject(kind: 'full' | 'simple'): Promise<CreateProjectOutcome> {
    const auth = useAuthStore();
    if (auth.isAuthenticated && !auth.canEditProject) {
      return {
        ok: false,
        errorMessage: '当前账号没有创建示例工程的权限（需要工程师或管理员权限）',
      };
    }

    const endpoint = kind === 'simple' ? '/demo/create-simple' : '/demo/create';
    const demoTitle = kind === 'simple' ? '简单检测演示' : 'PCB缺陷检测演示';
    const snap = captureApiSessionSnapshot();
    try {
      const created = await apiClient.post<ProjectDetail>(endpoint, undefined, {
        sessionEpoch: snap.sessionEpoch,
        authToken: snap.authToken,
      });
      if (getApiSessionEpoch() !== snap.sessionEpoch) {
        return { ok: false, staleSession: true };
      }
      upsertProjectSummary(created);
      return { ok: true, project: created };
    } catch (error) {
      if (isStaleSessionError(error) || getApiSessionEpoch() !== snap.sessionEpoch) {
        return { ok: false, staleSession: true };
      }
      if (isDuplicateProjectNameError(error)) {
        return {
          ok: false,
          duplicateName: true,
          errorMessage: `已存在同名示例工程“${demoTitle}”，请先打开、重命名或删除已有示例工程后再创建。`,
        };
      }
      return {
        ok: false,
        errorMessage: error instanceof Error ? error.message : '创建示例工程失败',
      };
    }
  }

  async function fetchDemoGuide(): Promise<DemoGuideDto | null> {
    const snap = captureApiSessionSnapshot();
    try {
      const guide = await apiClient.get<DemoGuideDto>('/demo/guide', {
        sessionEpoch: snap.sessionEpoch,
        authToken: snap.authToken,
      });
      if (getApiSessionEpoch() !== snap.sessionEpoch) {
        return null;
      }
      return guide;
    } catch (error) {
      if (isStaleSessionError(error) || getApiSessionEpoch() !== snap.sessionEpoch) {
        return null;
      }
      throw error;
    }
  }

  async function refreshProjectDetail(
    projectId: string
  ): Promise<RefreshProjectDetailOutcome> {
    const snap = captureApiSessionSnapshot();
    try {
      const detail = await apiClient.get<ProjectDetail>(`/projects/${projectId}`, {
        sessionEpoch: snap.sessionEpoch,
        authToken: snap.authToken,
      });
      if (getApiSessionEpoch() !== snap.sessionEpoch) {
        return { found: false, project: null, staleSession: true };
      }
      upsertProjectSummary(detail);

      if (currentProject.value?.id === projectId) {
        currentProject.value = detail;
        persistenceRevision.value = readPersistenceRevision(detail as unknown as Record<string, unknown>);
        savedGlobalVariablesSignature.value = detail.globalVariables
          ? JSON.stringify(detail.globalVariables)
          : '';
      }

      return {
        found: true,
        project: detail,
      };
    } catch (error) {
      if (isStaleSessionError(error) || getApiSessionEpoch() !== snap.sessionEpoch) {
        return { found: false, project: null, staleSession: true };
      }
      if (error instanceof ApiError && error.status === 404) {
        removeProjectFromList(projectId);
        if (currentProject.value?.id === projectId) {
          clearCurrentProject();
        }
        return {
          found: false,
          notFound: true,
          project: null,
          errorMessage: '该工程不存在或已被删除。',
        };
      }
      return {
        found: false,
        project: null,
        errorMessage: error instanceof Error ? error.message : '刷新工程最新版本失败',
      };
    }
  }

  async function renameProject(
    projectId: string,
    nextName: string,
    expectedPersistenceRevision: number
  ): Promise<RenameProjectOutcome> {
    const auth = useAuthStore();
    if (auth.isAuthenticated && !auth.canEditProject) {
      return {
        ok: false,
        errorMessage: '当前账号没有重命名工程的权限（需要工程师或管理员权限）',
      };
    }

    const trimmedName = nextName.trim();
    if (!trimmedName) {
      return { ok: false, errorMessage: '工程名称不能为空' };
    }

    const snap = captureApiSessionSnapshot();

    try {
      const updated = await apiClient.put<ProjectDetail>(
        `/projects/${projectId}`,
        {
          name: trimmedName,
          expectedPersistenceRevision,
        },
        {
          sessionEpoch: snap.sessionEpoch,
          authToken: snap.authToken,
        }
      );
      if (getApiSessionEpoch() !== snap.sessionEpoch) {
        return { ok: false, staleSession: true };
      }

      const updatedRev = readPersistenceRevision(updated as unknown as Record<string, unknown>);
      const updatedName = String(updated?.name ?? trimmedName);
      const updatedModifiedAt = updated?.modifiedAt ?? new Date().toISOString();

      upsertProjectSummary({
        ...updated,
        id: projectId,
        name: updatedName,
        modifiedAt: updatedModifiedAt,
        persistenceRevision: updatedRev ?? updated?.persistenceRevision,
      });

      if (currentProject.value?.id === projectId) {
        currentProject.value = {
          ...currentProject.value,
          name: updatedName,
          modifiedAt: updatedModifiedAt,
          ...(updatedRev !== null ? { persistenceRevision: updatedRev } : {}),
        };
        if (updatedRev !== null) {
          persistenceRevision.value = updatedRev;
        }
      }

      return {
        ok: true,
        project: updated,
      };
    } catch (error) {
      if (isStaleSessionError(error) || getApiSessionEpoch() !== snap.sessionEpoch) {
        return { ok: false, staleSession: true };
      }
      if (isPersistenceConflictError(error)) {
        return {
          ok: false,
          conflict: true,
          errorMessage: `版本冲突（${error instanceof ApiError && error.code ? error.code : '409'}）：工程已被其他操作更新，您的输入已保留，请刷新最新版本后重试。`,
        };
      }
      if (error instanceof ApiError && error.status === 404) {
        removeProjectFromList(projectId);
        if (currentProject.value?.id === projectId) {
          clearCurrentProject();
        }
        return {
          ok: false,
          notFound: true,
          errorMessage: '工程不存在或已被删除。',
        };
      }
      return {
        ok: false,
        errorMessage: error instanceof Error ? error.message : '重命名工程失败',
      };
    }
  }

  async function deleteProject(projectId: string): Promise<DeleteProjectOutcome> {
    const auth = useAuthStore();
    if (auth.isAuthenticated && !auth.canEditProject) {
      return {
        deleted: false,
        errorMessage: '当前账号没有删除工程的权限（需要工程师或管理员权限）',
      };
    }

    const snap = captureApiSessionSnapshot();
    try {
      await apiClient.delete<void>(`/projects/${projectId}`, {
        sessionEpoch: snap.sessionEpoch,
        authToken: snap.authToken,
        suppressUnauthorizedHandler: true,
      });
      if (getApiSessionEpoch() !== snap.sessionEpoch) {
        return { deleted: false, staleSession: true };
      }

      const wasCurrent = currentProject.value?.id === projectId;
      removeProjectFromList(projectId);
      if (wasCurrent) {
        clearCurrentProject();
      }
      return { deleted: true, wasCurrent };
    } catch (error) {
      if (isStaleSessionError(error) || getApiSessionEpoch() !== snap.sessionEpoch) {
        return { deleted: false, staleSession: true };
      }
      if (error instanceof ApiError && error.status === 401) {
        const notice =
          '删除过程中登录状态失效，工程可能已删除或未删除，请重新登录后在工程列表核对。';
        auth.handleUnauthorized({
          sessionEpoch: snap.sessionEpoch,
          notice,
        });
        return {
          deleted: false,
          errorMessage: notice,
        };
      }
      if (error instanceof ApiError && error.status === 404) {
        const wasCurrent = currentProject.value?.id === projectId;
        removeProjectFromList(projectId);
        if (wasCurrent) {
          clearCurrentProject();
        }
        return {
          deleted: true,
          alreadyGone: true,
          wasCurrent,
        };
      }
      if (isProjectRunningConflictError(error)) {
        return {
          deleted: false,
          runningConflict: true,
          errorMessage: '工程正在运行检测中，无法删除，请先停止检测后再试（GV031）。',
        };
      }
      if (isUncertainDeleteError(error)) {
        return {
          deleted: false,
          uncertain: true,
          errorMessage:
            '删除请求结果未确认（服务返回异常或连接中断），工程可能已删除或仍在服务端，请点击“立即核对状态”确认。',
        };
      }
      return {
        deleted: false,
        errorMessage: error instanceof Error ? error.message : '删除工程失败',
      };
    }
  }

  async function verifyProjectAfterUncertainDelete(
    projectId: string
  ): Promise<VerifyProjectPresenceOutcome> {
    const snap = captureApiSessionSnapshot();
    try {
      const detail = await apiClient.get<ProjectDetail>(`/projects/${projectId}`, {
        sessionEpoch: snap.sessionEpoch,
        authToken: snap.authToken,
      });
      if (getApiSessionEpoch() !== snap.sessionEpoch) {
        return { status: 'stale' };
      }
      upsertProjectSummary(detail);
      return { status: 'exists', project: detail };
    } catch (error) {
      if (isStaleSessionError(error) || getApiSessionEpoch() !== snap.sessionEpoch) {
        return { status: 'stale' };
      }
      if (error instanceof ApiError && error.status === 404) {
        const wasCurrent = currentProject.value?.id === projectId;
        removeProjectFromList(projectId);
        if (wasCurrent) {
          clearCurrentProject();
        }
        return { status: 'deleted', wasCurrent };
      }
      return {
        status: 'unreachable',
        errorMessage: error instanceof Error ? error.message : '无法连接本地服务以核对工程状态',
      };
    }
  }

  async function exportProjectJson(options: {
    projectId: string;
    mode: 'draft' | 'saved';
  }): Promise<ExportProjectOutcome> {
    const snap = captureApiSessionSnapshot();
    try {
      let sourceProject: ProjectDetail;
      let flowOverride: ProjectFlowData | null | undefined;
      let includedUnsavedDraft = false;

      if (options.mode === 'draft' && currentProject.value?.id === options.projectId) {
        sourceProject = currentProject.value;
        flowOverride = mergeFlowWithBaseMetadata(flowSnapshotProvider?.(), sourceProject.flow);
        includedUnsavedDraft = dirty.value;
      } else {
        sourceProject = await apiClient.get<ProjectDetail>(`/projects/${options.projectId}`, {
          sessionEpoch: snap.sessionEpoch,
          authToken: snap.authToken,
        });
        if (getApiSessionEpoch() !== snap.sessionEpoch) {
          return { exported: false, staleSession: true };
        }
        flowOverride = sourceProject.flow;
      }

      const envelope = buildProjectExportEnvelope(sourceProject, flowOverride);
      const filename = createProjectExportFilename(sourceProject.name);
      triggerJsonFileDownload(JSON.stringify(envelope, null, 2), filename);
      return {
        exported: true,
        filename,
        includedUnsavedDraft,
      };
    } catch (error) {
      if (isStaleSessionError(error) || getApiSessionEpoch() !== snap.sessionEpoch) {
        return { exported: false, staleSession: true };
      }
      return {
        exported: false,
        errorMessage: error instanceof Error ? error.message : '导出工程 JSON 失败',
      };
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

  /**
   * 参数编辑后统一入口：
   * - 无 Draft 预览权限的角色（Operator）绝不发起自动预览；
   * - 轻量算子在连续改参停止 350ms 后仅发一次预览请求；
   * - 真实相机采集与高成本算子禁止自动预览，维持手动触发。
   */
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
    const scheduledEpoch = getApiSessionEpoch();
    previewPendingDebounce.value = true;
    previewDebounceTimer = setTimeout(() => {
      previewDebounceTimer = null;
      previewPendingDebounce.value = false;
      if (
        scheduledEpoch !== getApiSessionEpoch() ||
        scheduledSeq !== previewSequence ||
        currentProject.value?.id !== scheduledProjectId ||
        selectedNode.value?.id !== nodeId
      ) {
        return;
      }
      void previewNode(nodeId);
    }, AUTO_PREVIEW_DEBOUNCE_MS);
  }

  function mergeFlowWithBaseMetadata(
    liveFlow: ProjectFlowData | null | undefined,
    baseFlow: ProjectFlowData | null | undefined
  ): ProjectFlowData | null {
    if (!liveFlow) return baseFlow ?? null;
    const liveRec = liveFlow as Record<string, unknown>;
    const baseRec = (baseFlow ?? {}) as Record<string, unknown>;
    const decisionConfiguration = (
      liveRec.decisionConfiguration ??
      liveRec.DecisionConfiguration ??
      baseRec.decisionConfiguration ??
      baseRec.DecisionConfiguration ??
      null
    ) as Record<string, unknown> | null;
    const name = (liveRec.name ?? liveRec.Name ?? baseRec.name ?? baseRec.Name) as string | undefined;
    return {
      ...liveFlow,
      ...(name ? { name } : {}),
      decisionConfiguration,
    };
  }

  async function saveProject(options: SaveProjectOptions = {}): Promise<SaveProjectOutcome> {
    const auth = useAuthStore();
    if (auth.isAuthenticated && !auth.canEditProject) {
      const msg = '当前账号没有编辑工程的权限（需要工程师或管理员权限）';
      saveError.value = msg;
      return { saved: false, conflict: false, revision: persistenceRevision.value, errorMessage: msg };
    }

    const project = currentProject.value;
    if (!project) {
      return { saved: false, conflict: false, revision: null, errorMessage: '当前未打开工程' };
    }

    // 锁定本次多步保存链所属的会话代次与令牌，绝不允许中途借用新账号会话继续提交后续步骤
    const saveSnap = captureApiSessionSnapshot();
    const stepOpts = {
      sessionEpoch: saveSnap.sessionEpoch,
      authToken: saveSnap.authToken,
      suppressUnauthorizedHandler: true,
    };
    const assertSameSession = (): void => {
      if (getApiSessionEpoch() !== saveSnap.sessionEpoch) {
        throw new ApiError('会话已切换', { status: 0, code: 'STALE_SESSION' });
      }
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

      if (getApiSessionEpoch() !== saveSnap.sessionEpoch) {
        return { saved: false, conflict: false, staleSession: true, revision: null };
      }
      const savedMeta = await apiClient.put<Record<string, unknown>>(
        `/projects/${project.id}`,
        projectPayload,
        stepOpts
      );
      if (getApiSessionEpoch() !== saveSnap.sessionEpoch) {
        return { saved: false, conflict: false, staleSession: true, revision: null };
      }
      completedSteps = 1;
      let nextRevision = readPersistenceRevision(savedMeta) ?? expectedRevision;

      let savedFlowResponse: Record<string, unknown> | null = null;
      if (liveFlow) {
        if (getApiSessionEpoch() !== saveSnap.sessionEpoch) {
          return { saved: false, conflict: false, staleSession: true, revision: null };
        }
        savedFlowResponse = await apiClient.put<Record<string, unknown>>(
          `/projects/${project.id}/flow`,
          toUpdateFlowRequest(liveFlow, nextRevision),
          stepOpts
        );
        if (getApiSessionEpoch() !== saveSnap.sessionEpoch) {
          return { saved: false, conflict: false, staleSession: true, revision: null };
        }
        completedSteps = 2;
        const flowRev = readPersistenceRevision(savedFlowResponse);
        if (flowRev !== null) {
          nextRevision = flowRev;
        }
      }

      const currentGvSig = project.globalVariables ? JSON.stringify(project.globalVariables) : '';
      if (project.globalVariables && currentGvSig !== savedGlobalVariablesSignature.value) {
        if (getApiSessionEpoch() !== saveSnap.sessionEpoch) {
          return { saved: false, conflict: false, staleSession: true, revision: null };
        }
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
        if (getApiSessionEpoch() !== saveSnap.sessionEpoch) {
          return { saved: false, conflict: false, staleSession: true, revision: null };
        }
        completedSteps = 3;
        const gvRev = readPersistenceRevision(savedGv);
        if (gvRev !== null) {
          nextRevision = gvRev;
        }
        savedGlobalVariablesSignature.value = currentGvSig;
      }

      assertSameSession();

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
      upsertProjectSummary(currentProject.value);

      return { saved: true, conflict: false, revision: nextRevision };
    } catch (error) {
      if (isStaleSessionError(error) || getApiSessionEpoch() !== saveSnap.sessionEpoch) {
        return { saved: false, conflict: false, staleSession: true, revision: null };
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
        return {
          saved: false,
          conflict: false,
          revision: null,
          errorMessage: notice || '登录状态无效，请重新登录。',
        };
      }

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
      if (getApiSessionEpoch() === saveSnap.sessionEpoch) {
        saving.value = false;
      }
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
    const snap = captureApiSessionSnapshot();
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
      snap.sessionEpoch === getApiSessionEpoch() &&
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
        {
          signal: controller.signal,
          sessionEpoch: snap.sessionEpoch,
          authToken: snap.authToken,
        }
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
      previewError.value = error instanceof Error ? error.message : '节点预览失败';
      return null;
    } finally {
      if (previewAbort === controller) {
        previewAbort = null;
      }
      if (snap.sessionEpoch === getApiSessionEpoch() && seq === previewSequence) {
        previewLoading.value = false;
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
    loadingOperators,
    operatorMap,
    selectedNode,
    selectedMetadata,
    selectedPreviewPolicy,
    flowRevision,
    autoPreviewEnabled,
    previewLoading,
    previewPendingDebounce,
    previewStale,
    previewResult,
    previewError,
    previewLastUpdatedAt,
    previewInputImageBase64,
    previewInputImageName,
    previewWarning,
    previewImageSourceKind,
    setFlowSnapshotProvider,
    invalidatePendingPreview,
    clearCurrentProject,
    discardUnsavedChanges,
    resetWorkspaceSession,
    fetchProjects,
    fetchOperatorLibrary,
    openProject,
    createProject,
    importProject,
    createDemoProject,
    fetchDemoGuide,
    refreshProjectDetail,
    renameProject,
    deleteProject,
    verifyProjectAfterUncertainDelete,
    exportProjectJson,
    markDirty,
    setSelectedNode,
    setAutoPreviewEnabled,
    setPreviewInputImage,
    notifyParameterEdited,
    saveProject,
    cancelPreview,
    previewNode,
  };
});
