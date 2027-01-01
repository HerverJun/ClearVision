import { computed, ref } from 'vue';
import { defineStore } from 'pinia';
import { apiClient, isStaleSessionError } from '@/lib/apiClient';
import type {
  VisionDatabaseBackupCatalog,
  VisionDatabaseBackupCatalogItem,
  VisionDatabaseBackupResult,
  VisionDatabaseCleanupRequest,
  VisionDatabaseCleanupResult,
  VisionDatabaseRestoreRequest,
  VisionDatabaseRestoreResult,
  VisionDatabaseStatus,
} from '@/types/databaseMaintenance';

export const useDatabaseMaintenanceStore = defineStore('databaseMaintenance', () => {
  const status = ref<VisionDatabaseStatus | null>(null);
  const backups = ref<VisionDatabaseBackupCatalogItem[]>([]);
  const loadingBackups = ref(false);
  const loading = ref(false);
  const backingUp = ref(false);
  const repairing = ref(false);
  const restoring = ref(false);
  const cleaning = ref(false);

  const lastBackupResult = ref<VisionDatabaseBackupResult | null>(null);
  const lastRestoreResult = ref<VisionDatabaseRestoreResult | null>(null);
  const lastCleanupResult = ref<VisionDatabaseCleanupResult | null>(null);
  const statusRefreshError = ref<unknown | null>(null);

  const busy = computed(
    () => loading.value || backingUp.value || repairing.value || restoring.value || cleaning.value
  );

  async function loadStatus(): Promise<VisionDatabaseStatus> {
    loading.value = true;
    try {
      const result = await apiClient.get<VisionDatabaseStatus>('/settings/database/status');
      status.value = result;
      statusRefreshError.value = null;
      return result;
    } finally {
      loading.value = false;
    }
  }

  async function loadBackups(): Promise<VisionDatabaseBackupCatalogItem[]> {
    loadingBackups.value = true;
    try {
      const catalog = await apiClient.get<VisionDatabaseBackupCatalog>('/settings/database/backups');
      backups.value = Array.isArray(catalog?.backups) ? catalog.backups : [];
      return backups.value;
    } catch (err) {
      if (isStaleSessionError(err)) throw err;
      return backups.value;
    } finally {
      loadingBackups.value = false;
    }
  }

  async function tryRefreshStatusAfterMutation(): Promise<void> {
    try {
      await loadStatus();
    } catch (err) {
      if (isStaleSessionError(err)) throw err;
      statusRefreshError.value = err;
    }
  }

  async function backup(): Promise<VisionDatabaseBackupResult> {
    backingUp.value = true;
    statusRefreshError.value = null;
    try {
      const result = await apiClient.post<VisionDatabaseBackupResult>(
        '/settings/database/backup',
        {}
      );
      lastBackupResult.value = result;
      await tryRefreshStatusAfterMutation();
      void loadBackups().catch(() => {});
      return result;
    } finally {
      backingUp.value = false;
    }
  }

  async function repair(): Promise<VisionDatabaseStatus> {
    repairing.value = true;
    try {
      const result = await apiClient.post<VisionDatabaseStatus>('/settings/database/repair', {});
      status.value = result;
      statusRefreshError.value = null;
      return result;
    } finally {
      repairing.value = false;
    }
  }

  async function restore(backupPath: string): Promise<VisionDatabaseRestoreResult> {
    restoring.value = true;
    try {
      const payload: VisionDatabaseRestoreRequest = { backupPath: backupPath.trim() };
      const result = await apiClient.post<VisionDatabaseRestoreResult>(
        '/settings/database/restore',
        payload
      );
      lastRestoreResult.value = result;
      if (result.status) {
        status.value = result.status;
        statusRefreshError.value = null;
      }
      return result;
    } finally {
      restoring.value = false;
    }
  }

  async function cleanup(retentionDays?: number): Promise<VisionDatabaseCleanupResult> {
    cleaning.value = true;
    statusRefreshError.value = null;
    try {
      const payload: VisionDatabaseCleanupRequest =
        retentionDays === undefined ? {} : { retentionDays };
      const result = await apiClient.post<VisionDatabaseCleanupResult>(
        '/settings/database/cleanup',
        payload
      );
      lastCleanupResult.value = result;
      await tryRefreshStatusAfterMutation();
      return result;
    } finally {
      cleaning.value = false;
    }
  }

  function reset(): void {
    status.value = null;
    backups.value = [];
    loadingBackups.value = false;
    loading.value = false;
    backingUp.value = false;
    repairing.value = false;
    restoring.value = false;
    cleaning.value = false;
    lastBackupResult.value = null;
    lastRestoreResult.value = null;
    lastCleanupResult.value = null;
    statusRefreshError.value = null;
  }

  return {
    status,
    backups,
    loadingBackups,
    loading,
    backingUp,
    repairing,
    restoring,
    cleaning,
    busy,
    lastBackupResult,
    lastRestoreResult,
    lastCleanupResult,
    statusRefreshError,
    loadStatus,
    loadBackups,
    backup,
    repair,
    restore,
    cleanup,
    reset,
  };
});
