import { defineStore } from 'pinia';
import { computed, ref } from 'vue';
import { apiClient, ApiError, isPersistenceConflictError } from '@/lib/apiClient';
import { useAuthStore } from '@/stores/auth';
import { readSettingsRevision } from '@/types/generalSettings';
import {
  createDefaultSecurityPolicy,
  normalizeSecurityPolicy,
  normalizeSecurityValidationIssues,
  normalizeUserItem,
  type CreateUserPayload,
  type SecurityPolicyConfig,
  type SecurityPolicyDraft,
  type SecurityPolicySaveResult,
  type SecurityValidationIssue,
  type UpdateUserPayload,
  type UserItemDto,
} from '@/types/users';

interface SettingsGetPayload {
  revision?: number;
  security?: Partial<SecurityPolicyConfig>;
}

interface SettingsPutPayload {
  message?: string;
  revision?: number;
  noOp?: boolean;
  config?: SettingsGetPayload;
}

export const useUsersStore = defineStore('users', () => {
  const users = ref<UserItemDto[]>([]);
  const security = ref<SecurityPolicyConfig>(createDefaultSecurityPolicy());
  const savedSecurity = ref<SecurityPolicyConfig | null>(null);
  const revision = ref<number | null>(null);
  const loaded = ref(false);
  const loading = ref(false);
  const mutating = ref(false);
  const savingSecurity = ref(false);
  const conflictRevision = ref<number | null>(null);
  const validationErrors = ref<SecurityValidationIssue[]>([]);

  const securityDirty = computed(() => {
    if (!savedSecurity.value) return false;
    return (
      security.value.passwordMinLength !== savedSecurity.value.passwordMinLength ||
      security.value.loginFailureLockoutCount !== savedSecurity.value.loginFailureLockoutCount
    );
  });

  function applyAuthoritativeSecurity(
    nextSecurity: SecurityPolicyConfig,
    nextRevision: number | null
  ): void {
    security.value = { ...nextSecurity };
    savedSecurity.value = { ...nextSecurity };
    revision.value = nextRevision;
    conflictRevision.value = null;
    validationErrors.value = [];
  }

  function syncAuthPasswordPolicy(minimumLength: number): void {
    const auth = useAuthStore();
    if (auth.user) {
      auth.user = {
        ...auth.user,
        passwordPolicy: { minimumLength },
      };
    }
  }

  async function loadAll(): Promise<void> {
    loading.value = true;
    try {
      const [rawUsers, settingsRes] = await Promise.all([
        apiClient.get<unknown[]>('/users'),
        apiClient.get<SettingsGetPayload>('/settings'),
      ]);

      users.value = Array.isArray(rawUsers) ? rawUsers.map(normalizeUserItem) : [];
      const nextRevision = readSettingsRevision(settingsRes);
      const normalized = normalizeSecurityPolicy(settingsRes?.security);

      if (savedSecurity.value !== null) {
        const prevBaseline = savedSecurity.value;
        const prevDraft = security.value;
        const minLenDirty = prevDraft.passwordMinLength !== prevBaseline.passwordMinLength;
        const lockoutDirty =
          prevDraft.loginFailureLockoutCount !== prevBaseline.loginFailureLockoutCount;
        savedSecurity.value = { ...normalized };
        security.value = {
          ...normalized,
          passwordMinLength: minLenDirty
            ? prevDraft.passwordMinLength
            : normalized.passwordMinLength,
          loginFailureLockoutCount: lockoutDirty
            ? prevDraft.loginFailureLockoutCount
            : normalized.loginFailureLockoutCount,
        };
        revision.value = nextRevision;
        conflictRevision.value = null;
        validationErrors.value = [];
      } else {
        applyAuthoritativeSecurity(normalized, nextRevision);
      }

      syncAuthPasswordPolicy(normalized.passwordMinLength);
      loaded.value = true;
    } finally {
      loading.value = false;
    }
  }

  async function createUser(payload: CreateUserPayload): Promise<UserItemDto> {
    mutating.value = true;
    try {
      const username = payload.username.trim();
      const body: CreateUserPayload = {
        username,
        password: payload.password,
        displayName: payload.displayName?.trim() || username,
        role: payload.role,
      };
      const raw = await apiClient.post<unknown>('/users', body);
      const created = normalizeUserItem(raw);
      users.value = [...users.value, created];
      return created;
    } finally {
      mutating.value = false;
    }
  }

  async function updateUser(id: string, payload: UpdateUserPayload): Promise<UserItemDto> {
    mutating.value = true;
    try {
      const raw = await apiClient.put<unknown>(`/users/${encodeURIComponent(id)}`, payload);
      const updated = normalizeUserItem(raw);
      users.value = users.value.map((item) => (item.id === id ? updated : item));
      return updated;
    } finally {
      mutating.value = false;
    }
  }

  async function deleteUser(id: string): Promise<void> {
    mutating.value = true;
    try {
      await apiClient.delete(`/users/${encodeURIComponent(id)}`);
      users.value = users.value.filter((item) => item.id !== id);
    } finally {
      mutating.value = false;
    }
  }

  async function resetUserPassword(id: string, newPassword: string): Promise<void> {
    mutating.value = true;
    try {
      await apiClient.post(`/users/${encodeURIComponent(id)}/reset-password`, { newPassword });
    } finally {
      mutating.value = false;
    }
  }

  async function saveSecurityPolicy(): Promise<SecurityPolicySaveResult> {
    if (revision.value === null) {
      throw new ApiError('尚未获取当前配置版本号，请先刷新配置。', {
        status: 422,
        code: 'APP_CONFIG_EXPECTED_REVISION_REQUIRED',
      });
    }

    savingSecurity.value = true;
    validationErrors.value = [];
    try {
      const requestBody = {
        expectedRevision: revision.value,
        saveScope: 'users' as const,
        security: {
          passwordMinLength: security.value.passwordMinLength,
          loginFailureLockoutCount: security.value.loginFailureLockoutCount,
        },
      };

      const response = await apiClient.put<SettingsPutPayload>('/settings', requestBody);
      const rawSecurity = response?.config?.security;
      if (!rawSecurity || typeof rawSecurity !== 'object') {
        throw new Error('保存安全策略响应缺少 config.security 字段。');
      }
      const nextSecurity = normalizeSecurityPolicy(rawSecurity);
      const nextRevision = readSettingsRevision(response) ?? revision.value;

      applyAuthoritativeSecurity(nextSecurity, nextRevision);
      syncAuthPasswordPolicy(nextSecurity.passwordMinLength);

      const noOp = Boolean(response?.noOp);
      const message =
        response?.message ?? (noOp ? '安全策略未发生变化。' : '安全策略已保存。');
      return { security: nextSecurity, revision: nextRevision, message, noOp };
    } catch (error) {
      if (isPersistenceConflictError(error) && error instanceof ApiError) {
        conflictRevision.value = readSettingsRevision(error.payload) ?? revision.value;
      } else if (error instanceof ApiError && error.status === 422) {
        validationErrors.value = normalizeSecurityValidationIssues(error.payload?.errors);
      }
      throw error;
    } finally {
      savingSecurity.value = false;
    }
  }

  function updateSecurityDraft(patch: Partial<SecurityPolicyDraft>): void {
    security.value = { ...security.value, ...patch };
    validationErrors.value = [];
  }

  function discardSecurityChanges(): void {
    if (!savedSecurity.value) return;
    security.value = { ...savedSecurity.value };
    conflictRevision.value = null;
    validationErrors.value = [];
  }

  function reset(): void {
    users.value = [];
    security.value = createDefaultSecurityPolicy();
    savedSecurity.value = null;
    revision.value = null;
    loaded.value = false;
    loading.value = false;
    mutating.value = false;
    savingSecurity.value = false;
    conflictRevision.value = null;
    validationErrors.value = [];
  }

  return {
    users,
    security,
    savedSecurity,
    revision,
    loaded,
    loading,
    mutating,
    savingSecurity,
    conflictRevision,
    validationErrors,
    securityDirty,
    loadAll,
    createUser,
    updateUser,
    deleteUser,
    resetUserPassword,
    saveSecurityPolicy,
    updateSecurityDraft,
    discardSecurityChanges,
    reset,
  };
});
