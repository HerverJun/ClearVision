import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { flushPromises, mount } from '@vue/test-utils';
import { createMemoryHistory, createRouter } from 'vue-router';
import { nextTick } from 'vue';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { createAgentV2ImagePool } from '@/lib/agentV2ImagePool';
import { extractStationDiagnosticsDownload } from '@/types/stations';
import { useAuthStore } from '@/stores/auth';
import { useGeneralSettingsStore } from '@/stores/generalSettings';
import { useInspectionStore } from '@/stores/inspection';
import { useWorkspaceStore } from '@/stores/workspace';
import AppShell from '@/components/shell/AppShell.vue';
import StationSensitivePanels from '@/components/stations/StationSensitivePanels.vue';
import InspectionView from '@/views/InspectionView.vue';

const origCreateObjectURL = URL.createObjectURL;
const origRevokeObjectURL = URL.revokeObjectURL;

const jsonRes = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('Win QA P0/P1 batch-1 regressions (D-01, D-04, D-05, D-06, D-07)', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.clear();
    window.localStorage.clear();
    syncApiSessionBinding('qa-token');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    URL.createObjectURL = origCreateObjectURL;
    URL.revokeObjectURL = origRevokeObjectURL;
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('D-01: InspectionView omits flowData for clean persisted projects and only sends draft flowData when dirty', async () => {
    const auth = useAuthStore();
    auth.user = { userId: 'u1', username: 'admin', displayName: 'Admin', role: 'Admin' } as never;
    const workspace = useWorkspaceStore();
    workspace.currentProject = {
      id: 'proj-1',
      name: 'PersistedProj',
      version: '1.0',
      persistenceRevision: 5,
      flow: { operators: [{ id: 'op-1', name: '采集', type: 'ImageAcquisition', x: 0, y: 0, isEnabled: true, parameters: [] }], connections: [] },
    } as never;
    workspace.persistenceRevision = 5;
    workspace.dirty = false;

    const inspection = useInspectionStore();
    const execSpy = vi.spyOn(inspection, 'executeSingle').mockResolvedValue({} as never);
    vi.spyOn(inspection, 'loadState').mockResolvedValue({} as never);
    vi.spyOn(inspection, 'connectEvents').mockImplementation(() => {});
    vi.spyOn(inspection, 'loadRuntimeVariables').mockResolvedValue([] as never);
    vi.stubGlobal('fetch', vi.fn(async () => jsonRes([])));

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [{ path: '/inspection/:id?', name: 'inspection', component: InspectionView }],
    });
    await router.push('/inspection/proj-1');
    await router.isReady();

    const wrapper = mount(InspectionView, {
      global: { plugins: [router], stubs: { AnalysisCardsList: true, InspectionPreviewStage: true, RuntimeVariablesDrawer: true } },
    });
    await flushPromises();

    // 已保存（非脏）工程：不传 flowData，交由后端走 PersistedProject
    await wrapper.find('[data-testid="btn-run-single"]').trigger('click');
    await flushPromises();
    expect(execSpy).toHaveBeenCalledTimes(1);
    expect(execSpy.mock.calls[0]?.[0]).toMatchObject({ projectId: 'proj-1', flowData: null, expectedProjectRevision: null });

    // 工作台存在未保存修改（dirty=true）：传当前草稿 flowData
    workspace.dirty = true;
    await wrapper.find('[data-testid="btn-run-single"]').trigger('click');
    await flushPromises();
    expect(execSpy).toHaveBeenCalledTimes(2);
    expect(execSpy.mock.calls[1]?.[0]?.flowData).toBeTruthy();
    expect(execSpy.mock.calls[1]?.[0]?.expectedProjectRevision).toBe(5);
    wrapper.unmount();
  });

  it('D-04: extracts safe diagnostics download URL and triggers authenticated blob download button', async () => {
    const validMsg = 'Collected 1 log file(s), 1256 byte(s), studioDownloadUrl=/api/stations/%E5%B7%A5%E4%BD%8D1/diagnostics/logs/collectlogs-cmd_1.zip.';
    expect(extractStationDiagnosticsDownload(validMsg)).toEqual({
      apiPath: '/stations/%E5%B7%A5%E4%BD%8D1/diagnostics/logs/collectlogs-cmd_1.zip',
      fileName: 'collectlogs-cmd_1.zip',
    });
    expect(extractStationDiagnosticsDownload('studioDownloadUrl=/api/stations/../etc/diagnostics/logs/a.zip')).toBeNull();
    expect(extractStationDiagnosticsDownload('studioDownloadUrl=https://evil.example/a.zip')).toBeNull();

    const fetchMock = vi.fn(async (_input: RequestInfo | URL) => new Response(new Uint8Array([80, 75, 3, 4]), { status: 200, headers: { 'Content-Type': 'application/zip' } }));
    vi.stubGlobal('fetch', fetchMock);
    const createdUrls: string[] = [];
    const revokedUrls: string[] = [];
    URL.createObjectURL = vi.fn(() => { createdUrls.push('blob:diag-1'); return 'blob:diag-1'; });
    URL.revokeObjectURL = vi.fn((u: string) => { revokedUrls.push(u); });

    const wrapper = mount(StationSensitivePanels, {
      props: {
        mode: 'commands',
        nowMs: Date.now(),
        logs: [],
        audits: [],
        commands: [{
          commandId: 'cmd_1', stationId: 'st-1', commandType: 'CollectLogs', status: 'Succeeded',
          progressPercent: 100, resultMessage: validMsg, createdAtUtc: '2026-12-25T13:00:00Z',
        } as never],
      },
    });
    const btn = wrapper.find('[data-testid="btn-download-diagnostics-bundle"]');
    expect(btn.exists()).toBe(true);
    await btn.trigger('click');
    await flushPromises();
    expect(fetchMock).toHaveBeenCalledTimes(1);
    expect(String(fetchMock.mock.calls[0]?.[0])).toContain('/api/stations/%E5%B7%A5%E4%BD%8D1/diagnostics/logs/collectlogs-cmd_1.zip');
    expect(createdUrls).toEqual(['blob:diag-1']);
    expect(revokedUrls).toEqual(['blob:diag-1']);
    wrapper.unmount();
  });

  it('D-05: saveProject cancels stale debounced preview and re-runs preview with updated revision', async () => {
    vi.useFakeTimers();
    const workspace = useWorkspaceStore();
    const previewRevisions: number[] = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const body = init?.body ? JSON.parse(String(init.body)) : {};
      if (url.endsWith('/projects/p1') && init?.method === 'PUT') return jsonRes({ id: 'p1', name: 'P1', persistenceRevision: 2 });
      if (url.endsWith('/projects/p1/flow') && init?.method === 'PUT') return jsonRes({ id: 'p1', persistenceRevision: 3, flow: body });
      if (url.endsWith('/flows/preview-node')) {
        previewRevisions.push(Number(body.expectedProjectRevision));
        return jsonRes({ success: true, targetNodeId: 'n1', executionTimeMs: 4 });
      }
      return jsonRes({});
    }));

    workspace.currentProject = {
      id: 'p1', name: 'P1', version: '1.0', persistenceRevision: 1,
      flow: { operators: [{ id: 'n1', name: '图像采集', type: 'ImageAcquisition', x: 0, y: 0, isEnabled: true, parameters: [] }], connections: [] },
    } as never;
    workspace.persistenceRevision = 1;
    workspace.selectedNode = { id: 'n1', name: '图像采集', type: 'ImageAcquisition', x: 0, y: 0, isEnabled: true, parameters: [] } as never;
    workspace.notifyParameterEdited('n1');
    expect(workspace.previewPendingDebounce).toBe(true);

    const savePromise = workspace.saveProject();
    await vi.advanceTimersByTimeAsync(500);
    await savePromise;
    await flushPromises();

    // 旧版本 rev=1 的防抖预览被取消，保存完成后仅以最新 rev=3 发起一次预览
    expect(previewRevisions).toEqual([3]);
  });

  it('D-06: createLocalPreviewUrl clones file into memory-backed Blob before creating ObjectURL', async () => {
    let passedArg: unknown = null;
    URL.createObjectURL = vi.fn((obj: Blob | MediaSource) => { passedArg = obj; return 'blob:mem-1'; });
    URL.revokeObjectURL = vi.fn();

    const pool = createAgentV2ImagePool();
    const diskLikeFile = new File([new Uint8Array([137, 80, 78, 71])], 'sample.png', { type: 'image/png' });
    Object.defineProperty(diskLikeFile, 'arrayBuffer', {
      value: async () => new Uint8Array([137, 80, 78, 71]).buffer,
    });
    const url = await pool.createLocalPreviewUrl(diskLikeFile);
    expect(url).toBe('blob:mem-1');
    expect(passedArg).toBeInstanceOf(Blob);
    expect(passedArg).not.toBe(diskLikeFile);
  });

  it('D-07: AppShell hydrates softwareTitle once auth.isAuthenticated resolves asynchronously after cold refresh', async () => {
    const auth = useAuthStore();
    auth.user = null;
    const general = useGeneralSettingsStore();
    const hydrateSpy = vi.spyOn(general, 'hydrateFromShell').mockResolvedValue();

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [{ path: '/projects', name: 'projects', component: { template: '<div />' } }],
    });
    await router.push('/projects');
    await router.isReady();

    const wrapper = mount(AppShell, {
      global: { plugins: [router], stubs: { AccountMenu: true, CommandPalette: true, ClearVisionLogo: true, UiBadge: true, UiTooltip: true } },
    });
    await nextTick();
    expect(hydrateSpy).not.toHaveBeenCalled();

    auth.token = 'qa-token';
    auth.user = { userId: 'u1', username: 'operator1', displayName: 'Op', role: 'Operator' } as never;
    await nextTick();
    expect(hydrateSpy).toHaveBeenCalledTimes(1);
    wrapper.unmount();
  });
});
