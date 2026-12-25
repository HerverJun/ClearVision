import { defineStore } from 'pinia';
import { computed, ref } from 'vue';
import { apiClient, ApiError, isPersistenceConflictError } from '@/lib/apiClient';
import { useAiModelsStore } from '@/stores/aiModels';
import { useAuthStore } from '@/stores/auth';
import { useCameraStore } from '@/stores/camera';
import { useCommunicationProfilesStore } from '@/stores/communicationProfiles';
import { useRuntimeSettingsStore } from '@/stores/runtimeSettings';
import { useStorageSettingsStore } from '@/stores/storageSettings';
import { useUsersStore } from '@/stores/users';
import {
  createDefaultGeneralSettings,
  extractGeneralSettingsDraft,
  normalizeGeneralSettings,
  readSettingsRevision,
  type GeneralSettingsConfig,
  type GeneralSettingsDraft,
  type GeneralSettingsResponse,
  type ResetSettingsPayload,
  type ResetSettingsResponse,
  type ResetSettingsResult,
  type SaveGeneralSettingsPayload,
  type SaveGeneralSettingsResponse,
  type SaveGeneralSettingsResult,
} from '@/types/generalSettings';

export function isCameraRuntimeConflictError(error: unknown): error is ApiError {
  return (
    error instanceof ApiError &&
    error.status === 409 &&
    error.code.trim().toUpperCase() === 'CAMERA_RUNTIME_CONFLICT'
  );
}

