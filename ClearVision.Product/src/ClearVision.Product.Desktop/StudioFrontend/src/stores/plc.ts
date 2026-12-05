import { defineStore } from 'pinia';
import { computed, ref } from 'vue';
import { apiClient, ApiError, isPersistenceConflictError } from '@/lib/apiClient';
import {
  clonePlcConfig,
  createDefaultPlcConfig,
  createEmptyPlcMapping,
  deriveSavedPlcProfileIds,
  getPlcProfileKey,
  normalizePlcConfig,
  normalizePlcProtocol,
  normalizePlcValidationIssues,
  sanitizePlcMappingsForSave,
  type PlcAddressMapping,
  type PlcCommunicationConfig,
  type PlcCommunicationProfile,
  type PlcConnectionStatus,
  type PlcConnectionTestResult,
  type PlcProtocol,
  type PlcSettingsResponse,
  type PlcSettingsUpdateRequest,
  type PlcTestConnectionRequest,
  type PlcTestConnectionResponse,
  type PlcValidationIssue,
  type S7CommunicationProfile,
} from '@/types/plc';

function readOptionalRevision(source: Record<string, unknown> | null | undefined): number | null {
  if (!source) return null;
  const raw = source.actualRevision ?? source.ActualRevision ?? source.revision ?? source.Revision;
  if (raw === null || raw === undefined || raw === '') return null;
  const parsed = Number(raw);
  return Number.isFinite(parsed) ? parsed : null;
}

