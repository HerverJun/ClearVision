import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { flushPromises, mount } from '@vue/test-utils';
import AiProviderModelsSection from '@/components/settings/AiProviderModelsSection.vue';
import UiToastHost from '@/components/ui/UiToastHost.vue';
import { flowHasCameraSource } from '@/lib/agentV2Format';
import { renderSafeMarkdown } from '@/lib/agentV2Markdown';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { clearToasts, pushToast, useToasts } from '@/lib/toast';
import { useAiAgentStore } from '@/stores/aiAgent';
import { useAuthStore } from '@/stores/auth';
import { useWorkspaceStore } from '@/stores/workspace';
import AiAssistantView from '@/views/AiAssistantView.vue';
import type { AgentV2ModelItem } from '@/types/agentV2';
import type { ProjectDetail, ProjectFlowData } from '@/types/studio';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const makeProject = (id: string, rev: number, flow: ProjectFlowData): ProjectDetail => ({
  id, name: `工程-${id}`, description: '', version: '1.0.0',
  createdAt: '2026-12-01T00:00:00Z', modifiedAt: '2026-12-01T00:00:00Z', persistenceRevision: rev, flow,
});

const mountView = async () => {
  const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/ai', component: AiAssistantView }, { path: '/settings', component: { template: '<div />' } }] });
  await router.push('/ai');
  await router.isReady();
  const wrapper = mount(AiAssistantView, { global: { plugins: [router], stubs: { DialogPortal: { template: '<div><slot /></div>' } } } });
  await flushPromises();
  return wrapper;
};

