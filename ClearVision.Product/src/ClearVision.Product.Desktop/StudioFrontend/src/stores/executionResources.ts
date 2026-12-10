import { defineStore } from 'pinia';
import { ref } from 'vue';
import { apiClient, ApiError, isPersistenceConflictError } from '@/lib/apiClient';
import {
  cloneExecutionResources,
  createDefaultPlcBinding,
  createDefaultPlcProfile,
  createDefaultSerialProfile,
  normalizeExecutionResources,
  type ExecutionResourcesPayload,
  type ExecutionResourcesResponse,
} from '@/types/executionResources';

export const useExecutionResourcesStore = defineStore('executionResources', () => {
  const draft = ref<ExecutionResourcesPayload>({ plcProfiles: [], serialProfiles: [] });
  const saved = ref<ExecutionResourcesPayload>({ plcProfiles: [], serialProfiles: [] });
  const revision = ref<number | null>(null);
  const loaded = ref(false);
  const loading = ref(false);
  const saving = ref(false);
  const dirty = ref(false);
  const conflictRevision = ref<number | null>(null);

  function syncDirty(): void {
    dirty.value = JSON.stringify(draft.value) !== JSON.stringify(saved.value);
  }

  function applySaved(payload: ExecutionResourcesPayload, nextRevision: number | null): void {
    draft.value = cloneExecutionResources(payload);
    saved.value = cloneExecutionResources(payload);
    revision.value = nextRevision;
    loaded.value = true;
    dirty.value = false;
    conflictRevision.value = null;
  }

  async function load(): Promise<ExecutionResourcesPayload> {
    loading.value = true;
    try {
      const response = await apiClient.get<ExecutionResourcesResponse>(
        '/settings/execution-resources'
      );
      const normalized = normalizeExecutionResources(response?.executionResources ?? response);
      const nextRev = typeof response?.revision === 'number' ? response.revision : null;
      applySaved(normalized, nextRev);
      return normalized;
    } finally {
      loading.value = false;
    }
  }

  async function save(): Promise<{ message: string; noOp: boolean; revision: number | null }> {
    if (revision.value === null) {
      throw new ApiError('尚未获取当前配置版本号，请先刷新配置。', {
        status: 422,
        code: 'APP_CONFIG_EXPECTED_REVISION_REQUIRED',
      });
    }

    saving.value = true;
    try {
      const response = await apiClient.put<ExecutionResourcesResponse>(
        '/settings/execution-resources',
        {
          expectedRevision: revision.value,
          plcProfiles: draft.value.plcProfiles,
          serialProfiles: draft.value.serialProfiles,
        }
      );
      const normalized = normalizeExecutionResources(response?.executionResources ?? draft.value);
      const nextRev = typeof response?.revision === 'number' ? response.revision : revision.value;
      applySaved(normalized, nextRev);
      return {
        message: response?.message || '执行资源 Profile 已保存。',
        noOp: Boolean(response?.noOp),
        revision: nextRev,
      };
    } catch (err) {
      if (err instanceof ApiError && isPersistenceConflictError(err)) {
        const actualRev = err.payload?.actualRevision;
        conflictRevision.value = typeof actualRev === 'number' ? actualRev : null;
      }
      throw err;
    } finally {
      saving.value = false;
    }
  }

  function addPlcProfile(): void {
    draft.value.plcProfiles.push(createDefaultPlcProfile(draft.value.plcProfiles.length));
    syncDirty();
  }

  function removePlcProfile(index: number): void {
    draft.value.plcProfiles.splice(index, 1);
    syncDirty();
  }

  function addPlcBinding(profileIndex: number): void {
    const profile = draft.value.plcProfiles[profileIndex];
    if (!profile) return;
    profile.bindings.push(createDefaultPlcBinding(profile.protocol));
    syncDirty();
  }

  function removePlcBinding(profileIndex: number, bindingIndex: number): void {
    const profile = draft.value.plcProfiles[profileIndex];
    if (!profile) return;
    profile.bindings.splice(bindingIndex, 1);
    syncDirty();
  }

  function addSerialProfile(): void {
    draft.value.serialProfiles.push(createDefaultSerialProfile(draft.value.serialProfiles.length));
    syncDirty();
  }

  function removeSerialProfile(index: number): void {
    draft.value.serialProfiles.splice(index, 1);
    syncDirty();
  }

  function markChanged(): void {
    syncDirty();
  }

  function discardChanges(): void {
    draft.value = cloneExecutionResources(saved.value);
    dirty.value = false;
    conflictRevision.value = null;
  }

  function reset(): void {
    draft.value = { plcProfiles: [], serialProfiles: [] };
    saved.value = { plcProfiles: [], serialProfiles: [] };
    revision.value = null;
    loaded.value = false;
    loading.value = false;
    saving.value = false;
    dirty.value = false;
    conflictRevision.value = null;
  }

  return {
    draft,
    saved,
    revision,
    loaded,
    loading,
    saving,
    dirty,
    conflictRevision,
    load,
    save,
    addPlcProfile,
    removePlcProfile,
    addPlcBinding,
    removePlcBinding,
    addSerialProfile,
    removeSerialProfile,
    markChanged,
    discardChanges,
    reset,
  };
});
