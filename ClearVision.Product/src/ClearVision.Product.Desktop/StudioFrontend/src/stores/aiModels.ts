import { computed, ref } from 'vue';
import { defineStore } from 'pinia';
import { apiClient, isStaleSessionError } from '@/lib/apiClient';
import {
  createNewAiModelPayload, formatAiSettingsError, groupAiModelsByProvider,
  normalizeAiReasoningSupport, resolveEffectiveRoleModels,
} from '@/lib/aiSettingsModel';
import type {
  AiBatchAddModelsRequest, AiBatchAddModelsResponse, AiDiscoverConnectionSnapshot,
  AiDiscoverModelsRequest, AiDiscoverModelsResponse, AiEndpointPreviewRequest,
  AiEndpointPreviewResponse, AiModelActionResponse, AiModelCreateRequest,
  AiModelCreateResponse, AiModelItem, AiModelUpdateRequest, AiPersistenceHealth,
  AiProviderSummary, AiReasoningSupportRequest, AiReasoningSupportResponse,
  AiTestConnectionResult,
} from '@/types/aiModels';

export const useAiModelsStore = defineStore('aiModels', () => {
  const models = ref<AiModelItem[]>([]);
  const providers = ref<AiProviderSummary[]>([]);
  const persistenceHealth = ref<AiPersistenceHealth | null>(null);
  const persistenceHealthError = ref<unknown | null>(null);
  const listSyncError = ref<string | null>(null);
  const selectedModelId = ref<string | null>(null);

  const loading = ref(false);
  const mutating = ref(false);
  const testingModelId = ref<string | null>(null);
  const discovering = ref(false);
  const batchAdding = ref(false);

  const lastTestResultById = ref<Record<string, AiTestConnectionResult>>({});
  const discoverResult = ref<AiDiscoverModelsResponse | null>(null);
  const discoverResultSource = ref<AiDiscoverConnectionSnapshot | null>(null);
  const endpointPreview = ref<AiEndpointPreviewResponse | null>(null);
  const reasoningSupportPreview = ref<AiReasoningSupportResponse | null>(null);
  let discoverSeq = 0;
  let endpointPreviewSeq = 0;
  let reasoningSupportSeq = 0;

  const selectedModel = computed<AiModelItem | null>(
    () => models.value.find((item) => item.id === selectedModelId.value) ?? null
  );
  const effectiveRoles = computed(() => resolveEffectiveRoleModels(models.value));
  const providerGroups = computed(() => groupAiModelsByProvider(models.value, providers.value));
  const isPersistenceDegraded = computed(
    () => Boolean(persistenceHealth.value?.degraded) || persistenceHealthError.value !== null
  );

  function clearPreviews(): void {
    endpointPreviewSeq += 1;
    reasoningSupportSeq += 1;
    endpointPreview.value = null;
    reasoningSupportPreview.value = null;
  }

  function selectModel(id: string | null): void {
    selectedModelId.value = id;
    clearPreviews();
  }

  function reconcileSelection(preferredId: string | null, preserveSelection: boolean): void {
    if (preferredId && models.value.some((item) => item.id === preferredId)) {
      selectedModelId.value = preferredId;
      return;
    }
    if (preserveSelection && selectedModelId.value && models.value.some((item) => item.id === selectedModelId.value)) {
      return;
    }
    selectedModelId.value = models.value.find((item) => item.isActive)?.id ?? models.value[0]?.id ?? null;
  }

  async function loadAll(
    isAdmin: boolean,
    options: { preserveSelection?: boolean; selectId?: string | null } = {}
  ): Promise<void> {
    loading.value = true;
    try {
      if (!isAdmin) {
        const list = await apiClient.get<AiModelItem[]>('/ai/models');
        models.value = Array.isArray(list) ? list : [];
        providers.value = [];
        persistenceHealth.value = null;
        persistenceHealthError.value = null;
        listSyncError.value = null;
        reconcileSelection(options.selectId ?? null, options.preserveSelection !== false);
        return;
      }

      const [modelsRes, providersRes, healthRes] = await Promise.allSettled([
        apiClient.get<AiModelItem[]>('/ai/models'),
        apiClient.get<AiProviderSummary[]>('/ai/providers'),
        apiClient.get<AiPersistenceHealth>('/ai/persistence-health'),
      ]);

      for (const item of [modelsRes, providersRes, healthRes]) {
        if (item.status === 'rejected' && isStaleSessionError(item.reason)) throw item.reason;
      }
      if (modelsRes.status === 'rejected') throw modelsRes.reason;

      models.value = Array.isArray(modelsRes.value) ? modelsRes.value : [];
      if (providersRes.status === 'fulfilled') {
        providers.value = Array.isArray(providersRes.value) ? providersRes.value : [];
        listSyncError.value = null;
      } else {
        listSyncError.value = formatAiSettingsError(providersRes.reason, '刷新服务商列表失败');
      }

      if (healthRes.status === 'fulfilled') {
        persistenceHealth.value = healthRes.value ?? null;
        persistenceHealthError.value = null;
      } else {
        persistenceHealth.value = null;
        persistenceHealthError.value = healthRes.reason;
      }
      reconcileSelection(options.selectId ?? null, options.preserveSelection !== false);
    } finally {
      loading.value = false;
    }
  }

  async function syncListAfterWrite(options: { preserveSelection?: boolean; selectId?: string | null }): Promise<void> {
    try {
      await loadAll(true, options);
    } catch (err) {
      if (isStaleSessionError(err)) throw err;
      listSyncError.value = formatAiSettingsError(err, '刷新模型列表失败');
    }
  }

  async function runMutation<T>(
    task: () => Promise<T>,
    afterRefresh?: (res: T) => { preserveSelection?: boolean; selectId?: string | null; clearPreviews?: boolean; clearReasoningOnSync?: boolean }
  ): Promise<T> {
    mutating.value = true;
    try {
      const res = await task();
      const opts = afterRefresh?.(res) ?? { preserveSelection: true };
      await syncListAfterWrite({ preserveSelection: opts.preserveSelection, selectId: opts.selectId });
      if (opts.clearPreviews) {
        clearPreviews();
      } else if (opts.clearReasoningOnSync && !listSyncError.value) {
        reasoningSupportSeq += 1;
        reasoningSupportPreview.value = null;
      }
      return res;
    } finally {
      mutating.value = false;
    }
  }

  const createModel = (payload: AiModelCreateRequest = createNewAiModelPayload()) =>
    runMutation(
      () => apiClient.post<AiModelCreateResponse>('/ai/models', payload),
      (created) => ({ selectId: created.id, preserveSelection: false, clearPreviews: true })
    );

  const updateModel = (id: string, payload: AiModelUpdateRequest) =>
    runMutation(
      () => apiClient.put<AiModelActionResponse>(`/ai/models/${encodeURIComponent(id)}`, payload),
      () => ({ selectId: id, preserveSelection: true, clearReasoningOnSync: true })
    );

  const deleteModel = (id: string) => {
    const wasSelected = selectedModelId.value === id;
    return runMutation(
      () => apiClient.delete<AiModelActionResponse>(`/ai/models/${encodeURIComponent(id)}`),
      () => ({ preserveSelection: !wasSelected, clearPreviews: wasSelected })
    );
  };

  const activateModel = (id: string) =>
    runMutation(() => apiClient.post<AiModelActionResponse>(`/ai/models/${encodeURIComponent(id)}/activate`, {}));

  const setDefaultPlanner = (id: string) =>
    runMutation(() => apiClient.post<AiModelActionResponse>(`/ai/models/${encodeURIComponent(id)}/default-planner`, {}));

  const setDefaultShadowEval = (id: string) =>
    runMutation(() => apiClient.post<AiModelActionResponse>(`/ai/models/${encodeURIComponent(id)}/default-shadow-eval`, {}));

  async function testModel(id: string): Promise<AiTestConnectionResult> {
    testingModelId.value = id;
    try {
      const res = await apiClient.post<AiTestConnectionResult>(`/ai/models/${encodeURIComponent(id)}/test`, {});
      lastTestResultById.value = { ...lastTestResultById.value, [id]: res };
      await syncListAfterWrite({ preserveSelection: true });
      return res;
    } finally {
      if (testingModelId.value === id) testingModelId.value = null;
    }
  }

  async function discoverProviderModels(request: AiDiscoverModelsRequest): Promise<AiDiscoverModelsResponse> {
    const seq = ++discoverSeq;
    const source: AiDiscoverConnectionSnapshot = {
      provider: request.provider ?? '',
      protocol: request.protocol ?? '',
      baseUrl: request.baseUrl ?? '',
      authMode: request.authMode ?? '',
      authHeaderName: request.authHeaderName ?? '',
    };
    discovering.value = true;
    try {
      const res = await apiClient.post<AiDiscoverModelsResponse>('/ai/providers/discover', request);
      if (seq === discoverSeq) {
        discoverResult.value = res;
        discoverResultSource.value = res?.ok ? source : null;
      }
      return res;
    } catch (err) {
      if (seq === discoverSeq) {
        discoverResult.value = null;
        discoverResultSource.value = null;
      }
      throw err;
    } finally {
      if (seq === discoverSeq) discovering.value = false;
    }
  }

  async function batchAddProviderModels(
    providerId: string,
    request: AiBatchAddModelsRequest
  ): Promise<AiBatchAddModelsResponse> {
    batchAdding.value = true;
    try {
      const res = await apiClient.post<AiBatchAddModelsResponse>(
        `/ai/providers/${encodeURIComponent(providerId)}/models/batch`,
        request
      );
      await syncListAfterWrite({ preserveSelection: true });
      return res;
    } finally {
      batchAdding.value = false;
    }
  }

  async function previewEndpoint(
    request: AiEndpointPreviewRequest,
    options: { signal?: AbortSignal; targetModelId?: string | null } = {}
  ): Promise<AiEndpointPreviewResponse> {
    const seq = ++endpointPreviewSeq;
    const expectedModelId = options.targetModelId !== undefined ? options.targetModelId : selectedModelId.value;
    const res = await apiClient.post<AiEndpointPreviewResponse>(
      '/ai/endpoint-preview',
      request,
      options.signal ? { signal: options.signal } : undefined
    );
    if (seq === endpointPreviewSeq && selectedModelId.value === expectedModelId) {
      endpointPreview.value = res;
    }
    return res;
  }

  async function queryReasoningSupport(
    request: AiReasoningSupportRequest,
    options: { signal?: AbortSignal; targetModelId?: string | null } = {}
  ): Promise<AiReasoningSupportResponse> {
    const seq = ++reasoningSupportSeq;
    const expectedModelId = options.targetModelId !== undefined ? options.targetModelId : selectedModelId.value;
    const res = await apiClient.post<AiReasoningSupportResponse>(
      '/ai/reasoning-support',
      request,
      options.signal ? { signal: options.signal } : undefined
    );
    const normalized = normalizeAiReasoningSupport(res);
    if (seq === reasoningSupportSeq && selectedModelId.value === expectedModelId) {
      reasoningSupportPreview.value = normalized;
    }
    return normalized;
  }

  function invalidateEndpointPreview(): void {
    endpointPreviewSeq += 1;
  }

  function invalidateReasoningSupportPreview(): void {
    reasoningSupportSeq += 1;
  }

  function clearDiscoverResult(): void {
    discoverSeq += 1;
    discovering.value = false;
    discoverResult.value = null;
    discoverResultSource.value = null;
  }

  function reset(): void {
    models.value = [];
    providers.value = [];
    persistenceHealth.value = null;
    persistenceHealthError.value = null;
    listSyncError.value = null;
    selectedModelId.value = null;
    discoverSeq += 1;
    endpointPreviewSeq += 1;
    reasoningSupportSeq += 1;
    loading.value = false;
    mutating.value = false;
    testingModelId.value = null;
    discovering.value = false;
    batchAdding.value = false;
    lastTestResultById.value = {};
    discoverResult.value = null;
    discoverResultSource.value = null;
    endpointPreview.value = null;
    reasoningSupportPreview.value = null;
  }

  return {
    models, providers, persistenceHealth, persistenceHealthError, listSyncError, selectedModelId,
    selectedModel, effectiveRoles, providerGroups, isPersistenceDegraded,
    loading, mutating, testingModelId, discovering, batchAdding,
    lastTestResultById, discoverResult, discoverResultSource, endpointPreview, reasoningSupportPreview,
    selectModel, loadAll, createModel, updateModel, deleteModel,
    activateModel, setDefaultPlanner, setDefaultShadowEval, testModel,
    discoverProviderModels, batchAddProviderModels, previewEndpoint,
    queryReasoningSupport, invalidateEndpointPreview, invalidateReasoningSupportPreview,
    clearPreviews, clearDiscoverResult, reset,
  };
});
