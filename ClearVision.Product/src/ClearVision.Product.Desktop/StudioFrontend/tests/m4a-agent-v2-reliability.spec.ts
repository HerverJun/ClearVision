import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { flushPromises, mount } from '@vue/test-utils';
import AgentMessageCard from '@/components/ai/AgentMessageCard.vue';
import AiProviderCatalogPicker from '@/components/settings/AiProviderCatalogPicker.vue';
import AiProviderWorkspace from '@/components/settings/AiProviderWorkspace.vue';
import { describeApiError, syncApiSessionBinding } from '@/lib/apiClient';
import { injectSampleImagePathIntoFlow, needsSampleImageBinding } from '@/lib/agentV2Format';
import { Capabilities } from '@/lib/permissions';
import { useAiAgentStore } from '@/stores/aiAgent';
import { useAuthStore } from '@/stores/auth';
import { useWorkspaceStore } from '@/stores/workspace';
import AiAssistantView from '@/views/AiAssistantView.vue';
import type { AgentV2Turn } from '@/types/agentV2';
import type { ProjectDetail, ProjectFlowData } from '@/types/studio';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const makeProject = (id: string, rev: number, flow: ProjectFlowData): ProjectDetail => ({
  id, name: `工程-${id}`, description: '', version: '1.0.0',
  createdAt: '2026-12-01T00:00:00Z', modifiedAt: '2026-12-01T00:00:00Z', persistenceRevision: rev, flow,
});

