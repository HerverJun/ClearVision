import { defineStore } from 'pinia';
import { ref, computed } from 'vue';
import { apiClient, ApiError, setUnauthorizedHandler } from '@/lib/apiClient';
import type { AuthUser } from '@/types/studio';

export const TOKEN_KEY = 'cv_auth_token';
export const USER_KEY = 'cv_current_user';
export const REMEMBERED_USERNAME_KEY = 'cv_remembered_username';
export const AUTH_BINDING_CHANGED_EVENT = 'clearvision:auth-binding-changed';
export const INSTALLATION_ALREADY_COMPLETED_CODE = 'INSTALLATION_ALREADY_COMPLETED';

export interface InitialAdminSetupStatus {
  requiresInitialAdminSetup: boolean;
  usernameMinLength: number;
  passwordMinLength: number;
  requiresUppercase: boolean;
  requiresLowercase: boolean;
  requiresDigit: boolean;
}

const DEFAULT_SETUP_STATUS: InitialAdminSetupStatus = {
  requiresInitialAdminSetup: false,
  usernameMinLength: 3,
  passwordMinLength: 6,
  requiresUppercase: false,
  requiresLowercase: false,
  requiresDigit: false,
};

export function notifyAuthBindingChanged(): void {
  try {
    window.dispatchEvent(new CustomEvent(AUTH_BINDING_CHANGED_EVENT));
  } catch {
    // Storage remains authoritative when DOM events are unavailable.
  }
}

export function isInstallationAlreadyCompletedError(error: unknown): boolean {
  if (error instanceof ApiError && error.status === 409) {
    const code = error.code.trim().toUpperCase();
    return (
      code === INSTALLATION_ALREADY_COMPLETED_CODE ||
      error.message.includes('已完成初始化')
    );
  }
  return error instanceof Error && error.message.includes('系统已完成初始化');
}

function normalizeSetupStatus(raw: Record<string, unknown> | null | undefined): InitialAdminSetupStatus {
  if (!raw || typeof raw !== 'object') {
    return { ...DEFAULT_SETUP_STATUS };
  }
  const usernameMinRaw = Number(raw.usernameMinLength ?? raw.UsernameMinLength);
  const passwordMinRaw = Number(raw.passwordMinLength ?? raw.PasswordMinLength);
  return {
    requiresInitialAdminSetup: Boolean(
      raw.requiresInitialAdminSetup ?? raw.RequiresInitialAdminSetup ?? false
    ),
    usernameMinLength: Number.isFinite(usernameMinRaw) && usernameMinRaw > 0 ? usernameMinRaw : 3,
    passwordMinLength: Number.isFinite(passwordMinRaw) && passwordMinRaw > 0 ? passwordMinRaw : 6,
    requiresUppercase: Boolean(raw.requiresUppercase ?? raw.RequiresUppercase ?? false),
    requiresLowercase: Boolean(raw.requiresLowercase ?? raw.RequiresLowercase ?? false),
    requiresDigit: Boolean(raw.requiresDigit ?? raw.RequiresDigit ?? false),
  };
}

