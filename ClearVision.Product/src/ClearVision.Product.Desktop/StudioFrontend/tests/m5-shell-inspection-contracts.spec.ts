import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { flushPromises, mount } from '@vue/test-utils';
import { computed, defineComponent, nextTick } from 'vue';
import AppShell from '@/components/shell/AppShell.vue';
import RuntimeVariablesDrawer from '@/components/inspection/RuntimeVariablesDrawer.vue';
import { Capabilities } from '@/lib/permissions';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { useWorkspaceUnsavedGuard } from '@/lib/useWorkspaceUnsavedGuard';
import { useAuthStore } from '@/stores/auth';
import { useInspectionStore } from '@/stores/inspection';
import { useWorkspaceStore } from '@/stores/workspace';
import { resolveRecoveryActionMeta, translateInspectionStatus } from '@/types/inspection';

describe('M5 Shell, Unsaved Guard & Inspection Contracts', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.localStorage.clear();
    window.sessionStorage.clear();
    syncApiSessionBinding('tok-m5');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('filters unauthorized sidebar items for Operator while keeping unified shell navigation', async () => {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/projects', name: 'projects', component: { template: '<div />' } },
        { path: '/inspection', name: 'inspection', component: { template: '<div />' } },
        { path: '/settings', name: 'settings', component: { template: '<div />' } },
      ],
    });
    await router.push('/projects');
    await router.isReady();

    const auth = useAuthStore();
    auth.token = 'tok-op';
    auth.user = {
      id: 'op-1',
      username: 'operator',
      role: 'Operator',
      capabilities: [Capabilities.INSPECTION_RESULTS_READ],
    };

    const wrapper = mount(AppShell, {
      global: { plugins: [router], stubs: { AccountMenu: true, CommandPalette: true, UiTooltip: { template: '<slot />' } } },
    });
    await nextTick();

    const nav = wrapper.get('nav[aria-label="主导航"]');
    expect(nav.find('[data-testid="nav-projects"]').exists()).toBe(true);
    expect(nav.find('[data-testid="nav-inspection"]').exists()).toBe(true);
    expect(nav.find('[data-testid="nav-settings"]').exists()).toBe(false);
    expect(nav.find('[data-testid="nav-stations"]').exists()).toBe(false);
    expect(nav.find('[data-testid="nav-ai"]').exists()).toBe(false);
    wrapper.unmount();
  });

  it('allows workspace -> same-project inspection without unsaved guard prompt', async () => {
    const workspace = useWorkspaceStore();
    workspace.currentProject = { id: 'p-100', name: 'TestProj', persistenceRevision: 1 };
    workspace.dirty = true;

    let guard!: ReturnType<typeof useWorkspaceUnsavedGuard>;
    const WorkspaceStub = defineComponent({
      setup() {
        guard = useWorkspaceUnsavedGuard({
          dirty: computed(() => workspace.dirty),
          isReadOnly: computed(() => false),
          saveProject: async () => ({ revision: 2 }),
          discardUnsavedChanges: () => { workspace.dirty = false; },
          onSaveError: () => {},
        });
        return {};
      },
      template: '<div data-testid="ws-stub" />',
    });
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/projects/:id/workspace', name: 'workspace', component: WorkspaceStub },
        { path: '/inspection', name: 'inspection', component: { template: '<div />' } },
        { path: '/projects', name: 'projects', component: { template: '<div />' } },
      ],
    });
    await router.push('/projects/p-100/workspace');
    await router.isReady();

    const w = mount({ template: '<router-view />' }, { global: { plugins: [router] } });
    await nextTick();

    await router.push({ name: 'inspection', query: { projectId: 'p-100' } });
    expect(router.currentRoute.value.name).toBe('inspection');
    expect(guard.unsavedGuardOpen.value).toBe(false);

    await router.push('/projects/p-100/workspace');
    await nextTick();
    const leavePromise = router.push('/projects');
    await nextTick();
    expect(guard.unsavedGuardOpen.value).toBe(true);
    guard.handleUnsavedDiscardAndContinue();
    await leavePromise;
    w.unmount();
  });

  it('persists inspection runMode/cameraId per project and maps protection stop reason', () => {
    const store = useInspectionStore();
    store.setProjectRunPreferences('p1', { runMode: 'flow', selectedCameraId: 'cam-a' });
    store.setProjectRunPreferences('p2', { runMode: 'camera', selectedCameraId: 'cam-b' });

    expect(store.getProjectRunPreferences('p1')).toEqual({ runMode: 'flow', selectedCameraId: 'cam-a' });
    expect(store.getProjectRunPreferences('p2')).toEqual({ runMode: 'camera', selectedCameraId: 'cam-b' });
    expect(translateInspectionStatus('Faulted')).toBe('故障停机');
    expect(translateInspectionStatus('Stopped')).toBe('已停止');
    expect(resolveRecoveryActionMeta('ResetAndRestart')?.label).toBe('复位并重启');
    expect(resolveRecoveryActionMeta('OpenRuntimeSettings')?.kind).toBe('settings');
  });

  it('disables runtime variable inputs and mutation buttons while continuous inspection is running', async () => {
    const wrapper = mount(RuntimeVariablesDrawer, {
      attachTo: document.body,
      props: {
        open: true,
        projectId: 'p1',
        variables: [
          {
            variableId: 'v1',
            name: 'Threshold',
            displayName: '阈值',
            valueType: 'Double',
            value: '12.5',
            version: 1,
            updatedAtUtc: null,
            updatedBy: 'admin',
            runId: null,
            operatorId: null,
            manualWriteAllowed: true,
            includeInResultMetadata: true,
          },
        ],
        loading: false,
        mutating: false,
        canEdit: true,
        isProjectRunning: true,
        onRefresh: vi.fn(),
        onUpdateValue: vi.fn(),
        onResetVariable: vi.fn(),
        onResetAll: vi.fn(),
      },
    });
    await flushPromises();

    expect(document.body.querySelector('[data-testid="runtime-vars-running-lock-notice"]')).not.toBeNull();
    expect((document.body.querySelector('[data-testid="runtime-var-input-v1"]') as HTMLInputElement).disabled).toBe(true);
    expect((document.body.querySelector('[data-testid="runtime-var-save-v1"]') as HTMLButtonElement).disabled).toBe(true);
    expect((document.body.querySelector('[data-testid="btn-reset-all-runtime-vars"]') as HTMLButtonElement).disabled).toBe(true);
    wrapper.unmount();
  });
});
