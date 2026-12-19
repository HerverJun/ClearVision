import { computed, ref } from 'vue';
import { defineStore } from 'pinia';
import { apiClient, captureApiSessionSnapshot, type RequestOptions } from '@/lib/apiClient';
import { FALLBACK_CUSTOM_PROTOCOLS } from '@/lib/aiSettingsModel';
import type {
  AiBatchAddModelItem,
  AiBatchAddModelsResponse,
  AiCatalogResponse,
  AiDiscoverModelsRequest,
  AiDiscoverModelsResponse,
  AiModelItem,
  AiModelUpdateRequest,
  AiProviderSummary,
  AiProviderWriteRequest,
  AiRoleRouting,
  AiRoleRoutingUpdateRequest,
  AiTestConnectionResult,
} from '@/types/aiModels';

const EMPTY_ROUTING = (): AiRoleRouting => ({
  activeModelId: null,
});

export const useAiModelsStore = defineStore('aiModels', () => {
  const catalog = ref<AiCatalogResponse>({
    presets: [],
    customProtocols: [...FALLBACK_CUSTOM_PROTOCOLS],
  });
  const providers = ref<AiProviderSummary[]>([]);
  const models = ref<AiModelItem[]>([]);
  const routing = ref<AiRoleRouting>(EMPTY_ROUTING());
  const selectedProviderId = ref<string | null>(null);

  const loading = ref(false);
  const mutating = ref(false);
  const testingModelId = ref<string | null>(null);
  const discovering = ref(false);
  const lastTestResultById = ref<Record<string, AiTestConnectionResult>>({});

  const selectedProvider = computed<AiProviderSummary | null>(
    () => providers.value.find((p) => p.id === selectedProviderId.value) ?? null
  );

  const modelsForSelectedProvider = computed<AiModelItem[]>(() =>
    selectedProviderId.value
      ? models.value.filter((m) => m.providerId === selectedProviderId.value)
      : []
  );

  const enabledModels = computed<AiModelItem[]>(() =>
    models.value.filter((m) => m.isEnabled !== false)
  );

  function reconcileSelectedProvider(preferredId?: string | null): void {
    if (preferredId && providers.value.some((p) => p.id === preferredId)) {
      selectedProviderId.value = preferredId;
      return;
    }
    if (selectedProviderId.value && providers.value.some((p) => p.id === selectedProviderId.value)) {
      return;
    }
    const activeProviderId = models.value.find((m) => m.id === routing.value.activeModelId)?.providerId;
    if (activeProviderId && providers.value.some((p) => p.id === activeProviderId)) {
      selectedProviderId.value = activeProviderId;
      return;
    }
    selectedProviderId.value = providers.value[0]?.id ?? null;
  }

  async function loadAll(isAdmin: boolean, preferredProviderId?: string | null): Promise<void> {
    loading.value = true;
    try {
      if (!isAdmin) {
        const [modelList, routingRes] = await Promise.all([
          apiClient.get<AiModelItem[]>('/ai/models'),
          apiClient.get<AiRoleRouting>('/ai/routing'),
        ]);
        models.value = Array.isArray(modelList) ? modelList : [];
        providers.value = [];
        routing.value = routingRes ?? EMPTY_ROUTING();
        selectedProviderId.value = null;
        return;
      }

      const [catalogRes, providerList, modelList, routingRes] = await Promise.all([
        apiClient.get<AiCatalogResponse>('/ai/catalog'),
        apiClient.get<AiProviderSummary[]>('/ai/providers'),
        apiClient.get<AiModelItem[]>('/ai/models'),
        apiClient.get<AiRoleRouting>('/ai/routing'),
      ]);

      if (catalogRes && Array.isArray(catalogRes.presets)) {
        catalog.value = {
          presets: catalogRes.presets,
          customProtocols:
            Array.isArray(catalogRes.customProtocols) && catalogRes.customProtocols.length > 0
              ? catalogRes.customProtocols
              : [...FALLBACK_CUSTOM_PROTOCOLS],
        };
      }
      providers.value = Array.isArray(providerList) ? providerList : [];
      models.value = Array.isArray(modelList) ? modelList : [];
      routing.value = routingRes ?? EMPTY_ROUTING();
      reconcileSelectedProvider(preferredProviderId);
    } finally {
      loading.value = false;
    }
  }

  async function refreshAdminState(preferredProviderId?: string | null, requestOptions?: RequestOptions): Promise<void> {
    const [providerList, modelList, routingRes] = await Promise.all([
      apiClient.get<AiProviderSummary[]>('/ai/providers', requestOptions),
      apiClient.get<AiModelItem[]>('/ai/models', requestOptions),
      apiClient.get<AiRoleRouting>('/ai/routing', requestOptions),
    ]);
    providers.value = Array.isArray(providerList) ? providerList : [];
    models.value = Array.isArray(modelList) ? modelList : [];
    routing.value = routingRes ?? EMPTY_ROUTING();
    reconcileSelectedProvider(preferredProviderId);
  }

  async function runMutation<T>(task: () => Promise<T>, selectProvider?: (res: T) => string | null): Promise<T> {
    mutating.value = true;
    try {
      const res = await task();
      await refreshAdminState(selectProvider ? selectProvider(res) : undefined);
      return res;
    } finally {
      mutating.value = false;
    }
  }

  async function createProviderWithModels(
    payload: AiProviderWriteRequest,
    initialModels: AiBatchAddModelItem[] = []
  ): Promise<AiProviderSummary> {
    mutating.value = true;
    let createdId: string | null = null;
    const stepOpts = captureApiSessionSnapshot();
    try {
      const created = await apiClient.post<AiProviderSummary>('/ai/providers', payload, stepOpts);
      createdId = created.id;
      if (initialModels.length > 0) {
        await apiClient.post<AiBatchAddModelsResponse>(
          `/ai/providers/${encodeURIComponent(created.id)}/models/batch`,
          { models: initialModels },
          stepOpts
        );
      }
      await refreshAdminState(created.id, stepOpts);
      return created;
    } catch (err) {
      if (createdId) {
        try {
          await refreshAdminState(createdId, stepOpts);
        } catch {
          // 忽略二次同步错误，保留原始业务失败原因
        }
      }
      throw err;
    } finally {
      mutating.value = false;
    }
  }

  const updateProvider = (id: string, payload: AiProviderWriteRequest) =>
    runMutation(
      () => apiClient.put<AiProviderSummary>(`/ai/providers/${encodeURIComponent(id)}`, payload),
      () => id
    );

  const deleteProvider = (id: string) =>
    runMutation(
      () => apiClient.delete(`/ai/providers/${encodeURIComponent(id)}?cascade=true`),
      () => (selectedProviderId.value === id ? null : selectedProviderId.value)
    );

  const addModels = (providerId: string, items: AiBatchAddModelItem[], wireApi?: string | null) =>
    runMutation(
      () =>
        apiClient.post<AiBatchAddModelsResponse>(
          `/ai/providers/${encodeURIComponent(providerId)}/models/batch`,
          { ...(wireApi ? { wireApi } : {}), models: items }
        ),
      () => providerId
    );

  const updateModel = (id: string, payload: AiModelUpdateRequest) =>
    runMutation(() => apiClient.put(`/ai/models/${encodeURIComponent(id)}`, payload));

  const deleteModel = (id: string) =>
    runMutation(() => apiClient.delete(`/ai/models/${encodeURIComponent(id)}`));

  const updateRouting = (payload: AiRoleRoutingUpdateRequest) =>
    runMutation(() => apiClient.put<AiRoleRouting>('/ai/routing', payload));

  async function testModel(id: string): Promise<AiTestConnectionResult> {
    testingModelId.value = id;
    try {
      const res = await apiClient.post<AiTestConnectionResult>(`/ai/models/${encodeURIComponent(id)}/test`, {});
      lastTestResultById.value = { ...lastTestResultById.value, [id]: res };
      await refreshAdminState();
      return res;
    } finally {
      if (testingModelId.value === id) testingModelId.value = null;
    }
  }

  async function discoverModels(payload: AiDiscoverModelsRequest): Promise<AiDiscoverModelsResponse> {
    discovering.value = true;
    try {
      return await apiClient.post<AiDiscoverModelsResponse>('/ai/providers/discover', payload);
    } finally {
      discovering.value = false;
    }
  }

  function reset(): void {
    catalog.value = { presets: [], customProtocols: [...FALLBACK_CUSTOM_PROTOCOLS] };
    providers.value = [];
    models.value = [];
    routing.value = EMPTY_ROUTING();
    selectedProviderId.value = null;
    loading.value = false;
    mutating.value = false;
    testingModelId.value = null;
    discovering.value = false;
    lastTestResultById.value = {};
  }

  return {
    catalog,
    providers,
    models,
    routing,
    selectedProviderId,
    selectedProvider,
    modelsForSelectedProvider,
    enabledModels,
    loading,
    mutating,
    testingModelId,
    discovering,
    lastTestResultById,
    loadAll,
    createProviderWithModels,
    updateProvider,
    deleteProvider,
    addModels,
    updateModel,
    deleteModel,
    updateRouting,
    testModel,
    discoverModels,
    reset,
  };
});
