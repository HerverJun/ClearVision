import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { flushPromises, mount } from '@vue/test-utils';
import {
  analyzeFlowHardwareDiff, listEnabledSoftwareCameras,
  preservePrimaryCameraBindingInFlow, resolveDefaultSoftCameraId,
} from '@/lib/agentV2ApplyGuard';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { clearToasts, useToasts } from '@/lib/toast';
import { useAiAgentStore } from '@/stores/aiAgent';
import { useAuthStore } from '@/stores/auth';
import { useCameraStore } from '@/stores/camera';
import { useWorkspaceStore } from '@/stores/workspace';
import AiAssistantView from '@/views/AiAssistantView.vue';
import { normalizeCameraBinding, type CameraBindingConfig } from '@/types/camera';
import type { AgentV2Turn } from '@/types/agentV2';
import type { ProjectDetail, ProjectFlowData } from '@/types/studio';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const makeCam = (id: string, overrides: Partial<CameraBindingConfig> = {}): CameraBindingConfig =>
  normalizeCameraBinding({ id, displayName: `相机-${id}`, isEnabled: true, triggerMode: 'Software', ...overrides });
const makeAcqFlow = (sourceType: 'Camera' | 'File', extra: { cameraId?: string; filePath?: string; commType?: string; commEnabled?: boolean } = {}): ProjectFlowData => ({
  operators: [
    {
      id: 'acq-1', type: 'ImageAcquisition', name: '图像采集',
      parameters: [
        { name: 'SourceType', value: sourceType },
        ...(extra.cameraId !== undefined ? [{ name: 'CameraId', value: extra.cameraId }] : []),
        ...(extra.filePath !== undefined ? [{ name: 'FilePath', value: extra.filePath }] : []),
      ],
    },
    ...(extra.commType ? [{ id: 'comm-1', type: extra.commType, name: '产线PLC', isEnabled: extra.commEnabled ?? true, parameters: [] }] : []),
  ],
  connections: [],
});
const makeProject = (id: string, rev: number, flow: ProjectFlowData): ProjectDetail => ({
  id, name: `工程-${id}`, description: '', version: '1.0.0',
  createdAt: '2026-12-01T00:00:00Z', modifiedAt: '2026-12-01T00:00:00Z', persistenceRevision: rev, flow,
});
const makeDoneTurn = (id: string, flow: ProjectFlowData, sourceProjectId: string | null = 'p-1'): AgentV2Turn => ({
  id, role: 'assistant', status: 'done', text: '已生成草稿', sourceProjectId, imageId: 'img-sample',
  steps: [], parameterChanges: [], runs: [], images: [], errorMessage: '', retryable: false,
  modelName: 'm1', commitId: 'c1', appliedProjectId: null, flow,
});
const mountView = async () => {
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/ai', component: AiAssistantView }] });
  await router.push('/ai'); await router.isReady();
  const wrapper = mount(AiAssistantView, { global: { plugins: [router], stubs: { DialogPortal: { template: '<div><slot /></div>' } } } });
  await flushPromises();
  return wrapper;
};

