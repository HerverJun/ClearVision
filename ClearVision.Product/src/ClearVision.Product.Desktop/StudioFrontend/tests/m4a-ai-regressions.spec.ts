import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { flushPromises, mount } from '@vue/test-utils';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { clearToasts } from '@/lib/toast';
import { useAiAgentStore } from '@/stores/aiAgent';
import { useAuthStore } from '@/stores/auth';
import AiAssistantView from '@/views/AiAssistantView.vue';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const sse = (events: Array<{ event: string; data: unknown }>) => {
  const enc = new TextEncoder();
  let i = 0;
  return new Response(
    new ReadableStream<Uint8Array>({
      pull(c) {
        if (i < events.length) {
          c.enqueue(enc.encode(`event: ${events[i]!.event}\ndata: ${JSON.stringify(events[i++]!.data)}\n\n`));
        } else {
          c.close();
        }
      },
    }),
    { status: 200, headers: { 'Content-Type': 'text/event-stream' } }
  );
};
const deferred = <T>() => {
  let resolve!: (v: T) => void;
  const promise = new Promise<T>((r) => {
    resolve = r;
  });
  return { promise, resolve };
};
const el = <T extends HTMLElement>(w: ReturnType<typeof mount>, id: string) =>
  w.get(`[data-testid="${id}"]`).element as T;
const clickFlush = async (w: ReturnType<typeof mount>, id: string) => {
  await w.get(`[data-testid="${id}"]`).trigger('click');
  await flushPromises();
};
const fire = (node: HTMLElement, type: string) => node.dispatchEvent(new Event(type, { bubbles: true }));

