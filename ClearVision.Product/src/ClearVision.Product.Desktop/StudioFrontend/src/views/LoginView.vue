<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { Eye, EyeOff, Loader2, Moon, Sun } from 'lucide-vue-next';
import ClearVisionLogo from '@/components/ui/ClearVisionLogo.vue';
import DesktopWindowControls from '@/components/shell/DesktopWindowControls.vue';
import {
  REMEMBERED_USERNAME_KEY,
  consumeAuthNotice,
  consumeTempPrefillUsername,
  isInstallationAlreadyCompletedError,
  useAuthStore,
  type AuthNoticeTone,
} from '@/stores/auth';
import { getCurrentTheme, toggleStudioTheme } from '@/lib/theme';
import { useDesktopWindow } from '@/lib/desktopWindow';

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();
const {
  state: desktop,
  onDragMouseDown,
  onDragDblClick,
  onDragContextMenu,
} = useDesktopWindow();

const theme = ref<'light' | 'dark'>(getCurrentTheme());

function readRememberedUsername(): string {
  try {
    return window.localStorage.getItem(REMEMBERED_USERNAME_KEY) || '';
  } catch {
    return '';
  }
}

function writeRememberedUsername(username: string | null): void {
  try {
    if (username && username.trim()) {
      window.localStorage.setItem(REMEMBERED_USERNAME_KEY, username.trim());
    } else {
      window.localStorage.removeItem(REMEMBERED_USERNAME_KEY);
    }
  } catch {
    // ignore storage failure
  }
}

// 尊重“记住用户名”持久化偏好：
// - 勾选框仅由 localStorage.cv_remembered_username 决定；
// - 改密重登等临时预填仅填充用户名输入框，不修改持久化偏好也不擅自勾选。
const initialRememberedUsername = readRememberedUsername();
const initialTempPrefillUsername = consumeTempPrefillUsername();
const initialNotice = consumeAuthNotice();

// 普通登录表单状态
const loginUsername = ref(initialTempPrefillUsername || initialRememberedUsername);
const loginPassword = ref('');
const rememberUsername = ref(Boolean(initialRememberedUsername));
const showLoginPassword = ref(false);

// 首次初始化表单状态
const setupUsername = ref('');
const setupDisplayName = ref('');
const setupPassword = ref('');
const setupConfirmPassword = ref('');
const showSetupPassword = ref(false);
const showSetupConfirmPassword = ref(false);

const submitting = ref(false);
const noticeMessage = ref(initialNotice?.message ?? '');
const noticeTone = ref<AuthNoticeTone>(initialNotice?.tone ?? 'error');

const isSetupMode = computed(() => auth.needsSetup);

const setupRules = computed<string[]>(() => {
  const rules: string[] = [
    `用户名至少 ${auth.setupStatus.usernameMinLength} 位`,
    `密码长度不少于 ${auth.setupStatus.passwordMinLength} 位`,
  ];
  if (auth.setupStatus.requiresUppercase) {
    rules.push('密码需包含至少 1 个大写字母');
  }
  if (auth.setupStatus.requiresLowercase) {
    rules.push('密码需包含至少 1 个小写字母');
  }
  if (auth.setupStatus.requiresDigit) {
    rules.push('密码需包含至少 1 个数字');
  }
  return rules;
});

function setNotice(message: string, tone: AuthNoticeTone = 'error'): void {
  noticeMessage.value = message;
  noticeTone.value = tone;
}

function handleThemeChanged(): void {
  theme.value = getCurrentTheme();
}

onMounted(() => {
  theme.value = getCurrentTheme();
  window.addEventListener('cv:theme-changed', handleThemeChanged);
});

onBeforeUnmount(() => {
  window.removeEventListener('cv:theme-changed', handleThemeChanged);
});

function handleToggleTheme(event?: MouseEvent): void {
  theme.value = toggleStudioTheme(event);
}

function resolvePostLoginDestination(loggedInUsername: string): string | { name: 'projects' } {
  const rawRedirect = typeof route.query.redirect === 'string' ? route.query.redirect.trim() : '';
  const isSafeInternalRedirect =
    rawRedirect.startsWith('/') &&
    !rawRedirect.startsWith('/login') &&
    !rawRedirect.startsWith('//');

  if (!isSafeInternalRedirect) {
    return { name: 'projects' };
  }

  // 401 失效重登场景仅允许同一账号回跳；不同账号登录一律进入工程列表防止跨账号上下文混淆。
  // 普通未登录访问深链（lastInvalidatedUsername 为空）则直接回跳目标站内路由。
  const invalidatedUser = auth.lastInvalidatedUsername?.trim();
  if (invalidatedUser && invalidatedUser.toLowerCase() !== loggedInUsername.toLowerCase()) {
    return { name: 'projects' };
  }
  return rawRedirect;
}

