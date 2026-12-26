import { defineStore } from 'pinia';
import { computed, ref } from 'vue';
import {
  ApiError,
  apiClient,
  captureApiSessionSnapshot,
  getApiAuthToken,
  getApiSessionSignal,
  resolveApiBaseUrl,
} from '@/lib/apiClient';
import { buildFlowWithUnsupervisedModel, type BuildUnsupervisedFlowResult } from '@/lib/unsupervisedFlowBuilder';
import { readPersistenceRevision, toUpdateFlowRequest } from '@/lib/utils';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import type { ProjectDetail, ProjectFlowData } from '@/types/studio';
import type {
  ScannedSampleImage,
  UnsupervisedEvaluateResponse,
  UnsupervisedJobStatus,
  UnsupervisedModelRecord,
  UnsupervisedTrainRequest,
} from '@/types/unsupervised';

export const useUnsupervisedModelsStore = defineStore('unsupervisedModels', () => {
  const models = ref<UnsupervisedModelRecord[]>([]);
  const loading = ref(false);
  const selectedModelId = ref<string | null>(null);
  const activeJob = ref<UnsupervisedJobStatus | null>(null);
  const evaluating = ref(false);
  const lastEvaluation = ref<UnsupervisedEvaluateResponse | null>(null);
  const applyingModelId = ref<string | null>(null);

  let pollTimer: ReturnType<typeof setTimeout> | null = null;

  const selectedModel = computed(
    () => models.value.find((m) => m.id === selectedModelId.value) ?? null
  );

  const isTraining = computed(
    () => activeJob.value?.status === 'queued' || activeJob.value?.status === 'running'
  );

  function stopPolling(): void {
    if (pollTimer !== null) {
      clearTimeout(pollTimer);
      pollTimer = null;
    }
  }

  function reset(): void {
    stopPolling();
    models.value = [];
    loading.value = false;
    selectedModelId.value = null;
    activeJob.value = null;
    evaluating.value = false;
    lastEvaluation.value = null;
    applyingModelId.value = null;
  }

  async function loadModels(): Promise<UnsupervisedModelRecord[]> {
    loading.value = true;
    try {
      const res = await apiClient.get<{ models?: UnsupervisedModelRecord[] }>('/unsupervised/models');
      const list = Array.isArray(res?.models) ? res.models : [];
      models.value = list;
      if (selectedModelId.value && !list.some((m) => m.id === selectedModelId.value)) {
        selectedModelId.value = list[0]?.id ?? null;
      }
      return list;
    } finally {
      loading.value = false;
    }
  }

  async function scanFolder(folderPath: string, recursive = false): Promise<ScannedSampleImage[]> {
    const res = await apiClient.post<{ images?: ScannedSampleImage[] }>('/unsupervised/folders/scan', {
      folderPath,
      recursive,
    });
    return Array.isArray(res?.images) ? res.images : [];
  }

  async function uploadSamples(files: File[]): Promise<ScannedSampleImage[]> {
    if (files.length === 0) return [];
    const formData = new FormData();
    for (const file of files) {
      formData.append('files', file, file.name || 'sample.png');
    }

    const token = getApiAuthToken();
    const headers: Record<string, string> = {};
    if (token) headers.Authorization = `Bearer ${token}`;

    const response = await fetch(`${resolveApiBaseUrl()}/unsupervised/samples/upload`, {
      method: 'POST',
      headers,
      body: formData,
      signal: getApiSessionSignal(),
    });
    if (!response.ok) {
      const text = await response.text().catch(() => '');
      let message = `样本上传失败 (HTTP ${response.status})`;
      try {
        const parsed = JSON.parse(text) as Record<string, unknown>;
        if (typeof parsed.error === 'string' && parsed.error.trim()) message = parsed.error;
      } catch {
        // fallback message
      }
      throw new ApiError(message, { status: response.status });
    }
    const payload = (await response.json()) as { images?: ScannedSampleImage[] };
    return Array.isArray(payload?.images) ? payload.images : [];
  }

  async function startTraining(
    request: UnsupervisedTrainRequest,
    onCompleted?: (job: UnsupervisedJobStatus) => void
  ): Promise<UnsupervisedJobStatus> {
    stopPolling();
    const job = await apiClient.post<UnsupervisedJobStatus>('/unsupervised/jobs', request);
    activeJob.value = job;
    schedulePoll(job.jobId, onCompleted);
    return job;
  }

  function schedulePoll(jobId: string, onCompleted?: (job: UnsupervisedJobStatus) => void): void {
    stopPolling();
    pollTimer = setTimeout(() => {
      void refreshJobOnce(jobId, onCompleted);
    }, 600);
  }

  async function refreshJobOnce(
    jobId: string,
    onCompleted?: (job: UnsupervisedJobStatus) => void
  ): Promise<UnsupervisedJobStatus | null> {
    try {
      const status = await apiClient.get<UnsupervisedJobStatus>(
        `/unsupervised/jobs/${encodeURIComponent(jobId)}`
      );
      activeJob.value = status;
      if (status.status === 'queued' || status.status === 'running') {
        schedulePoll(jobId, onCompleted);
        return status;
      }
      stopPolling();
      if (status.status === 'completed' && status.model) {
        await loadModels();
        selectedModelId.value = status.model.id;
        lastEvaluation.value = status.initialEvaluation ?? null;
      }
      onCompleted?.(status);
      return status;
    } catch {
      stopPolling();
      return null;
    }
  }

  async function resumeActiveJobPolling(
    onCompleted?: (job: UnsupervisedJobStatus) => void
  ): Promise<UnsupervisedJobStatus | null> {
    const job = activeJob.value;
    if (!job || (job.status !== 'queued' && job.status !== 'running')) {
      return null;
    }
    return refreshJobOnce(job.jobId, onCompleted);
  }

  async function cancelActiveJob(): Promise<void> {
    const jobId = activeJob.value?.jobId;
    if (!jobId) return;
    await apiClient.post(`/unsupervised/jobs/${encodeURIComponent(jobId)}/cancel`);
  }

  async function evaluateModel(
    modelId: string,
    payload: {
      okImagePaths: string[];
      ngImagePaths: string[];
      threshold?: number;
      includePreviews?: boolean;
      persistSummary?: boolean;
    }
  ): Promise<UnsupervisedEvaluateResponse> {
    evaluating.value = true;
    try {
      const res = await apiClient.post<UnsupervisedEvaluateResponse>(
        `/unsupervised/models/${encodeURIComponent(modelId)}/evaluate`,
        payload
      );
      lastEvaluation.value = res;
      await loadModels();
      return res;
    } finally {
      evaluating.value = false;
    }
  }

  async function updateModel(
    modelId: string,
    patch: { name?: string; description?: string; activeThreshold?: number }
  ): Promise<UnsupervisedModelRecord> {
    const updated = await apiClient.put<UnsupervisedModelRecord>(
      `/unsupervised/models/${encodeURIComponent(modelId)}`,
      patch
    );
    const idx = models.value.findIndex((m) => m.id === modelId);
    if (idx >= 0) models.value[idx] = updated;
    else models.value.unshift(updated);
    return updated;
  }

  async function deleteModel(modelId: string): Promise<void> {
    await apiClient.delete(`/unsupervised/models/${encodeURIComponent(modelId)}`);
    models.value = models.value.filter((m) => m.id !== modelId);
    if (selectedModelId.value === modelId) {
      selectedModelId.value = models.value[0]?.id ?? null;
      lastEvaluation.value = null;
    }
  }

  async function applyModelToCanvas(
    model: UnsupervisedModelRecord,
    options: { mode?: 'update_or_append' | 'append_new'; sampleImagePath?: string | null } = {}
  ): Promise<{ projectId: string; result: BuildUnsupervisedFlowResult }> {
    const workspace = useWorkspaceStore();
    const projectsStore = useProjectsStore();
    const stepOpts = captureApiSessionSnapshot();
    applyingModelId.value = model.id;

    try {
      if (workspace.operators.length === 0) {
        await workspace.fetchOperatorLibrary();
      }

      const currentProject = workspace.currentProject;
      if (currentProject) {
        const expectedRevision = workspace.persistenceRevision;
        const built = buildFlowWithUnsupervisedModel({
          baseFlow: currentProject.flow,
          model,
          operatorMap: workspace.operatorMap,
          mode: options.mode ?? 'update_or_append',
          sampleImagePath: options.sampleImagePath,
        });

        const savedRaw = await apiClient.put<Record<string, unknown>>(
          `/projects/${currentProject.id}/flow`,
          toUpdateFlowRequest(built.flow, expectedRevision),
          stepOpts
        );
        const nextRev =
          readPersistenceRevision(savedRaw) ??
          readPersistenceRevision(currentProject as unknown as Record<string, unknown>);
        const nextFlow =
          (savedRaw?.flow as ProjectFlowData | undefined) ??
          (savedRaw?.Flow as ProjectFlowData | undefined) ??
          built.flow;

        const detail: ProjectDetail = {
          ...currentProject,
          modifiedAt: String(savedRaw?.modifiedAt ?? savedRaw?.ModifiedAt ?? new Date().toISOString()),
          ...(nextRev !== null ? { persistenceRevision: nextRev } : {}),
          flow: nextFlow,
        };
        workspace.discardUnsavedChanges();
        workspace.syncCurrentProjectDetail(detail);
        projectsStore.upsertProjectSummary(detail);
        return { projectId: currentProject.id, result: built };
      }

      const built = buildFlowWithUnsupervisedModel({
        baseFlow: null,
        model,
        operatorMap: workspace.operatorMap,
        sampleImagePath: options.sampleImagePath,
      });
      const created = await projectsStore.createProject({
        name: `${model.name}_检测工程`,
        description: `基于无监督模型「${model.name}」自动创建的检测流程。`,
        flow: built.flow,
      });
      await workspace.openProject(created.id);
      return { projectId: created.id, result: built };
    } finally {
      if (applyingModelId.value === model.id) applyingModelId.value = null;
    }
  }

  return {
    models,
    loading,
    selectedModelId,
    selectedModel,
    activeJob,
    isTraining,
    evaluating,
    lastEvaluation,
    applyingModelId,
    stopPolling,
    reset,
    loadModels,
    scanFolder,
    uploadSamples,
    startTraining,
    resumeActiveJobPolling,
    cancelActiveJob,
    evaluateModel,
    updateModel,
    deleteModel,
    applyModelToCanvas,
  };
});
