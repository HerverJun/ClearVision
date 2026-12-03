import { defineStore } from 'pinia';
import { ref, computed } from 'vue';
import { apiClient, setUnauthorizedHandler } from '@/lib/apiClient';
import type { AuthUser } from '@/types/studio';

const TOKEN_KEY = 'cv_auth_token';
const USER_KEY = 'cv_current_user';

export const useAuthStore = defineStore('auth', () => {
  const token = ref<string | null>(null);
  const user = ref<AuthUser | null>(null);
  const initialized = ref(false);
  const needsSetup = ref(false);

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
  }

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

  async function bootstrap(): Promise<void> {
    if (initialized.value) return;

    setUnauthorizedHandler(() => {
      clearSession();
    });

    try {
      const setupStatus = await apiClient.get<{ requiresInitialAdminSetup?: boolean; RequiresInitialAdminSetup?: boolean }>(
        '/auth/setup-status',
        { skipAuth: true }
      );
      needsSetup.value = Boolean(
        setupStatus?.requiresInitialAdminSetup ?? setupStatus?.RequiresInitialAdminSetup
      );
    } catch {
      needsSetup.value = false;
    }

    const stored = loadStoredSession();
    if (stored.token) {
      token.value = stored.token;
      user.value = stored.user;
      try {
        const me = await apiClient.get<{ user?: AuthUser; User?: AuthUser; username?: string; displayName?: string; role?: string }>('/auth/me');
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
    const res = await apiClient.post<{ token?: string; Token?: string; user?: AuthUser; User?: AuthUser }>(
      '/auth/login',
      { username, password },
      { skipAuth: true }
    );
    const nextToken = res?.token ?? res?.Token;
    const nextUser = res?.user ?? res?.User;
    if (!nextToken || !nextUser) {
      throw new Error('登录响应缺少会话信息');
    }
    needsSetup.value = false;
    persistSession(nextToken, nextUser);
  }

  async function setupAdmin(username: string, password: string): Promise<void> {
    const res = await apiClient.post<{ token?: string; Token?: string; user?: AuthUser; User?: AuthUser }>(
      '/auth/setup-admin',
      { username, password },
      { skipAuth: true }
    );
    const nextToken = res?.token ?? res?.Token;
    const nextUser = res?.user ?? res?.User;
    if (!nextToken || !nextUser) {
      throw new Error('初始化管理员响应缺少会话信息');
    }
    needsSetup.value = false;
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
    needsSetup,
    isAuthenticated,
    bootstrap,
    login,
    setupAdmin,
    logout,
    clearSession,
  };
});