export const useAuthStore = defineStore('auth', () => {
  const token = ref<string | null>(null);
  const user = ref<AuthUser | null>(null);
  const initialized = ref(false);
  const setupStatus = ref<InitialAdminSetupStatus>({ ...DEFAULT_SETUP_STATUS });

  const needsSetup = computed(() => setupStatus.value.requiresInitialAdminSetup);
  const isAuthenticated = computed(() => Boolean(token.value && user.value));

  function persistSession(nextToken: string, nextUser: AuthUser): void {
    token.value = nextToken;
    user.value = nextUser;
    try {
      window.sessionStorage.setItem(TOKEN_KEY, nextToken);
      window.sessionStorage.setItem(USER_KEY, JSON.stringify(nextUser));
      window.localStorage.removeItem(TOKEN_KEY);
      window.localStorage.removeItem(USER_KEY);
    } catch {
      // ignore storage failure
    }
    notifyAuthBindingChanged();
  }

  function clearSession(): void {
    token.value = null;
    user.value = null;
    try {
      window.sessionStorage.removeItem(TOKEN_KEY);
      window.sessionStorage.removeItem(USER_KEY);
      window.localStorage.removeItem(TOKEN_KEY);
      window.localStorage.removeItem(USER_KEY);
    } catch {
      // ignore
    }
    notifyAuthBindingChanged();
  }

  // 注册 401 统一清理钩子，确保任意 401 响应均清理会话并通知宿主绑定失效
  setUnauthorizedHandler(() => {
    clearSession();
  });

  function loadStoredSession(): { token: string | null; user: AuthUser | null } {
    try {
      const storedToken =
        window.sessionStorage.getItem(TOKEN_KEY) || window.localStorage.getItem(TOKEN_KEY);
      const rawUser =
        window.sessionStorage.getItem(USER_KEY) || window.localStorage.getItem(USER_KEY);
      const parsedUser = rawUser ? (JSON.parse(rawUser) as AuthUser) : null;
      return { token: storedToken, user: parsedUser };
    } catch {
      return { token: null, user: null };
    }
  }

  async function refreshSetupStatus(): Promise<InitialAdminSetupStatus> {
    try {
      const raw = await apiClient.get<Record<string, unknown>>('/auth/setup-status', {
        skipAuth: true,
      });
      setupStatus.value = normalizeSetupStatus(raw);
    } catch {
      setupStatus.value = { ...DEFAULT_SETUP_STATUS };
    }
    return setupStatus.value;
  }

  async function bootstrap(): Promise<void> {
    if (initialized.value) return;

    setUnauthorizedHandler(() => {
      clearSession();
    });

    await refreshSetupStatus();

    const stored = loadStoredSession();
    if (stored.token) {
      token.value = stored.token;
      user.value = stored.user;
      try {
        const me = await apiClient.get<{
          user?: AuthUser;
          User?: AuthUser;
          username?: string;
          displayName?: string;
          role?: string;
        }>('/auth/me');
        const resolvedUser = me?.user ?? me?.User ?? (me?.username ? (me as AuthUser) : stored.user);
        if (resolvedUser) {
          persistSession(stored.token, resolvedUser);
        }
      } catch {
        clearSession();
      }
    }

    initialized.value = true;
  }

  async function login(username: string, password: string): Promise<void> {
    const res = await apiClient.post<{
      token?: string;
      Token?: string;
      user?: AuthUser;
      User?: AuthUser;
    }>('/auth/login', { username, password }, { skipAuth: true });
    const nextToken = res?.token ?? res?.Token;
    const nextUser = res?.user ?? res?.User;
    if (!nextToken || !nextUser) {
      throw new Error('登录响应缺少会话信息');
    }
    setupStatus.value = {
      ...setupStatus.value,
      requiresInitialAdminSetup: false,
    };
    persistSession(nextToken, nextUser);
  }

  async function setupAdmin(
    username: string,
    password: string,
    confirmPassword: string
  ): Promise<void> {
    const res = await apiClient.post<{
      token?: string;
      Token?: string;
      user?: AuthUser;
      User?: AuthUser;
    }>(
      '/auth/setup-admin',
      { username, password, confirmPassword },
      { skipAuth: true }
    );
    const nextToken = res?.token ?? res?.Token;
    const nextUser = res?.user ?? res?.User;
    if (!nextToken || !nextUser) {
      throw new Error('初始化管理员响应缺少会话信息');
    }
    setupStatus.value = {
      ...setupStatus.value,
      requiresInitialAdminSetup: false,
    };
    persistSession(nextToken, nextUser);
  }

  async function logout(): Promise<void> {
    try {
      await apiClient.post('/auth/logout');
    } catch {
      // clear local session regardless
    } finally {
      clearSession();
    }
  }

  return {
    token,
    user,
    initialized,
    setupStatus,
    needsSetup,
    isAuthenticated,
    refreshSetupStatus,
    bootstrap,
    login,
    setupAdmin,
    logout,
    clearSession,
  };
});
