import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { nextTick, ref } from 'vue';
import { mount } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import AppShell from '@/components/shell/AppShell.vue';
import SettingsView from '@/views/SettingsView.vue';
import {
  useWorkspacePanelFocus,
  type CollapsiblePanelHandle,
  type PanelStorageAdapter,
} from '@/lib/useWorkspacePanelFocus';
import { useResizableRightPanels } from '@/lib/useResizableRightPanels';
import { Capabilities } from '@/lib/permissions';
import { useAuthStore } from '@/stores/auth';
import { useWorkspaceStore } from '@/stores/workspace';

function createMockPanel(initialSize: number, onStateChange: (collapsed: boolean) => void) {
  let size = initialSize;
  const handle: CollapsiblePanelHandle = {
    collapse: vi.fn(() => onStateChange(true)),
    expand: vi.fn(() => onStateChange(false)),
    getSize: vi.fn(() => size),
    resize: vi.fn((next: number) => {
      size = next;
    }),
  };
  return handle;
}

describe('Apple HIG Slice 1: Shell slimming, workspace responsive collapse & settings guides', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
  });

  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('removes redundant footer while surfacing readonly badge in titlebar and project name without rev # in context bar', async () => {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/projects', name: 'projects', component: { template: '<div />' } },
        { path: '/projects/:id/workspace', name: 'workspace', component: { template: '<div />' } },
      ],
    });
    await router.push('/projects/p-1/workspace');
    await router.isReady();

    const auth = useAuthStore();
    auth.token = 'tok-op';
    auth.user = { id: 'o1', username: 'op', role: 'Operator', capabilities: [Capabilities.INSPECTION_RESULTS_READ] };

    const workspace = useWorkspaceStore();
    workspace.currentProject = { id: 'p-1', name: '焊点检测', persistenceRevision: 7 };
    workspace.persistenceRevision = 7;

    const wrapper = mount(AppShell, {
      global: {
        plugins: [router],
        stubs: { AccountMenu: true, CommandPalette: true, UiTooltip: { template: '<slot />' } },
      },
    });
    await nextTick();

    expect(wrapper.find('footer').exists()).toBe(false);
    expect(wrapper.find('header [data-testid="footer-readonly-badge"]').exists()).toBe(true);
    expect(wrapper.get('[data-testid="topbar-project-context"]').text()).toContain('焊点检测');
    expect(wrapper.get('[data-testid="topbar-project-context"]').text()).not.toContain('rev #');
    wrapper.unmount();
  });

  it('auto-collapses preview panel below 1180px without mutating storage, restores at >= 1220px, and respects manual override', () => {
    const storageMap = new Map<string, string>();
    const baseStorage: PanelStorageAdapter = {
      getItem: (k) => storageMap.get(k) ?? null,
      setItem: vi.fn((k, v) => storageMap.set(k, v)),
    };

    const inspectorRef = ref<CollapsiblePanelHandle | null>(null);
    const previewRef = ref<CollapsiblePanelHandle | null>(null);
    const focus = useWorkspacePanelFocus({
      inspectorPanelRef: inspectorRef,
      previewPanelRef: previewRef,
      baseStorage,
    });

    inspectorRef.value = createMockPanel(19, (c) => (c ? focus.handleInspectorCollapse() : focus.handleInspectorExpand()));
    previewRef.value = createMockPanel(25, (c) => (c ? focus.handlePreviewCollapse() : focus.handlePreviewExpand()));

    // Zero width (hidden/JSDOM) must not collapse
    focus.syncContainerWidth(0);
    expect(focus.previewCollapsed.value).toBe(false);

    // Narrow viewport auto-collapses preview and suppresses storage write
    focus.syncContainerWidth(1120);
    expect(focus.previewCollapsed.value).toBe(true);
    expect(focus.isAutoPreviewCollapsed.value).toBe(true);
    focus.panelStorage.setItem('cv-studio-workspace-v1', '[19,81,0]');
    expect(baseStorage.setItem).not.toHaveBeenCalled();

    // Hysteresis zone (1190px) stays collapsed
    focus.syncContainerWidth(1190);
    expect(focus.previewCollapsed.value).toBe(true);

    // Widening to >= 1220px restores preview with original size
    focus.syncContainerWidth(1240);
    expect(focus.previewCollapsed.value).toBe(false);
    expect(focus.isAutoPreviewCollapsed.value).toBe(false);
    expect(previewRef.value.resize).toHaveBeenCalledWith(25);

    // Manual override during narrow viewport prevents forced re-collapse
    focus.syncContainerWidth(1100);
    expect(focus.previewCollapsed.value).toBe(true);
    focus.togglePreviewPanel();
    expect(focus.previewCollapsed.value).toBe(false);
    focus.syncContainerWidth(1060);
    expect(focus.previewCollapsed.value).toBe(false);

    // Returning wide clears manual override so future narrow shrinks work again
    focus.syncContainerWidth(1280);
    focus.syncContainerWidth(1080);
    expect(focus.previewCollapsed.value).toBe(true);
  });

  it('applies readable max-width guides in SettingsView for form tabs (960px) vs wide workspace tabs (1280px)', async () => {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [{ path: '/settings', name: 'settings', component: SettingsView }],
    });
    await router.push('/settings?tab=general');
    await router.isReady();

    const wrapper = mount(SettingsView, {
      global: {
        plugins: [router],
        stubs: {
          GeneralSettingsTab: { template: '<div data-testid="stub-general" />' },
          CameraSettingsTab: { template: '<div data-testid="stub-camera" />' },
        },
      },
    });
    await nextTick();
    expect(wrapper.get('[data-testid="settings-content-guide"]').classes()).toContain('max-w-[960px]');

    await router.push('/settings?tab=camera');
    await nextTick();
    expect(wrapper.get('[data-testid="settings-content-guide"]').classes()).toContain('max-w-[1280px]');
    wrapper.unmount();
  });

  it('collapses both right panels independently in focus mode and restores exact pixel widths', () => {
    const storageMap = new Map<string, string>();
    const baseStorage: PanelStorageAdapter = {
      getItem: (k) => storageMap.get(k) ?? null,
      setItem: vi.fn((k, v) => storageMap.set(k, v)),
    };
    const inspectorRef = ref<CollapsiblePanelHandle | null>(null);
    const previewRef = ref<CollapsiblePanelHandle | null>(null);
    const focus = useWorkspacePanelFocus({ inspectorPanelRef: inspectorRef, previewPanelRef: previewRef, baseStorage });
    const dock = useResizableRightPanels({
      containerRef: ref(null),
      getStorage: () => focus.panelStorage,
      isInspectorCollapsed: () => focus.inspectorCollapsed.value,
      isPreviewCollapsed: () => focus.previewCollapsed.value,
      onInspectorCollapse: focus.handleInspectorCollapse,
      onInspectorExpand: focus.handleInspectorExpand,
      onPreviewCollapse: focus.handlePreviewCollapse,
      onPreviewExpand: focus.handlePreviewExpand,
    });
    inspectorRef.value = dock.inspectorHandle;
    previewRef.value = dock.previewHandle;

    dock.inspectorHandle.resize(310);
    dock.previewHandle.resize(340);
    focus.toggleFocusMode();
    expect(focus.isFocusMode.value).toBe(true);
    expect(focus.inspectorCollapsed.value).toBe(true);
    expect(focus.previewCollapsed.value).toBe(true);

    focus.toggleFocusMode();
    expect(focus.isFocusMode.value).toBe(false);
    expect(focus.inspectorCollapsed.value).toBe(false);
    expect(focus.previewCollapsed.value).toBe(false);
    expect(dock.inspectorWidthPx.value).toBe(310);
    expect(dock.previewWidthPx.value).toBe(340);

    // Single-panel collapse -> focus -> restore preserves only inspector
    focus.togglePreviewPanel();
    expect(focus.previewCollapsed.value).toBe(true);
    expect(focus.inspectorCollapsed.value).toBe(false);
    focus.toggleFocusMode();
    expect(focus.inspectorCollapsed.value).toBe(true);
    focus.toggleFocusMode();
    expect(focus.inspectorCollapsed.value).toBe(false);
    expect(focus.previewCollapsed.value).toBe(true);
    expect(dock.inspectorWidthPx.value).toBe(310);

    // Narrowing dock below persisted max widths (480+560) refits both panels without clipping and restores when widened
    focus.togglePreviewPanel();
    dock.inspectorHandle.resize(480);
    dock.previewHandle.resize(560);
    dock.syncDockWidth(1140);
    expect(dock.effectiveInspectorWidthPx.value + dock.effectivePreviewWidthPx.value).toBe(1140 - 360 - 2);
    dock.syncDockWidth(1600);
    expect(dock.effectiveInspectorWidthPx.value).toBe(480);
    expect(dock.effectivePreviewWidthPx.value).toBe(560);
  });
});
