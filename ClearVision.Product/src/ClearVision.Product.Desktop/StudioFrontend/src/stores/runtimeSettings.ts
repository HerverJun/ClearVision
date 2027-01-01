import { defineStore } from 'pinia';
import { computed, ref } from 'vue';
import { apiClient, ApiError, isPersistenceConflictError } from '@/lib/apiClient';
import {
  cloneRuntimeSettings,
  createDefaultRuntimeSettings,
  normalizeRuntimeSettings,
  normalizeRuntimeValidationIssues,
  type AppSettingsResponse,
  type RuntimeDegradedInfo,
  type RuntimeSettingsDto,
  type RuntimeSettingsSaveResult,
  type RuntimeSettingsUpdateRequest,
  type RuntimeSettingsUpdateResponse,
  type RuntimeValidationIssue,
} from '@/types/runtimeSettings';

function asRecord(value: unknown): Record<string, unknown> | null {
  return value && typeof value === 'object' ? (value as Record<string, unknown>) : null;
}

function readOptionalRevision(source: Record<string, unknown> | null | undefined): number | null {
  if (!source) return null;
  const raw = source.actualRevision ?? source.ActualRevision ?? source.revision ?? source.Revision;
  if (raw === null || raw === undefined || raw === '') return null;
  const parsed = Number(raw);
  return Number.isFinite(parsed) ? parsed : null;
}

