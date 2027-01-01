import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { flushPromises, mount } from '@vue/test-utils';
import { createMemoryHistory, createRouter } from 'vue-router';
import { nextTick } from 'vue';
import { ApiError, syncApiSessionBinding } from '@/lib/apiClient';
import { getOperatorPreviewCostPolicy } from '@/lib/previewCostPolicy';
import { STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import { useAuthStore } from '@/stores/auth';
import { useInspectionStore } from '@/stores/inspection';
import { useProjectsStore } from '@/stores/projects';
import { useStationsStore } from '@/stores/stations';
import { useWorkspaceStore } from '@/stores/workspace';
import AgentComposer from '@/components/ai/AgentComposer.vue';
import CreateProjectDialog from '@/components/projects/CreateProjectDialog.vue';
import ExportRuntimePackageDialog from '@/components/projects/ExportRuntimePackageDialog.vue';
import ResultsFilterBar from '@/components/results/ResultsFilterBar.vue';
import ResultsTable from '@/components/results/ResultsTable.vue';
import WorkspaceTopbarActions from '@/components/workspace/WorkspaceTopbarActions.vue';
import InspectionView from '@/views/InspectionView.vue';
import LoginView from '@/views/LoginView.vue';
import StationsView from '@/views/StationsView.vue';
import WorkspaceView from '@/views/WorkspaceView.vue';

const origCreateObjectURL = URL.createObjectURL;
const origRevokeObjectURL = URL.revokeObjectURL;
const jsonRes = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('Win QA P2 polish batch-2 regressions (B1, D-11~D-18)', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.clear();
    window.localStorage.clear();
    syncApiSessionBinding('qa-token');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    URL.createObjectURL = vi.fn(() => 'blob:mock-image');
    URL.revokeObjectURL = vi.fn();
  });

  afterEach(() => {
    URL.createObjectURL = origCreateObjectURL; URL.revokeObjectURL = origRevokeObjectURL;
    vi.useRealTimers(); vi.restoreAllMocks();
  });

  it('B1: retries transient image 404 once and maps persistent image 404 accurately', async () => {
    vi.useFakeTimers();
    let calls = 0;
    vi.stubGlobal('fetch', vi.fn(async () => (++calls === 1
      ? new Response('', { status: 404 })
      : new Response(new Uint8Array([137, 80, 78, 71]), { status: 200, headers: { 'Content-Type': 'image/png' } }))));
    const store = useInspectionStore();
    const pending = store.loadResultImage('proj-1', 'res-1');
    await vi.advanceTimersByTimeAsync(160);
    expect(await pending).toBe('blob:mock-image');
    expect(calls).toBe(2); expect(store.resultImageError).toBeNull();

    vi.stubGlobal('fetch', vi.fn(async () => new Response('', { status: 404 })));
    const failed = store.loadResultImage('proj-1', 'res-2');
    await vi.advanceTimersByTimeAsync(160);
    expect(await failed).toBeNull();
    expect(store.resultImageError).toBe('检测结果图像暂不可用或已被清理');
    expect(store.resultImageError).not.toContain('工程不存在');
  });

  it('D-11/D-12/D-13: native select appearance-none, row click opens detail, sticky export footer', async () => {
    const filterW = mount(ResultsFilterBar, { props: {
      filters: { source: 'project', projectId: 'p1', stationId: '', status: 'all', defectType: '', flowVersionHash: '', diagnosticCode: '', timePreset: '24h', startTime: '', endTime: '', pageIndex: 0, pageSize: 20 },
      projects: [{ id: 'p1', name: 'Demo' } as never], stations: [], loading: false, hasItems: false, currentPageCount: 0, totalCount: 0,
    } });
    expect(filterW.get('[data-testid="filter-project-select"]').classes()).toContain('cv-select-trigger');
    filterW.unmount();

    const row = { key: 'project:r1', source: 'project', id: 'r1', projectId: 'p1', timestamp: '2026-12-25T10:00:00Z', status: 'OK', outcomeLabel: 'OK', outcomeTone: 'ok', processingTimeMs: 12, defectCount: 0, hasImage: true, raw: {} } as never;
    const tableW = mount(ResultsTable, { props: { items: [row], source: 'project', totalCount: 1, pageIndex: 0, pageSize: 20, loading: false, activeRowKey: null } });
    await tableW.get('[data-testid="result-row-r1"] td').trigger('click');
    expect(tableW.emitted('selectDetail')).toHaveLength(1);
    await tableW.get('[data-testid="btn-row-compare-r1"]').trigger('click');
    expect(tableW.emitted('selectCompare')).toHaveLength(1);
    expect(tableW.emitted('selectDetail')).toHaveLength(1);
    tableW.unmount();

    const expW = mount(ExportRuntimePackageDialog, { props: { open: true, projectId: 'p1', projectName: 'P1' }, attachTo: document.body });
    await nextTick();
    expect(document.body.querySelector('[data-testid="runtime-export-footer"]')?.className).toContain('shrink-0');
    expW.unmount();
  });

  it('D-14/D-15: removes V2 label with pr-6 spacing and aligns offline StationsView avgMs KPI', async () => {
    const compW = mount(AgentComposer, {
      props: { modelValue: '', mode: 'docked', isForbidden: false, streaming: false, attachmentBusy: false, canSend: false, models: [], selectedModelId: '', modelsLoading: false, modelsLoaded: true, supportedModelsCount: 0, attachments: [], activeAttachment: null, quickPrompts: [] },
    });
    const sel = compW.get('[data-testid="ai-model-select"]');
    expect(sel.attributes('aria-label')).toBe('选择 AI 模型');
    expect(sel.classes()).toContain('pr-6');
    compW.unmount();

    const auth = useAuthStore();
    auth.user = { userId: 'u1', username: 'admin', role: 'Admin' } as never;
    const st = useStationsStore();
    vi.spyOn(st, 'loadFleet').mockResolvedValue(undefined as never);
    vi.spyOn(st, 'loadPackages').mockResolvedValue(undefined as never);
    vi.spyOn(st, 'connectEvents').mockImplementation(() => {});
    st.stations = [{ stationId: 's1', stationName: 'St1', isEnabled: true, onlineState: 'Offline', runtimeState: 'Idle', lastSeenAtUtc: '2020-01-01T00:00:00Z', sessionOutcomeStatistics: { ok: 1, ng: 0, executionFailures: 0 }, averageExecutionTimeMs: 42, recentResultCount: 3 } as never];
    st.summary = { totalStations: 1, onlineStations: 0, offlineStations: 1, averageExecutionTimeMs: 42, offlineThresholdSeconds: 15 } as never;
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/stations', name: 'stations', component: StationsView }] });
    await router.push('/stations');
    await router.isReady();
    const stW = mount(StationsView, { global: { plugins: [router], stubs: { StationFleetGrid: true, StationInspectorDrawer: true, StationCommandConfirmDialog: true } } });
    await flushPromises();
    expect(stW.get('[data-testid="stations-kpi-avg-ms-subtitle"]').text()).toBe('当前无在线工位');
    expect(stW.text()).not.toContain('42ms');
    stW.unmount();
  });

  it('D-16: pauses comm auto-preview, adds icon-only a11y labels, and blurs inspector before Ctrl+S', async () => {
    for (const type of ['TcpCommunication', 'ModbusCommunication', 'SiemensS7Communication', 'MitsubishiMcCommunication', 'OmronFinsCommunication', 'SerialCommunication', 'HttpRequest']) {
      expect(getOperatorPreviewCostPolicy({ type, parameters: [] }).autoPreviewAllowed).toBe(false);
    }
    const slot = document.createElement('div');
    slot.id = 'studio-topbar-actions';
    document.body.appendChild(slot);
    const barW = mount(WorkspaceTopbarActions, {
      props: { hasProject: true, hasSelectedNode: true, dirty: false, saving: false, loadingProject: false, exportingDraft: false, previewLoading: false, canPreview: true, isReadOnly: false, isAdmin: true },
      global: { provide: { [STUDIO_TOPBAR_READY_KEY as symbol]: { value: true } } },
    });
    await nextTick();
    for (const tid of ['btn-open-template-library', 'btn-open-global-variables', 'btn-open-final-decision', 'btn-reload-project', 'btn-topbar-preview']) {
      const el = slot.querySelector(`[data-testid="${tid}"]`);
      expect(el?.getAttribute('aria-label')).toBeTruthy();
      expect(el?.getAttribute('title')).toBeTruthy();
    }
    barW.unmount();
    slot.remove();

    const ws = useWorkspaceStore();
    vi.spyOn(ws, 'fetchOperatorLibrary').mockResolvedValue([] as never);
    vi.spyOn(ws, 'openProject').mockResolvedValue({ id: 'p1', name: 'P1', version: '1.0', flow: { operators: [], connections: [] } } as never);
    const saveOrder: string[] = [];
    vi.spyOn(ws, 'saveProject').mockImplementation(async () => { saveOrder.push('save'); return { revision: 2 }; });
    const wsRouter = createRouter({ history: createMemoryHistory(), routes: [{ path: '/projects/:id/workspace', name: 'workspace', component: WorkspaceView }] });
    await wsRouter.push('/projects/p1/workspace');
    await wsRouter.isReady();
    const wsW = mount(WorkspaceView, { attachTo: document.body, global: { plugins: [wsRouter], stubs: {
      WorkspaceTopbarActions: true, OperatorSidebar: true, FlowCanvasHost: true, NodePreviewPanel: true, WorkspaceDialogs: true,
      GlobalVariableDialog: true, FinalDecisionDialog: true, TemplateLibraryDialog: true, ExportRuntimePackageDialog: true,
      ParameterPanel: { template: '<div data-testid="property-inspector-panel"><input data-testid="blur-probe" /></div>' },
    } } });
    await flushPromises();
    const probe = wsW.get('[data-testid="blur-probe"]').element as HTMLInputElement;
    probe.addEventListener('blur', () => saveOrder.push('blur'));
    probe.focus();
    window.dispatchEvent(new KeyboardEvent('keydown', { key: 's', ctrlKey: true, cancelable: true }));
    await flushPromises();
    expect(saveOrder).toEqual(['blur', 'save']);
    wsW.unmount();
  });

  it('D-17/D-18: honors ?redirect=/stations, updates demo copy/409 hint, and clears stale inspection errors', async () => {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => (String(input).endsWith('/auth/login') ? jsonRes({ token: 'tok-1', user: { username: 'admin', role: 'Admin' } }) : jsonRes([]))));
    const router = createRouter({ history: createMemoryHistory(), routes: [
      { path: '/login', name: 'login', component: LoginView },
      { path: '/projects', name: 'projects', component: { template: '<div />' } },
      { path: '/stations', name: 'stations', component: { template: '<div />' } },
      { path: '/inspection', name: 'inspection', component: InspectionView },
    ] });
    await router.push('/login?redirect=/stations');
    await router.isReady();
    const loginW = mount(LoginView, { global: { plugins: [router] } });
    await loginW.get('[data-testid="login-username-input"]').setValue('admin');
    await loginW.get('[data-testid="login-password-input"]').setValue('Pass1234');
    await loginW.get('[data-testid="login-form"]').trigger('submit');
    await flushPromises();
    expect(router.currentRoute.value.fullPath).toBe('/stations');
    loginW.unmount();

    const projectsStore = useProjectsStore();
    vi.spyOn(projectsStore, 'createDemoProject').mockRejectedValue(new ApiError('duplicate', { status: 409, code: 'PSV027' }));
    const dlgW = mount(CreateProjectDialog, { props: { open: true }, attachTo: document.body });
    await nextTick();
    expect(document.body.textContent).toContain('3 算子 2 连线');
    (document.body.querySelector('[data-testid="create-mode-demo-simple"]') as HTMLInputElement).click();
    await nextTick();
    (document.body.querySelector('[data-testid="create-project-form"]') as HTMLFormElement).dispatchEvent(new Event('submit', { cancelable: true }));
    await flushPromises();
    expect(document.body.querySelector('[data-testid="create-project-error"]')?.textContent).toContain('简单检测演示');
    dlgW.unmount();

    const insp = useInspectionStore();
    insp.lastError = '旧错误横幅';
    vi.spyOn(insp, 'loadState').mockResolvedValue({} as never);
    vi.spyOn(insp, 'connectEvents').mockImplementation(() => {});
    const inspW = mount(InspectionView, { global: { plugins: [router], stubs: { AnalysisCardsList: true, InspectionCanvas: true, RuntimeVariablesDrawer: true } } });
    await flushPromises();
    expect(insp.lastError).toBeNull();
    insp.lastError = '切页前错误';
    inspW.unmount();
    expect(insp.lastError).toBeNull();
  });
});