describe('Agent V2 reliability, sample binding, UI overflow & superseded params', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-rel');
    syncApiSessionBinding('tok-rel');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    const auth = useAuthStore();
    auth.token = 'tok-rel';
    auth.user = { username: 'eng', role: 'Engineer', capabilities: [Capabilities.PROJECT_EDIT] };
  });

  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('injects sample path only into empty File-mode ImageAcquisition without overwriting Camera or existing paths', () => {
    const emptyFileFlow: ProjectFlowData = {
      operators: [{ id: 'n1', type: 'ImageAcquisition', parameters: [{ name: 'SourceType', value: 'File' }, { name: 'FilePath', value: '' }] }],
      connections: [],
    };
    const cameraFlow: ProjectFlowData = {
      operators: [{ id: 'n2', type: 'ImageAcquisition', parameters: [{ name: 'SourceType', value: 'Camera' }, { name: 'FilePath', value: '' }] }],
      connections: [],
    };
    const existingPathFlow: ProjectFlowData = {
      operators: [{ id: 'n3', type: 'ImageAcquisition', parameters: [{ name: 'SourceType', value: 'File' }, { name: 'FilePath', value: 'D:/keep.png' }] }],
      connections: [],
    };

    expect([needsSampleImageBinding(emptyFileFlow), needsSampleImageBinding(cameraFlow), needsSampleImageBinding(existingPathFlow)]).toEqual([true, false, false]);
    const injected = injectSampleImagePathIntoFlow(emptyFileFlow, 'D:/samples/holes.png');
    expect(injected.updated).toBe(true);
    const params = (injected.flow.operators[0] as { parameters: Array<{ name: string; value: string }> }).parameters;
    expect(params.find((p) => p.name === 'FilePath')?.value).toBe('D:/samples/holes.png');
    expect(injectSampleImagePathIntoFlow(cameraFlow, 'D:/samples/holes.png').updated).toBe(false);
    expect(injectSampleImagePathIntoFlow(existingPathFlow, 'D:/samples/holes.png').updated).toBe(false);
  });

  it('binds sample image before PUT, sends appliedFlow to /applied, and aborts if workspace switches mid-bind', async () => {
    const store = useAiAgentStore();
    const workspace = useWorkspaceStore();
    workspace.currentProject = makeProject('p-1', 3, { operators: [], connections: [] });
    workspace.persistenceRevision = 3;
    store.sessionId = 'sess-bind';

    const calls: string[] = [];
    let savedFilePath = '';
    let appliedPayload: Record<string, unknown> | null = null;
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      calls.push(`${method} ${url.replace('http://localhost:5000/api', '')}`);
      if (url.endsWith('/bind-sample-image')) {
        return Promise.resolve(json({ bound: true, filePath: 'C:/App_Data/ProjectSamples/p-1/u1.png', source: 'persisted_upload' }));
      }
      if (method === 'PUT' && url.endsWith('/projects/p-1/flow')) {
        const body = JSON.parse(String(init?.body)) as { operators: Array<{ parameters: Array<{ name: string; value: string }> }> };
        savedFilePath = body.operators[0]?.parameters.find((p) => p.name === 'FilePath')?.value ?? '';
        return Promise.resolve(json({ projectId: 'p-1', persistenceRevision: 4, flow: { operators: body.operators, connections: [] } }));
      }
      if (url.endsWith('/applied')) {
        appliedPayload = JSON.parse(String(init?.body)) as Record<string, unknown>;
        return Promise.resolve(json({ ok: true, projectId: 'p-1', hasUnappliedDraft: false }));
      }
      return Promise.resolve(json({}, 404));
    }));

    const flowWithEmptyAcq: ProjectFlowData = {
      operators: [{ id: 'acq', type: 'ImageAcquisition', parameters: [{ name: 'SourceType', value: 'File' }, { name: 'FilePath', value: '' }] }],
      connections: [],
    };
    store.turns = [{
      id: 'a-bind', role: 'assistant', status: 'done', text: 'ok', imageId: 'img-1',
      steps: [], parameterChanges: [], runs: [], images: [], errorMessage: '', retryable: false,
      modelName: 'gpt-5', commitId: 'c-1', appliedProjectId: null, flow: flowWithEmptyAcq,
    }];

    const rec = await store.applyTurnFlow('a-bind');
    await flushPromises();
    expect([savedFilePath, rec.boundSamplePath, Boolean(appliedPayload && (appliedPayload as Record<string, unknown>).appliedFlow)]).toEqual([
      'C:/App_Data/ProjectSamples/p-1/u1.png', 'C:/App_Data/ProjectSamples/p-1/u1.png', true,
    ]);
    expect(calls).toEqual(['POST /ai-v2/sessions/sess-bind/bind-sample-image', 'PUT /projects/p-1/flow', 'POST /ai-v2/sessions/sess-bind/applied']);

    // 1) 等待 bind-sample-image 期间从工程 p-1 切换至 p-2：必须中止写入，绝不向 p-2 发 PUT
    let releaseBind!: (r: Response) => void;
    const putUrls: string[] = [];
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/bind-sample-image')) return new Promise<Response>((res) => { releaseBind = res; });
      if (init?.method === 'PUT') putUrls.push(url);
      return Promise.resolve(json({}, 200));
    }));
    const applyPromise = store.applyTurnFlow('a-bind');
    workspace.currentProject = makeProject('p-2', 9, { operators: [], connections: [] });
    workspace.persistenceRevision = 9;
    releaseBind(json({ bound: true, filePath: 'C:/App_Data/ProjectSamples/p-1/u1.png', source: 'persisted_upload' }));
    const switchedErr = await applyPromise.catch((e) => e);
    expect(describeApiError(switchedErr)).toContain('当前工程已切换');
    expect(putUrls).toEqual([]);

    // 2) /bind-sample-image 返回 bound=false 或 500 时均通过 describeApiError 保留可操作提示且不落盘
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input).endsWith('/bind-sample-image')) return Promise.resolve(json({ bound: false, filePath: null, source: 'missing', error: '样本缓存已失效，请重新上传' }));
      if (init?.method === 'PUT') putUrls.push(String(input));
      return Promise.resolve(json({}, 200));
    }));
    const bindFalseErr = await store.applyTurnFlow('a-bind').catch((e) => e);
    expect(describeApiError(bindFalseErr)).toContain('样本缓存已失效');
    expect(putUrls).toEqual([]);
  });

  it('renders overflow-safe sandbox summary, incomplete continue button, superseded params and cross-project guard', async () => {
    const turn: AgentV2Turn = {
      id: 't-ui', role: 'assistant', status: 'done', text: '已总结',
      steps: [], images: [], errorMessage: '', retryable: false,
      modelName: 'gpt-5', commitId: 'c1', appliedProjectId: null,
      draftRevision: 2, sourceProjectId: 'proj-other',
      completionStatus: 'max_iterations_reached',
      completionNotice: '已达本轮工具调试步数上限（24/24 步）',
      effectiveParameters: [{ nodeAlias: 'morph', nodeName: '形态学', operatorType: 'MorphologicalOperation', parameterName: 'Operation', value: 'Open', defaultValue: 'Close' }],
      lintWarnings: ['[PARAM_002] 提示检查面积上限'],
      runs: [{ runIndex: 1, isSuccess: true, executionTimeMs: 42, errorMessage: null, skippedSideEffectNodes: [], images: [], nodes: [{ nodeAlias: 'blob', nodeName: 'Blob', operatorType: 'BlobAnalysis', isSuccess: true, executionTimeMs: 12, errorMessage: null, outputs: { BlobCount: 5, LongMetric: 'x'.repeat(200) } }] }],
      parameterChanges: [
        { stepIndex: 1, nodeAlias: 'blob', nodeName: 'Blob', parameterName: 'MinArea', oldValue: '100', newValue: '300', draftRevision: 1 },
        { stepIndex: 2, nodeAlias: 'morph', nodeName: '形态学', parameterName: 'Operation', oldValue: 'Close', newValue: 'Open', draftRevision: 2 },
      ],
      flow: { operators: [{ id: 'op1', type: 'BlobAnalysis' }], connections: [] },
    };

    const wrapper = mount(AgentMessageCard, {
      props: { turn, canEditProject: true, canUndo: false, applying: false, undoing: false, streaming: false, hasActiveProject: true, currentProjectId: 'proj-cur' },
    });

    const runGrid = wrapper.get('[data-testid="sandbox-run-summary"] .grid');
    expect(runGrid.classes()).toContain('grid-cols-1');
    const runRow = wrapper.get('[data-testid="sandbox-run-row-1"]');
    expect(runRow.classes()).toEqual(expect.arrayContaining(['min-w-0', 'max-w-full', 'overflow-hidden']));
    expect(wrapper.get('[data-testid="agent-completion-notice"]').text()).toContain('24/24');
    await wrapper.get('[data-testid="btn-continue-turn"]').trigger('click');
    expect(wrapper.emitted('continue')?.[0]).toEqual(['t-ui']);
    expect(wrapper.get('[data-testid="agent-superseded-param-changes"]').text()).toContain('已被流程重建覆盖的历史调参（1 项）');
    expect(wrapper.get('[data-testid="agent-effective-params"]').text()).toContain('morph.Operation=Open');
    expect(wrapper.get('[data-testid="agent-lint-warnings"]').text()).toContain('PARAM_002');
    expect(wrapper.get('[data-testid="agent-flow-action-bar"]').text()).toContain('生成于另一工程');
    wrapper.unmount();

    const plainDone = mount(AgentMessageCard, {
      props: { turn: { ...turn, steps: [], runs: [], parameterChanges: [], images: [], flow: null, completionStatus: 'completed', completionNotice: null, text: '纯文本回复' }, canEditProject: true, canUndo: false, applying: false, undoing: false, streaming: false, hasActiveProject: false },
    });
    expect(plainDone.text()).not.toContain('准备中');
    plainDone.unmount();

    // 跨工程应用取消确认时不发起 PUT（走统一 UiConfirmDialog，不再触发浏览器原生 window.confirm）
    const workspace = useWorkspaceStore();
    workspace.currentProject = makeProject('proj-cur', 1, { operators: [], connections: [] });
    const store = useAiAgentStore();
    store.turns = [turn];
    const nativeConfirmSpy = vi.spyOn(window, 'confirm');
    const putSpy = vi.fn((_input: RequestInfo | URL) => Promise.resolve(json({ models: [] })));
    vi.stubGlobal('fetch', putSpy);
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/ai', component: AiAssistantView }] });
    await router.push('/ai'); await router.isReady();
    const view = mount(AiAssistantView, { global: { plugins: [router], stubs: { DialogPortal: { template: '<div><slot /></div>' } } } });
    await flushPromises();
    await view.get('[data-testid="btn-apply-flow"]').trigger('click');
    await flushPromises();
    expect(nativeConfirmSpy).not.toHaveBeenCalled();
    expect(view.get('[data-testid="ai-confirm-dialog"]').text()).toContain('跨工程覆盖确认');
    await view.get('[data-testid="btn-ai-confirm-cancel"]').trigger('click');
    await flushPromises();
    expect(putSpy.mock.calls.some((c) => String(c[0]).includes('/flow'))).toBe(false);
    view.unmount();
  });

  it('replaces retired flow-generation copy in provider settings with honest Agent V2 support text', () => {
    const picker = mount(AiProviderCatalogPicker, {
      props: {
        presets: [{ id: 'anthropic', name: 'Anthropic', category: 'cloud', provider: 'Anthropic', protocol: 'anthropic', defaultWireApi: 'chat_completions', defaultBaseUrl: 'https://api.anthropic.com', authMode: 'header_key', requiresApiKey: true, supportsModelDiscovery: false, supportsAgentV2: false, suggestedModels: [] }],
        customProtocols: [], saving: false, canCreate: true,
      },
    });
    expect(picker.text()).toContain('暂不支持 AI 助手');
    expect(picker.text()).not.toContain('仅流程生成');
    picker.unmount();

    const ws = mount(AiProviderWorkspace, {
      props: {
        provider: { id: 'p-anth', presetId: 'anthropic', name: 'Anthropic', provider: 'Anthropic', protocol: 'anthropic', defaultWireApi: 'chat_completions', apiFormat: 'anthropic', baseUrl: 'https://api.anthropic.com', authMode: 'header_key', hasApiKey: true, apiKeyMasked: 'sk-***', supportsModelDiscovery: false, supportsAgentV2: false, modelCount: 0 },
        preset: null, customProtocols: [], models: [], activeModelId: null,
        canUpdate: true, canDelete: true, canTest: true, mutating: false, discovering: false, testingModelId: null, lastTestResultById: {},
      },
      global: { stubs: { DialogPortal: { template: '<div><slot /></div>' } } },
    });
    expect(ws.text()).toContain('暂不支持 AI 助手');
    expect(ws.text()).not.toContain('流程生成可用');
    ws.unmount();
  });

  it('preserves stream interruption reason (not offline error) and sends /cancel fallback to avoid busy deadlock', async () => {
    const store = useAiAgentStore();
    store.models = [{ id: 'm1', name: 'M1', model: 'm1', protocol: 'openai_compatible', wireApi: 'chat_completions', isActive: true, supportedByV2: true }];
    store.selectedModelId = 'm1';
    store.sessionId = 'sess-drop';
    let cancelCalls = 0;
    let streamCalls = 0;
    let releaseFirstCancel = (): void => {};
    let releaseSecondCancel = (): void => {};
    const enc = new TextEncoder();
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/cancel')) {
        cancelCalls += 1;
        if (cancelCalls === 1) return new Promise<Response>((resolve) => { releaseFirstCancel = () => resolve(json({ cancelled: true })); });
        if (cancelCalls === 2) return new Promise<Response>((resolve) => { releaseSecondCancel = () => resolve(json({ cancelled: true })); });
        return Promise.resolve(json({ cancelled: true }));
      }
      if (url.endsWith('/chat/stream')) {
        streamCalls += 1;
        if (streamCalls === 1) {
          return Promise.resolve(new Response(new ReadableStream({ start(c) { c.enqueue(enc.encode(': stream-open\n\n')); c.close(); } }), { status: 200, headers: { 'Content-Type': 'text/event-stream' } }));
        }
        return Promise.resolve(new Response(new ReadableStream({ start(c) { c.enqueue(enc.encode(`event: done\ndata: ${JSON.stringify({ kind: 'done', message: '完成', data: { sessionId: 'sess-drop', projectId: null, model: 'm1', commitId: null, flow: null, parameterChanges: [], runCount: 0, assistantText: '重试成功' } })}\n\n`)); c.close(); } }), { status: 200, headers: { 'Content-Type': 'text/event-stream' } }));
      }
      return Promise.resolve(json({}, 404));
    }));

    const sendPromise = store.sendMessage('测试断流');
    await flushPromises();
    expect([cancelCalls, store.streaming]).toEqual([1, true]);
    releaseFirstCancel();
    const t = await sendPromise;
    expect([t?.status, store.streaming, t?.errorMessage.includes('流式响应意外中断'), t?.errorMessage.includes('无法连接本地服务')]).toEqual(['error', false, true, false]);
    t!.errorMessage = '当前会话正在运行中，请等待完成或先点击停止。';
    const firstRetry = store.retryTurn(t!.id);
    const secondRetry = store.retryTurn(t!.id);
    expect(store.streaming).toBe(true);
    releaseSecondCancel();
    const [retried, ignored] = await Promise.all([firstRetry, secondRetry]);
    expect([cancelCalls, streamCalls, ignored, retried?.status, retried?.text]).toEqual([2, 2, null, 'done', '重试成功']);
  });

  it('sends matching clientTurnId on /chat/stream and /cancel and supports PascalCase Operators in sample binding', async () => {
    const pascalFlow = {
      Operators: [{ Id: 'n1', Type: 'ImageAcquisition', Parameters: [{ Name: 'SourceType', Value: 'File' }, { Name: 'FilePath', Value: '' }] }],
      Connections: [],
    } as unknown as ProjectFlowData;
    expect(needsSampleImageBinding(pascalFlow)).toBe(true);
    const injected = injectSampleImagePathIntoFlow(pascalFlow, 'D:/wafer/die.png');
    expect(injected.updated).toBe(true);
    const injectedOps = (injected.flow as unknown as { Operators: Array<{ Parameters: Array<{ Name: string; Value: string }> }> }).Operators;
    expect(injectedOps[0]?.Parameters.find((p) => p.Name === 'FilePath')?.Value).toBe('D:/wafer/die.png');

    const store = useAiAgentStore();
    store.models = [{ id: 'm1', name: 'M1', model: 'm1', protocol: 'openai_compatible', wireApi: 'chat_completions', isActive: true, supportedByV2: true }];
    store.selectedModelId = 'm1';
    store.sessionId = 'sess-ctid';
    let streamClientTurnId: string | null = null;
    let cancelClientTurnId: string | null = null;
    const enc = new TextEncoder();
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const parsed = init?.body ? JSON.parse(String(init.body)) as { clientTurnId?: string } : {};
      if (url.endsWith('/chat/stream')) {
        streamClientTurnId = parsed.clientTurnId ?? null;
        return Promise.resolve(new Response(new ReadableStream({ start(c) { c.enqueue(enc.encode(': open\n\n')); c.close(); } }), { status: 200, headers: { 'Content-Type': 'text/event-stream' } }));
      }
      if (url.endsWith('/cancel')) {
        cancelClientTurnId = parsed.clientTurnId ?? null;
        return Promise.resolve(json({ cancelled: true }));
      }
      return Promise.resolve(json({}, 404));
    }));

    await store.sendMessage('测试 clientTurnId 透传');
    expect(streamClientTurnId).toBeTruthy();
    expect(cancelClientTurnId).toBe(streamClientTurnId);

    // 切工程后上传样本图携带目标 projectId 并清理旧工程前端附件，确保首条消息附带新样本成功
    const workspace = useWorkspaceStore();
    workspace.currentProject = makeProject('proj-B', 1, { operators: [], connections: [] });
    store.boundProjectId = 'proj-A';
    store.attachments = [{ imageId: 'img-a', fileName: 'a.png', filePath: 'D:/a.png', width: 10, height: 10, role: 'Input', imageUrl: '/img/a' }];
    store.activeAttachmentId = 'img-a';
    let attachedProjectId: string | undefined;
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/attachments')) {
        attachedProjectId = (JSON.parse(String(init?.body)) as { projectId?: string }).projectId;
        return Promise.resolve(json({ imageId: 'img-b', fileName: 'b.png', width: 20, height: 20, imageUrl: '' }));
      }
      return Promise.resolve(json({}, 404));
    }));
    await store.attachFilePath('D:/wafer/b.png', 'b.png');
    expect([attachedProjectId, store.attachments.map((a) => a.imageId), store.activeAttachmentId]).toEqual(['proj-B', ['img-b'], 'img-b']);

    // 切到 proj-C 未上传新图时点击继续调试，不应携带已清理的旧工程 img-b
    workspace.currentProject = makeProject('proj-C', 1, { operators: [], connections: [] });
    store.turns = [{
      id: 'turn-incomplete', role: 'assistant', status: 'done', text: '未完成', promptText: '检测',
      imageId: 'img-b', modelId: 'm1', modelName: 'M1', sourceProjectId: 'proj-B', steps: [], parameterChanges: [],
      runs: [], images: [], flow: null, commitId: null, appliedProjectId: null, errorMessage: '',
      retryable: false, completionStatus: 'max_iterations_reached',
    }];
    let continuedImageId: string | null | undefined = 'unset';
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input).endsWith('/chat/stream')) {
        continuedImageId = (JSON.parse(String(init?.body)) as { imageId: string | null }).imageId;
        return Promise.resolve(new Response(new ReadableStream({ start(c) { c.enqueue(enc.encode(`event: done\ndata: ${JSON.stringify({ kind: 'done', message: '完成', data: { sessionId: 'sess-ctid', projectId: 'proj-C', model: 'm1', commitId: null, flow: null, parameterChanges: [], runCount: 0, assistantText: '继续完成' } })}\n\n`)); c.close(); } }), { status: 200, headers: { 'Content-Type': 'text/event-stream' } }));
      }
      return Promise.resolve(json({}, 404));
    }));
    await store.continueTurn('turn-incomplete');
    expect([continuedImageId, store.attachments.length]).toEqual([null, 0]);
  });

  it('hides stale incomplete notice and collapses superseded turn once a newer assistant turn follows', async () => {
    vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(json({ models: [] }))));
    const store = useAiAgentStore();
    const prevTurn: AgentV2Turn = {
      id: 'a-prev', role: 'assistant', status: 'done', text: '已搭完待试跑',
      steps: [], parameterChanges: [], runs: [], images: [], errorMessage: '', retryable: false,
      modelName: 'gpt-5', commitId: 'c1', appliedProjectId: null, flow: null,
      completionStatus: 'incomplete_unverified',
      completionNotice: '当前流程草稿在最后一次修改后尚未通过完整沙盒试跑验证，建议点击「继续调试」完成试跑验证后再应用。',
      timeline: [{ id: 'tl-1', kind: 'tool', toolName: 'SetFlowDraft', title: '构建视觉流程草稿', detail: 'v1', status: 'done', ts: '18:00:00' }],
    };
    store.turns = [prevTurn];

    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/ai', component: AiAssistantView }] });
    await router.push('/ai'); await router.isReady();
    const view = mount(AiAssistantView, { global: { plugins: [router], stubs: { DialogPortal: { template: '<div><slot /></div>' } } } });
    await flushPromises();

    // 仅存在旧轮次时：显示黄色未验证提示、继续调试按钮且时间线保持展开
    const prevCard = view.get('[data-testid="turn-assistant-a-prev"]');
    expect(prevCard.find('[data-testid="agent-completion-notice"]').exists()).toBe(true);
    expect(prevCard.find('[data-testid="btn-continue-turn"]').exists()).toBe(true);
    expect(prevCard.get('[data-testid="agent-timeline-body"]').attributes('data-open')).toBe('true');

    // 追加后续「继续调试」完成的轮次：旧卡片自动隐藏过时告警条与按钮、归档为“已继续调试”并折叠时间线
    const nextTurn: AgentV2Turn = {
      id: 'a-next', role: 'assistant', status: 'done', text: '已完成完整试跑验证。',
      steps: [], parameterChanges: [], runs: [], images: [], errorMessage: '', retryable: false,
      modelName: 'gpt-5', commitId: 'c2', appliedProjectId: null, flow: null,
      completionStatus: 'completed', completionNotice: null,
    };
    store.turns.push(
      { id: 'u-cont', role: 'user', status: 'done', text: '继续调试', steps: [], parameterChanges: [], runs: [], images: [], errorMessage: '', retryable: false, modelName: '', commitId: null, flow: null, appliedProjectId: null },
      nextTurn
    );
    await flushPromises();

    expect(prevCard.find('[data-testid="agent-completion-notice"]').exists()).toBe(false);
    expect(prevCard.find('[data-testid="btn-continue-turn"]').exists()).toBe(false);
    expect(prevCard.text()).toContain('已继续调试');
    expect(prevCard.get('[data-testid="agent-timeline-body"]').attributes('data-open')).toBe('false');

    const nextCard = view.get('[data-testid="turn-assistant-a-next"]');
    expect(nextCard.find('[data-testid="agent-completion-notice"]').exists()).toBe(false);
    expect(nextCard.text()).toContain('已完成');

    // 若最新轮次本身仍未验证，则仅最新轮次展示提示条与继续调试按钮
    const reactiveNext = store.turns.at(-1)!;
    reactiveNext.completionStatus = 'incomplete_unverified';
    reactiveNext.completionNotice = '当前流程草稿在最后一次修改后尚未通过完整沙盒试跑验证，建议点击「继续调试」完成试跑验证后再应用。';
    await flushPromises();
    expect(prevCard.find('[data-testid="agent-completion-notice"]').exists()).toBe(false);
    expect(nextCard.find('[data-testid="agent-completion-notice"]').exists()).toBe(true);
    expect(nextCard.find('[data-testid="btn-continue-turn"]').exists()).toBe(true);
    view.unmount();
  });
});