describe('Agent V2 camera capture bridge & hardware apply guard', () => {
  const origCreateUrl = URL.createObjectURL; const origRevokeUrl = URL.revokeObjectURL;

  beforeEach(() => {
    setActivePinia(createPinia()); clearToasts();
    window.sessionStorage.setItem('cv_auth_token', 'tok-cam'); syncApiSessionBinding('tok-cam');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    URL.createObjectURL = vi.fn(() => 'blob:mock-cam-frame'); URL.revokeObjectURL = vi.fn();
  });
  afterEach(() => {
    URL.createObjectURL = origCreateUrl; URL.revokeObjectURL = origRevokeUrl;
    clearToasts(); vi.restoreAllMocks(); document.body.innerHTML = '';
  });

  it('filters enabled software cameras, detects camera/comm degradation, and clones with preserved primary CameraId', () => {
    const soft = listEnabledSoftwareCameras([
      makeCam('c1', { triggerMode: 'Software', isEnabled: true }),
      makeCam('c2', { triggerMode: 'External', isEnabled: true }),
      makeCam('c3', { triggerMode: 'Software', isEnabled: false }),
      makeCam('c4', { triggerMode: 'Continuous', isEnabled: true }),
    ]);
    expect([soft.map((c) => c.id), resolveDefaultSoftCameraId(soft, ['', 'c1'])]).toEqual([['c1'], 'c1']);

    const camWithComm = makeAcqFlow('Camera', { cameraId: 'cam-top', commType: 'ModbusCommunication' });
    const fileOnly = makeAcqFlow('File', { filePath: 'D:/sample.png' });
    const diff = analyzeFlowHardwareDiff(camWithComm, fileOnly);
    expect([diff.hasDegradation, diff.cameraDowngradedToFile, diff.canPreservePrimaryCamera, diff.communicationRemoved]).toEqual([true, true, true, true]);
    expect([diff.lostCameraIds, diff.lostCommunicationNodes]).toEqual([['cam-top'], ['产线PLC (ModbusCommunication)']]);

    const multiCam: ProjectFlowData = {
      operators: [
        ...makeAcqFlow('Camera', { cameraId: 'cam-1' }).operators,
        { id: 'acq-2', type: 'ImageAcquisition', parameters: [{ name: 'SourceType', value: 'Camera' }, { name: 'CameraId', value: 'cam-2' }] },
        { id: 'comm-off', type: 'TcpCommunication', isEnabled: false, parameters: [] },
      ],
      connections: [],
    };
    const multiDiff = analyzeFlowHardwareDiff(multiCam, fileOnly);
    expect([multiDiff.cameraDowngradedToFile, multiDiff.canPreservePrimaryCamera, multiDiff.communicationRemoved]).toEqual([true, false, false]);

    const preserved = preservePrimaryCameraBindingInFlow(camWithComm, fileOnly);
    const params = (preserved.operators[0] as { parameters: Array<{ name: string; value: string }> }).parameters;
    expect([params.find((p) => p.name === 'SourceType')?.value, params.find((p) => p.name === 'CameraId')?.value, params.find((p) => p.name === 'FilePath')?.value]).toEqual(['Camera', 'cam-top', '']);
    expect(((fileOnly.operators[0] as { parameters: Array<{ name: string; value: string }> }).parameters).find((p) => p.name === 'SourceType')?.value).toBe('File');
  });

  it('gates camera capture button by capability/software bindings, captures PNG into session attachment, and surfaces errors via describeApiError', async () => {
    const auth = useAuthStore(); auth.token = 'tok-cam';
    auth.user = { username: 'op', role: 'Operator', capabilities: [Capabilities.PROJECT_EDIT] };
    const fetchNoCap = vi.fn((_input: RequestInfo | URL) => Promise.resolve(json({ models: [] })));
    vi.stubGlobal('fetch', fetchNoCap);
    const w0 = await mountView();
    expect([w0.find('[data-testid="btn-camera-capture"]').exists(), fetchNoCap.mock.calls.some((c) => String(c[0]).includes('/cameras/bindings'))]).toEqual([false, false]);
    w0.unmount();

    auth.user = { username: 'eng', role: 'Engineer', capabilities: [Capabilities.PROJECT_EDIT, Capabilities.CAMERA_CAPTURE] };
    const captureBodies: Array<Record<string, unknown>> = []; const uploadedNames: string[] = []; let failCapture = false;
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/ai-v2/models')) return Promise.resolve(json({ models: [] }));
      if (url.endsWith('/cameras/bindings')) return Promise.resolve(json([makeCam('cam-1'), makeCam('cam-2'), makeCam('cam-ext', { triggerMode: 'External' })]));
      if (url.endsWith('/settings')) return Promise.resolve(json({ activeCameraId: 'cam-2', revision: 1 }));
      if (url.endsWith('/cameras/soft-trigger-capture')) {
        captureBodies.push(JSON.parse(String(init?.body)));
        if (failCapture) return Promise.resolve(json({ error: '相机被其他任务占用' }, 400));
        return Promise.resolve(new Response(new Blob(['fake-png'], { type: 'image/png' }), { status: 200 }));
      }
      if (url.endsWith('/ai-v2/sessions')) return Promise.resolve(json({ sessionId: 's-cam', projectId: null, hasFlow: false, operatorCount: 0 }));
      if (url.endsWith('/attachments')) {
        const file = (init?.body as FormData).get('file') as File;
        uploadedNames.push(file.name);
        return Promise.resolve(json({ imageId: 'img-cam-1', fileName: file.name, filePath: 'C:/tmp/cam.png', width: 1280, height: 960, role: 'Input', imageUrl: '' }));
      }
      return Promise.resolve(json({}, 404));
    }));

    const store = useAiAgentStore();
    const w1 = await mountView();
    const select = w1.get('[data-testid="ai-camera-capture-select"]');
    expect((select.element as HTMLSelectElement).value).toBe('cam-2');
    await select.setValue('cam-1');
    await w1.get('[data-testid="btn-camera-capture"]').trigger('click'); await flushPromises();

    expect(captureBodies[0]).toEqual({ cameraBindingId: 'cam-1' });
    expect(uploadedNames[0]).toMatch(/^camera_cam-1_\d+\.png$/);
    expect([store.activeAttachmentId, w1.findAll('[data-testid="btn-camera-capture"]').length]).toEqual(['img-cam-1', 1]);

    failCapture = true;
    await w1.get('[data-testid="btn-camera-capture"]').trigger('click'); await flushPromises();
    expect(useToasts().items.some((t) => t.tone === 'error' && t.message.includes('相机被其他任务占用'))).toBe(true);
    w1.unmount(); useCameraStore().reset();
  });

  it('guards same-project camera downgrade with cancel/preserve/overwrite choices and warns when PLC/TCP comm nodes are dropped', async () => {
    const auth = useAuthStore(); auth.token = 'tok-cam';
    auth.user = { username: 'eng', role: 'Engineer', capabilities: [Capabilities.PROJECT_EDIT] };
    const workspace = useWorkspaceStore(); const store = useAiAgentStore();
    workspace.currentProject = makeProject('p-1', 2, makeAcqFlow('Camera', { cameraId: 'cam-top' }));
    workspace.persistenceRevision = 2; store.sessionId = 'sess-guard';
    store.turns = [makeDoneTurn('a-cam', makeAcqFlow('File', { filePath: '' }), 'p-1')];

    let rev = 2; let bindCalls = 0; const putFlows: Array<Record<string, unknown>> = [];
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/ai-v2/models')) return Promise.resolve(json({ models: [] }));
      if (url.endsWith('/bind-sample-image')) { bindCalls += 1; return Promise.resolve(json({ bound: true, filePath: 'C:/samples/s.png', source: 'upload' })); }
      if (init?.method === 'PUT' && url.endsWith('/projects/p-1/flow')) {
        const body = JSON.parse(String(init.body)) as Record<string, unknown>;
        putFlows.push(body);
        return Promise.resolve(json({ projectId: 'p-1', persistenceRevision: ++rev, flow: { operators: body.operators, connections: [] } }));
      }
      if (url.endsWith('/applied')) return Promise.resolve(json({ ok: true }));
      return Promise.resolve(json({}, 404));
    }));

    const wrapper = await mountView();
    // 1) 同工程相机降级：点取消不落盘；点「保留原相机绑定并应用」恢复 CameraId 且不白调样本绑定
    await wrapper.get('[data-testid="btn-apply-flow"]').trigger('click'); await flushPromises();
    expect(wrapper.get('[data-testid="ai-hardware-guard-dialog"]').text()).toContain('cam-top');
    await wrapper.get('[data-testid="btn-apply-guard-cancel"]').trigger('click'); await flushPromises();
    expect(putFlows.length).toBe(0);

    await wrapper.get('[data-testid="btn-apply-flow"]').trigger('click'); await flushPromises();
    await wrapper.get('[data-testid="btn-apply-guard-preserve-camera"]').trigger('click'); await flushPromises();
    const firstParams = ((putFlows[0]?.operators as Array<{ parameters: Array<{ name: string; value: string }> }>)[0]?.parameters) ?? [];
    expect([bindCalls, firstParams.find((p) => p.name === 'SourceType')?.value, firstParams.find((p) => p.name === 'CameraId')?.value, firstParams.find((p) => p.name === 'FilePath')?.value]).toEqual([0, 'Camera', 'cam-top', '']);

    // 2) 新一轮同工程草稿点「按草稿覆盖应用」-> 正常按 File 覆盖并自动绑定样本路径
    store.turns = [makeDoneTurn('a-over', makeAcqFlow('File', { filePath: '' }), 'p-1')]; await flushPromises();
    await wrapper.get('[data-testid="btn-apply-flow"]').trigger('click'); await flushPromises();
    await wrapper.get('[data-testid="btn-apply-guard-overwrite"]').trigger('click'); await flushPromises();
    const secondParams = ((putFlows[1]?.operators as Array<{ parameters: Array<{ name: string; value: string }> }>)[0]?.parameters) ?? [];
    expect([bindCalls, secondParams.find((p) => p.name === 'SourceType')?.value, secondParams.find((p) => p.name === 'FilePath')?.value]).toEqual([1, 'File', 'C:/samples/s.png']);

    // 3) 原画布含已启用 SiemensS7Communication 但草稿移除全部通讯 -> 弹窗确认，取消不写盘，确认才写盘
    workspace.currentProject = makeProject('p-1', rev, makeAcqFlow('File', { filePath: 'D:/a.png', commType: 'SiemensS7Communication' }));
    workspace.persistenceRevision = rev;
    store.turns = [makeDoneTurn('a-comm', makeAcqFlow('File', { filePath: '' }), 'p-1')]; await flushPromises();
    await wrapper.get('[data-testid="btn-apply-flow"]').trigger('click'); await flushPromises();
    expect(wrapper.get('[data-testid="ai-confirm-dialog"]').text()).toContain('SiemensS7Communication');
    await wrapper.get('[data-testid="btn-ai-confirm-cancel"]').trigger('click'); await flushPromises();
    expect(putFlows.length).toBe(2);
    await wrapper.get('[data-testid="btn-apply-flow"]').trigger('click'); await flushPromises();
    await wrapper.get('[data-testid="btn-ai-confirm-proceed"]').trigger('click'); await flushPromises();
    expect(putFlows.length).toBe(3);
    wrapper.unmount();
  });
});