describe('M4A-2 AI assistant attachment regressions', () => {
  const origCreateUrl = URL.createObjectURL;
  const origRevokeUrl = URL.revokeObjectURL;
  let createdUrls: string[];
  let revokedUrls: string[];

  beforeEach(() => {
    setActivePinia(createPinia());
    clearToasts();
    window.sessionStorage.setItem('cv_auth_token', 'tok-reg');
    syncApiSessionBinding('tok-reg');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    createdUrls = [];
    revokedUrls = [];
    URL.createObjectURL = vi.fn(() => {
      const u = `blob:reg-${createdUrls.length + 1}`;
      createdUrls.push(u);
      return u;
    });
    URL.revokeObjectURL = vi.fn((u) => {
      revokedUrls.push(String(u));
    });
  });

  afterEach(() => {
    URL.createObjectURL = origCreateUrl;
    URL.revokeObjectURL = origRevokeUrl;
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('Bug 5 & upload busy: pending upload disables new session, completed reset empties attachments, DELETE blocks send/Enter/retry', async () => {
    const auth = useAuthStore();
    auth.token = 'tok-reg';
    auth.user = { id: 'u1', username: 'engineer', displayName: 'Engineer', role: 'Engineer', capabilities: [Capabilities.PROJECT_EDIT] };

    const uploadGate = deferred<Response>();
    const deleteGate = deferred<Response>();
    let streamCalls = 0;
    let sessionCalls = 0;
    let uploadCalls = 0;

    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const m = init?.method ?? 'GET';
        const p = String(input).replace('http://localhost:5000', '');
        if (p.endsWith('/ai-v2/models')) {
          return json({
            models: [{ id: 'm1', name: 'M1', model: 'gpt-4o', protocol: 'openai_compatible', wireApi: 'chat_completions', isActive: true, supportedByV2: true }],
          });
        }
        if (m === 'POST' && p.endsWith('/ai-v2/sessions')) {
          return json({ sessionId: `s-${++sessionCalls}`, projectId: null, hasFlow: false, operatorCount: 0 });
        }
        if (m === 'POST' && p.endsWith('/attachments')) {
          return ++uploadCalls === 1
            ? uploadGate.promise
            : json({ imageId: 'img-2', fileName: 'b.png', filePath: 'C:/b.png', width: 640, height: 480, role: 'Input', imageUrl: '/api/ai-v2/sessions/s-2/images/img-2' });
        }
        if (m === 'DELETE' && p.endsWith('/attachments/img-2')) return deleteGate.promise;
        if (p.endsWith('/chat/stream')) {
          streamCalls += 1;
          return sse([{ event: 'error', data: { kind: 'error', message: '上游超时' } }]);
        }
        return json({}, 404);
      })
    );

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/ai', name: 'ai', component: AiAssistantView },
        { path: '/settings', name: 'settings', component: { template: '<div />' } },
      ],
    });
    await router.push('/ai');
    await router.isReady();
    const wrapper = mount(AiAssistantView, {
      global: { plugins: [router], stubs: { DialogPortal: { template: '<div><slot /></div>' } } },
    });
    await flushPromises();

    const store = useAiAgentStore();
    const input = el<HTMLInputElement>(wrapper, 'ai-sample-file-input');
    Object.defineProperty(input, 'files', { value: [new File(['img'], 'a.png', { type: 'image/png' })], configurable: true });
    fire(input, 'change');
    await flushPromises();
    expect([el<HTMLButtonElement>(wrapper, 'btn-new-session').disabled, store.sessionId]).toEqual([true, 's-1']);

    await clickFlush(wrapper, 'btn-new-session');
    expect(store.sessionId).toBe('s-1');

    uploadGate.resolve(json({ imageId: 'img-1', fileName: 'a.png', filePath: 'C:/a.png', width: 640, height: 480, role: 'Input', imageUrl: '/api/ai-v2/sessions/s-1/images/img-1' }));
    await flushPromises();
    expect([el<HTMLButtonElement>(wrapper, 'btn-new-session').disabled, store.attachments.map((a) => a.imageId)]).toEqual([false, ['img-1']]);

    await clickFlush(wrapper, 'btn-new-session');
    expect([store.sessionId, store.attachments, store.activeAttachment, wrapper.find('[data-testid="ai-active-attachment-bar"]').exists()]).toEqual([null, [], null, false]);

    const att = await store.uploadAttachmentFile(new File(['img2'], 'b.png', { type: 'image/png' }));
    await store.sendMessage('首轮检测');
    await flushPromises();
    await wrapper.get('[data-testid="ai-prompt-input"]').setValue('移除期间禁止发旧图');
    await wrapper.get('[data-testid="btn-remove-attachment"]').trigger('click');
    expect([
      el<HTMLButtonElement>(wrapper, 'btn-send-message').disabled,
      el<HTMLButtonElement>(wrapper, 'btn-retry-turn').disabled,
      el<HTMLButtonElement>(wrapper, 'btn-remove-attachment').disabled,
      el<HTMLButtonElement>(wrapper, 'btn-pick-sample-image').disabled,
      el<HTMLButtonElement>(wrapper, 'btn-new-session').disabled,
    ]).toEqual([true, true, true, true, true]);

    await wrapper.get('[data-testid="ai-prompt-input"]').trigger('keydown', { key: 'Enter' });
    await clickFlush(wrapper, 'btn-send-message');
    await clickFlush(wrapper, 'btn-retry-turn');
    expect(streamCalls).toBe(1);

    deleteGate.resolve(json({ removed: true, defaultSampleImageId: null, availableSampleImageIds: [] }));
    await flushPromises();
    expect([
      wrapper.find('[data-testid="ai-active-attachment-bar"]').exists(),
      el<HTMLButtonElement>(wrapper, 'btn-send-message').disabled,
      el<HTMLButtonElement>(wrapper, 'btn-retry-turn').disabled,
      wrapper.find(`img[src="${att.previewUrl}"]`).exists(),
      revokedUrls.includes(att.previewUrl!),
    ]).toEqual([false, false, false, true, false]);

    wrapper.unmount();
  });
});
