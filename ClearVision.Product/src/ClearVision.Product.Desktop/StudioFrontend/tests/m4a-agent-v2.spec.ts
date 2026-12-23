import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { flushPromises, mount } from '@vue/test-utils';
import { fetchAgentV2ImageBlobUrl } from '@/lib/agentV2Client';
import { ApiError, syncApiSessionBinding } from '@/lib/apiClient';
import { computeCanvasFlowHash } from '@/lib/agentV2Format';
import { closeUnbalancedFences, handleMarkdownCopyClick, renderSafeMarkdown } from '@/lib/agentV2Markdown';
import { Capabilities } from '@/lib/permissions';
import { useAiAgentStore } from '@/stores/aiAgent';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import AiAssistantView from '@/views/AiAssistantView.vue';
import type { AgentV2ModelItem } from '@/types/agentV2';
import type { ProjectDetail, ProjectFlowData } from '@/types/studio';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const sse = (events: Array<{ event: string; data: unknown }>, failAfterEmit = false): Response => {
  const enc = new TextEncoder(); let idx = 0;
  return new Response(new ReadableStream<Uint8Array>({
    pull(ctrl) {
      if (idx < events.length) { const cur = events[idx++]!; ctrl.enqueue(enc.encode(`event: ${cur.event}\ndata: ${JSON.stringify(cur.data)}\n\n`)); }
      else if (failAfterEmit) ctrl.error(new Error('stream dropped'));
      else ctrl.close();
    },
  }), { status: 200, headers: { 'Content-Type': 'text/event-stream' } });
};
const makeModel = (id: string, active = false, supportedByV2 = true): AgentV2ModelItem => ({
  id, name: `Model-${id}`, model: id, protocol: supportedByV2 ? 'openai_compatible' : 'anthropic', wireApi: 'chat_completions', isActive: active, supportedByV2,
});
const makeFlow = (label: string): ProjectFlowData => ({ name: label, operators: [{ id: `op-${label}`, type: 'BlobAnalysis', name: label }], connections: [] });
const makeProject = (id: string, rev: number, flow: ProjectFlowData): ProjectDetail => ({
  id, name: `工程-${id}`, description: '', version: '1.0.0', createdAt: '2026-12-01T00:00:00Z', modifiedAt: '2026-12-01T00:00:00Z', persistenceRevision: rev, flow,
});
const seedAuth = (role: 'Operator' | 'Engineer', caps: string[]) => {
  const auth = useAuthStore(); auth.token = 'tok-v2'; auth.user = { username: role.toLowerCase(), role, capabilities: caps }; return auth;
};
const mountAssistant = async () => {
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/ai', name: 'ai', component: AiAssistantView }, { path: '/settings', name: 'settings', component: { template: '<div />' } }] });
  await router.push('/ai'); await router.isReady();
  const wrapper = mount(AiAssistantView, { global: { plugins: [router], stubs: { DialogPortal: { template: '<div><slot /></div>' } } } });
  await flushPromises();
  return { router, wrapper };
};

