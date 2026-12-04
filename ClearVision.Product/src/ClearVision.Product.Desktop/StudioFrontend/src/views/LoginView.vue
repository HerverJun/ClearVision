<script setup lang="ts">
import { computed, ref } from 'vue';
import { useRouter } from 'vue-router';
import { ArrowLeftRight, Eye, EyeOff, Loader2, Moon, Sun } from 'lucide-vue-next';
import {
  REMEMBERED_USERNAME_KEY,
  isInstallationAlreadyCompletedError,
  useAuthStore,
} from '@/stores/auth';

const router = useRouter();
const auth = useAuthStore();

const theme = ref<'light' | 'dark'>(
  document.documentElement.dataset.theme === 'dark' ? 'dark' : 'light'
);

function readRememberedUsername(): string {
  try {
    return window.localStorage.getItem(REMEMBERED_USERNAME_KEY) || '';
  } catch {
    return '';
  }
}

const initialRememberedUsername = readRememberedUsername();

// 普通登录表单状态
const loginUsername = ref(initialRememberedUsername);
const loginPassword = ref('');
const rememberUsername = ref(Boolean(initialRememberedUsername));
const showLoginPassword = ref(false);

// 首次初始化表单状态
const setupUsername = ref('');
const setupPassword = ref('');
const setupConfirmPassword = ref('');
const showSetupPassword = ref(false);
const showSetupConfirmPassword = ref(false);

const submitting = ref(false);
const errorMessage = ref('');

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

function toggleTheme(): void {
  const next = theme.value === 'dark' ? 'light' : 'dark';
  theme.value = next;
  document.documentElement.dataset.theme = next;
  document.documentElement.style.colorScheme = next;
  try {
    window.localStorage.setItem('cv_theme', next);
  } catch {
    // ignore
  }
  window.dispatchEvent(new CustomEvent('cv:theme-changed', { detail: { theme: next } }));
}

function backToLegacy(): void {
  window.location.assign('/login.html');
}

async function handleLoginSubmit(): Promise<void> {
  errorMessage.value = '';
  const username = loginUsername.value.trim();
  const password = loginPassword.value;

  if (!username || !password) {
    errorMessage.value = '请输入用户名和密码';
    return;
  }

  submitting.value = true;
  try {
    await auth.login(username, password);
    writeRememberedUsername(rememberUsername.value ? username : null);
    await router.replace({ name: 'projects' });
  } catch (err) {
    errorMessage.value = err instanceof Error ? err.message : '用户名或密码错误';
  } finally {
    submitting.value = false;
  }
}

async function handleSetupSubmit(): Promise<void> {
  errorMessage.value = '';
  const username = setupUsername.value.trim();
  const password = setupPassword.value;
  const confirmPassword = setupConfirmPassword.value;

  if (!username) {
    errorMessage.value = '请输入管理员账号';
    return;
  }
  if (username.length < auth.setupStatus.usernameMinLength) {
    errorMessage.value = `用户名长度不能少于 ${auth.setupStatus.usernameMinLength} 位`;
    return;
  }
  if (!password || !confirmPassword) {
    errorMessage.value = '请输入密码并确认密码';
    return;
  }
  if (password !== confirmPassword) {
    errorMessage.value = '两次输入的密码不一致';
    return;
  }
  if (password.length < auth.setupStatus.passwordMinLength) {
    errorMessage.value = `密码长度不能少于 ${auth.setupStatus.passwordMinLength} 位`;
    return;
  }

  submitting.value = true;
  try {
    await auth.setupAdmin(username, password, confirmPassword);
    writeRememberedUsername(username);
    await router.replace({ name: 'projects' });
  } catch (err) {
    if (isInstallationAlreadyCompletedError(err)) {
      loginUsername.value = username;
      loginPassword.value = '';
      await auth.refreshSetupStatus();
      errorMessage.value = err instanceof Error ? err.message : '系统已完成初始化，请直接登录';
      return;
    }
    errorMessage.value = err instanceof Error ? err.message : '管理员初始化失败';
  } finally {
    submitting.value = false;
  }
}

</script>