describe('Wave 3 AI UI, permissions, markdown safety & settings polish', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    clearToasts();
    window.sessionStorage.setItem('cv_auth_token', 'tok-w3');
    syncApiSessionBinding('tok-w3');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    const auth = useAuthStore();
    auth.token = 'tok-w3';
    auth.user = { username: 'eng', role: 'Engineer', capabilities: [Capabilities.PROJECT_EDIT] };
  });

  afterEach(() => {
    clearToasts();
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('shows forbidden banner (not offline) and disables upload/input on 403', async () => {
    useAuthStore().user = { username: 'op', role: 'Operator', capabilities: [] };
    vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(json({ error: 'forbidden' }, 403))));
    const wrapper = await mountView();
    const store = useAiAgentStore();
    const banner = wrapper.get('[data-testid="ai-models-unavailable-banner"]');
    expect(store.availabilityState).toBe('forbidden');
    expect(banner.text()).toContain('无权使用');
    expect(banner.text()).not.toContain('无法连接');
    expect(wrapper.find('[data-testid="btn-goto-ai-settings"]').exists()).toBe(false);
    expect((wrapper.get('[data-testid="btn-pick-sample-image"]').element as HTMLButtonElement).disabled).toBe(true);
    expect((wrapper.get('[data-testid="ai-prompt-input"]').element as HTMLTextAreaElement).disabled).toBe(true);
    wrapper.unmount();
  });

  it('supports multi-sample switching, blocks silent image swap on retry, and distinguishes manual removal copy', async () => {
    const models: AgentV2ModelItem[] = [{ id: 'm1', name: 'M1', model: 'm1', protocol: 'openai_compatible', wireApi: 'chat_completions', isActive: true, supportedByV2: true }];
    let streamCalls = 0;
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/ai-v2/models')) return Promise.resolve(json({ models }));
      if (url.endsWith('/attachments/img-b') && init?.method === 'DELETE') {
        return Promise.resolve(json({ removed: true, defaultSampleImageId: 'img-a', availableSampleImageIds: ['img-a'] }));
      }
      if (url.endsWith('/chat/stream')) { streamCalls += 1; return Promise.resolve(json({ error: '500' }, 500)); }
      return Promise.resolve(json({}, 404));
    }));
    const store = useAiAgentStore();
    store.sessionId = 's-multi';
    store.attachments = [
      { imageId: 'img-a', fileName: 'wafer_a.png', filePath: 'D:/a.png', width: 240, height: 180, role: 'Input', imageUrl: '' },
      { imageId: 'img-b', fileName: 'wafer_b.png', filePath: 'D:/b.png', width: 240, height: 180, role: 'Input', imageUrl: '' },
    ];
    store.activeAttachmentId = 'img-b';
    const wrapper = await mountView();
    expect(wrapper.find('[data-testid="ai-attachment-switcher"]').exists()).toBe(true);
    await wrapper.get('[data-testid="ai-attachment-chip-img-a"]').trigger('click');
    expect(store.activeAttachmentId).toBe('img-a');

    store.turns = [
      {
        id: 'u-fail', role: 'user', status: 'done', text: '检测B', modelName: '',
        attachment: { imageId: 'img-b', fileName: 'wafer_b.png', filePath: 'D:/b.png', width: 240, height: 180, role: 'Input', imageUrl: '' },
        steps: [], parameterChanges: [], runs: [], images: [], flow: null, commitId: null, appliedProjectId: null, errorMessage: '', retryable: false,
      },
      {
        id: 't-fail', role: 'assistant', status: 'error', text: '', promptText: '检测B', imageId: 'img-b',
        modelId: 'm1', modelName: 'M1', steps: [], parameterChanges: [], runs: [], images: [],
        flow: null, commitId: null, appliedProjectId: null, errorMessage: '上游失败', retryable: true,
      },
    ];
    await store.removeAttachment('img-b');
    const retried = await store.retryTurn('t-fail');
    expect(streamCalls).toBe(0);
    expect(retried?.errorMessage).toContain('原样本图已被手动移除');
    expect(retried?.errorMessage).not.toContain('旧会话失效');

    // 用户显式确认后可改用当前选中的新样本图重跑，并同步更新用户气泡附件名避免错位
    await store.retryTurn('t-fail', { useActiveAttachment: true });
    expect([streamCalls, store.turns[0]?.attachment?.imageId, store.turns[1]?.imageId]).toEqual([1, 'img-a', 'img-a']);
    wrapper.unmount();
  });

  it('avoids @@CODEBLOCK_0@@ collision, moves toast host to bottom with cap 3, and restores selection after re-enabling models', async () => {
    const html = renderSafeMarkdown('@@CODEBLOCK_0@@\n\n```js\nconst x = 1;\n```');
    expect((html.match(/<pre class="cv-aiv2-code-block">/g) ?? []).length).toBe(1);
    expect(html).toContain('@@CODEBLOCK_0@@');

    for (let i = 1; i <= 5; i++) pushToast(`msg-${i}`, 'info', 0);
    expect(useToasts().items.map((t) => t.message)).toEqual(['msg-3', 'msg-4', 'msg-5']);
    const host = mount(UiToastHost);
    expect(host.html()).toContain('bottom-5');
    expect(host.html()).not.toContain('top-16');
    host.unmount();

    let list: AgentV2ModelItem[] = [];
    vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(json({ models: list }))));
    const store = useAiAgentStore();
    await store.loadModels();
    expect(store.selectedModelId).toBe('');
    list = [{ id: 'm-re', name: 'ReEnabled', model: 'gpt-4o', protocol: 'openai_compatible', wireApi: 'chat_completions', isActive: true, supportedByV2: true }];
    await store.loadModels();
    expect(store.selectedModelId).toBe('m-re');
  });

  it('validates non-image drop, deduplicates 409 punctuation, warns Camera overwrite, and edits WireApi/ExtraBody', async () => {
    const cameraFlow: ProjectFlowData = {
      operators: [{ id: 'c1', type: 'ImageAcquisition', parameters: [{ name: 'SourceType', value: 'Camera' }] }],
      connections: [],
    };
    expect(flowHasCameraSource(cameraFlow)).toBe(true);

    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/ai-v2/models')) return Promise.resolve(json({ models: [{ id: 'm1', name: 'M1', model: 'm1', protocol: 'openai_compatible', wireApi: 'chat_completions', isActive: true, supportedByV2: true }] }));
      if (init?.method === 'PUT' && url.includes('/flow')) return Promise.resolve(json({ code: 'PSV011', message: 'conflict' }, 409));
      return Promise.resolve(json({}, 404));
    }));
    const workspace = useWorkspaceStore();
    workspace.currentProject = makeProject('proj-cam', 2, cameraFlow);
    workspace.persistenceRevision = 2;
    const store = useAiAgentStore();
    store.turns = [{
      id: 't-cross', role: 'assistant', status: 'done', text: 'ok', sourceProjectId: 'proj-other',
      modelName: 'M1', steps: [], parameterChanges: [], runs: [], images: [], commitId: null, appliedProjectId: null,
      errorMessage: '', retryable: false, flow: { operators: [{ id: 'f1', type: 'Thresholding', parameters: [] }], connections: [] },
    }];
    const nativeConfirmSpy = vi.spyOn(window, 'confirm');
    const wrapper = await mountView();

    await wrapper.get('[data-testid="ai-assistant-view"]').trigger('drop', {
      dataTransfer: { files: [new File(['txt'], 'notes.txt', { type: 'text/plain' })] },
    });
    expect(useToasts().items.some((t) => t.tone === 'warning' && t.message.includes('仅支持'))).toBe(true);

    clearToasts();
    await wrapper.get('[data-testid="btn-apply-flow"]').trigger('click');
    await flushPromises();
    expect(nativeConfirmSpy).not.toHaveBeenCalled();
    expect(wrapper.get('[data-testid="ai-confirm-dialog"]').text()).toContain('相机采集源（Camera）');
    await wrapper.get('[data-testid="btn-ai-confirm-proceed"]').trigger('click');
    await flushPromises();
    const conflictToast = useToasts().items.find((t) => t.message.includes('草稿已保留'))?.message ?? '';
    expect(conflictToast).not.toContain('。，');
    wrapper.unmount();

    const section = mount(AiProviderModelsSection, {
      props: {
        provider: { id: 'p1', name: 'Fab', provider: 'OpenAI Compatible', protocol: 'openai_compatible', defaultWireApi: 'chat_completions', apiFormat: 'openai_chat', baseUrl: 'http://10.0.0.1/v1', hasApiKey: true, apiKeyMasked: 'sk-***', supportsModelDiscovery: false, supportsAgentV2: true, modelCount: 1 },
        preset: null, activeModelId: 'm1', canUpdate: true, canDelete: true, canTest: true, mutating: false, discovering: false, discoverOpen: false, discoverResult: null, testingModelId: null, lastTestResultById: {},
        models: [{ id: 'm1', name: 'qwen', model: 'qwen3', provider: 'OpenAI Compatible', isEnabled: true, isActive: true, wireApi: 'chat_completions', timeoutMs: 60000 }],
      },
    });
    await section.get('[data-testid="btn-expand-model-m1"]').trigger('click');
    await section.get('[data-testid="ai-model-opt-wire-api"]').setValue('responses');
    await section.get('[data-testid="ai-model-opt-extra-body"]').setValue('{bad');
    await section.get('[data-testid="btn-save-model-options"]').trigger('click');
    expect(section.find('[data-testid="ai-model-opt-extra-body-error"]').exists()).toBe(true);
    await section.get('[data-testid="ai-model-opt-extra-body"]').setValue('{"top_p":0.9}');
    await section.get('[data-testid="btn-save-model-options"]').trigger('click');
    expect(section.emitted('update-model')?.[0]?.[0]).toMatchObject({ id: 'm1', data: { wireApi: 'responses', extraBody: { top_p: 0.9 } } });
    section.unmount();
  });
});
