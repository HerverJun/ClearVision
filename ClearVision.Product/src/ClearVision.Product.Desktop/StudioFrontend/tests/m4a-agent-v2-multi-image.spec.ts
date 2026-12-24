import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { flushPromises, mount } from '@vue/test-utils';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { bindAndInjectTurnSampleImages } from '@/lib/agentV2Client';
import { FILE_PICKED_EVENT, IMAGE_FILE_FILTER, PICK_FILE_COMMAND, extractPickedFilePaths } from '@/lib/filePicker';
import { Capabilities } from '@/lib/permissions';
import { clearToasts, useToasts } from '@/lib/toast';
import { useAiAgentStore } from '@/stores/aiAgent';
import { useAuthStore } from '@/stores/auth';
import { useWorkspaceStore } from '@/stores/workspace';
import AiAssistantView from '@/views/AiAssistantView.vue';
import type { AgentV2ModelItem } from '@/types/agentV2';
import type { ProjectDetail, ProjectFlowData } from '@/types/studio';

const { bridgeHandlers, mockBridge } = vi.hoisted(() => {
  const handlers = new Map<string, Set<(payload: Record<string, unknown>) => void>>();
  const bridge = {
    mockMode: false,
    sendMessage: vi.fn(async (_type: string, _payload?: Record<string, unknown>) => undefined),
    on: vi.fn((type: string, handler: (payload: Record<string, unknown>) => void) => {
      let set = handlers.get(type);
      if (!set) { set = new Set(); handlers.set(type, set); }
      set.add(handler);
      return () => { set?.delete(handler); };
    }),
  };
  return { bridgeHandlers: handlers, mockBridge: bridge };
});

vi.mock('@/engine/core/messaging/webMessageBridge.js', () => ({ default: mockBridge }));

const emitHost = (type: string, payload: Record<string, unknown>) => {
  for (const fn of [...(bridgeHandlers.get(type) ?? [])]) fn(payload);
};
const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const sse = (events: Array<{ event: string; data: unknown }>): Response => {
  const enc = new TextEncoder();
  return new Response(new ReadableStream<Uint8Array>({
    start(ctrl) {
      for (const e of events) ctrl.enqueue(enc.encode(`event: ${e.event}\ndata: ${JSON.stringify(e.data)}\n\n`));
      ctrl.close();
    },
  }), { status: 200, headers: { 'Content-Type': 'text/event-stream' } });
};

const mountView = async () => {
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/ai', component: AiAssistantView }] });
  await router.push('/ai'); await router.isReady();
  const wrapper = mount(AiAssistantView, { global: { plugins: [router], stubs: { DialogPortal: { template: '<div><slot /></div>' } } } });
  await flushPromises();
  return wrapper;
};