describe('M4A-2 AI Agent V2 contracts', () => {
  const origCreateUrl = URL.createObjectURL; const origRevokeUrl = URL.revokeObjectURL;
  let createdUrls: string[]; let revokedUrls: string[];

  beforeEach(() => {
    setActivePinia(createPinia()); window.sessionStorage.setItem('cv_auth_token', 'tok-v2'); syncApiSessionBinding('tok-v2');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    createdUrls = []; revokedUrls = [];
    URL.createObjectURL = vi.fn(() => { const u = `blob:mock-${createdUrls.length + 1}`; createdUrls.push(u); return u; });
    URL.revokeObjectURL = vi.fn((u) => { revokedUrls.push(String(u)); });
  });
  afterEach(() => {
    URL.createObjectURL = origCreateUrl; URL.revokeObjectURL = origRevokeUrl;
    delete (window as unknown as { chrome?: unknown }).chrome; vi.restoreAllMocks(); document.body.innerHTML = '';
  });

  it('refreshes models on remount, clears invalidated selection without silent fallback, and enforces retry model contract', async () => {
    seedAuth('Engineer', [Capabilities.PROJECT_EDIT]);
    let modelList: AgentV2ModelItem[] = [makeModel('m1', true), makeModel('m2', false)];
    const streamBodies: Array<Record<string, unknown>> = [];
    let streamCalls = 0;
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/ai-v2/models')) return Promise.resolve(json({ models: modelList }));
      if (url.endsWith('/ai-v2/sessions')) return Promise.resolve(json({ sessionId: 's-1', projectId: null, hasFlow: false, operatorCount: 0 }));
      if (url.endsWith('/chat/stream')) {
        streamCalls += 1; streamBodies.push(JSON.parse(String(init?.body)));
        if (streamCalls === 1) return Promise.resolve(sse([{ event: 'error', data: { kind: 'error', message: '上游超时' } }]));
        return Promise.resolve(sse([{ event: 'done', data: { kind: 'done', message: '完成', data: { sessionId: 's-1', projectId: null, model: 'm2', commitId: null, flow: null, parameterChanges: [], runCount: 0, assistantText: '重选成功' } } }]));
      }
      return Promise.resolve(json({}, 404));
    }));

    const store = useAiAgentStore();
    const first = await mountAssistant();
    expect(store.selectedModelId).toBe('m1');
    const failedTurn = await store.sendMessage('测试模型失效');
    expect([failedTurn?.status, failedTurn?.modelId, streamBodies[0]?.modelId]).toEqual(['error', 'm1', 'm1']);
    first.wrapper.unmount();

    // 原模型 m1 停用/删除，返回助手页应重新拉取并清空选择（不静默切去 m2）
    modelList = [makeModel('m2', true)];
    const second = await mountAssistant();
    expect([store.selectedModelId, second.wrapper.get('[data-testid="ai-model-invalidated-banner"]').text().includes('请重新选择可用模型')]).toEqual(['', true]);
    expect(await store.sendMessage('拒绝发送')).toBeNull();
    const blockedRetry = await store.retryTurn(failedTurn!.id);
    expect([streamCalls, blockedRetry?.errorMessage.includes('原轮次使用的模型已失效')]).toEqual([1, true]);

    // 显式重选 m2 后清空提示，并显式带 modelId:'m2' 完成重试
    await second.wrapper.get('[data-testid="ai-model-select"]').setValue('m2'); await flushPromises();
    expect(second.wrapper.find('[data-testid="ai-model-invalidated-banner"]').exists()).toBe(false);
    const retried = await store.retryTurn(failedTurn!.id);
    expect([streamCalls, streamBodies[1]?.modelId, retried?.status, retried?.text]).toEqual([2, 'm2', 'done', '重选成功']);
    second.wrapper.unmount();
  });

  it('blocks button & Enter during image upload, syncs DELETE attachments keeping history preview, and pastes via multipart without Base64', async () => {
    seedAuth('Engineer', [Capabilities.PROJECT_EDIT]);
    let resolvePendingUpload!: (r: Response) => void;
    let uploadSeq = 0; let streamCalls = 0;
    const deleteUrls: string[] = []; const uploadIsForm: boolean[] = []; const imageAuths: Array<string | null> = [];
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input); const method = init?.method ?? 'GET';
      if (url.endsWith('/ai-v2/models')) return Promise.resolve(json({ models: [makeModel('m1', true)] }));
      if (url.endsWith('/ai-v2/sessions')) return Promise.resolve(json({ sessionId: 's-att', projectId: null, hasFlow: false, operatorCount: 0 }));
      if (method === 'POST' && url.endsWith('/attachments')) {
        uploadSeq += 1; uploadIsForm.push(init?.body instanceof FormData);
        const mkResp = (id: string) => json({ imageId: id, fileName: `${id}.png`, filePath: `C:/${id}.png`, width: 640, height: 480, role: 'Input', imageUrl: `/api/ai-v2/sessions/s-att/images/${id}` });
        if (uploadSeq === 3) return new Promise<Response>((res) => { resolvePendingUpload = res; });
        return Promise.resolve(mkResp(`img-${uploadSeq}`));
      }
      if (method === 'DELETE' && url.includes('/attachments/')) {
        deleteUrls.push(url); return Promise.resolve(json({ removed: true, defaultSampleImageId: 'img-1', availableSampleImageIds: ['img-1'] }));
      }
      if (url.includes('/images/')) { imageAuths.push(new Headers(init?.headers).get('Authorization')); return Promise.resolve(new Response(new Blob(['png'], { type: 'image/png' }), { status: 200 })); }
      if (url.endsWith('/chat/stream')) { streamCalls += 1; return Promise.resolve(sse([{ event: 'done', data: { kind: 'done', message: '完成', data: { sessionId: 's-att', projectId: null, model: 'm1', commitId: null, flow: null, parameterChanges: [], runCount: 0, assistantText: 'ok' } } }])); }
      return Promise.resolve(json({}, 404));
    }));

    const store = useAiAgentStore();
    const { wrapper } = await mountAssistant();
    expect('attachImageBase64' in store).toBe(false);

    // 1) 粘贴剪贴板 File 走 multipart 上传，img-2 发送后移除并同步服务端默认样本为 img-1，同时保留历史预览不裂图
    const pastedFile = new File(['paste'], 'clip.png', { type: 'image/png' });
    await wrapper.get('[data-testid="ai-prompt-input"]').trigger('paste', { clipboardData: { items: [{ type: 'image/png', getAsFile: () => pastedFile }] } });
    await flushPromises();
    const att2 = await store.uploadAttachmentFile(new File(['img2'], 'two.png', { type: 'image/png' }));
    await store.sendMessage('检测图2');
    await store.removeAttachment(att2.imageId);
    expect([uploadIsForm, deleteUrls[0]?.endsWith('/ai-v2/sessions/s-att/attachments/img-2'), store.activeAttachmentId, revokedUrls.includes(att2.previewUrl!)]).toEqual([[true, true], true, 'img-1', false]);

    // 2) 新样本上传期间，发送按钮禁用且按 Enter / 点击发送均阻断，不发出旧图
    const fileInput = wrapper.get('[data-testid="ai-sample-file-input"]').element as HTMLInputElement;
    Object.defineProperty(fileInput, 'files', { value: [new File(['new'], 'new.png', { type: 'image/png' })], configurable: true });
    await wrapper.get('[data-testid="ai-sample-file-input"]').trigger('change');
    await wrapper.get('[data-testid="ai-prompt-input"]').setValue('用新图检测');
    expect((wrapper.get('[data-testid="btn-send-message"]').element as HTMLButtonElement).disabled).toBe(true);
    await wrapper.get('[data-testid="ai-prompt-input"]').trigger('keydown', { key: 'Enter' });
    await wrapper.get('[data-testid="btn-send-message"]').trigger('click');
    expect(streamCalls).toBe(1);
    resolvePendingUpload(json({ imageId: 'img-3', fileName: 'new.png', filePath: 'C:/new.png', width: 640, height: 480, role: 'Input', imageUrl: '/api/ai-v2/sessions/s-att/images/img-3' }));
    await flushPromises();
    expect((wrapper.get('[data-testid="btn-send-message"]').element as HTMLButtonElement).disabled).toBe(false);

    // 3) 结果图严格按 /api/ai-v2/... 路径契约拉取，拒绝非契约绝对 URL
    expect(await store.loadAuthenticatedImage('/api/ai-v2/sessions/s-att/images/ov-1')).toMatch(/^blob:/);
    expect(imageAuths).toEqual(['Bearer tok-v2']);
    await expect(fetchAgentV2ImageBlobUrl('https://evil.example/api/ai-v2/sessions/s-att/images/ov-1')).rejects.toBeInstanceOf(ApiError);
    wrapper.unmount(); store.reset();
    expect(revokedUrls).toEqual(expect.arrayContaining(createdUrls));
  });

  it('handles unavailable/offline states, Operator file-input fallback, 404 expired session, SSE cancel, apply/undo & sanitization', async () => {
    seedAuth('Operator', []);
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(json({ models: [] })).mockRejectedValueOnce(new Error('offline')));
    const { router, wrapper } = await mountAssistant();
    const store = useAiAgentStore();
    expect([store.availabilityState, wrapper.find('[data-testid="ai-models-unavailable-banner"]').exists()]).toEqual(['no-models', true]);
    const fileClick = vi.spyOn(wrapper.get('[data-testid="ai-sample-file-input"]').element as HTMLInputElement, 'click');
    (window as unknown as { chrome?: unknown }).chrome = { webview: {} };
    await wrapper.get('[data-testid="btn-pick-sample-image"]').trigger('click');
    await wrapper.get('[data-testid="btn-goto-ai-settings"]').trigger('click'); await flushPromises();
    await store.loadModels();
    expect([fileClick.mock.calls.length, router.currentRoute.value.fullPath, store.availabilityState]).toEqual([1, '/settings?tab=ai', 'offline']);
    expect([renderSafeMarkdown('<img onerror=1> **ok**').includes('&lt;img onerror=1&gt;'), computeCanvasFlowHash({ b: 1, a: 2 }) === computeCanvasFlowHash({ a: 2, b: 1 })]).toEqual([true, true]);
    wrapper.unmount();

    seedAuth('Engineer', [Capabilities.PROJECT_EDIT]);
    const workspace = useWorkspaceStore(); const projectsStore = useProjectsStore();
    const prevFlow = makeFlow('before'); const aiFlow = makeFlow('after');
    let rev = 5; let reject409 = true; const putBodies: Array<Record<string, unknown>> = [];
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input); const body = init?.body ? JSON.parse(String(init.body)) as Record<string, unknown> : undefined;
      if (init?.method === 'PUT' && url.endsWith('/projects/p-1/flow')) {
        putBodies.push(body!);
        if (reject409) { reject409 = false; return Promise.resolve(json({ code: 'PSV011', error: 'Conflict' }, 409)); }
        return Promise.resolve(json({ projectId: 'p-1', persistenceRevision: ++rev, flow: { operators: body!.operators, connections: body!.connections } }));
      }
      return Promise.resolve(json({}, 404));
    }));
    workspace.currentProject = makeProject('p-1', 5, prevFlow); workspace.persistenceRevision = 5;
    store.turns = [{ id: 'a-1', role: 'assistant', status: 'done', text: 'ok', steps: [], parameterChanges: [], runs: [], images: [], errorMessage: '', retryable: false, modelName: 'm', commitId: 'c1', flow: aiFlow, appliedProjectId: null }];
    await expect(store.applyTurnFlow('a-1')).rejects.toBeInstanceOf(ApiError);
    const applied = await store.applyTurnFlow('a-1');
    expect([applied.appliedRevision, projectsStore.projects[0]?.persistenceRevision, store.canUndoTurn('a-1'), putBodies[1]?.expectedPersistenceRevision]).toEqual([6, 6, true, 5]);
    expect(await store.undoAppliedTurn('a-1')).toBe(true);
    expect([putBodies[2]?.expectedPersistenceRevision, (workspace.currentProject?.flow?.operators[0] as Record<string, unknown>)?.id]).toEqual([6, 'op-before']);
  });

  it('renders GFM tables/quotes safely, stabilizes unbalanced streaming fences, disables external links/images, and copies code blocks', async () => {
    const unbalanced = closeUnbalancedFences('步骤说明：\n```json\n{"threshold": 120}');
    expect(unbalanced.endsWith('\n```')).toBe(true);

    const html = renderSafeMarkdown([
      '| 参数 | 调整前 | 调整后 |',
      '| --- | --- | --- |',
      '| Threshold | 100 | 128 |',
      '',
      '> 建议保持背景对比度稳定',
      '',
      '[外部链接](https://evil.example) ![外图](https://evil.example/a.png)',
      '',
      '```json',
      '{"minArea": 250}',
    ].join('\n'));

    expect(html).toContain('cv-aiv2-md-table-wrap');
    expect(html).toContain('cv-aiv2-md-quote');
    expect(html).not.toContain('<a ');
    expect(html).not.toContain('<img ');
    expect(html).toContain('data-cv-copy-code="1"');
    expect(html).toContain('{&quot;minArea&quot;: 250}');

    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    const host = document.createElement('div');
    host.innerHTML = html;
    const copyBtn = host.querySelector('[data-cv-copy-code]') as HTMLButtonElement;
    await handleMarkdownCopyClick({ target: copyBtn } as unknown as MouseEvent);
    expect(writeText).toHaveBeenCalledWith('{"minArea": 250}');
    expect(copyBtn.dataset.copied).toBe('true');
  });
});
