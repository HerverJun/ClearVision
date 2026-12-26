import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { nextTick } from 'vue';
import { mount } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import AppShell from '@/components/shell/AppShell.vue';
import LoginView from '@/views/LoginView.vue';
import { applyStudioTheme } from '@/lib/theme';
import { resetDesktopWindowBridgeForTests } from '@/lib/desktopWindow';
import { useInspectionStore } from '@/stores/inspection';

function createShellRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/login', name: 'login', component: LoginView },
      ...['projects', 'inspection', 'results', 'stations', 'ai', 'settings'].map((name) => ({
        path: `/${name}`,
        name,
        component: { template: '<div />' },
      })),
    ],
  });
}

function installDesktopWebViewMock(options: { supportsNativeDragRegion?: boolean; isDebug?: boolean } = {}) {
  const posted: unknown[] = [];
  const listeners = new Map<string, Set<(e: Event) => void>>();

  const webview = {
    postMessage: vi.fn((msg: unknown) => {
      posted.push(msg);
    }),
    addEventListener: vi.fn((type: string, fn: (e: Event) => void) => {
      let set = listeners.get(type);
      if (!set) {
        set = new Set();
        listeners.set(type, set);
      }
      set.add(fn);
    }),
    removeEventListener: vi.fn((type: string, fn: (e: Event) => void) => {
      listeners.get(type)?.delete(fn);
    }),
  };

  Object.defineProperty(window, '__CLEARVISION_STARTUP__', {
    value: {
      hostKind: 'desktop-webview2',
      desktopChrome: {
        enabled: true,
        supportsNativeDragRegion: options.supportsNativeDragRegion ?? true,
        isDebug: options.isDebug ?? false,
      },
    },
    configurable: true,
    writable: true,
  });

  Object.defineProperty(window, 'chrome', {
    value: { webview },
    configurable: true,
    writable: true,
  });

  return {
    posted,
    emitHostMessage(data: unknown) {
      const event = { data } as unknown as Event;
      for (const fn of listeners.get('message') ?? []) {
        fn(event);
      }
    },
  };
}

function clearDesktopGlobals() {
  resetDesktopWindowBridgeForTests();
  Reflect.deleteProperty(window, '__CLEARVISION_STARTUP__');
  Reflect.deleteProperty(window, 'chrome');
}

describe('Desktop frameless window chrome & bridge contracts', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    clearDesktopGlobals();
    applyStudioTheme('light', { persist: false });
  });

  afterEach(() => {
    clearDesktopGlobals();
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('hides desktop window controls and app menu in browser mode across AppShell and LoginView', async () => {
    const router = createShellRouter();
    await router.push('/projects');
    await router.isReady();

    const shell = mount(AppShell, {
      global: {
        plugins: [router],
        stubs: { AccountMenu: true, CommandPalette: true, UiTooltip: { template: '<slot />' } },
      },
    });
    expect(shell.find('[data-testid="desktop-window-controls"]').exists()).toBe(false);
    expect(shell.find('[data-testid="btn-desktop-app-menu"]').exists()).toBe(false);
    shell.unmount();

    await router.push('/login');
    const login = mount(LoginView, { global: { plugins: [router] } });
    expect(login.find('[data-testid="desktop-window-controls"]').exists()).toBe(false);
    expect(login.find('[data-testid="login-theme-toggle"]').exists()).toBe(true);
    login.unmount();
  });

  it('dispatches native window commands, reflects maximized/inactive states, and syncs theme in WebView2 host', async () => {
    const mock = installDesktopWebViewMock({ supportsNativeDragRegion: true, isDebug: true });
    const router = createShellRouter();
    await router.push('/projects');
    await router.isReady();

    const wrapper = mount(AppShell, {
      global: {
        plugins: [router],
        stubs: { AccountMenu: true, CommandPalette: true, UiTooltip: { template: '<slot />' } },
      },
    });

    expect(wrapper.find('[data-testid="desktop-window-controls"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="btn-desktop-app-menu"]').exists()).toBe(true);
    expect(mock.posted).toContainEqual({ messageType: 'desktopWindow:getState' });
    expect(mock.posted).toContainEqual({ messageType: 'desktopWindow:syncTheme', payload: { theme: 'light' } });

    await wrapper.get('[data-testid="btn-window-minimize"]').trigger('click');
    await wrapper.get('[data-testid="btn-window-maximize"]').trigger('click');
    await wrapper.get('[data-testid="btn-window-close"]').trigger('click');

    expect(mock.posted).toContainEqual({ messageType: 'desktopWindow:minimize' });
    expect(mock.posted).toContainEqual({ messageType: 'desktopWindow:toggleMaximize' });
    expect(mock.posted).toContainEqual({ messageType: 'desktopWindow:close' });

    mock.emitHostMessage({
      messageType: 'desktopWindow:stateChanged',
      payload: { isMaximized: true, isActive: false, theme: 'light', isDebug: true, supportsNativeDragRegion: true },
    });
    await nextTick();

    const maxBtn = wrapper.get('[data-testid="btn-window-maximize"]');
    expect(maxBtn.attributes('title')).toBe('向下还原');
    expect(maxBtn.classes()).toContain('opacity-55');

    applyStudioTheme('dark', { persist: false });
    expect(mock.posted).toContainEqual({ messageType: 'desktopWindow:syncTheme', payload: { theme: 'dark' } });
    wrapper.unmount();
  });

  it('activates fallback drag/dblclick/contextmenu only when native drag region is unavailable', async () => {
    const mock = installDesktopWebViewMock({ supportsNativeDragRegion: false });
    const router = createShellRouter();
    await router.push('/login');
    await router.isReady();

    const wrapper = mount(LoginView, { global: { plugins: [router] } });
    const titlebar = wrapper.get('[data-testid="login-titlebar"]');

    await titlebar.trigger('mousedown', { button: 0, detail: 1 });
    await titlebar.trigger('dblclick');
    await titlebar.trigger('contextmenu');

    expect(mock.posted).toContainEqual({ messageType: 'desktopWindow:startDrag' });
    expect(mock.posted).toContainEqual({ messageType: 'desktopWindow:toggleMaximize' });
    expect(mock.posted).toContainEqual({ messageType: 'desktopWindow:showSystemMenu' });

    // 点击标题栏内部按钮不应误触发拖拽
    const beforeCount = mock.posted.length;
    await wrapper.get('[data-testid="login-theme-toggle"]').trigger('mousedown', { button: 0, detail: 1 });
    expect(mock.posted.slice(beforeCount)).not.toContainEqual({ messageType: 'desktopWindow:startDrag' });
    wrapper.unmount();
  });

  it('shows live inspection breathing indicator on nav item only while realtime inspection is active', async () => {
    const router = createShellRouter();
    await router.push('/projects');
    await router.isReady();

    const inspection = useInspectionStore();
    const wrapper = mount(AppShell, {
      global: {
        plugins: [router],
        stubs: { AccountMenu: true, CommandPalette: true, UiTooltip: { template: '<slot />' } },
      },
    });
    expect(wrapper.find('[data-testid="nav-inspection-live-dot"]').exists()).toBe(false);

    inspection.runtimeState.status = 'running';
    await nextTick();
    expect(wrapper.find('[data-testid="nav-inspection-live-dot"]').exists()).toBe(true);

    inspection.runtimeState.status = 'idle';
    await nextTick();
    expect(wrapper.find('[data-testid="nav-inspection-live-dot"]').exists()).toBe(false);
    wrapper.unmount();
  });
});