export const useRuntimeSettingsStore = defineStore('runtimeSettings', () => {
  const config = ref<RuntimeSettingsDto>(createDefaultRuntimeSettings());
  const savedConfig = ref<RuntimeSettingsDto | null>(null);
  const revision = ref<number | null>(null);
  const safeSubset = ref(false);
  const degradedDetail = ref<RuntimeDegradedInfo | null>(null);
  const loaded = ref(false);
  const loading = ref(false);
  const saving = ref(false);
  const dirty = ref(false);
  const conflictRevision = ref<number | null>(null);
  const validationErrors = ref<RuntimeValidationIssue[]>([]);
  const degraded = computed(() => degradedDetail.value !== null);

  function syncDirty(): void {
    dirty.value = !savedConfig.value || JSON.stringify(config.value) !== JSON.stringify(savedConfig.value);
  }

  function clearTransientErrors(): void {
    dirty.value = false;
    conflictRevision.value = null;
    validationErrors.value = [];
  }

  function applyAuthoritativeSettings(settings: RuntimeSettingsDto, nextRevision: number | null): void {
    config.value = cloneRuntimeSettings(settings);
    savedConfig.value = cloneRuntimeSettings(settings);
    revision.value = nextRevision;
    safeSubset.value = false;
    degradedDetail.value = null;
    loaded.value = true;
    clearTransientErrors();
  }

  function applyDegradedError(error: ApiError, hydrateLastGood: boolean): void {
    const payload = error.payload;
    degradedDetail.value = {
      message: error.message,
      configStatus: String(payload?.configStatus ?? '').trim(),
      hasLastGood: Boolean(payload?.hasLastGood),
    };
    if (!hydrateLastGood) return;

    loaded.value = false;
    clearTransientErrors();
    const lastGood = asRecord(payload?.lastGood);
    const nextRevision = readOptionalRevision(payload) ?? readOptionalRevision(lastGood);
    if (nextRevision !== null) revision.value = nextRevision;
    if (!lastGood) return;

    if (Boolean(lastGood.safeSubset)) {
      safeSubset.value = true;
      config.value = createDefaultRuntimeSettings();
      savedConfig.value = null;
    } else if (lastGood.runtime !== undefined || lastGood.Runtime !== undefined) {
      const normalized = normalizeRuntimeSettings(lastGood.runtime ?? lastGood.Runtime);
      config.value = cloneRuntimeSettings(normalized);
      savedConfig.value = cloneRuntimeSettings(normalized);
      safeSubset.value = false;
    }
  }

  async function loadSettings(): Promise<RuntimeSettingsDto | null> {
    loading.value = true;
    try {
      const response = await apiClient.get<AppSettingsResponse>('/settings');
      const nextRevision = readOptionalRevision(asRecord(response));
      if (Boolean(response?.safeSubset)) {
        config.value = createDefaultRuntimeSettings();
        savedConfig.value = null;
        revision.value = nextRevision;
        safeSubset.value = true;
        degradedDetail.value = null;
        loaded.value = true;
        clearTransientErrors();
        return null;
      }
      const normalized = normalizeRuntimeSettings(response?.runtime ?? response?.Runtime);
      applyAuthoritativeSettings(normalized, nextRevision);
      return normalized;
    } catch (error) {
      if (error instanceof ApiError && (error.status === 503 || error.payload?.degraded === true)) {
        applyDegradedError(error, true);
      }
      throw error;
    } finally {
      loading.value = false;
    }
  }

  async function saveSettings(): Promise<RuntimeSettingsSaveResult> {
    if (revision.value === null) {
      throw new ApiError('尚未获取当前配置版本号，请先刷新配置。', {
        status: 422,
        code: 'APP_CONFIG_EXPECTED_REVISION_REQUIRED',
      });
    }
    saving.value = true;
    validationErrors.value = [];
    try {
      const payload: RuntimeSettingsUpdateRequest = {
        saveScope: 'runtime',
        expectedRevision: revision.value,
        runtime: {
          autoRun: Boolean(config.value.autoRun),
          autoRunProjectId: config.value.autoRunProjectId?.trim() || null,
          autoRunCameraId: config.value.autoRunCameraId?.trim() || null,
          stopOnConsecutiveNg: config.value.stopOnConsecutiveNg,
          missingMaterialTimeoutSeconds: config.value.missingMaterialTimeoutSeconds,
          applyProtectionRules: Boolean(config.value.applyProtectionRules),
          consecutiveFailureStopThreshold: config.value.consecutiveFailureStopThreshold,
          protectionStopPlcProfileId: config.value.protectionStopPlcProfileId?.trim() || null,
          protectionStopPlcAddress: config.value.protectionStopPlcAddress?.trim() || null,
          protectionStopPlcValue: config.value.protectionStopPlcValue?.trim() || null,
        },
      };
      const response = await apiClient.put<RuntimeSettingsUpdateResponse>('/settings', payload);
      const responseConfig = response?.config ?? response?.Config;
      const normalized = normalizeRuntimeSettings(
        responseConfig?.runtime ?? responseConfig?.Runtime ?? payload.runtime
      );
      const nextRevision =
        readOptionalRevision(asRecord(response)) ??
        readOptionalRevision(asRecord(responseConfig)) ??
        revision.value;

      applyAuthoritativeSettings(normalized, nextRevision);
      const noOp = Boolean(response?.noOp);
      const message =
        response?.message ??
        response?.Message ??
        (noOp ? '运行保护配置未发生变化。' : '运行保护配置已保存。');
      return { settings: normalized, revision: nextRevision, message, noOp };
    } catch (error) {
      if (isPersistenceConflictError(error) && error instanceof ApiError) {
        conflictRevision.value = readOptionalRevision(error.payload) ?? revision.value;
      } else if (error instanceof ApiError && error.status === 422) {
        validationErrors.value = normalizeRuntimeValidationIssues(error.payload?.errors);
      } else if (error instanceof ApiError && (error.status === 503 || error.payload?.degraded === true)) {
        applyDegradedError(error, false);
      }
      throw error;
    } finally {
      saving.value = false;
    }
  }

  function updateConfig(patch: Partial<RuntimeSettingsDto>): void {
    config.value = { ...config.value, ...patch };
    syncDirty();
  }

  function discardChanges(): void {
    if (!savedConfig.value) return;
    config.value = cloneRuntimeSettings(savedConfig.value);
    clearTransientErrors();
  }

  function reset(): void {
    config.value = createDefaultRuntimeSettings();
    savedConfig.value = null;
    revision.value = null;
    safeSubset.value = false;
    degradedDetail.value = null;
    loaded.value = false;
    loading.value = false;
    saving.value = false;
    clearTransientErrors();
  }

  return {
    config, savedConfig, revision, safeSubset, degraded, degradedDetail,
    loaded, loading, saving, dirty, conflictRevision, validationErrors,
    loadSettings, saveSettings, updateConfig, discardChanges, reset,
  };
});
