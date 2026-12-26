import { defineStore } from 'pinia';
import { ref, computed } from 'vue';
import {
  apiClient,
  ApiError,
  getApiSessionEpoch,
  setUnauthorizedHandler,
  syncApiSessionBinding,
  type UnauthorizedEventContext,
} from '@/lib/apiClient';
import { Capabilities, getRoleDisplayName, type CapabilityName } from '@/lib/permissions';
import { clearToasts } from '@/lib/toast';
import type { AuthUser, PasswordPolicy } from '@/types/studio';

export const TOKEN_KEY = 'cv_auth_token';
export const USER_KEY = 'cv_current_user';
export const REMEMBERED_USERNAME_KEY = 'cv_remembered_username';
export const TEMP_PREFILL_USERNAME_KEY = 'cv_temp_prefill_username';
export const LOGOUT_NOTICE_KEY = 'cv_logout_notice';
export const LOGOUT_NOTICE_TONE_KEY = 'cv_logout_notice_tone';
export const AUTH_BINDING_CHANGED_EVENT = 'clearvision:auth-binding-changed';
export const INSTALLATION_ALREADY_COMPLETED_CODE = 'INSTALLATION_ALREADY_COMPLETED';

export type AuthNoticeTone = 'error' | 'warning' | 'success' | 'info';

export interface AuthNotice {
  message: string;
  tone: AuthNoticeTone;
}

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

const DEFAULT_SESSION_INVALID_NOTICE = '登录状态无效，请重新登录。';
const DIRTY_SESSION_INVALID_NOTICE = '登录状态已失效，请重新登录（刚才的未保存修改尚未写入服务端）。';

export function notifyAuthBindingChanged(): void {
  try {
    window.dispatchEvent(new CustomEvent(AUTH_BINDING_CHANGED_EVENT));
  } catch {
    // Storage remains authoritative when DOM events are unavailable.
  }
}

export function writeAuthNotice(message: string | null, tone: AuthNoticeTone = 'error'): void {
  try {
    if (!message || !message.trim()) {
      window.sessionStorage.removeItem(LOGOUT_NOTICE_KEY);
      window.sessionStorage.removeItem(LOGOUT_NOTICE_TONE_KEY);
      return;
    }
    window.sessionStorage.setItem(LOGOUT_NOTICE_KEY, message.trim());
    window.sessionStorage.setItem(LOGOUT_NOTICE_TONE_KEY, tone);
  } catch {
    // ignore storage failure
  }
}

export function consumeAuthNotice(): AuthNotice | null {
  try {
    const message = window.sessionStorage.getItem(LOGOUT_NOTICE_KEY) || '';
    const rawTone = window.sessionStorage.getItem(LOGOUT_NOTICE_TONE_KEY) || 'error';
    window.sessionStorage.removeItem(LOGOUT_NOTICE_KEY);
    window.sessionStorage.removeItem(LOGOUT_NOTICE_TONE_KEY);
    if (!message.trim()) return null;
    const tone: AuthNoticeTone =
      rawTone === 'success' || rawTone === 'warning' || rawTone === 'info' ? rawTone : 'error';
    return { message: message.trim(), tone };
  } catch {
    return null;
  }
}

export function writeTempPrefillUsername(username: string | null): void {
  try {
    if (!username || !username.trim()) {
      window.sessionStorage.removeItem(TEMP_PREFILL_USERNAME_KEY);
      return;
    }
    window.sessionStorage.setItem(TEMP_PREFILL_USERNAME_KEY, username.trim());
  } catch {
    // ignore
  }
}

export function consumeTempPrefillUsername(): string {
  try {
    const value = window.sessionStorage.getItem(TEMP_PREFILL_USERNAME_KEY) || '';
    window.sessionStorage.removeItem(TEMP_PREFILL_USERNAME_KEY);
    return value.trim();
  } catch {
    return '';
  }
}

export function isInstallationAlreadyCompletedError(error: unknown): boolean {
  if (error instanceof ApiError && error.status === 409) {
    const code = error.code.trim().toUpperCase();
    return code === INSTALLATION_ALREADY_COMPLETED_CODE || error.message.includes('已完成初始化');
  }
  return error instanceof Error && error.message.includes('系统已完成初始化');
}