describe('Agent V2 multi-image picking, sending & dual-acquisition apply binding', () => {
  const origCreateUrl = URL.createObjectURL; const origRevokeUrl = URL.revokeObjectURL;

  beforeEach(() => {
    setActivePinia(createPinia()); clearToasts(); bridgeHandlers.clear(); mockBridge.sendMessage.mockClear();
    window.sessionStorage.setItem('cv_auth_token', 'tok-multi'); syncApiSessionBinding('tok-multi');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    const auth = useAuthStore(); auth.token = 'tok-multi';
    auth.user = { username: 'eng', role: 'Engineer', capabilities: [Capabilities.PROJECT_EDIT] };
    URL.createObjectURL = vi.fn(() => 'blob:mock-multi');
    URL.revokeObjectURL = vi.fn();
  });

  afterEach(() => {
    URL.createObjectURL = origCreateUrl; URL.revokeObjectURL = origRevokeUrl;
    delete (window as unknown as { chrome?: unknown }).chrome;
    clearToasts(); vi.restoreAllMocks(); document.body.innerHTML = '';
  });

  it('requests multiselect PickFileCommand, registers all picked paths & dropped images, sends imageIds together, and binds distinct FilePaths per acquisition node on apply', async () => {
    expect(extractPickedFilePaths({ FilePaths: ['D:\\a.png', 'D:\\b.png', 'D:\\a.png'] })).toEqual(['D:\\a.png', 'D:\\b.png']);
    expect(extractPickedFilePaths({ FilePath: 'D:\\single.png' })).toEqual(['D:\\single.png']);

    const models: AgentV2ModelItem[] = [{ id: 'm1', name: 'VLM', model: 'gpt-4o', protocol: 'openai_compatible', wireApi: 'chat_completions', isActive: true, supportedByV2: true }];
    const dualAcqFlow: ProjectFlowData = {
      name: '双图对比流程',
      operators: [
        { id: 'op-acq-1', name: '基准图采集', type: 'ImageAcquisition', parameters: [{ name: 'SourceType', value: 'File' }, { name: 'FilePath', value: '' }] },
        { id: 'op-acq-2', name: '对比图采集', type: 'ImageAcquisition', parameters: [{ name: 'SourceType', value: 'File' }, { name: 'FilePath', value: '' }] },
        { id: 'op-diff', name: '图像差异率分析', type: 'ImageDiff', parameters: [] },
      ],
      connections: [],
    };
    const streamPayloads: Array<Record<string, unknown>> = [];
    const bindRequests: Array<Record<string, unknown>> = [];
    const putFlows: Array<Record<string, unknown>> = [];
    let attSeq = 0;

    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input); const method = init?.method ?? 'GET';
      if (url.endsWith('/ai-v2/models')) return Promise.resolve(json({ models }));
      if (url.endsWith('/ai-v2/sessions')) return Promise.resolve(json({ sessionId: 's-dual', projectId: 'p-dual', hasFlow: false, operatorCount: 0 }));
      if (method === 'POST' && url.endsWith('/attachments')) {
        attSeq += 1;
        const bodyObj = typeof init?.body === 'string' ? JSON.parse(init.body) as { filePath?: string } : null;
        const name = bodyObj?.filePath ? bodyObj.filePath.split(/[\\/]/).pop()! : `drop_${attSeq}.png`;
        return Promise.resolve(json({ imageId: `img-${attSeq}`, fileName: name, filePath: bodyObj?.filePath ?? `C:/${name}`, width: 320, height: 240, role: 'Input', imageUrl: `/api/ai-v2/sessions/s-dual/images/img-${attSeq}` }));
      }
      if (url.includes('/images/')) return Promise.resolve(new Response(new Blob(['png'], { type: 'image/png' }), { status: 200 }));
      if (url.endsWith('/chat/stream')) {
        streamPayloads.push(JSON.parse(String(init?.body)));
        return Promise.resolve(sse([{
          event: 'done',
          data: {
            kind: 'done', message: '完成',
            data: {
              sessionId: 's-dual', projectId: 'p-dual', model: 'gpt-4o', commitId: 'c-dual',
              flow: dualAcqFlow,
              nodeSampleBindings: { 'op-acq-1': 'img-1', 'op-acq-2': 'img-2' },
              parameterChanges: [], runCount: 1, assistantText: '双图对比完成，差异率 12.5%。',
            },
          },
        }]));
      }
      if (url.endsWith('/bind-sample-image')) {
        const req = JSON.parse(String(init?.body)) as { imageId?: string };
        bindRequests.push(req);
        const path = req.imageId === 'img-1' ? 'D:\\samples\\base.png' : 'D:\\samples\\compare.png';
        return Promise.resolve(json({ bound: true, filePath: path, source: 'original_file', imageId: req.imageId }));
      }
      if (method === 'PUT' && url.endsWith('/projects/p-dual/flow')) {
        const payload = JSON.parse(String(init?.body)) as Record<string, unknown>;
        putFlows.push(payload);
        return Promise.resolve(json({ projectId: 'p-dual', persistenceRevision: 2, flow: { operators: payload.operators, connections: payload.connections } }));
      }
      if (url.endsWith('/applied')) return Promise.resolve(json({ ok: true, synced: true }));
      return Promise.resolve(json({}, 404));
    }));

    const workspace = useWorkspaceStore();
    workspace.currentProject = {
      id: 'p-dual', name: '双图工程', description: '', version: '1.0.0',
      createdAt: '2026-12-01T00:00:00Z', modifiedAt: '2026-12-01T00:00:00Z', persistenceRevision: 1,
      flow: { operators: [], connections: [] },
    } as ProjectDetail;
    workspace.persistenceRevision = 1;

    // 1. 桌面端原生选图传 multiselect: true，并一次性接收两张图
    (window as unknown as { chrome?: unknown }).chrome = { webview: { postMessage: vi.fn() } };
    mockBridge.mockMode = false;
    const wrapper = await mountView();
    const store = useAiAgentStore();

    expect((wrapper.get('[data-testid="ai-sample-file-input"]').element as HTMLInputElement).multiple).toBe(true);
    await wrapper.get('[data-testid="btn-pick-sample-image"]').trigger('click');
    expect(mockBridge.sendMessage).toHaveBeenCalledWith(PICK_FILE_COMMAND, expect.objectContaining({
      filter: IMAGE_FILE_FILTER,
      multiselect: true,
    }));
    const sentParamName = String((mockBridge.sendMessage.mock.calls[0]?.[1] as { parameterName?: string } | undefined)?.parameterName ?? '');
    emitHost(FILE_PICKED_EVENT, {
      ParameterName: sentParamName,
      FilePath: 'D:\\samples\\base.png',
      FilePaths: ['D:\\samples\\base.png', 'D:\\samples\\compare.png'],
      IsCancelled: false,
    });
    await flushPromises();
    expect(store.attachments.map((a) => a.imageId)).toEqual(['img-1', 'img-2']);
    expect(wrapper.find('[data-testid="ai-attachment-switcher"]').exists()).toBe(true);

    // 2. 发送消息时两张图一并作为 imageIds 发送，用户气泡展示 2 张附件
    await store.sendMessage('请对比这两张图的差异');
    await flushPromises();
    expect(streamPayloads[0]?.imageIds).toEqual(['img-1', 'img-2']);
    expect(wrapper.findAll('[data-testid="user-turn-attachments"] button')).toHaveLength(2);

    // 3. 点击应用到工程：按 nodeSampleBindings 精准回填两张不同路径，绝不互相覆盖
    const assistantTurn = store.turns.find((t) => t.role === 'assistant')!;
    await store.applyTurnFlow(assistantTurn.id);
    expect(bindRequests.map((r) => r.imageId)).toEqual(['img-1', 'img-2']);
    const savedOps = (putFlows[0]?.operators ?? []) as Array<{ id: string; parameters?: Array<{ name: string; value: string }> }>;
    const fp1 = savedOps.find((o) => o.id === 'op-acq-1')?.parameters?.find((p) => p.name === 'FilePath')?.value;
    const fp2 = savedOps.find((o) => o.id === 'op-acq-2')?.parameters?.find((p) => p.name === 'FilePath')?.value;
    expect([fp1, fp2]).toEqual(['D:\\samples\\base.png', 'D:\\samples\\compare.png']);

    // 4. 批量拖拽混入非图片文件时上传所有合法图片并提示忽略非图片
    clearToasts();
    await wrapper.get('[data-testid="ai-assistant-view"]').trigger('drop', {
      dataTransfer: {
        files: [
          new File(['a'], 'extra1.png', { type: 'image/png' }),
          new File(['txt'], 'readme.txt', { type: 'text/plain' }),
          new File(['b'], 'extra2.jpg', { type: 'image/jpeg' }),
        ],
      },
    });
    await flushPromises();
    expect(store.attachments.map((a) => a.imageId)).toEqual(['img-1', 'img-2', 'img-3', 'img-4']);
    expect(useToasts().items.some((t) => t.tone === 'warning' && t.message.includes('已忽略 1 个'))).toBe(true);

    // 5. 多采集节点缺少完整 nodeSampleBindings 时禁止静默拿同一张 fallbackImageId 填满两路采集
    await expect(
      bindAndInjectTurnSampleImages('s-dual', dualAcqFlow, {
        projectId: 'p-dual',
        nodeSampleBindings: null,
        fallbackImageId: 'img-1',
      })
    ).rejects.toMatchObject({ code: 'AI_V2_MULTI_SAMPLE_BINDING_INCOMPLETE' });

    // 6. 禁用的备用采集节点不计入多图绑定门禁
    const singleWithDisabledSpare: ProjectFlowData = {
      ...dualAcqFlow,
      operators: dualAcqFlow.operators.map((op) => (op.id === 'op-acq-2' ? { ...op, isEnabled: false } : op)),
    };
    const boundSingle = await bindAndInjectTurnSampleImages('s-dual', singleWithDisabledSpare, {
      projectId: 'p-dual',
      nodeSampleBindings: null,
      fallbackImageId: 'img-1',
    });
    expect(boundSingle.boundSamplePath).toBe('D:\\samples\\base.png');
    wrapper.unmount();
  });
});
