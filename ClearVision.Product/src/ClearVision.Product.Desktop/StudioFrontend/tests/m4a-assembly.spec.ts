import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { flushPromises, mount } from '@vue/test-utils';
import AppShell from '@/components/shell/AppShell.vue';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { applyStudioTheme } from '@/lib/theme';
import { installAuthSessionHooks } from '@/router';
import { useAiAgentStore } from '@/stores/aiAgent';
import { useAiModelsStore } from '@/stores/aiModels';
import { useAuthStore } from '@/stores/auth';
import { useCommunicationProfilesStore } from '@/stores/communicationProfiles';
import { useDatabaseMaintenanceStore } from '@/stores/databaseMaintenance';
import { useGeneralSettingsStore } from '@/stores/generalSettings';
import { useUsersStore } from '@/stores/users';
import AiAssistantView from '@/views/AiAssistantView.vue';
import SettingsView from '@/views/SettingsView.vue';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const ALL_TABS: ReadonlyArray<readonly [string, string]> = [
  ['general', 'general-settings-tab'],
  ['camera', 'camera-settings-tab'],
  ['communication', 'communication-settings-tab'],
  ['station', 'station-communication-tab'],
  ['runtime', 'runtime-settings-tab'],
  ['storage', 'storage-settings-tab'],
  ['ai', 'ai-settings-tab'],
  ['users', 'user-management-tab'],
  ['database', 'database-maintenance-tab'],
];

const DB_STATUS_OK = {
  databasePath: 'C:\\vision.db', exists: true, state: 'Healthy', schemaVersion: 12, currentSchemaVersion: 12,
  appliedMigrations: [], pendingMigrations: [], missingSchemaItems: [], integrityCheck: 'ok',
  foreignKeyViolationCount: 0, rowCounts: {}, issues: [], databaseSizeBytes: 1024, walSizeBytes: 0,
  backupRootDirectory: 'C:\\backups', packageRootDirectory: 'C:\\packages', packageFileCount: 0,
};

const ADMIN_CAPS = Object.values(Capabilities);

function buildTestRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/login', name: 'login', component: { template: '<div data-testid="login-stub" />' } },
      { path: '/projects', name: 'projects', component: { template: '<div data-testid="projects-stub" />' } },
      { path: '/projects/:id/workspace', name: 'workspace', component: { template: '<div />' } },
      { path: '/inspection', name: 'inspection', component: { template: '<div />' } },
      { path: '/results', name: 'results', component: { template: '<div />' } },
      { path: '/stations', name: 'stations', component: { template: '<div />' } },
      { path: '/ai', name: 'ai', component: AiAssistantView },
      { path: '/settings', name: 'settings', component: SettingsView },
    ],
  });
}

function stubSettingsAndAiApi() {
  vi.stubGlobal(
    'fetch',
    vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/settings')) {
        return json({
          revision: 5,
          general: { softwareTitle: 'ClearVision Studio', theme: 'light', autoStart: false },
          runtime: { autoRunEnabled: false, stopOnConsecutiveNg: 5, missingMaterialTimeoutSeconds: 30 },
          storage: { imageSavePath: 'D:\\Images', savePolicy: 'NgOnly', retentionDays: 30, minFreeSpaceGb: 10 },
          security: { passwordMinLength: 8, loginFailureLockoutCount: 5, sessionTimeoutMinutes: 30 },
        });
      }
      if (url.includes('/settings/disk-usage')) return json({ path: 'D:\\Images', availableFreeSpaceBytes: 10e9, totalSizeBytes: 100e9 });
      if (url.endsWith('/settings/database/status')) return json(DB_STATUS_OK);
      if (url.endsWith('/cameras/bindings')) return json({ bindings: [], activeCameraId: '' });
      if (url.endsWith('/trigger-input/serial-photoelectric-ports')) return json({ ports: [] });
      if (url.endsWith('/communication/profiles')) {
        return json({ success: true, revision: 1, plcProfiles: [], tcpProfiles: [], serialProfiles: [] });
      }
      if (url.endsWith('/communication/profiles/options')) {
        return json({ success: true, plcProfiles: [], tcpProfiles: [], serialProfiles: [] });
      }
      if (url.endsWith('/station-communication/settings')) {
        return json({ saved: { enabled: false, listenMode: 'Loopback', port: 5000 }, currentRunning: { enabled: false, port: 5000 }, requiresRestart: false });
      }
      if (url.endsWith('/users')) return json([{ id: 'u1', username: 'admin', displayName: 'Admin', role: 'Admin', isActive: true }]);
      if (url.endsWith('/settings/theme')) return json({ theme: 'dark', revision: 6, noOp: false });
      if (url.endsWith('/ai/catalog')) return json({ presets: [], customProtocols: [] });
      if (url.endsWith('/ai/models')) return json([{ id: 'm-def', name: 'DeepSeek', displayName: 'DeepSeek', provider: 'OpenAI Compatible', providerId: 'p1', hasApiKey: false, model: 'deepseek-chat', baseUrl: 'https://api.deepseek.com', timeoutMs: 60000, isActive: true, isEnabled: true, protocol: 'openai_compatible', wireApi: 'chat_completions', lastTestStatus: 'untested' }]);
      if (url.endsWith('/ai/providers')) return json([{ id: 'p1', presetId: 'deepseek', name: 'DeepSeek', provider: 'OpenAI Compatible', protocol: 'openai_compatible', defaultWireApi: 'chat_completions', apiFormat: 'openai_chat', baseUrl: 'https://api.deepseek.com', authMode: 'bearer', hasApiKey: false, apiKeyMasked: '', supportsModelDiscovery: true, supportsAgentV2: true, modelCount: 1 }]);
      if (url.endsWith('/ai/routing')) return json({ activeModelId: 'm-def' });
      if (url.endsWith('/ai-v2/models')) return json({ models: [] });
      if (url.endsWith('/auth/logout')) return json({ ok: true });
      return json({});
    })
  );
}