<template>
  <div class="relative flex min-h-full w-full items-center justify-center overflow-y-auto bg-bg p-6">
    <!-- Subtle top-right host utilities without breaking centered card symmetry -->
    <div class="fixed top-4 right-4 z-10 flex items-center gap-1.5">
      <button
        type="button"
        class="inline-flex h-8 items-center gap-1.5 rounded-md border border-border bg-surface px-2.5 text-xs font-medium text-fg-muted hover:border-border-strong hover:text-fg cursor-pointer transition-colors"
        title="切换到旧前端入口"
        data-testid="login-switch-legacy"
        @click="backToLegacy"
      >
        <ArrowLeftRight class="size-3.5" />
        <span>旧入口</span>
      </button>
      <button
        type="button"
        class="inline-flex size-8 items-center justify-center rounded-md border border-border bg-surface text-fg-muted hover:border-border-strong hover:text-fg cursor-pointer transition-colors"
        :title="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
        data-testid="login-theme-toggle"
        @click="toggleTheme"
      >
        <Sun v-if="theme === 'dark'" class="size-3.5" />
        <Moon v-else class="size-3.5" />
      </button>
    </div>

    <div class="w-full max-w-[420px] rounded-[10px] border border-border bg-surface p-9 cv-shadow-float">
      <!-- Centered ClearVision Hexagonal Reticle Brand Header (Legacy Parity) -->
      <div class="mb-7 flex flex-col items-center gap-1.5 text-center">
        <div
          class="mb-1.5 grid size-[52px] place-items-center rounded-[10px] border border-action/30 bg-action-soft text-action"
          data-testid="login-brand-logo"
        >
          <svg viewBox="0 0 64 64" class="size-[29px]" fill="none" xmlns="http://www.w3.org/2000/svg" aria-hidden="true">
            <path d="M32 4L58 19V45L32 60L6 45V19L32 4Z" stroke="currentColor" stroke-width="3" stroke-linecap="round" stroke-linejoin="round" />
            <circle cx="32" cy="32" r="16" stroke="currentColor" stroke-width="3" />
            <path d="M32 16V22" stroke="currentColor" stroke-width="2" stroke-linecap="round" />
            <path d="M32 42V48" stroke="currentColor" stroke-width="2" stroke-linecap="round" />
            <path d="M48 32H42" stroke="currentColor" stroke-width="2" stroke-linecap="round" />
            <path d="M22 32H16" stroke="currentColor" stroke-width="2" stroke-linecap="round" />
            <circle cx="32" cy="32" r="6" fill="currentColor" />
          </svg>
        </div>
        <h1 class="text-[27px] leading-tight font-bold tracking-[-0.03em] text-fg">ClearVision</h1>
        <p class="text-[13px] font-medium text-fg-muted" data-testid="login-subtitle">
          {{ isSetupMode ? '首次启动管理员初始化' : '工业视觉检测平台' }}
        </p>
      </div>

      <!-- Setup Mode Pill Badge -->
      <div
        v-if="isSetupMode"
        class="mx-auto -mt-2 mb-5 flex h-6 w-max items-center rounded-full border border-action/30 bg-action-soft px-2.5 text-[11px] font-semibold text-action"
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
            class="text-xs font-semibold text-fg-muted transition-colors group-focus-within:text-action"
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
            class="h-[42px] w-full rounded-md border border-border bg-surface px-3 text-sm text-fg placeholder:text-fg-subtle hover:border-border-strong focus:border-action focus:outline-none focus:ring-[3px] focus:ring-action/15 transition-colors"
          />
        </div>

        <div class="group grid gap-1.5">
          <label
            for="studio-login-password"
            class="text-xs font-semibold text-fg-muted transition-colors group-focus-within:text-action"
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
              class="cv-password-input h-[42px] w-full rounded-md border border-border bg-surface pl-3 pr-[42px] text-sm text-fg placeholder:text-fg-subtle hover:border-border-strong focus:border-action focus:outline-none focus:ring-[3px] focus:ring-action/15 transition-colors"
            />
            <button
              type="button"
              tabindex="-1"
              :aria-label="showLoginPassword ? '隐藏密码' : '显示密码'"
              data-testid="login-password-toggle"
              class="absolute top-1/2 right-1.5 grid size-[30px] -translate-y-1/2 place-items-center rounded text-fg-subtle hover:bg-toolbar hover:text-fg-muted cursor-pointer transition-colors"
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
          class="mt-0.5 inline-flex h-[44px] w-full items-center justify-center gap-2 rounded-md border border-action bg-action px-4 text-sm font-semibold text-action-fg hover:border-action-hover hover:bg-action-hover disabled:cursor-not-allowed disabled:opacity-55 cursor-pointer transition-colors"
        >
          <Loader2 v-if="submitting" class="size-4 animate-spin" />
          <span>{{ submitting ? '登录中...' : '登录' }}</span>
        </button>
      </form>

      <!-- First-Run Initial Admin Setup Form -->
      <form
        v-else
        class="grid gap-4"
        novalidate
        data-testid="setup-form"
        @submit.prevent="handleSetupSubmit"
      >
        <div class="rounded-md border border-border bg-toolbar p-3">
          <h2 class="mb-1 text-[15px] font-semibold text-fg">创建系统管理员</h2>
          <p class="text-[13px] leading-relaxed text-fg-muted">
            当前系统还没有任何账号。请先创建首个管理员后进入软件。
          </p>
        </div>

        <div class="group grid gap-1.5">
          <label
            for="studio-setup-username"
            class="text-xs font-semibold text-fg-muted transition-colors group-focus-within:text-action"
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
            class="h-[42px] w-full rounded-md border border-border bg-surface px-3 text-sm text-fg placeholder:text-fg-subtle hover:border-border-strong focus:border-action focus:outline-none focus:ring-[3px] focus:ring-action/15 transition-colors"
          />
        </div>

        <div class="group grid gap-1.5">
          <label
            for="studio-setup-password"
            class="text-xs font-semibold text-fg-muted transition-colors group-focus-within:text-action"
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
              class="cv-password-input h-[42px] w-full rounded-md border border-border bg-surface pl-3 pr-[42px] text-sm text-fg placeholder:text-fg-subtle hover:border-border-strong focus:border-action focus:outline-none focus:ring-[3px] focus:ring-action/15 transition-colors"
            />
            <button
              type="button"
              tabindex="-1"
              :aria-label="showSetupPassword ? '隐藏密码' : '显示密码'"
              data-testid="setup-password-toggle"
              class="absolute top-1/2 right-1.5 grid size-[30px] -translate-y-1/2 place-items-center rounded text-fg-subtle hover:bg-toolbar hover:text-fg-muted cursor-pointer transition-colors"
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
            class="text-xs font-semibold text-fg-muted transition-colors group-focus-within:text-action"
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
              class="cv-password-input h-[42px] w-full rounded-md border border-border bg-surface pl-3 pr-[42px] text-sm text-fg placeholder:text-fg-subtle hover:border-border-strong focus:border-action focus:outline-none focus:ring-[3px] focus:ring-action/15 transition-colors"
            />
            <button
              type="button"
              tabindex="-1"
              :aria-label="showSetupConfirmPassword ? '隐藏确认密码' : '显示确认密码'"
              data-testid="setup-confirm-password-toggle"
              class="absolute top-1/2 right-1.5 grid size-[30px] -translate-y-1/2 place-items-center rounded text-fg-subtle hover:bg-toolbar hover:text-fg-muted cursor-pointer transition-colors"
              @click="showSetupConfirmPassword = !showSetupConfirmPassword"
            >
              <EyeOff v-if="showSetupConfirmPassword" class="size-[17px]" />
              <Eye v-else class="size-[17px]" />
            </button>
          </div>
        </div>

        <div class="rounded-md border border-border bg-toolbar p-3" data-testid="setup-rules-box">
          <div class="mb-1.5 text-xs font-semibold text-fg-muted">账号要求</div>
          <ul class="grid list-disc gap-1 pl-4 text-xs text-fg-subtle">
            <li v-for="rule in setupRules" :key="rule">{{ rule }}</li>
          </ul>
        </div>

        <button
          type="submit"
          :disabled="submitting"
          data-testid="setup-submit-btn"
          class="mt-0.5 inline-flex h-[44px] w-full items-center justify-center gap-2 rounded-md border border-action bg-action px-4 text-sm font-semibold text-action-fg hover:border-action-hover hover:bg-action-hover disabled:cursor-not-allowed disabled:opacity-55 cursor-pointer transition-colors"
        >
          <Loader2 v-if="submitting" class="size-4 animate-spin" />
          <span>{{ submitting ? '初始化中...' : '创建管理员并进入系统' }}</span>
        </button>
      </form>

      <!-- Error Notice -->
      <div
        v-if="errorMessage"
        class="mt-4 rounded-md border border-ng/30 bg-ng-soft px-3 py-2.5 text-center text-[13px] leading-snug text-ng-soft-fg"
        role="alert"
        data-testid="login-error-alert"
      >
        {{ errorMessage }}
      </div>

      <!-- Footer -->
      <div class="mt-5 border-t border-border pt-4 text-center">
        <p class="text-[11px] text-fg-subtle" data-testid="login-footer-text">
          {{ isSetupMode ? '初始化完成后将自动登录并进入系统。' : '请输入现有账号登录系统。' }}
        </p>
      </div>
    </div>
  </div>
</template>
