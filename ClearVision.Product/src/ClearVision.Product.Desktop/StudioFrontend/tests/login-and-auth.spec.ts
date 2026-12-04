import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { mount, flushPromises } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import LoginView from '@/views/LoginView.vue';
import {
  AUTH_BINDING_CHANGED_EVENT,
  INSTALLATION_ALREADY_COMPLETED_CODE,
  REMEMBERED_USERNAME_KEY,
  useAuthStore,
} from '@/stores/auth';
import { apiClient } from '@/lib/apiClient';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

function createTestRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/login', name: 'login', component: LoginView },
      { path: '/projects', name: 'projects', component: { template: '<div>projects</div>' } },
    ],
  });
}

describe('auth store binding notifications & LoginView login/setup flows', () => {
  let bindingEvents = 0;
  const onBindingChanged = () => {
    bindingEvents += 1;
  };

  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.clear();
    window.localStorage.clear();
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    bindingEvents = 0;
    window.addEventListener(AUTH_BINDING_CHANGED_EVENT, onBindingChanged);
  });

  afterEach(() => {
    window.removeEventListener(AUTH_BINDING_CHANGED_EVENT, onBindingChanged);
    vi.restoreAllMocks();
  });

  it('notifies WebMessageBridge binding change across login, setupAdmin, logout, and 401 unauthorized', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/auth/login')) {
        return jsonResponse({ token: 'tok-login', user: { username: 'admin', role: 'Admin' } });
      }
      if (url.endsWith('/auth/setup-admin')) {
        const body = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>;
        expect(body.confirmPassword).toBe('InitPass#123');
        return jsonResponse({ token: 'tok-setup', user: { username: 'rootadmin', role: 'Admin' } });
      }
      if (url.endsWith('/auth/logout')) {
        return jsonResponse({ ok: true });
      }
      if (url.endsWith('/projects')) {
        return jsonResponse({ error: 'Unauthorized' }, 401);
      }
      return jsonResponse({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    const auth = useAuthStore();

    // 1. Normal login
    await auth.login('admin', 'secret');
    expect(bindingEvents).toBe(1);
    expect(window.sessionStorage.getItem('cv_auth_token')).toBe('tok-login');

    // 2. Logout
    await auth.logout();
    expect(bindingEvents).toBe(2);
    expect(window.sessionStorage.getItem('cv_auth_token')).toBeNull();

    // 3. Initial admin setup
    await auth.setupAdmin('rootadmin', 'InitPass#123', 'InitPass#123');
    expect(bindingEvents).toBe(3);
    expect(window.sessionStorage.getItem('cv_auth_token')).toBe('tok-setup');

    // 4. 401 on protected endpoint clears session & emits binding change
    await expect(apiClient.get('/projects')).rejects.toThrow();
    expect(bindingEvents).toBe(4);
    expect(auth.isAuthenticated).toBe(false);
    expect(window.sessionStorage.getItem('cv_auth_token')).toBeNull();
  });

  it('renders legacy brand reticle & subtitle, toggles password visibility, and remembers only username', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/auth/login')) {
        return jsonResponse({ token: 'tok-1', user: { username: 'operator01', role: 'Engineer' } });
      }
      return jsonResponse({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    const router = createTestRouter();
    await router.push('/login');
    await router.isReady();

    const wrapper = mount(LoginView, { global: { plugins: [router] } });

    expect(wrapper.find('[data-testid="login-brand-logo"] svg').exists()).toBe(true);
    expect(wrapper.get('[data-testid="login-subtitle"]').text()).toBe('工业视觉检测平台');

    const pwdInput = wrapper.get('[data-testid="login-password-input"]');
    expect(pwdInput.attributes('type')).toBe('password');
    await wrapper.get('[data-testid="login-password-toggle"]').trigger('click');
    expect(pwdInput.attributes('type')).toBe('text');

    await wrapper.get('[data-testid="login-username-input"]').setValue('operator01');
    await pwdInput.setValue('MySecret99!');
    await wrapper.get('[data-testid="login-remember-username"]').setValue(true);
    await wrapper.get('[data-testid="login-form"]').trigger('submit');
    await flushPromises();

    // Only username is persisted, never password
    expect(window.localStorage.getItem(REMEMBERED_USERNAME_KEY)).toBe('operator01');
    expect(JSON.stringify(window.localStorage)).not.toContain('MySecret99!');

    // Remount restores remembered username & checked state
    const wrapper2 = mount(LoginView, { global: { plugins: [router] } });
    expect((wrapper2.get('[data-testid="login-username-input"]').element as HTMLInputElement).value).toBe('operator01');
    expect((wrapper2.get('[data-testid="login-remember-username"]').element as HTMLInputElement).checked).toBe(true);

    wrapper.unmount();
    wrapper2.unmount();
  });

  it('displays server setup-status rules, blocks mismatched confirmPassword locally, and falls back to login on 409 preserving username', async () => {
    let setupStatusCalls = 0;
    let setupPostCalls = 0;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/auth/setup-status')) {
        setupStatusCalls += 1;
        if (setupStatusCalls === 1) {
          return jsonResponse({
            requiresInitialAdminSetup: true,
            usernameMinLength: 4,
            passwordMinLength: 8,
            requiresUppercase: false,
            requiresLowercase: false,
            requiresDigit: true,
          });
        }
        return jsonResponse({
          requiresInitialAdminSetup: false,
          usernameMinLength: 4,
          passwordMinLength: 8,
          requiresUppercase: false,
          requiresLowercase: false,
          requiresDigit: true,
        });
      }
      if (url.endsWith('/auth/setup-admin')) {
        setupPostCalls += 1;
        const body = JSON.parse(String(init?.body ?? '{}')) as Record<string, unknown>;
        expect(body).toEqual({
          username: 'chief_admin',
          password: 'Password123',
          confirmPassword: 'Password123',
        });
        return jsonResponse(
          {
            code: INSTALLATION_ALREADY_COMPLETED_CODE,
            error: '系统已完成初始化，请直接登录',
          },
          409
        );
      }
      return jsonResponse({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    const auth = useAuthStore();
    await auth.refreshSetupStatus();

    const router = createTestRouter();
    await router.push('/login');
    await router.isReady();
    const wrapper = mount(LoginView, { global: { plugins: [router] } });

    expect(wrapper.get('[data-testid="login-mode-badge"]').text()).toBe('首次初始化');
    const rulesText = wrapper.get('[data-testid="setup-rules-box"]').text();
    expect(rulesText).toContain('用户名至少 4 位');
    expect(rulesText).toContain('密码长度不少于 8 位');
    expect(rulesText).toContain('数字');

    // Mismatched passwords must be rejected locally without sending setup-admin request
    await wrapper.get('[data-testid="setup-username-input"]').setValue('chief_admin');
    await wrapper.get('[data-testid="setup-password-input"]').setValue('Password123');
    await wrapper.get('[data-testid="setup-confirm-password-input"]').setValue('Password999');
    await wrapper.get('[data-testid="setup-form"]').trigger('submit');
    await flushPromises();

    expect(setupPostCalls).toBe(0);
    expect(wrapper.get('[data-testid="login-error-alert"]').text()).toContain('两次输入的密码不一致');

    // Matching passwords -> 409 INSTALLATION_ALREADY_COMPLETED -> refresh status & switch to login preserving username
    await wrapper.get('[data-testid="setup-confirm-password-input"]').setValue('Password123');
    await wrapper.get('[data-testid="setup-form"]').trigger('submit');
    await flushPromises();

    expect(setupPostCalls).toBe(1);
    expect(setupStatusCalls).toBe(2);
    expect(wrapper.find('[data-testid="login-form"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="setup-form"]').exists()).toBe(false);
    expect((wrapper.get('[data-testid="login-username-input"]').element as HTMLInputElement).value).toBe(
      'chief_admin'
    );
    expect(wrapper.get('[data-testid="login-error-alert"]').text()).toContain('系统已完成初始化');
    wrapper.unmount();
  });
});