export const useGeneralSettingsStore = defineStore('generalSettings', () => {
  const config = ref<GeneralSettingsConfig>(createDefaultGeneralSettings());
  const draft = ref<GeneralSettingsDraft>(extractGeneralSettingsDraft(config.value));
  const revision = ref<number | null>(null);
  const safeSubset = ref(false);
  const loaded = ref(false);
  const loading = ref(false);
  const saving = ref(false);
  const resetting = ref(false);
  const conflictRevision = ref<number | null>(null);
  let stateVersion = 0;
  let activeLoadSeq = 0;

  const dirty = computed(
    () => loaded.value && draft.value.softwareTitle !== config.value.softwareTitle
  );

  function requireRevision(): number {
    if (revision.value === null) {
      throw new ApiError('尚未获取当前配置版本号，请先刷新配置。', {
        status: 422,
        code: 'APP_CONFIG_EXPECTED_REVISION_REQUIRED',
      });
    }
    return revision.value;
  }

  function applySoftwareTitle(title: string): void {
    const trimmed = title.trim();
    if (typeof document !== 'undefined') {
      document.title = trimmed || 'ClearVision Studio';
    }
  }

  function syncAuthPasswordPolicy(rawMinLen: unknown, fallback?: number): void {
    const auth = useAuthStore();
    if (!auth.user) return;
    const parsed = Number(rawMinLen);
    const minimumLength = Number.isInteger(parsed) && parsed > 0 ? parsed : fallback;
    if (minimumLength === undefined) return;
    auth.user = {
      ...auth.user,
      passwordPolicy: { minimumLength },
    };
  }

  function invalidateDependentSettingsStores(): void {
    useCameraStore().reset();
    useCommunicationProfilesStore().reset();
    useRuntimeSettingsStore().reset();
    useStorageSettingsStore().reset();
    useUsersStore().reset();
    useAiModelsStore().reset();
  }

  async function load(options?: { preserveDirtyFields?: boolean }): Promise<GeneralSettingsConfig> {
    const seq = ++stateVersion;
    activeLoadSeq = seq;
    loading.value = true;
    try {
      const response = await apiClient.get<GeneralSettingsResponse>('/settings');
      if (seq !== stateVersion) {
        return config.value;
      }
      const normalized = normalizeGeneralSettings(response?.general);
      const shouldMergeDirty = Boolean(options?.preserveDirtyFields && loaded.value);
      const titleDirty = shouldMergeDirty && draft.value.softwareTitle !== config.value.softwareTitle;
      const nextDraft: GeneralSettingsDraft = {
        softwareTitle: titleDirty ? draft.value.softwareTitle : normalized.softwareTitle,
      };

      config.value = normalized;
      draft.value = nextDraft;
      revision.value = readSettingsRevision(response);
      safeSubset.value = Boolean(response?.safeSubset);
      loaded.value = true;
      conflictRevision.value = null;
      applySoftwareTitle(normalized.softwareTitle);
      syncAuthPasswordPolicy(response?.security?.passwordMinLength);
      return normalized;
    } finally {
      if (activeLoadSeq === seq) {
        loading.value = false;
      }
    }
  }

  async function hydrateFromShell(): Promise<void> {
    if (loaded.value || loading.value) return;
    const seq = ++stateVersion;
    activeLoadSeq = seq;
    loading.value = true;
    try {
      const response = await apiClient.get<GeneralSettingsResponse>('/settings');
      if (seq !== stateVersion || loaded.value) {
        return;
      }
      if (!response?.general || typeof response.general !== 'object') {
        return;
      }
      const normalized = normalizeGeneralSettings(response.general);
      config.value = normalized;
      draft.value = extractGeneralSettingsDraft(normalized);
      revision.value = readSettingsRevision(response);
      safeSubset.value = Boolean(response.safeSubset);
      loaded.value = true;
      conflictRevision.value = null;
      applySoftwareTitle(normalized.softwareTitle);
      syncAuthPasswordPolicy(response.security?.passwordMinLength);
    } finally {
      if (activeLoadSeq === seq) {
        loading.value = false;
      }
    }
  }

  async function save(): Promise<SaveGeneralSettingsResult> {
    const expectedRevision = requireRevision();

    saving.value = true;
    try {
      const payload: SaveGeneralSettingsPayload = {
        expectedRevision,
        saveScope: 'general',
        general: {
          softwareTitle: draft.value.softwareTitle.trim(),
        },
      };
      const response = await apiClient.put<SaveGeneralSettingsResponse>('/settings', payload);
      const rawGeneral = response?.config?.general;
      if (!rawGeneral || typeof rawGeneral !== 'object') {
        throw new Error('保存常规设置响应缺少 config.general 字段。');
      }
      const savedGeneral = normalizeGeneralSettings(rawGeneral);
      const nextRevision = readSettingsRevision(response) ?? expectedRevision;

      stateVersion += 1;
      config.value = savedGeneral;
      draft.value = extractGeneralSettingsDraft(savedGeneral);
      revision.value = nextRevision;
      safeSubset.value = false;
      loaded.value = true;
      conflictRevision.value = null;
      applySoftwareTitle(savedGeneral.softwareTitle);

      const noOp = Boolean(response?.noOp);
      const message =
        response?.message ?? (noOp ? '常规设置未发生变化。' : '常规设置已保存。');
      return { config: savedGeneral, revision: nextRevision, message, noOp };
    } catch (error) {
      if (isPersistenceConflictError(error) && error instanceof ApiError) {
        conflictRevision.value = readSettingsRevision(error.payload) ?? revision.value;
      }
      throw error;
    } finally {
      saving.value = false;
    }
  }

  async function resetAll(): Promise<ResetSettingsResult> {
    const expectedRevision = requireRevision();

    resetting.value = true;
    try {
      const payload: ResetSettingsPayload = { expectedRevision };
      const response = await apiClient.post<ResetSettingsResponse>('/settings/reset', payload);
      const rawGeneral = response?.config?.general;
      if (!rawGeneral || typeof rawGeneral !== 'object') {
        throw new Error('恢复默认设置响应缺少 config.general 字段。');
      }
      const nextGeneral = normalizeGeneralSettings(rawGeneral);
      const nextRevision = readSettingsRevision(response) ?? expectedRevision;

      stateVersion += 1;
      config.value = nextGeneral;
      draft.value = extractGeneralSettingsDraft(nextGeneral);
      revision.value = nextRevision;
      safeSubset.value = false;
      loaded.value = true;
      conflictRevision.value = null;
      applySoftwareTitle(nextGeneral.softwareTitle);
      syncAuthPasswordPolicy(response?.config?.security?.passwordMinLength, 6);
      invalidateDependentSettingsStores();

      const message = response?.message ?? '系统配置和 AI 模型配置已恢复默认值。';
      const resetScope = Array.isArray(response?.resetScope) ? response.resetScope : [];
      return { config: nextGeneral, revision: nextRevision, message, resetScope };
    } catch (error) {
      if (isPersistenceConflictError(error) && error instanceof ApiError) {
        conflictRevision.value = readSettingsRevision(error.payload) ?? revision.value;
      } else if (error instanceof ApiError && error.status === 503 && error.payload?.appConfigCommitted === true) {
        invalidateDependentSettingsStores();
      }
      throw error;
    } finally {
      resetting.value = false;
    }
  }

  function updateDraft(patch: Partial<GeneralSettingsDraft>): void {
    draft.value = {
      softwareTitle: patch.softwareTitle ?? draft.value.softwareTitle,
    };
  }

  function discardChanges(): void {
    draft.value = extractGeneralSettingsDraft(config.value);
    conflictRevision.value = null;
  }

  function reset(): void {
    stateVersion += 1;
    activeLoadSeq = stateVersion;
    const defaults = createDefaultGeneralSettings();
    config.value = defaults;
    draft.value = extractGeneralSettingsDraft(defaults);
    revision.value = null;
    safeSubset.value = false;
    loaded.value = false;
    loading.value = false;
    saving.value = false;
    resetting.value = false;
    conflictRevision.value = null;
  }

  return {
    config,
    draft,
    revision,
    safeSubset,
    loaded,
    loading,
    saving,
    resetting,
    conflictRevision,
    dirty,
    load,
    hydrateFromShell,
    save,
    resetAll,
    updateDraft,
    discardChanges,
    reset,
  };
});