describe('M4A-3 assembly: 10/10 settings tabs, /ai nav, theme sync & logout reset', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-m4a3');
    syncApiSessionBinding('tok-m4a3');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    applyStudioTheme('light', { persist: false });
    const auth = useAuthStore();
    auth.token = 'tok-m4a3';
    auth.initialized = true;
    auth.user = { id: 'u1', username: 'admin', displayName: 'Admin', role: 'Admin', capabilities: ADMIN_CAPS };
    stubSettingsAndAiApi();
  });

  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('mounts all 10 settings tabs defaulting to general and routes /ai <-> /settings?tab=ai via AppShell', async () => {
    const router = buildTestRouter();
    await router.push('/settings');
    await router.isReady();
    const wrapper = mount(
      { components: { AppShell }, template: '<AppShell><router-view /></AppShell>' },
      { attachTo: document.body, global: { plugins: [router], stubs: { DialogPortal: { template: '<div><slot /></div>' } } } }
    );
    await flushPromises();

    expect(wrapper.findAll('[data-testid^="settings-tab-"]').length).toBe(9);
    expect(wrapper.find('[data-testid="general-settings-tab"]').exists()).toBe(true);
    expect([wrapper.get('[data-testid="shell-brand-title"]').text(), document.title]).toEqual(['ClearVision Studio', 'ClearVision Studio']);

    for (const [tabId, panelTestId] of ALL_TABS) {
      await wrapper.get(`[data-testid="settings-tab-${tabId}"]`).trigger('click');
      await vi.waitFor(() => {
        expect(wrapper.find(`[data-testid="${panelTestId}"]`).exists()).toBe(true);
      });
      await flushPromises();
      if (tabId === 'ai') expect(wrapper.get('[data-testid="ai-workspace-provider-name"]').text()).toBe('DeepSeek');
    }

    await wrapper.get('[data-testid="nav-ai"]').trigger('click');
    await vi.waitFor(() => {
      expect(wrapper.find('[data-testid="ai-assistant-view"]').exists()).toBe(true);
    });
    expect(router.currentRoute.value.name).toBe('ai');
    expect(wrapper.findAll('main').length).toBe(1);

    await wrapper.get('[data-testid="btn-goto-ai-settings"]').trigger('click');
    await vi.waitFor(() => {
      expect(wrapper.find('[data-testid="ai-settings-tab"]').exists()).toBe(true);
    });
    expect(router.currentRoute.value.name).toBe('settings');
    expect(router.currentRoute.value.query.tab).toBe('ai');

    expect(wrapper.get('[data-testid="btn-toggle-theme"]').attributes('title')).toBe('切换深色主题');
    await wrapper.get('[data-testid="btn-toggle-theme"]').trigger('click');
    await flushPromises();
    expect([wrapper.get('[data-testid="btn-toggle-theme"]').attributes('title'), useGeneralSettingsStore().draft.theme]).toEqual(['切换浅色主题', 'dark']);

    wrapper.unmount();
  });

  it('resets all five M4A stores when auth session hooks clear on logout', async () => {
    const router = buildTestRouter();
    await router.push('/ai');
    await router.isReady();
    installAuthSessionHooks(router);

    const general = useGeneralSettingsStore();
    const communication = useCommunicationProfilesStore();
    const users = useUsersStore();
    const db = useDatabaseMaintenanceStore();
    const aiModels = useAiModelsStore();
    const aiAgent = useAiAgentStore();

    general.revision = 9;
    communication.revision = 7;
    users.users = [{ id: 'u2', username: 'op', displayName: 'Op', role: 'Operator', isActive: true, lastLoginAt: null }];
    db.status = { ...DB_STATUS_OK };
    aiModels.selectedProviderId = 'p1';
    aiAgent.sessionId = 'sess-old';
    aiAgent.selectedModelId = 'm-1';

    await useAuthStore().logout();
    await flushPromises();

    expect(general.revision).toBeNull();
    expect(communication.revision).toBeNull();
    expect(users.users).toEqual([]);
    expect(db.status).toBeNull();
    expect(aiModels.selectedProviderId).toBeNull();
    expect([aiAgent.sessionId, aiAgent.selectedModelId]).toEqual([null, '']);
  });
});