async function handleLoginSubmit(): Promise<void> {
  setNotice('');
  const username = loginUsername.value.trim();
  const password = loginPassword.value;

  if (!username || !password) {
    setNotice('请输入用户名和密码', 'error');
    return;
  }

  submitting.value = true;
  try {
    await auth.login(username, password);
    writeRememberedUsername(rememberUsername.value ? username : null);
    const dest = resolvePostLoginDestination(username);
    auth.lastInvalidatedUsername = null;
    await router.replace(dest);
  } catch (err) {
    setNotice(err instanceof Error ? err.message : '用户名或密码错误', 'error');
  } finally {
    submitting.value = false;
  }
}

async function handleSetupSubmit(): Promise<void> {
  setNotice('');
  const username = setupUsername.value.trim();
  const password = setupPassword.value;
  const confirmPassword = setupConfirmPassword.value;

  if (!username) {
    setNotice('请输入管理员账号', 'error');
    return;
  }
  if (username.length < auth.setupStatus.usernameMinLength) {
    setNotice(`用户名长度不能少于 ${auth.setupStatus.usernameMinLength} 位`, 'error');
    return;
  }
  if (!password || !confirmPassword) {
    setNotice('请输入密码并确认密码', 'error');
    return;
  }
  if (password !== confirmPassword) {
    setNotice('两次输入的密码不一致', 'error');
    return;
  }
  if (password.length < auth.setupStatus.passwordMinLength) {
    setNotice(`密码长度不能少于 ${auth.setupStatus.passwordMinLength} 位`, 'error');
    return;
  }

  submitting.value = true;
  try {
    await auth.setupAdmin(username, password, confirmPassword, setupDisplayName.value);
    writeRememberedUsername(username);
    await router.replace({ name: 'projects' });
  } catch (err) {
    if (isInstallationAlreadyCompletedError(err)) {
      loginUsername.value = username;
      loginPassword.value = '';
      await auth.refreshSetupStatus();
      setNotice(err instanceof Error ? err.message : '系统已完成初始化，请直接登录', 'warning');
      return;
    }
    setNotice(err instanceof Error ? err.message : '管理员初始化失败', 'error');
  } finally {
    submitting.value = false;
  }
}
</script>

