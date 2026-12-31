import { readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { mount } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { nextTick, ref } from 'vue';
import AppShell from '@/components/shell/AppShell.vue';
import AgentComposer from '@/components/ai/AgentComposer.vue';
import RunControlBar from '@/components/inspection/RunControlBar.vue';
import ResultsFilterBar from '@/components/results/ResultsFilterBar.vue';
import NodePreviewPanel from '@/components/workspace/NodePreviewPanel.vue';
import { handleCardPointerLeave, handleCardPointerMove } from '@/lib/pointerGlow';
import { STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import { useInspectionStore } from '@/stores/inspection';
import { useWorkspaceStore } from '@/stores/workspace';

const SRC_ROOT = resolve(import.meta.dirname, '../src');

function createTestRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/projects', name: 'projects', component: { template: '<div />' } },
      { path: '/workspace/:id', name: 'workspace', component: { template: '<div />' } },
      { path: '/ai', name: 'ai', component: { template: '<div />' } },
      { path: '/inspection', name: 'inspection', component: { template: '<div />' } },
      { path: '/results', name: 'results', component: { template: '<div />' } },
      { path: '/stations', name: 'stations', component: { template: '<div />' } },
      { path: '/unsupervised', name: 'unsupervised', component: { template: '<div />' } },
      { path: '/settings', name: 'settings', component: { template: '<div />' } },
    ],
  });
}

