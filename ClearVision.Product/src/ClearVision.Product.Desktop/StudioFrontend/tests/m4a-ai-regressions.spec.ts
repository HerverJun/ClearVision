import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { flushPromises, mount } from '@vue/test-utils';
import settingsApi from '@legacy/features/settings/settingsApi.js';
import { installSettingsNormalizers } from '@legacy/features/settings/settingsNormalizers.js';
import { installAiTab } from '@legacy/features/settings/tabs/aiTab.js';
import { installAiProviderTools } from '@legacy/features/settings/tabs/aiProviderTools.js';
import AiSettingsTab from '@/components/settings/AiSettingsTab.vue';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { clearToasts } from '@/lib/toast';
import { useAiAgentStore } from '@/stores/aiAgent';
import { useAiModelsStore } from '@/stores/aiModels';
import { useAuthStore } from '@/stores/auth';
import AiAssistantView from '@/views/AiAssistantView.vue';
import type { AiModelItem, AiProviderSummary } from '@/types/aiModels';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const sse = (events: Array<{ event: string; data: unknown }>) => {
  const enc = new TextEncoder(); let i = 0;
  return new Response(new ReadableStream<Uint8Array>({ pull(c) { i < events.length ? c.enqueue(enc.encode(`event: ${events[i]!.event}\ndata: ${JSON.stringify(events[i++]!.data)}\n\n`)) : c.close(); } }), { status: 200, headers: { 'Content-Type': 'text/event-stream' } });
};
const deferred = <T>() => { let resolve!: (v: T) => void; const promise = new Promise<T>((r) => { resolve = r; }); return { promise, resolve }; };
const MOUNT_OPTS = { attachTo: document.body, global: { stubs: { DialogPortal: { template: '<div><slot /></div>' } } } };
const ADMIN_CAPS = [Capabilities.USERS_READ, Capabilities.AI_MODELS_CREATE, Capabilities.AI_MODELS_UPDATE, Capabilities.AI_MODELS_DELETE, Capabilities.AI_MODELS_ACTIVATE, Capabilities.AI_MODELS_SET_DEFAULT, Capabilities.AI_MODELS_TEST];
const OK_HEALTH = { degraded: false, activeFailures: [], recentRetryableEvents: [], lastRecoveredAtUtc: null };
const OK_PREVIEW = { protocol: 'openai_compatible', chatUrl: 'https://api.deepseek.com/v1/chat/completions', modelsUrl: 'https://api.deepseek.com/v1/models', modelsSupported: true };
const GPT5_SUPPORT: AiModelItem['reasoningSupport'] = { familyId: 'openai_gpt5', familyName: 'OpenAI GPT-5', allowedModes: ['auto', 'on'], allowedEfforts: ['low', 'medium', 'high', 'xhigh'], helpText: 'GPT-5', supportsExplicitMode: true, supportsEffort: true, isModelLockedOn: false };
const RESTRICTED_SUPPORT: AiModelItem['reasoningSupport'] = { familyId: 'restricted', familyName: 'Restricted', allowedModes: ['auto'], allowedEfforts: ['medium'], helpText: 'Auto only', supportsExplicitMode: false, supportsEffort: false, isModelLockedOn: false };
const makeProvider = (o: Partial<AiProviderSummary> = {}): AiProviderSummary => ({ id: 'prov_1', name: 'Provider A', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://api.deepseek.com', authMode: 'bearer', authHeaderName: 'Authorization', hasApiKey: true, apiKeyMasked: 'sk-***89', modelCount: 1, ...o });
const makeModel = (o: Partial<AiModelItem> = {}): AiModelItem => ({ id: 'm_1', name: 'Model A', displayName: 'Model A', provider: 'OpenAI Compatible', providerId: 'prov_1', hasApiKey: true, apiKeyMasked: 'sk-***89', model: 'legacy-chat', baseUrl: 'https://api.deepseek.com', timeoutMs: 120000, isActive: true, isEnabled: true, protocol: 'openai_compatible', wireApi: 'chat_completions', authMode: 'bearer', authHeaderName: 'Authorization', roleBindings: ['generation'], modelRole: 'generation', priority: 100, remark: '', lastTestStatus: 'untested', reasoning: { mode: 'auto', effort: 'medium' }, reasoningSupport: RESTRICTED_SUPPORT, ...o });
const seedAuth = (role: 'Admin' | 'Engineer', capabilities: string[]) => { const auth = useAuthStore(); auth.token = 'tok-reg'; auth.user = { id: 'u1', username: role.toLowerCase(), displayName: role, role, capabilities }; };
const mockFetch = (h: (m: string, p: string, b: unknown, init?: RequestInit) => Response | Promise<Response>) => vi.stubGlobal('fetch', vi.fn((i: RequestInfo | URL, init?: RequestInit) => h(init?.method ?? 'GET', String(i).replace('http://localhost:5000', ''), typeof init?.body === 'string' ? JSON.parse(init.body) : undefined, init)));
const adminBase = (m: string, p: string, models: AiModelItem[]) => (m === 'GET' && p === '/api/ai/models' ? json(models) : m === 'GET' && p === '/api/ai/providers' ? json([makeProvider({ modelCount: models.length })]) : m === 'GET' && p === '/api/ai/persistence-health' ? json(OK_HEALTH) : m === 'POST' && p === '/api/ai/endpoint-preview' ? json(OK_PREVIEW) : null);
const el = <T extends HTMLElement>(w: ReturnType<typeof mount>, id: string) => w.get(`[data-testid="${id}"]`).element as T;
const clickFlush = async (w: ReturnType<typeof mount>, id: string) => { await w.get(`[data-testid="${id}"]`).trigger('click'); await flushPromises(); };
const fire = (node: HTMLElement, type: string) => node.dispatchEvent(new Event(type, { bubbles: true }));

class LegacySettingsStub {
  aiModels: Record<string, unknown>[] = []; aiProviders: Record<string, unknown>[] = [];
  editingAiModelId: string | null = null; activeAiModelId: string | null = null;
  aiDiscoverState: unknown = null; aiReasoningSupportPreview: unknown = null; _pendingFormEdits: Record<string, unknown> = {};
  constructor(public container: HTMLElement) {}
  hasCapability() { return true; } requireCapability() { return true; } escapeHtml(v: unknown) { return String(v ?? ''); }
  renderScopeNotice() { return ''; } setTrackedTimeout(fn: () => void, ms = 0) { return setTimeout(fn, ms); } clearTrackedTimeout(id: ReturnType<typeof setTimeout> | null) { if (id) clearTimeout(id); }
}
type LegacyView = LegacySettingsStub & { renderAiTab(): string; bindAiProviderToolEvents(a: Element | null): void; refreshAiTableAndForm(): void; discoverAiModelsFromUpstream(): Promise<void> };
for (const install of [installSettingsNormalizers, installAiTab, installAiProviderTools]) install(LegacySettingsStub as unknown as { prototype: Record<string, unknown> });

describe('M4A-2 frontend regressions (Bugs 2/3/4/5)', () => {
  const origCreateUrl = URL.createObjectURL; const origRevokeUrl = URL.revokeObjectURL;
  let createdUrls: string[]; let revokedUrls: string[];
  beforeEach(() => {
    setActivePinia(createPinia()); clearToasts();
    window.sessionStorage.setItem('cv_auth_token', 'tok-reg'); syncApiSessionBinding('tok-reg');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    createdUrls = []; revokedUrls = [];
    URL.createObjectURL = vi.fn(() => { const u = `blob:reg-${createdUrls.length + 1}`; createdUrls.push(u); return u; });
    URL.revokeObjectURL = vi.fn((u) => { revokedUrls.push(String(u)); });
  });
  afterEach(() => { URL.createObjectURL = origCreateUrl; URL.revokeObjectURL = origRevokeUrl; vi.useRealTimers(); vi.restoreAllMocks(); document.body.innerHTML = ''; });

  it('Bug 2: legacy discover sends explicit useSavedCredentials toggle and handles key/clear interactions', async () => {
    const discoverSpy = vi.spyOn(settingsApi, 'discoverAiModels').mockResolvedValue({ ok: true, latencyMs: 12, models: [] });
    vi.spyOn(settingsApi, 'previewAiEndpoint').mockResolvedValue({});
    const host = document.createElement('div'); document.body.appendChild(host);
    const view = new LegacySettingsStub(host) as LegacyView;
    view.aiModels = [
      { id: 'm1', name: 'M1', providerId: 'prov_1', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://api.deepseek.com', authMode: 'bearer', hasApiKey: true, model: 'deepseek-chat' },
      { id: 'm2', name: 'M2', providerId: null, provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://api.deepseek.com', authMode: 'bearer', hasApiKey: false, model: '' },
    ];
    view.aiProviders = [{ id: 'prov_1', name: 'DeepSeek', hasApiKey: true }];
    view.editingAiModelId = 'm1'; view.activeAiModelId = 'm1';
    host.innerHTML = `<div data-section="ai">${view.renderAiTab()}</div>`;
    view.bindAiProviderToolEvents(host.querySelector('[data-section="ai"]'));
    view.refreshAiTableAndForm();

    const reuseCb = host.querySelector('#cfg-ai-discover-use-saved-credentials') as HTMLInputElement;
    const keyInput = host.querySelector('#cfg-ai-apikey') as HTMLInputElement;
    const clearCb = host.querySelector('#cfg-ai-apikey-clear') as HTMLInputElement;
    const savedReq = { useSavedCredentials: true, providerId: 'prov_1', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://api.deepseek.com', authMode: 'bearer' };
    expect([reuseCb.disabled, reuseCb.checked]).toEqual([false, true]);
    await view.discoverAiModelsFromUpstream();
    expect(discoverSpy.mock.calls[0]?.[0]).toEqual(savedReq);

    keyInput.value = 'sk-temp'; view._pendingFormEdits = { apiKey: 'sk-temp' }; fire(keyInput, 'input'); expect(reuseCb.checked).toBe(false);
    reuseCb.checked = true; fire(reuseCb, 'change'); await view.discoverAiModelsFromUpstream();
    expect([keyInput.value, view._pendingFormEdits, discoverSpy.mock.calls[1]?.[0]]).toEqual(['sk-temp', { apiKey: 'sk-temp' }, savedReq]);

    clearCb.checked = true; view._pendingFormEdits = { apiKey: 'sk-temp', 'apiKey.clear': true }; fire(clearCb, 'change'); expect(reuseCb.checked).toBe(false);
    reuseCb.checked = true; fire(reuseCb, 'change'); await view.discoverAiModelsFromUpstream();
    expect([clearCb.checked, keyInput.value, view._pendingFormEdits, discoverSpy.mock.calls[2]?.[0]]).toEqual([true, 'sk-temp', { apiKey: 'sk-temp', 'apiKey.clear': true }, savedReq]);

    reuseCb.checked = false; keyInput.value = ''; await view.discoverAiModelsFromUpstream();
    expect(discoverSpy.mock.calls[3]?.[0]).toEqual({ useSavedCredentials: false, providerId: null, provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://api.deepseek.com', authMode: 'bearer', apiKey: '' });

    view.editingAiModelId = 'm2'; view.refreshAiTableAndForm();
    const disabledCb = host.querySelector('#cfg-ai-discover-use-saved-credentials') as HTMLInputElement;
    expect([disabledCb.disabled, disabledCb.checked]).toEqual([true, false]);
  });

  it('Bug 3: discover blocks batch-add for A->B results even after reverting URL to A until re-fetched for A', async () => {
    seedAuth('Admin', ADMIN_CAPS);
    const batchReqs: Record<string, unknown>[] = []; let models = [makeModel()];
    mockFetch((m, p, body) => {
      const base = adminBase(m, p, models); if (base) return base;
      if (m === 'POST' && p === '/api/ai/providers/discover') {
        const url = (body as Record<string, unknown>).baseUrl;
        if (url === 'https://fail.example/v1') return json({ error: '上游错误' }, 500);
        return json({ ok: true, latencyMs: 30, models: [url === 'https://upstream-b.example/v1' ? { id: 'model-b', displayName: 'Model B' } : { id: 'model-a', displayName: 'Model A' }] });
      }
      if (m === 'POST' && p === '/api/ai/providers/prov_1/models/batch') {
        batchReqs.push(body as Record<string, unknown>);
        const added = makeModel({ id: 'm_a2', name: 'model-a', model: 'model-a', isActive: false });
        models = [...models, added]; return json({ added: [added], skipped: 0 });
      }
      return json({}, 404);
    });

    const tab = mount(AiSettingsTab, MOUNT_OPTS); await flushPromises();
    await tab.get('[data-testid="btn-open-discover-from-form"]').trigger('click');
    await tab.get('[data-testid="discover-baseurl-input"]').setValue('https://upstream-b.example/v1');
    await clickFlush(tab, 'btn-discover-fetch');
    expect([el<HTMLInputElement>(tab, 'discover-check-model-b').disabled, el<HTMLButtonElement>(tab, 'btn-discover-select-all').disabled, el<HTMLButtonElement>(tab, 'btn-discover-batch-add').disabled, tab.get('[data-testid="discover-batch-block-hint"]').text().includes('重新获取模型')]).toEqual([true, true, true, true]);
    await tab.get('[data-testid="discover-baseurl-input"]').setValue('https://api.deepseek.com'); await flushPromises();
    expect([el<HTMLInputElement>(tab, 'discover-check-model-b').disabled, el<HTMLButtonElement>(tab, 'btn-discover-batch-add').disabled, batchReqs.length]).toEqual([true, true, 0]);
    await clickFlush(tab, 'btn-discover-fetch');
    expect(el<HTMLInputElement>(tab, 'discover-check-model-a').disabled).toBe(false);
    await tab.get('[data-testid="discover-check-model-a"]').setValue(true); await clickFlush(tab, 'btn-discover-batch-add');
    expect([batchReqs[0]?.models, useAiModelsStore().models.some((x) => x.model === 'model-a')]).toEqual([[{ model: 'model-a', displayName: 'Model A' }], true]);
    await clickFlush(tab, 'btn-select-model-m_a2'); expect([useAiModelsStore().discoverResult, useAiModelsStore().discoverResultSource]).toEqual([null, null]);
    await clickFlush(tab, 'btn-discover-fetch'); expect(useAiModelsStore().discoverResult?.ok).toBe(true);
    await tab.get('[data-testid="discover-baseurl-input"]').setValue('https://fail.example/v1'); await clickFlush(tab, 'btn-discover-fetch');
    expect([useAiModelsStore().discoverResult, useAiModelsStore().discoverResultSource]).toEqual([null, null]);
    tab.unmount();
  });

  it('Bug 4: late reasoning-support preview for model A cannot overwrite draft mode/effort for model B during debounce', async () => {
    vi.useFakeTimers(); seedAuth('Admin', ADMIN_CAPS);
    const lateA = deferred<Response>(); let reasoningCalls = 0; let signalA: AbortSignal | null | undefined;
    const models = [makeModel()];
    mockFetch((m, p, _b, init) => adminBase(m, p, models) ?? (m === 'POST' && p === '/api/ai/reasoning-support' ? (++reasoningCalls === 2 ? ((signalA = init?.signal), lateA.promise) : json(GPT5_SUPPORT)) : json({}, 404)));
    const tab = mount(AiSettingsTab, MOUNT_OPTS); await flushPromises();
    await tab.get('[data-testid="ai-input-model"]').setValue('gpt-5.4'); await vi.advanceTimersByTimeAsync(180); await flushPromises();
    await tab.get('[data-testid="ai-input-model"]').setValue('model-a'); await vi.advanceTimersByTimeAsync(180); await flushPromises();
    await tab.get('[data-testid="ai-input-model"]').setValue('gpt-5.4-pro');
    await tab.get('[data-testid="ai-input-reasoning-mode"]').setValue('on'); await tab.get('[data-testid="ai-input-reasoning-effort"]').setValue('high');
    await vi.advanceTimersByTimeAsync(50); expect([signalA?.aborted, reasoningCalls]).toEqual([true, 2]);
    lateA.resolve(json(RESTRICTED_SUPPORT)); await flushPromises();
    expect([el<HTMLSelectElement>(tab, 'ai-input-reasoning-mode').value, el<HTMLSelectElement>(tab, 'ai-input-reasoning-effort').value, useAiModelsStore().reasoningSupportPreview?.familyId]).toEqual(['on', 'high', 'openai_gpt5']);
    await vi.advanceTimersByTimeAsync(150); await flushPromises();
    expect([reasoningCalls, el<HTMLSelectElement>(tab, 'ai-input-reasoning-mode').value, el<HTMLSelectElement>(tab, 'ai-input-reasoning-effort').value]).toEqual([3, 'on', 'high']);
    await clickFlush(tab, 'btn-ai-reload'); await clickFlush(tab, 'btn-ai-reload-confirm');
    expect([useAiModelsStore().reasoningSupportPreview, el<HTMLInputElement>(tab, 'ai-input-model').value]).toEqual([null, 'legacy-chat']);
    tab.unmount();
  });

  it('Bug 5 & upload busy: pending upload disables new session, completed reset empties attachments, DELETE blocks send/Enter/retry', async () => {
    seedAuth('Engineer', [Capabilities.PROJECT_EDIT]);
    const uploadGate = deferred<Response>(); const deleteGate = deferred<Response>();
    let streamCalls = 0; let sessionCalls = 0; let uploadCalls = 0;
    mockFetch((m, p) => {
      if (p.endsWith('/ai-v2/models')) return json({ models: [{ id: 'm1', name: 'M1', model: 'gpt-4o', protocol: 'openai_compatible', wireApi: 'chat_completions', isActive: true, supportedByV2: true }] });
      if (m === 'POST' && p.endsWith('/ai-v2/sessions')) return json({ sessionId: `s-${++sessionCalls}`, projectId: null, hasFlow: false, operatorCount: 0 });
      if (m === 'POST' && p.endsWith('/attachments')) return ++uploadCalls === 1 ? uploadGate.promise : json({ imageId: 'img-2', fileName: 'b.png', filePath: 'C:/b.png', width: 640, height: 480, role: 'Input', imageUrl: '/api/ai-v2/sessions/s-2/images/img-2' });
      if (m === 'DELETE' && p.endsWith('/attachments/img-2')) return deleteGate.promise;
      if (p.endsWith('/chat/stream')) { streamCalls += 1; return sse([{ event: 'error', data: { kind: 'error', message: '上游超时' } }]); }
      return json({}, 404);
    });
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/ai', name: 'ai', component: AiAssistantView }, { path: '/settings', name: 'settings', component: { template: '<div />' } }] });
    await router.push('/ai'); await router.isReady();
    const wrapper = mount(AiAssistantView, { global: { plugins: [router], stubs: { DialogPortal: { template: '<div><slot /></div>' } } } });
    await flushPromises();
    const store = useAiAgentStore();
    const input = el<HTMLInputElement>(wrapper, 'ai-sample-file-input');
    Object.defineProperty(input, 'files', { value: [new File(['img'], 'a.png', { type: 'image/png' })], configurable: true });
    fire(input, 'change'); await flushPromises();
    expect([el<HTMLButtonElement>(wrapper, 'btn-new-session').disabled, store.sessionId]).toEqual([true, 's-1']);
    await clickFlush(wrapper, 'btn-new-session'); expect(store.sessionId).toBe('s-1');
    uploadGate.resolve(json({ imageId: 'img-1', fileName: 'a.png', filePath: 'C:/a.png', width: 640, height: 480, role: 'Input', imageUrl: '/api/ai-v2/sessions/s-1/images/img-1' }));
    await flushPromises();
    expect([el<HTMLButtonElement>(wrapper, 'btn-new-session').disabled, store.attachments.map((a) => a.imageId)]).toEqual([false, ['img-1']]);
    await clickFlush(wrapper, 'btn-new-session');
    expect([store.sessionId, store.attachments, store.activeAttachment, wrapper.find('[data-testid="ai-active-attachment-bar"]').exists()]).toEqual([null, [], null, false]);
    const att = await store.uploadAttachmentFile(new File(['img2'], 'b.png', { type: 'image/png' }));
    await store.sendMessage('首轮检测'); await flushPromises();
    await wrapper.get('[data-testid="ai-prompt-input"]').setValue('移除期间禁止发旧图');
    await wrapper.get('[data-testid="btn-remove-attachment"]').trigger('click');
    expect([el<HTMLButtonElement>(wrapper, 'btn-send-message').disabled, el<HTMLButtonElement>(wrapper, 'btn-retry-turn').disabled, el<HTMLButtonElement>(wrapper, 'btn-remove-attachment').disabled, el<HTMLButtonElement>(wrapper, 'btn-pick-sample-image').disabled, el<HTMLButtonElement>(wrapper, 'btn-new-session').disabled]).toEqual([true, true, true, true, true]);
    await wrapper.get('[data-testid="ai-prompt-input"]').trigger('keydown', { key: 'Enter' });
    await clickFlush(wrapper, 'btn-send-message'); await clickFlush(wrapper, 'btn-retry-turn'); expect(streamCalls).toBe(1);
    deleteGate.resolve(json({ removed: true, defaultSampleImageId: null, availableSampleImageIds: [] })); await flushPromises();
    expect([wrapper.find('[data-testid="ai-active-attachment-bar"]').exists(), el<HTMLButtonElement>(wrapper, 'btn-send-message').disabled, el<HTMLButtonElement>(wrapper, 'btn-retry-turn').disabled, wrapper.find(`img[src="${att.previewUrl}"]`).exists(), revokedUrls.includes(att.previewUrl!)]).toEqual([false, false, false, true, false]);
    wrapper.unmount();
  });
});