<template>
  <div class="cv-optical-stage relative flex h-full w-full flex-col overflow-y-auto px-6 py-4">
    <!-- Shared ClearVision Optical Aura + Reticle Grid -->
    <div aria-hidden="true" class="pointer-events-none fixed inset-0 overflow-hidden">
      <div class="cv-optical-aura absolute -inset-12" />
      <div class="cv-optical-grid absolute inset-0" />
    </div>

    <!-- Seamless transparent frameless titlebar overlay (native drag + window controls on desktop) -->
    <div
      class="fixed inset-x-0 top-0 z-20 flex h-[50px] items-center justify-between select-none"
      :class="desktop.isDesktopHost ? 'cv-window-drag pl-4 pr-0' : 'px-4'"
      data-testid="login-titlebar"
      @mousedown="onDragMouseDown"
      @dblclick="onDragDblClick"
      @contextmenu="onDragContextMenu"
    >
      <div class="flex-1 h-full" aria-hidden="true" />
      <div class="cv-window-no-drag flex h-full items-center gap-1.5">
        <button
          type="button"
          class="cv-mac-glass-pill inline-flex size-8 items-center justify-center rounded-full text-fg-muted hover:text-fg cursor-pointer transition-colors"
          :class="desktop.isDesktopHost && 'mr-1'"
          :title="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
          data-testid="login-theme-toggle"
          @click="handleToggleTheme($event)"
        >
          <Sun v-if="theme === 'dark'" class="size-4" />
          <Moon v-else class="size-4" />
        </button>
        <DesktopWindowControls variant="overlay" />
      </div>
    </div>

    <div
      class="cv-optical-glass-card cv-ai-step-enter relative z-10 mx-auto my-auto w-full max-w-[432px] shrink-0 rounded-[24px]"
      :class="isSetupMode ? 'p-7' : 'p-10'"
    >
      <!-- Centered ClearVision Snowflake Brand Header -->
      <div class="flex flex-col items-center gap-1.5 text-center" :class="isSetupMode ? 'mb-4' : 'mb-8'">
        <div
          class="grid place-items-center rounded-[20px] bg-gradient-to-b from-white to-[#f2f4f8] shadow-[inset_0_1px_0_rgba(255,255,255,0.95),0_10px_24px_-8px_rgba(0,122,255,0.2),0_0_0_0.5px_rgba(0,0,0,0.08)] dark:from-[#262934] dark:to-[#1a1d24] dark:shadow-[inset_0_1px_0_rgba(255,255,255,0.14),0_12px_28px_-8px_rgba(10,132,255,0.28),0_0_0_0.5px_rgba(255,255,255,0.1)]"
          :class="isSetupMode ? 'mb-1 size-13' : 'mb-2 size-16'"
          data-testid="login-brand-logo"
        >
          <ClearVisionLogo :class="isSetupMode ? 'size-7.5' : 'size-9.5'" />
        </div>
        <h1 class="text-[28px] leading-tight font-semibold tracking-[-0.03em] text-fg">ClearVision</h1>
        <p class="text-[13.5px] font-normal text-fg-muted" data-testid="login-subtitle">
          {{ isSetupMode ? '首次启动管理员初始化' : '工业视觉检测平台' }}
        </p>
      </div>

      <!-- Setup Mode Pill Badge -->
      <div
        v-if="isSetupMode"
        class="mx-auto -mt-1 mb-3 flex h-6 w-max items-center rounded-full border border-action/30 bg-action-soft px-2.5 text-xs font-semibold text-action"
        data-testid="login-mode-badge"
      >
        首次初始化
      </div>

      <!-- Normal Login Form -->
      <form
        v-if="!isSetupMode"
        class="grid gap-4"
        novalidate
        data-testid="login-form"
        @submit.prevent="handleLoginSubmit"
      >
        <div class="group grid gap-1.5">
          <label
            for="studio-login-username"
            class="text-[13px] font-semibold text-fg-muted transition-colors group-focus-within:text-action"
          >
            用户名
          </label>
          <input
            id="studio-login-username"
            v-model="loginUsername"
            type="text"
            autocomplete="username"
            placeholder="请输入用户名"
            data-testid="login-username-input"
            class="h-[44px] w-full rounded-xl border border-transparent bg-toolbar px-3.5 text-[14.5px] text-fg shadow-[inset_0_0_0_0.5px_rgba(0,0,0,0.055)] placeholder:text-fg-subtle hover:bg-surface-2 focus:border-action focus:bg-surface focus:shadow-none focus:outline-none focus:ring-[3px] focus:ring-action/20 dark:shadow-[inset_0_0_0_0.5px_rgba(255,255,255,0.06)] transition-all"
          />
        </div>

        <div class="group grid gap-1.5">
          <label
            for="studio-login-password"
            class="text-[13px] font-semibold text-fg-muted transition-colors group-focus-within:text-action"
          >
            密码
          </label>
          <div class="relative">
            <input
              id="studio-login-password"
              v-model="loginPassword"
              :type="showLoginPassword ? 'text' : 'password'"
              autocomplete="current-password"
              placeholder="请输入密码"
              data-testid="login-password-input"
              class="cv-password-input h-[44px] w-full rounded-xl border border-transparent bg-toolbar pl-3.5 pr-[44px] text-[14.5px] text-fg shadow-[inset_0_0_0_0.5px_rgba(0,0,0,0.055)] placeholder:text-fg-subtle hover:bg-surface-2 focus:border-action focus:bg-surface focus:shadow-none focus:outline-none focus:ring-[3px] focus:ring-action/20 dark:shadow-[inset_0_0_0_0.5px_rgba(255,255,255,0.06)] transition-all"
            />
            <button
              type="button"
              tabindex="-1"
              :aria-label="showLoginPassword ? '隐藏密码' : '显示密码'"
              data-testid="login-password-toggle"
              class="absolute top-1/2 right-1.5 grid size-[30px] -translate-y-1/2 place-items-center rounded-lg text-fg-subtle hover:bg-surface-hover hover:text-fg cursor-pointer transition-colors"
              @click="showLoginPassword = !showLoginPassword"
            >
              <EyeOff v-if="showLoginPassword" class="size-[17px]" />
              <Eye v-else class="size-[17px]" />
            </button>
          </div>
        </div>

        <div class="flex min-h-6 items-center justify-between">
          <label class="inline-flex items-center gap-2 text-[13px] text-fg-muted cursor-pointer select-none">
            <input
              v-model="rememberUsername"
              type="checkbox"
              data-testid="login-remember-username"
              class="size-4 accent-action cursor-pointer"
            />
            <span>记住用户名</span>
          </label>
        </div>

        <button
          type="submit"
          :disabled="submitting"
          data-testid="login-submit-btn"
          class="cv-btn-primary-craft mt-1 inline-flex h-[46px] w-full items-center justify-center gap-2 rounded-xl border border-action bg-action px-4 text-[15px] font-semibold text-action-fg hover:bg-action-hover disabled:cursor-not-allowed disabled:opacity-55 cursor-pointer transition-all"
        >
          <Loader2 v-if="submitting" class="size-4 animate-spin" />
          <span>{{ submitting ? '登录中...' : '登录' }}</span>
        </button>
      </form>

      <!-- First-Run Initial Admin Setup Form -->
      <form
        v-else
        class="grid gap-3"
        novalidate
        data-testid="setup-form"
        @submit.prevent="handleSetupSubmit"
      >
        <div class="rounded-xl bg-toolbar px-3.5 py-2.5">
          <h2 class="mb-0.5 text-[14px] font-semibold text-fg">创建系统管理员</h2>
          <p class="text-[12px] leading-snug text-fg-muted">
            当前系统还没有任何账号。请先创建首个管理员后进入软件。
          </p>
        </div>

        <div class="group grid gap-1.5">
          <label
            for="studio-setup-username"
            class="text-[13px] font-semibold text-fg-muted transition-colors group-focus-within:text-action"
          >
            管理员账号
          </label>
          <input
            id="studio-setup-username"
            v-model="setupUsername"
            type="text"
            autocomplete="username"
            placeholder="请输入管理员登录名"
            data-testid="setup-username-input"
            class="h-[42px] w-full rounded-xl border border-transparent bg-toolbar px-3.5 text-sm text-fg shadow-[inset_0_0_0_0.5px_rgba(0,0,0,0.055)] placeholder:text-fg-subtle hover:bg-surface-2 focus:border-action focus:bg-surface focus:shadow-none focus:outline-none focus:ring-[3px] focus:ring-action/20 dark:shadow-[inset_0_0_0_0.5px_rgba(255,255,255,0.06)] transition-all"
          />
        </div>

        <div class="group grid gap-1.5">
          <label
            for="studio-setup-display-name"
            class="text-[13px] font-semibold text-fg-muted transition-colors group-focus-within:text-action"
          >
            显示名称（选填）
          </label>
          <input
            id="studio-setup-display-name"
            v-model="setupDisplayName"
            type="text"
            autocomplete="name"
            placeholder="留空默认使用登录名，如 系统管理员"
            data-testid="setup-display-name-input"
            class="h-[42px] w-full rounded-xl border border-transparent bg-toolbar px-3.5 text-sm text-fg shadow-[inset_0_0_0_0.5px_rgba(0,0,0,0.055)] placeholder:text-fg-subtle hover:bg-surface-2 focus:border-action focus:bg-surface focus:shadow-none focus:outline-none focus:ring-[3px] focus:ring-action/20 dark:shadow-[inset_0_0_0_0.5px_rgba(255,255,255,0.06)] transition-all"
          />
        </div>

        <div class="group grid gap-1.5">
          <label
            for="studio-setup-password"
            class="text-[13px] font-semibold text-fg-muted transition-colors group-focus-within:text-action"
          >
            管理员密码
          </label>
          <div class="relative">
            <input
              id="studio-setup-password"
              v-model="setupPassword"
              :type="showSetupPassword ? 'text' : 'password'"
              autocomplete="new-password"
              placeholder="请输入管理员密码"
              data-testid="setup-password-input"
              class="cv-password-input h-[42px] w-full rounded-xl border border-transparent bg-toolbar pl-3.5 pr-[42px] text-sm text-fg shadow-[inset_0_0_0_0.5px_rgba(0,0,0,0.055)] placeholder:text-fg-subtle hover:bg-surface-2 focus:border-action focus:bg-surface focus:shadow-none focus:outline-none focus:ring-[3px] focus:ring-action/20 dark:shadow-[inset_0_0_0_0.5px_rgba(255,255,255,0.06)] transition-all"
            />
            <button
              type="button"
              tabindex="-1"
              :aria-label="showSetupPassword ? '隐藏密码' : '显示密码'"
              data-testid="setup-password-toggle"
              class="absolute top-1/2 right-1.5 grid size-[30px] -translate-y-1/2 place-items-center rounded-lg text-fg-subtle hover:bg-surface-hover hover:text-fg cursor-pointer transition-colors"
              @click="showSetupPassword = !showSetupPassword"
            >
              <EyeOff v-if="showSetupPassword" class="size-[17px]" />
              <Eye v-else class="size-[17px]" />
            </button>
          </div>
        </div>

        <div class="group grid gap-1.5">
          <label
            for="studio-setup-confirm-password"
            class="text-[13px] font-semibold text-fg-muted transition-colors group-focus-within:text-action"
          >
            确认密码
          </label>
          <div class="relative">
            <input
              id="studio-setup-confirm-password"
              v-model="setupConfirmPassword"
              :type="showSetupConfirmPassword ? 'text' : 'password'"
              autocomplete="new-password"
              placeholder="请再次输入密码"
              data-testid="setup-confirm-password-input"
              class="cv-password-input h-[42px] w-full rounded-xl border border-transparent bg-toolbar pl-3.5 pr-[42px] text-sm text-fg shadow-[inset_0_0_0_0.5px_rgba(0,0,0,0.055)] placeholder:text-fg-subtle hover:bg-surface-2 focus:border-action focus:bg-surface focus:shadow-none focus:outline-none focus:ring-[3px] focus:ring-action/20 dark:shadow-[inset_0_0_0_0.5px_rgba(255,255,255,0.06)] transition-all"
            />
            <button
              type="button"
              tabindex="-1"
              :aria-label="showSetupConfirmPassword ? '隐藏确认密码' : '显示确认密码'"
              data-testid="setup-confirm-password-toggle"
              class="absolute top-1/2 right-1.5 grid size-[30px] -translate-y-1/2 place-items-center rounded-lg text-fg-subtle hover:bg-surface-hover hover:text-fg cursor-pointer transition-colors"
              @click="showSetupConfirmPassword = !showSetupConfirmPassword"
            >
              <EyeOff v-if="showSetupConfirmPassword" class="size-[17px]" />
              <Eye v-else class="size-[17px]" />
            </button>
          </div>
        </div>

        <div class="rounded-xl bg-toolbar p-3.5" data-testid="setup-rules-box">
          <div class="mb-1.5 text-xs font-semibold text-fg-muted">账号要求</div>
          <ul class="grid list-disc gap-1 pl-4 text-xs text-fg-subtle">
            <li v-for="rule in setupRules" :key="rule">{{ rule }}</li>
          </ul>
        </div>

        <button
          type="submit"
          :disabled="submitting"
          data-testid="setup-submit-btn"
          class="cv-btn-primary-craft mt-1 inline-flex h-[46px] w-full items-center justify-center gap-2 rounded-xl border border-action bg-action px-4 text-[15px] font-semibold text-action-fg hover:bg-action-hover disabled:cursor-not-allowed disabled:opacity-55 cursor-pointer transition-all"
        >
          <Loader2 v-if="submitting" class="size-4 animate-spin" />
          <span>{{ submitting ? '初始化中...' : '创建管理员并进入系统' }}</span>
        </button>
      </form>

      <!-- Semantic Notice / Error Banner (supports success/info/warning/error from session events) -->
      <div
        v-if="noticeMessage"
        class="mt-4 rounded-xl border border-transparent px-3.5 py-2.5 text-center text-[13px] leading-snug"
        :class="{
          'bg-ok-soft text-ok-soft-fg': noticeTone === 'success',
          'bg-info-soft text-info-soft-fg': noticeTone === 'info',
          'bg-warn-soft text-warn-soft-fg': noticeTone === 'warning',
          'bg-ng-soft text-ng-soft-fg': noticeTone === 'error',
        }"
        role="alert"
        :data-notice-tone="noticeTone"
        data-testid="login-error-alert"
      >
        {{ noticeMessage }}
      </div>

      <!-- Footer -->
      <div class="border-t border-[var(--cv-hairline)] text-center" :class="isSetupMode ? 'mt-3.5 pt-3' : 'mt-5 pt-4'">
        <p class="text-xs text-fg-subtle" data-testid="login-footer-text">
          {{ isSetupMode ? '初始化完成后将自动登录并进入系统。' : '请输入现有账号登录系统。' }}
        </p>
      </div>
    </div>
  </div>
</template>