function normalizeCapabilities(value: unknown): string[] {
  if (!Array.isArray(value)) return [];
  return Array.from(
    new Set(
      value
        .filter((item): item is string => typeof item === 'string')
        .map((item) => item.trim())
        .filter(Boolean)
    )
  ).sort((a, b) => a.localeCompare(b, 'en'));
}

function normalizePasswordPolicy(value: unknown): PasswordPolicy {
  const source = value && typeof value === 'object' ? (value as Record<string, unknown>) : {};
  const minRaw = Number(source.minimumLength ?? source.MinimumLength);
  return {
    minimumLength: Number.isInteger(minRaw) && minRaw > 0 ? minRaw : null,
  };
}

function normalizeUserRecord(
  raw: Record<string, unknown> | null | undefined,
  fallback?: AuthUser | null
): AuthUser | null {
  const source =
    (raw?.user as Record<string, unknown> | undefined) ??
    (raw?.User as Record<string, unknown> | undefined) ??
    raw ??
    {};
  const userId = String(
    source.userId ?? source.UserId ?? source.id ?? source.Id ?? fallback?.userId ?? fallback?.id ?? ''
  ).trim();
  const username = String(source.username ?? source.Username ?? fallback?.username ?? '').trim();
  const role = String(source.role ?? source.Role ?? fallback?.role ?? '').trim();
  if (!username) return null;

  const displayName = String(
    source.displayName ?? source.DisplayName ?? fallback?.displayName ?? username
  ).trim();

  const rawCaps = source.capabilities ?? source.Capabilities;
  const rawPolicy = source.passwordPolicy ?? source.PasswordPolicy;

  return {
    id: userId || undefined,
    userId: userId || undefined,
    username,
    displayName: displayName || username,
    role: role || undefined,
    capabilities:
      rawCaps !== undefined
        ? normalizeCapabilities(rawCaps)
        : normalizeCapabilities(fallback?.capabilities),
    passwordPolicy:
      rawPolicy !== undefined
        ? normalizePasswordPolicy(rawPolicy)
        : normalizePasswordPolicy(fallback?.passwordPolicy),
  };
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

export type SessionResetHook = () => { wasDirty?: boolean } | void;
export type AuthNavigationHook = (options: { preserveRedirect: boolean }) => Promise<void> | void;

export const useAuthStore = defineStore('auth', () => {
  const token = ref<string | null>(null);
  const user = ref<AuthUser | null>(null);
  const initialized = ref(false);
  const setupStatus = ref<InitialAdminSetupStatus>({ ...DEFAULT_SETUP_STATUS });
  const sessionEpoch = ref<number>(getApiSessionEpoch());
  const lastInvalidatedUsername = ref<string | null>(null);

  let handlingUnauthorized = false;
  let sessionResetHook: SessionResetHook | null = null;
  let loginNavigatorHook: AuthNavigationHook | null = null;

  const needsSetup = computed(() => setupStatus.value.requiresInitialAdminSetup);
  const isAuthenticated = computed(() => Boolean(token.value && user.value));
  const capabilities = computed<string[]>(() => user.value?.capabilities ?? []);
  const passwordPolicy = computed<PasswordPolicy>(
    () => user.value?.passwordPolicy ?? { minimumLength: null }
  );
  const roleLabel = computed(() => getRoleDisplayName(user.value?.role));

  function hasCapability(capability: CapabilityName | string): boolean {
    if (!isAuthenticated.value || !capability) return false;
    return capabilities.value.includes(capability);
  }

  // 严格 fail-closed：仅当后端 /api/auth/me 下发 project.edit 才允许编辑或发起 Draft 节点预览
  const canEditProject = computed(() => hasCapability(Capabilities.PROJECT_EDIT));
  const canPreviewDraft = computed(() => canEditProject.value);
  const isAdmin = computed(() => hasCapability(Capabilities.USERS_READ));
  const isReadOnlyRole = computed(() => isAuthenticated.value && !canEditProject.value);

  function registerSessionHooks(hooks: {
    onResetWorkspace?: SessionResetHook | null;
    onNavigateToLogin?: AuthNavigationHook | null;
  }): void {
    if ('onResetWorkspace' in hooks) {
      sessionResetHook = hooks.onResetWorkspace ?? null;
    }
    if ('onNavigateToLogin' in hooks) {
      loginNavigatorHook = hooks.onNavigateToLogin ?? null;
    }
  }

  function persistSession(nextToken: string, nextUser: AuthUser): void {
    const normalizedUser = normalizeUserRecord(nextUser as unknown as Record<string, unknown>, nextUser) ?? nextUser;
    token.value = nextToken;
    user.value = normalizedUser;
    sessionEpoch.value = syncApiSessionBinding(nextToken);
    handlingUnauthorized = false;
    clearToasts();
    try {
      window.sessionStorage.setItem(TOKEN_KEY, nextToken);
      window.sessionStorage.setItem(USER_KEY, JSON.stringify(normalizedUser));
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
    sessionEpoch.value = syncApiSessionBinding(null);
    clearToasts();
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

  async function hydrateFromMe(nextToken: string, fallbackUser: AuthUser | null): Promise<AuthUser | null> {
    try {
      const me = await apiClient.get<Record<string, unknown>>('/auth/me', {
        authToken: nextToken,
        suppressUnauthorizedHandler: true,
      });
      return normalizeUserRecord(me, fallbackUser);
    } catch (err) {
      if (err instanceof ApiError && err.status === 401) {
        return null;
      }
      // 容错（例如仅 mock /auth/login 的旧测试）：仍严格 fail-closed（capabilities=[]、minimumLength=null）
      return fallbackUser
        ? {
            ...fallbackUser,
            capabilities: [],
            passwordPolicy: { minimumLength: null },
          }
        : null;
    }
  }

  function handleUnauthorized(
    context?: Partial<UnauthorizedEventContext> & { notice?: string }
  ): void {
    // 迟到的旧会话 401 绝不能踢出当前新会话
    if (
      context?.sessionEpoch !== undefined &&
      context.sessionEpoch !== sessionEpoch.value
    ) {
      return;
    }
    if (handlingUnauthorized) {
      return;
    }

    handlingUnauthorized = true;
    try {
      const prevUsername = user.value?.username ?? null;
      if (prevUsername) {
        lastInvalidatedUsername.value = prevUsername;
      }

      const resetInfo = sessionResetHook?.();
      const wasDirty = Boolean(resetInfo && resetInfo.wasDirty);
      const noticeMessage =
        context?.notice?.trim() ||
        (wasDirty ? DIRTY_SESSION_INVALID_NOTICE : DEFAULT_SESSION_INVALID_NOTICE);

      writeAuthNotice(noticeMessage, 'error');
      clearSession();

      const navResult = loginNavigatorHook?.({ preserveRedirect: true });
      if (navResult && typeof (navResult as Promise<void>).finally === 'function') {
        void (navResult as Promise<void>).finally(() => {
          handlingUnauthorized = false;
        });
      } else {
        handlingUnauthorized = false;
      }
    } catch {
      handlingUnauthorized = false;
    }
  }

  // 注册全局 401 处理器，覆盖所有受保护请求
  setUnauthorizedHandler((ctx) => {
    handleUnauthorized(ctx);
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

    setUnauthorizedHandler((ctx) => {
      handleUnauthorized(ctx);
    });

    await refreshSetupStatus();

    const stored = loadStoredSession();
    if (stored.token) {
      const hydrated = await hydrateFromMe(stored.token, stored.user);
      if (hydrated) {
        persistSession(stored.token, hydrated);
      } else {
        sessionResetHook?.();
        clearSession();
      }
    } else {
      sessionEpoch.value = syncApiSessionBinding(null);
    }

    initialized.value = true;
  }

  async function login(username: string, password: string): Promise<void> {
    const res = await apiClient.post<Record<string, unknown>>(
      '/auth/login',
      { username, password },
      { skipAuth: true }
    );
    const nextToken = String(res?.token ?? res?.Token ?? '').trim();
    const baseUser = normalizeUserRecord(res);
    if (!nextToken || !baseUser) {
      throw new Error('登录响应缺少会话信息');
    }

    const hydrated = await hydrateFromMe(nextToken, baseUser);
    if (!hydrated) {
      throw new Error('无法验证会话上下文，请重试');
    }

    setupStatus.value = {
      ...setupStatus.value,
      requiresInitialAdminSetup: false,
    };
    // 切换登录前清理任何旧会话的工作台残留
    sessionResetHook?.();
    persistSession(nextToken, hydrated);
  }

  async function setupAdmin(
    username: string,
    password: string,
    confirmPassword: string,
    displayName?: string
  ): Promise<void> {
    const trimmedDisplay = displayName?.trim() || '';
    const payload = trimmedDisplay
      ? { username, password, confirmPassword, displayName: trimmedDisplay }
      : { username, password, confirmPassword };
    const res = await apiClient.post<Record<string, unknown>>(
      '/auth/setup-admin',
      payload,
      { skipAuth: true }
    );
    const nextToken = String(res?.token ?? res?.Token ?? '').trim();
    const baseUser = normalizeUserRecord(res);
    if (!nextToken || !baseUser) {
      throw new Error('初始化管理员响应缺少会话信息');
    }

    const hydrated = await hydrateFromMe(nextToken, baseUser);
    if (!hydrated) {
      throw new Error('无法验证管理员会话上下文，请重试');
    }

    setupStatus.value = {
      ...setupStatus.value,
      requiresInitialAdminSetup: false,
    };
    sessionResetHook?.();
    persistSession(nextToken, hydrated);
  }

  async function revokeCurrentSession(options: {
    notice: string;
    tone?: AuthNoticeTone;
    prefillUsername?: string | null;
  }): Promise<void> {
    const prefill = options.prefillUsername?.trim() ?? '';
    if (prefill) {
      lastInvalidatedUsername.value = prefill;
      writeTempPrefillUsername(prefill);
    } else {
      lastInvalidatedUsername.value = null;
      writeTempPrefillUsername(null);
    }
    sessionResetHook?.();
    clearSession();
    writeAuthNotice(options.notice, options.tone ?? 'info');
    await loginNavigatorHook?.({ preserveRedirect: false });
  }

  /**
   * 修改当前用户密码：
   * 后端成功修改后立即吊销该用户的全部在线会话（RevokeSessionsForUser），
   * 前端同步清理本地会话与工作台状态，临时预填用户名（不篡改 cv_remembered_username 持久化偏好），并引导重新登录。
   */
  async function changePassword(oldPassword: string, newPassword: string): Promise<void> {
    const currentUsername = user.value?.username ?? '';
    const boundEpoch = sessionEpoch.value;
    const boundToken = token.value;

    await apiClient.post(
      '/auth/change-password',
      { oldPassword, newPassword },
      {
        sessionEpoch: boundEpoch,
        authToken: boundToken,
      }
    );

    await revokeCurrentSession({
      notice: '密码修改成功，当前会话已失效，请使用新密码重新登录。',
      tone: 'success',
      prefillUsername: currentUsername,
    });
  }

  async function logout(): Promise<void> {
    const boundEpoch = sessionEpoch.value;
    const boundToken = token.value;
    try {
      if (boundToken) {
        await apiClient.post('/auth/logout', undefined, {
          sessionEpoch: boundEpoch,
          authToken: boundToken,
          suppressUnauthorizedHandler: true,
        });
      }
    } catch (error) {
      if (!(error instanceof ApiError && error.status === 401)) {
        writeAuthNotice(
          '服务端登出失败，但本地会话已清理。若其他终端仍在线，请稍后确认会话状态。',
          'warning'
        );
      }
    } finally {
      lastInvalidatedUsername.value = null;
      sessionResetHook?.();
      clearSession();
    }
  }

  return {
    token,
    user,
    initialized,
    setupStatus,
    sessionEpoch,
    lastInvalidatedUsername,
    needsSetup,
    isAuthenticated,
    capabilities,
    passwordPolicy,
    roleLabel,
    canEditProject,
    canPreviewDraft,
    isAdmin,
    isReadOnlyRole,
    hasCapability,
    registerSessionHooks,
    refreshSetupStatus,
    bootstrap,
    login,
    setupAdmin,
    changePassword,
    revokeCurrentSession,
    logout,
    clearSession,
    handleUnauthorized,
  };
});