export const usePlcStore = defineStore('plc', () => {
  const config = ref<PlcCommunicationConfig>(createDefaultPlcConfig());
  const savedConfig = ref<PlcCommunicationConfig | null>(null);
  const revision = ref<number | null>(null);
  const savedProfileIds = ref<PlcProtocol[]>([]);
  const loaded = ref(false);
  const loading = ref(false);
  const saving = ref(false);
  const testing = ref(false);
  const dirty = ref(false);
  const conflictRevision = ref<number | null>(null);
  const validationErrors = ref<PlcValidationIssue[]>([]);
  const connectionStatus = ref<PlcConnectionStatus>('idle');
  const lastTestResult = ref<PlcConnectionTestResult | null>(null);

  const activeProtocol = computed<PlcProtocol>(() => config.value.activeProtocol);
  const activeProfile = computed<PlcCommunicationProfile | S7CommunicationProfile>(
    () => config.value[getPlcProfileKey(config.value.activeProtocol)]
  );
  const isActiveProfileSaved = computed(() => savedProfileIds.value.includes(config.value.activeProtocol));
  const canTestActiveProfile = computed(
    () => loaded.value && !dirty.value && isActiveProfileSaved.value
  );

  function syncDirty(): void {
    dirty.value = !savedConfig.value || JSON.stringify(config.value) !== JSON.stringify(savedConfig.value);
  }

  function applyAuthoritativeSettings(settings: PlcCommunicationConfig, nextRev: number | null): void {
    config.value = clonePlcConfig(settings);
    savedConfig.value = clonePlcConfig(settings);
    revision.value = nextRev;
    savedProfileIds.value = deriveSavedPlcProfileIds(settings);
    loaded.value = true;
    dirty.value = false;
    conflictRevision.value = null;
    validationErrors.value = [];
  }

  async function loadSettings(): Promise<PlcCommunicationConfig> {
    loading.value = true;
    try {
      const response = await apiClient.get<PlcSettingsResponse>('/plc/settings');
      const normalized = normalizePlcConfig(response?.settings ?? response);
      const nextRevision = readOptionalRevision(response as unknown as Record<string, unknown>);
      applyAuthoritativeSettings(normalized, nextRevision);
      return normalized;
    } finally {
      loading.value = false;
    }
  }

  async function saveSettings(): Promise<{
    settings: PlcCommunicationConfig;
    revision: number | null;
    message: string;
    noOp: boolean;
  }> {
    if (revision.value === null) {
      throw new ApiError('尚未获取当前配置版本号，请先刷新配置。', {
        status: 422,
        code: 'APP_CONFIG_EXPECTED_REVISION_REQUIRED',
      });
    }
    saving.value = true;
    validationErrors.value = [];
    try {
      const payload: PlcSettingsUpdateRequest = {
        activeProtocol: config.value.activeProtocol,
        heartbeatIntervalMs: config.value.heartbeatIntervalMs,
        s7: {
          ...config.value.s7,
          ipAddress: config.value.s7.ipAddress.trim(),
          cpuType: config.value.s7.cpuType.trim() || 'S7-1200',
          mappings: sanitizePlcMappingsForSave(config.value.s7.mappings),
        },
        mc: {
          ...config.value.mc,
          ipAddress: config.value.mc.ipAddress.trim(),
          mappings: sanitizePlcMappingsForSave(config.value.mc.mappings),
        },
        fins: {
          ...config.value.fins,
          ipAddress: config.value.fins.ipAddress.trim(),
          mappings: sanitizePlcMappingsForSave(config.value.fins.mappings),
        },
        expectedRevision: revision.value,
      };

      const response = await apiClient.put<PlcSettingsResponse>('/plc/settings', payload);
      const normalized = normalizePlcConfig(response?.settings ?? payload);
      const nextRevision = readOptionalRevision(response as unknown as Record<string, unknown>) ?? revision.value;
      applyAuthoritativeSettings(normalized, nextRevision);
      return {
        settings: normalized,
        revision: nextRevision,
        message: response?.message || (response?.noOp ? 'PLC 配置未发生变化。' : 'PLC 配置已保存。'),
        noOp: Boolean(response?.noOp),
      };
    } catch (error) {
      if (isPersistenceConflictError(error) && error instanceof ApiError) {
        conflictRevision.value = readOptionalRevision(error.payload) ?? revision.value;
      } else if (error instanceof ApiError && error.status === 422) {
        validationErrors.value = normalizePlcValidationIssues(error.payload?.errors, config.value.activeProtocol);
      }
      throw error;
    } finally {
      saving.value = false;
    }
  }

  async function testConnection(profileId: string): Promise<PlcConnectionTestResult> {
    const trimmedId = String(profileId ?? '').trim();
    const requestBody: PlcTestConnectionRequest = { profileId: trimmedId };
    const startedAt = typeof performance !== 'undefined' ? performance.now() : Date.now();
    testing.value = true;
    connectionStatus.value = 'testing';
    try {
      const response = await apiClient.post<PlcTestConnectionResponse>('/plc/test-connection', requestBody);
      const elapsed = Math.max(
        0,
        Math.round((typeof performance !== 'undefined' ? performance.now() : Date.now()) - startedAt)
      );
      const ok = Boolean(response?.success);
      const result: PlcConnectionTestResult = {
        profileId: trimmedId,
        protocol: normalizePlcProtocol(String(response?.protocol ?? trimmedId)),
        success: ok,
        message: String(response?.message ?? (ok ? '连接成功。' : '连接失败。')),
        durationMs: elapsed,
        testedAt: new Date().toISOString(),
      };
      connectionStatus.value = ok ? 'connected' : 'failed';
      lastTestResult.value = result;
      return result;
    } catch (error) {
      connectionStatus.value = 'failed';
      throw error;
    } finally {
      testing.value = false;
    }
  }

  function setActiveProtocol(protocol: PlcProtocol): void {
    config.value.activeProtocol = normalizePlcProtocol(protocol);
    validationErrors.value = [];
    connectionStatus.value = 'idle';
    syncDirty();
  }

  function updateHeartbeatInterval(heartbeatIntervalMs: number): void {
    config.value.heartbeatIntervalMs = heartbeatIntervalMs;
    syncDirty();
  }

  function updateActiveProfile(patch: Partial<S7CommunicationProfile>): void {
    const key = getPlcProfileKey(config.value.activeProtocol);
    if (key === 's7') {
      config.value.s7 = { ...config.value.s7, ...patch };
    } else {
      const { ipAddress, port, mappings } = patch;
      config.value[key] = {
        ...config.value[key],
        ...(ipAddress !== undefined ? { ipAddress } : {}),
        ...(port !== undefined ? { port } : {}),
        ...(mappings !== undefined ? { mappings } : {}),
      };
    }
    syncDirty();
  }

  function addMapping(initial?: Partial<PlcAddressMapping>): void {
    config.value[getPlcProfileKey(config.value.activeProtocol)].mappings.push({
      ...createEmptyPlcMapping(),
      ...initial,
    });
    syncDirty();
  }

  function updateMapping(index: number, patch: Partial<PlcAddressMapping>): void {
    const mappings = config.value[getPlcProfileKey(config.value.activeProtocol)].mappings;
    if (index < 0 || index >= mappings.length) return;
    mappings[index] = { ...mappings[index]!, ...patch };
    syncDirty();
  }

  function removeMapping(index: number): void {
    const mappings = config.value[getPlcProfileKey(config.value.activeProtocol)].mappings;
    if (index < 0 || index >= mappings.length) return;
    mappings.splice(index, 1);
    syncDirty();
  }

  function discardChanges(): void {
    if (!savedConfig.value) return;
    config.value = clonePlcConfig(savedConfig.value);
    dirty.value = false;
    conflictRevision.value = null;
    validationErrors.value = [];
  }

  function reset(): void {
    config.value = createDefaultPlcConfig();
    savedConfig.value = null;
    revision.value = null;
    savedProfileIds.value = [];
    loaded.value = false;
    loading.value = false;
    saving.value = false;
    testing.value = false;
    dirty.value = false;
    conflictRevision.value = null;
    validationErrors.value = [];
    connectionStatus.value = 'idle';
    lastTestResult.value = null;
  }

  return {
    config,
    savedConfig,
    revision,
    savedProfileIds,
    loaded,
    loading,
    saving,
    testing,
    dirty,
    conflictRevision,
    validationErrors,
    connectionStatus,
    lastTestResult,
    activeProtocol,
    activeProfile,
    isActiveProfileSaved,
    canTestActiveProfile,
    loadSettings,
    saveSettings,
    testConnection,
    setActiveProtocol,
    updateHeartbeatInterval,
    updateActiveProfile,
    addMapping,
    updateMapping,
    removeMapping,
    discardChanges,
    reset,
  };
});
