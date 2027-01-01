import { defineStore } from 'pinia';
import { ref } from 'vue';
import {
  apiClient,
  ApiError,
  describeApiError,
  isPersistenceConflictError,
  isStaleSessionError,
} from '@/lib/apiClient';
import {
  createDefaultStorageSettings,
  normalizeDiskUsage,
  normalizeStorageSettings,
  normalizeStorageValidationIssues,
  type DiskUsageDto,
  type SettingsGetResponse,
  type SettingsPutResponse,
  type StorageSettingsDto,
  type StorageSettingsUpdatePayload,
  type StorageSettingsUpdateSection,
  type StorageValidationIssue,
} from '@/types/storageSettings';

function readOptionalRevision(source: Record<string, unknown> | null | undefined): number | null {
  if (!source) return null;
  const raw = source.actualRevision ?? source.ActualRevision ?? source.revision ?? source.Revision;
  if (raw === null || raw === undefined || raw === '') return null;
  const parsed = Number(raw);
  return Number.isFinite(parsed) ? parsed : null;
}

function isEditableEqual(a: StorageSettingsDto, b: StorageSettingsDto): boolean {
  return (
    a.imageSavePath === b.imageSavePath &&
    a.savePolicy === b.savePolicy &&
    a.retentionDays === b.retentionDays &&
    a.minFreeSpaceGb === b.minFreeSpaceGb
  );
}

export const useStorageSettingsStore = defineStore('storageSettings', () => {
  const config = ref<StorageSettingsDto>(createDefaultStorageSettings());
  const savedConfig = ref<StorageSettingsDto | null>(null);
  const revision = ref<number | null>(null);
  const safeSubset = ref(false);
  const loaded = ref(false);
  const loading = ref(false);
  const saving = ref(false);
  const dirty = ref(false);
  const conflictRevision = ref<number | null>(null);
  const validationErrors = ref<StorageValidationIssue[]>([]);
  const diskUsage = ref<DiskUsageDto | null>(null);
  const diskUsageLoading = ref(false);
  const diskUsageError = ref('');

  let diskUsageRequestSeq = 0;

  function syncDirty(): void {
    dirty.value = !savedConfig.value || !isEditableEqual(config.value, savedConfig.value);
  }

  function clearDiskState(): void {
    diskUsageRequestSeq += 1;
    diskUsage.value = null;
    diskUsageLoading.value = false;
    diskUsageError.value = '';
  }

  function applyAuthoritativeSettings(settings: StorageSettingsDto, nextRev: number | null): void {
    config.value = { ...settings };
    savedConfig.value = { ...settings };
    revision.value = nextRev;
    safeSubset.value = false;
    loaded.value = true;
    dirty.value = false;
    conflictRevision.value = null;
    validationErrors.value = [];
  }

  async function loadDiskUsage(path?: string): Promise<DiskUsageDto | null> {
    const seq = ++diskUsageRequestSeq;
    const trimmed = typeof path === 'string' ? path.trim() : '';
    const endpoint = trimmed
      ? `/settings/disk-usage?path=${encodeURIComponent(trimmed)}`
      : '/settings/disk-usage';

    diskUsageLoading.value = true;
    try {
      const response = await apiClient.get<Partial<DiskUsageDto>>(endpoint);
      if (seq !== diskUsageRequestSeq) return null;
      const normalized = normalizeDiskUsage(response);
      diskUsage.value = normalized;
      diskUsageError.value = '';
      return normalized;
    } catch (error) {
      if (seq !== diskUsageRequestSeq || isStaleSessionError(error)) return null;
      diskUsage.value = null;
      diskUsageError.value = describeApiError(error, '磁盘空间检测失败');
      return null;
    } finally {
      if (seq === diskUsageRequestSeq) diskUsageLoading.value = false;
    }
  }

  async function loadSettings(): Promise<StorageSettingsDto | null> {
    loading.value = true;
    try {
      const response = await apiClient.get<SettingsGetResponse>('/settings');
      const nextRev = readOptionalRevision(response as unknown as Record<string, unknown>);

      if (response?.safeSubset) {
        clearDiskState();
        config.value = createDefaultStorageSettings();
        savedConfig.value = null;
        revision.value = nextRev;
        safeSubset.value = true;
        loaded.value = true;
        dirty.value = false;
        conflictRevision.value = null;
        validationErrors.value = [];
        return null;
      }

      const normalized = normalizeStorageSettings(response?.storage);
      applyAuthoritativeSettings(normalized, nextRev);
      await loadDiskUsage(normalized.imageSavePath);
      return normalized;
    } finally {
      loading.value = false;
    }
  }

  async function saveSettings(): Promise<{
    settings: StorageSettingsDto;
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
      const payload: StorageSettingsUpdatePayload = {
        saveScope: 'storage',
        expectedRevision: revision.value,
        storage: {
          imageSavePath: config.value.imageSavePath.trim(),
          savePolicy: config.value.savePolicy,
          retentionDays: config.value.retentionDays,
          minFreeSpaceGb: config.value.minFreeSpaceGb,
        },
      };

      const response = await apiClient.put<SettingsPutResponse>('/settings', payload);
      const nextSettings = normalizeStorageSettings(
        response?.config?.storage ?? payload.storage,
        config.value.minFreeSpaceGb
      );
      const nextRevision =
        readOptionalRevision(response as unknown as Record<string, unknown>) ??
        readOptionalRevision(response?.config as unknown as Record<string, unknown>) ??
        revision.value;

      applyAuthoritativeSettings(nextSettings, nextRevision);
      await loadDiskUsage(nextSettings.imageSavePath);
      return {
        settings: nextSettings,
        revision: nextRevision,
        message: response?.message || (response?.noOp ? '存储配置未发生变化。' : '存储配置已保存。'),
        noOp: Boolean(response?.noOp),
      };
    } catch (error) {
      if (isPersistenceConflictError(error) && error instanceof ApiError) {
        conflictRevision.value = readOptionalRevision(error.payload) ?? revision.value;
      } else if (error instanceof ApiError && error.status === 422) {
        validationErrors.value = normalizeStorageValidationIssues(error.payload?.errors);
      }
      throw error;
    } finally {
      saving.value = false;
    }
  }

  function updateDraft(patch: Partial<StorageSettingsUpdateSection>): void {
    config.value = { ...config.value, ...patch };
    validationErrors.value = [];
    syncDirty();
  }

  function discardChanges(): void {
    if (!savedConfig.value) return;
    config.value = { ...savedConfig.value };
    dirty.value = false;
    conflictRevision.value = null;
    validationErrors.value = [];
  }

  function reset(): void {
    clearDiskState();
    config.value = createDefaultStorageSettings();
    savedConfig.value = null;
    revision.value = null;
    safeSubset.value = false;
    loaded.value = false;
    loading.value = false;
    saving.value = false;
    dirty.value = false;
    conflictRevision.value = null;
    validationErrors.value = [];
  }

  return {
    config,
    savedConfig,
    revision,
    safeSubset,
    loaded,
    loading,
    saving,
    dirty,
    conflictRevision,
    validationErrors,
    diskUsage,
    diskUsageLoading,
    diskUsageError,
    loadSettings,
    loadDiskUsage,
    saveSettings,
    updateDraft,
    discardChanges,
    reset,
  };
});