describe('Pure macOS Native Desktop Architecture (v2)', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.localStorage.clear();
  });

  afterEach(() => {
    document.body.innerHTML = '';
    window.localStorage.clear();
  });

  it('defines flat native macOS hairline palette, Apple system blue & 2% cinnabar tokens without dual-mode scoping', () => {
    const mainCss = readFileSync(join(SRC_ROOT, 'styles/main.css'), 'utf-8');
    const macosCss = readFileSync(join(SRC_ROOT, 'styles/macos-theme.css'), 'utf-8');
    const controlsCss = readFileSync(join(SRC_ROOT, 'styles/macos-controls.css'), 'utf-8');
    const motionCss = readFileSync(join(SRC_ROOT, 'styles/macos-motion.css'), 'utf-8');
    const indexHtml = readFileSync(resolve(SRC_ROOT, '../index.html'), 'utf-8');
    const runtimeTab = readFileSync(join(SRC_ROOT, 'components/settings/RuntimeSettingsTab.vue'), 'utf-8');
    const storageTab = readFileSync(join(SRC_ROOT, 'components/settings/StorageSettingsTab.vue'), 'utf-8');

    expect(mainCss).toContain('@custom-variant dark');
    expect(macosCss).not.toContain('data-ui-style');
    expect(macosCss).not.toContain('data-darkroom');
    expect(motionCss).not.toContain('data-ui-style');
    expect(indexHtml).not.toContain('data-ui-style');
    expect(indexHtml).not.toContain('cv_ui_style');
    expect(runtimeTab).not.toContain('for-id=');
    expect(storageTab).not.toContain('for-id=');
    expect(runtimeTab).toContain('html-for="runtime-stop-ng-input"');
    expect(storageTab).toContain('html-for="storage-image-save-path"');
    expect(macosCss).toContain('--cv-bg: #ffffff');
    expect(macosCss).toContain('--cv-sidebar-bg: #f5f5f7');
    expect(macosCss).toContain('--cv-action: #007aff');
    expect(macosCss).toContain('--cv-action: #0a84ff');
    expect(macosCss).toContain('--cv-brand: #b6453c');
    expect(macosCss).toContain('.cv-hairline-resizer');
    expect(macosCss).toContain('@media (prefers-reduced-transparency: reduce)');
    expect(controlsCss).not.toContain('data-testid');
    expect(motionCss).toContain('@media (prefers-reduced-motion: reduce)');
    expect(motionCss).toContain('cv-vt-circle-reveal');
    expect(motionCss).toContain('cv-ai-glow-spin');
  });

  it('activates Apple Intelligence streaming aura on AgentComposer and tracks pointer specular coordinates', async () => {
    const composer = mount(AgentComposer, {
      props: {
        modelValue: '',
        mode: 'hero',
        isForbidden: false,
        streaming: false,
        attachmentBusy: false,
        canSend: false,
        models: [],
        selectedModelId: '',
        modelsLoading: false,
        modelsLoaded: true,
        supportedModelsCount: 0,
        attachments: [],
        activeAttachment: null,
        quickPrompts: [],
      },
    });

    expect(composer.get('.cv-ai-composer-shell').attributes('data-streaming')).toBe('false');
    await composer.setProps({ streaming: true });
    expect(composer.get('.cv-ai-composer-shell').attributes('data-streaming')).toBe('true');
    composer.unmount();

    const card = document.createElement('div');
    card.getBoundingClientRect = () => ({ left: 10, top: 20, width: 200, height: 100 } as DOMRect);
    handleCardPointerMove({ currentTarget: card, clientX: 60, clientY: 50 } as unknown as PointerEvent);
    expect(card.style.getPropertyValue('--cv-px')).toBe('50.0px');
    expect(card.style.getPropertyValue('--cv-py')).toBe('30.0px');
    handleCardPointerLeave({ currentTarget: card } as unknown as PointerEvent);
    expect(card.style.getPropertyValue('--cv-px')).toBe('');
  });

  it('renders pure edge-to-edge macOS chrome, enters Document Window mode on workspace/inspection, slims sidebar on settings, and removes runtime classic switch', async () => {
    const router = createTestRouter();
    await router.push('/projects');
    await router.isReady();

    const workspace = useWorkspaceStore();
    workspace.currentProject = {
      id: 'proj-1',
      name: 'Apple 视觉样例',
      flow: { operators: [], connections: [] },
    } as never;
    workspace.dirty = true;

    const wrapper = mount(AppShell, {
      slots: {
        default: '<div data-testid="route-body" />',
      },
      global: {
        plugins: [router],
        stubs: {
          AccountMenu: { template: '<div data-testid="stub-account" />' },
          CommandPalette: { template: '<div />' },
          UiTooltip: { template: '<div><slot /></div>' },
        },
      },
    });
    await nextTick();

    expect(wrapper.find('[data-testid="macos-app-shell"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="classic-app-shell"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="btn-shell-toggle-ui-style"]').exists()).toBe(false);
    expect(wrapper.get('[data-testid="macos-sidebar"]').classes()).toContain('w-[216px]');
    expect(wrapper.find('#studio-topbar-actions').exists()).toBe(true);

    // Document Window Mode on workspace: permanent sidebar hidden, centered mode switcher & shrinkable leading project identity
    await router.push('/workspace/proj-1');
    await nextTick();
    expect(wrapper.get('[data-testid="macos-app-shell"]').attributes('data-shell-mode')).toBe('document');
    expect(wrapper.find('[data-testid="macos-sidebar"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="document-mode-switcher"]').exists()).toBe(true);
    expect(wrapper.get('[data-testid="topbar-leading-zone"]').classes()).not.toContain('shrink-0');
    expect(wrapper.get('[data-testid="titlebar-drag-spacer"]').classes()).toContain('shrink-0');
    expect(wrapper.get('nav[aria-label="主导航"]').text()).toContain('工程');

    // Settings route keeps 54px compact icon rail and allows manual expansion
    await router.push('/settings');
    await nextTick();
    expect(wrapper.get('[data-testid="macos-sidebar"]').classes()).toContain('w-[54px]');

    await wrapper.get('[data-testid="btn-toggle-sidebar"]').trigger('click');
    await nextTick();
    expect(wrapper.get('[data-testid="macos-sidebar"]').classes()).toContain('w-[216px]');

    // Inspection route follows the global theme (no forced darkroom) and keeps theme toggle + project sync
    const inspection = useInspectionStore();
    await router.push('/inspection?projectId=proj-1');
    await nextTick();
    expect(wrapper.get('[data-testid="macos-app-shell"]').attributes('data-shell-mode')).toBe('document');
    expect(wrapper.get('[data-testid="studio-titlebar"]').attributes('data-darkroom')).toBeUndefined();
    expect(wrapper.find('[data-testid="btn-toggle-theme"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="topbar-project-context"]').exists()).toBe(false);

    inspection.projectId = 'proj-2';
    await nextTick();
    await wrapper.get('[data-testid="mode-switch-workspace"]').trigger('click');
    await vi.waitFor(() => {
      expect(router.currentRoute.value.fullPath).toBe('/workspace/proj-2');
    });

    wrapper.unmount();
  });

  it('keeps RunControlBar camera selector visible across desktop widths and renders preview error even with fallback image', () => {
    const bar = mount(RunControlBar, {
      props: {
        projects: [{ id: 'p1', name: 'P1' }],
        selectedProjectId: 'p1',
        runMode: 'camera',
        cameras: [{ id: 'cam-1', label: 'Cam 1' }],
        selectedCameraId: 'cam-1',
        runtimeState: { projectId: 'p1', status: 'Idle', isBusy: false, sessionId: null, startedAt: null, stoppedAt: null, errorMessage: null },
        streamState: 'connected',
        executingSingle: false,
        startingRealtime: false,
        stoppingRealtime: false,
      },
    });
    const camContainer = bar.get('[data-testid="inspection-camera-select"]').element.parentElement;
    expect(camContainer?.className).not.toContain('hidden');
    bar.unmount();

    const preview = mount(NodePreviewPanel, {
      props: {
        node: { id: 'n1', name: '高斯滤波', type: 'Filtering', parameters: [] },
        loading: false,
        pendingDebounce: false,
        stale: false,
        autoPreviewEnabled: true,
        costPolicy: { level: 'light', autoPreviewAllowed: true, reason: null, timeoutMs: 15000 },
        result: null,
        error: '卷积核尺寸必须为奇数',
        previewWarning: null,
        imageSourceKind: 'input-fallback',
        lastUpdatedAt: null,
        inputImageBase64: 'iVBORw0KGgo=',
      },
    });
    expect(preview.find('[data-testid="preview-image"]').exists()).toBe(true);
    expect(preview.get('[data-testid="preview-error-banner"]').text()).toContain('卷积核尺寸必须为奇数');
    expect(preview.get('[data-testid="preview-scroll-body"]').classes()).toContain('overflow-y-auto');
    preview.unmount();

    // Camera capture stays available in top strip even after a preview result populates imageSrc
    const cameraPreview = mount(NodePreviewPanel, {
      props: {
        node: { id: 'blob-1', name: 'Blob分析', type: 'BlobAnalysis', parameters: [] },
        flow: {
          operators: [
            { id: 'cam-1', name: '相机采图', type: 'ImageAcquisition', isEnabled: true, parameters: [{ name: 'SourceType', value: 'Camera' }, { name: 'CameraId', value: 'binding-cam-1' }] },
            { id: 'blob-1', name: 'Blob分析', type: 'BlobAnalysis', isEnabled: true, parameters: [] },
          ],
          connections: [{ id: 'c1', sourceOperatorId: 'cam-1', targetOperatorId: 'blob-1' }],
        },
        loading: false,
        pendingDebounce: false,
        stale: false,
        autoPreviewEnabled: true,
        costPolicy: { level: 'light', autoPreviewAllowed: true, reason: null, timeoutMs: 15000 },
        result: { success: true, projectId: 'p1', targetNodeId: 'blob-1', executionTimeMs: 12, outputImageBase64: 'iVBORw0KGgo=' },
        error: null,
        previewWarning: null,
        imageSourceKind: 'output',
        lastUpdatedAt: null,
        inputImageBase64: null,
      },
    });
    expect(cameraPreview.find('[data-testid="preview-image"]').exists()).toBe(true);
    expect(cameraPreview.findAll('[data-testid="btn-capture-camera-preview"]')).toHaveLength(1);
    cameraPreview.unmount();
  });

  it('falls back ResultsFilterBar to a wrapping sub-bar at 1040px and teleports into topbar at 1440px', async () => {
    const slot = document.createElement('div');
    slot.id = 'studio-topbar-actions';
    document.body.appendChild(slot);

    const prevWidth = window.innerWidth;
    try {
      Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: 1040 });
      const bar = mount(ResultsFilterBar, {
        props: {
          filters: { source: 'project', projectId: 'p1', stationId: '', status: 'all', defectType: 'all', diagnosticCode: '', flowVersionHash: '', timePreset: '7d', startTime: '', endTime: '', pageIndex: 1, pageSize: 20 },
          projects: [{ id: 'p1', name: '示例工程' } as never],
          stations: [],
          loading: false,
          hasItems: false,
          totalCount: 0,
          currentPageCount: 0,
        },
        global: { provide: { [STUDIO_TOPBAR_READY_KEY as symbol]: ref(true) } },
      });
      await nextTick();
      expect(slot.querySelector('[data-testid="btn-results-query"]')).toBeNull();
      expect(bar.find('[data-testid="btn-results-query"]').exists()).toBe(true);

      Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: 1440 });
      window.dispatchEvent(new Event('resize'));
      await nextTick();
      expect(slot.querySelector('[data-testid="btn-results-query"]')).not.toBeNull();
      bar.unmount();
    } finally {
      Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: prevWidth });
      slot.remove();
    }
  });
});
