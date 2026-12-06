import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { flushPromises, mount } from '@vue/test-utils';
import AiSettingsTab from '@/components/settings/AiSettingsTab.vue';
import { AI_PROVIDER_PRESETS } from '@/lib/aiSettingsModel';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { clearToasts } from '@/lib/toast';
import { useAiModelsStore } from '@/stores/aiModels';
import { useAuthStore } from '@/stores/auth';
import type { AiModelItem, AiProviderSummary } from '@/types/aiModels';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const MOUNT_OPTS = { attachTo: document.body, global: { stubs: { DialogPortal: { template: '<div><slot /></div>' } } } };
const ADMIN_CAPS = [Capabilities.USERS_READ, Capabilities.AI_MODELS_CREATE, Capabilities.AI_MODELS_UPDATE, Capabilities.AI_MODELS_DELETE, Capabilities.AI_MODELS_ACTIVATE, Capabilities.AI_MODELS_SET_DEFAULT, Capabilities.AI_MODELS_TEST];
const makeProvider = (o: Partial<AiProviderSummary> = {}): AiProviderSummary => ({ id: 'prov_1', name: 'DeepSeek 主连接', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://api.deepseek.com', authMode: 'header_key', authHeaderName: 'X-Gateway-Key', hasApiKey: true, apiKeyMasked: 'sk-***89', modelCount: 2, ...o });
const makeModel = (o: Partial<AiModelItem> = {}): AiModelItem => ({
  id: 'm_1', name: 'DeepSeek Chat', displayName: 'DeepSeek Chat', provider: 'OpenAI Compatible', providerId: 'prov_1',
  hasApiKey: true, apiKeyMasked: 'sk-***89', model: 'deepseek-chat', baseUrl: 'https://api.deepseek.com', timeoutMs: 120000,
  isActive: true, isEnabled: true, protocol: 'openai_compatible', wireApi: 'chat_completions', authMode: 'header_key', authHeaderName: 'X-Gateway-Key',
  roleBindings: ['generation'], modelRole: 'generation', priority: 100, remark: '', lastTestStatus: 'untested',
  reasoning: { mode: 'auto', effort: 'medium' },
  reasoningSupport: { familyId: 'deepseek', familyName: 'DeepSeek', allowedModes: ['auto', 'off', 'on'], allowedEfforts: ['medium'], helpText: 'DeepSeek', supportsExplicitMode: true, supportsEffort: false, isModelLockedOn: false },
  ...o,
});
const OK_HEALTH = { degraded: false, activeFailures: [], recentRetryableEvents: [], lastRecoveredAtUtc: null };
const OK_PREVIEW = { protocol: 'openai_compatible', chatUrl: 'https://api.deepseek.com/v1/chat/completions', modelsUrl: 'https://api.deepseek.com/v1/models', modelsSupported: true };
const seedAuth = (role: 'Admin' | 'Operator', capabilities: string[]) => {
  const auth = useAuthStore(); auth.token = `tok-${role.toLowerCase()}`;
  auth.user = { id: 'u1', username: role.toLowerCase(), displayName: role, role, capabilities };
};
const mockFetch = (h: (m: string, p: string, b: unknown, init?: RequestInit) => Response | Promise<Response>) =>
  vi.stubGlobal('fetch', vi.fn((i: RequestInfo | URL, init?: RequestInit) => h(init?.method ?? 'GET', String(i).replace('http://localhost:5000', ''), init?.body ? JSON.parse(String(init.body)) : undefined, init)));
const clickFlush = async (w: ReturnType<typeof mount>, id: string) => { await w.get(`[data-testid="${id}"]`).trigger('click'); await flushPromises(); };
const deferred = <T>() => { let resolve!: (v: T) => void; const promise = new Promise<T>((r) => { resolve = r; }); return { promise, resolve }; };

describe('M4A-2 AiSettingsTab & aiModels store contracts', () => {
  beforeEach(() => {
    setActivePinia(createPinia()); clearToasts();
    window.sessionStorage.setItem('cv_auth_token', 'tok-admin'); syncApiSessionBinding('tok-admin');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });
  afterEach(() => { vi.useRealTimers(); vi.restoreAllMocks(); document.body.innerHTML = ''; });

  it('loads Admin vs Operator view, validates @legacy / 503, and syncs role actions into detail form without rolling back on save', async () => {
    seedAuth('Admin', ADMIN_CAPS);
    let models = [makeModel({ isEnabled: false, priority: 100 })], failNextPut503 = false;
    const putBodies: Record<string, unknown>[] = [], postPaths: string[] = [];
    mockFetch((m, p, body) => {
      if (m === 'GET' && p === '/api/ai/models') return json(models);
      if (m === 'GET' && p === '/api/ai/providers') return json([makeProvider({ modelCount: models.length })]);
      if (m === 'GET' && p === '/api/ai/persistence-health') return json({ degraded: true, activeFailures: [{ authority: 'audit', operation: 'append', errorCode: 'IO_BUSY', occurredAtUtc: '2026-12-06T00:00:00Z', retryable: true }], recentRetryableEvents: [], lastRecoveredAtUtc: null });
      if (m === 'POST' && p === '/api/ai/endpoint-preview') return json(OK_PREVIEW);
      if (m === 'POST' && p === '/api/ai/models') { models = [...models, makeModel({ id: 'm_new', name: '新建模型', model: '', baseUrl: '', isActive: false, hasApiKey: false, apiKeyMasked: '' })]; return json({ id: 'm_new' }); }
      if (m === 'PUT' && p.startsWith('/api/ai/models/')) {
        if (failNextPut503) { failNextPut503 = false; return json({ errorCode: 'AI_COMMIT_FAILED', publicMessage: 'AI model configuration was not durably committed.' }, 503); }
        const req = body as Record<string, unknown>; putBodies.push(req);
        models = models.map((x) => (x.id === p.split('/').pop() ? { ...x, remark: String(req.remark ?? ''), authHeaderName: String(req.authHeaderName ?? ''), roleBindings: (req.roleBindings as string[]) ?? x.roleBindings, priority: Number(req.priority ?? x.priority), isEnabled: Boolean(req.isEnabled) } : x));
        return json({ message: '模型已更新' });
      }
      if (m === 'POST' && p === '/api/ai/models/m_1/default-planner') { postPaths.push(p); models = models.map((x) => (x.id === 'm_1' ? { ...x, roleBindings: ['planner', 'generation'], modelRole: 'planner', priority: 1, isEnabled: true } : x)); return json({ message: 'ok' }); }
      if (m === 'POST' && /\/(activate|default-planner|default-shadow-eval)$/.test(p)) { postPaths.push(p); return json({ message: 'ok' }); }
      if (m === 'DELETE' && p.startsWith('/api/ai/models/')) return models.length <= 1 ? json({ error: '至少需保留一个模型配置' }, 400) : ((models = models.filter((x) => x.id !== p.split('/').pop())), json({ message: '已删除' }));
      return json({}, 404);
    });

    const tab = mount(AiSettingsTab, MOUNT_OPTS); await flushPromises();
    expect([AI_PROVIDER_PRESETS.length, tab.get('[data-testid="ai-persistence-health-banner"]').text().includes('IO_BUSY')]).toEqual([10, true]);
    await tab.get('[data-testid="btn-apikey-replace"]').trigger('click');
    await tab.get('[data-testid="ai-model-detail-form"]').trigger('submit'); await flushPromises();
    expect([putBodies.length, tab.get('[data-testid="ai-form-validation-error"]').text().includes('replacement API key')]).toEqual([0, true]);

    await tab.get('[data-testid="btn-apikey-keep"]').trigger('click');
    failNextPut503 = true;
    await tab.get('[data-testid="ai-model-detail-form"]').trigger('submit'); await flushPromises();
    expect(tab.get('[data-testid="ai-error-banner"]').text()).toContain('AI model configuration was not durably committed. (AI_COMMIT_FAILED)');

    // 修改备注后点列表 Planner，表单应保留备注并同步新角色/优先级/启用态，保存不静默回滚
    await tab.get('[data-testid="ai-input-remark"]').setValue('保留头且不回滚角色');
    await clickFlush(tab, 'btn-planner-m_1');
    await tab.get('[data-testid="ai-model-detail-form"]').trigger('submit'); await flushPromises();
    expect(putBodies[0]).toMatchObject({ remark: '保留头且不回滚角色', authHeaderName: 'X-Gateway-Key', roleBindings: ['planner', 'generation'], priority: 1, isEnabled: true });
    expect('providerId' in putBodies[0]!).toBe(false);

    for (const id of ['btn-ai-create', 'btn-activate-m_new', 'btn-shadow-m_new']) await clickFlush(tab, id);
    await tab.get('[data-testid="btn-delete-m_new"]').trigger('click'); await clickFlush(tab, 'btn-ai-delete-confirm');
    await tab.get('[data-testid="btn-delete-m_1"]').trigger('click'); await clickFlush(tab, 'btn-ai-delete-confirm');
    expect([postPaths.length, tab.get('[data-testid="ai-error-banner"]').text().includes('至少需保留一个模型配置')]).toEqual([3, true]);
    tab.unmount();

    useAiModelsStore().reset(); seedAuth('Operator', []);
    const seen: string[] = [];
    mockFetch((m, p) => { seen.push(`${m} ${p}`); return p === '/api/ai/models' ? json([{ id: 'm_safe', displayName: 'Safe', provider: 'OpenAI Compatible', model: 'gpt-4o-mini', isEnabled: true, isActive: true }]) : json({}, 403); });
    const safeTab = mount(AiSettingsTab, MOUNT_OPTS); await flushPromises();
    expect([seen, safeTab.find('[data-testid="ai-readonly-banner"]').exists(), (safeTab.get('[data-testid="btn-ai-create"]').element as HTMLButtonElement).disabled]).toEqual([['GET /api/ai/models'], true, true]);
    safeTab.unmount();
  });

  it('separates discover credentials from batch target, disables saved credentials on URL change, and omits providerId in temp mode', async () => {
    seedAuth('Admin', ADMIN_CAPS);
    const discoverReqs: Record<string, unknown>[] = [], batchReqs: Record<string, unknown>[] = [];
    let models = [makeModel()];
    mockFetch((m, p, body) => {
      if (m === 'GET' && p === '/api/ai/models') return json(models);
      if (m === 'GET' && p === '/api/ai/providers') return json([makeProvider()]);
      if (m === 'GET' && p === '/api/ai/persistence-health') return json(OK_HEALTH);
      if (m === 'POST' && p === '/api/ai/endpoint-preview') return json(OK_PREVIEW);
      if (m === 'POST' && p === '/api/ai/providers/discover') { discoverReqs.push(body as Record<string, unknown>); return json({ ok: true, latencyMs: 65, resolvedUrl: 'https://api.deepseek.com/models', models: [{ id: 'deepseek-chat' }, { id: 'deepseek-v3', displayName: 'DeepSeek V3' }] }); }
      if (m === 'POST' && p === '/api/ai/providers/prov_1/models/batch') { batchReqs.push(body as Record<string, unknown>); const added = makeModel({ id: 'm_b1', name: 'deepseek-v3', model: 'deepseek-v3', isActive: false }); models = [...models, added]; return json({ added: [added], skipped: 0 }); }
      return json({}, 404);
    });

    const tab = mount(AiSettingsTab, MOUNT_OPTS); await flushPromises();
    await tab.get('[data-testid="btn-open-discover-from-form"]').trigger('click');
    await clickFlush(tab, 'btn-discover-fetch');
    expect([discoverReqs[0]?.useSavedCredentials, discoverReqs[0]?.providerId, 'apiKey' in discoverReqs[0]!]).toEqual([true, 'prov_1', false]);

    await tab.get('[data-testid="discover-use-saved-credentials"]').setValue(false);
    await clickFlush(tab, 'btn-discover-fetch');
    expect([discoverReqs[1]?.useSavedCredentials, discoverReqs[1]?.apiKey, 'providerId' in discoverReqs[1]!]).toEqual([false, '', false]);
    await tab.get('[data-testid="discover-check-deepseek-v3"]').setValue(true);
    await clickFlush(tab, 'btn-discover-batch-add');
    expect([batchReqs[0]?.models, useAiModelsStore().models.some((x) => x.model === 'deepseek-v3')]).toEqual([[{ model: 'deepseek-v3', displayName: 'DeepSeek V3' }], true]);

    await tab.get('[data-testid="discover-use-saved-credentials"]').setValue(true);
    await tab.get('[data-testid="discover-baseurl-input"]').setValue('https://other-gateway.example/v1');
    await flushPromises();
    const savedCb = tab.get('[data-testid="discover-use-saved-credentials"]').element as HTMLInputElement;
    expect([savedCb.checked, savedCb.disabled, tab.get('[data-testid="discover-credential-notice"]').text().includes('临时 API Key')]).toEqual([false, true, true]);
    await clickFlush(tab, 'btn-discover-fetch');
    expect([discoverReqs[2]?.useSavedCredentials, discoverReqs[2]?.baseUrl, 'providerId' in discoverReqs[2]!]).toEqual([false, 'https://other-gateway.example/v1', false]);
    tab.unmount();
  });

  it('keeps reasoning draft & providers when GET fails after write, preserves draft on quick test, and drops stale preview on switch', async () => {
    vi.useFakeTimers(); seedAuth('Admin', ADMIN_CAPS);
    let failGetModels = false, failGetProviders = false, reasoningCalls = 0;
    const gpt5Support: AiModelItem['reasoningSupport'] = { familyId: 'openai_gpt5', familyName: 'OpenAI GPT-5', allowedModes: ['auto', 'on'], allowedEfforts: ['low', 'medium', 'high', 'xhigh'], helpText: 'GPT-5', supportsExplicitMode: true, supportsEffort: true, isModelLockedOn: false };
    let models = [
      makeModel({ id: 'm_1', name: 'Model A', model: 'deepseek-chat', reasoning: { mode: 'auto', effort: 'medium' } }),
      makeModel({ id: 'm_2', name: 'Model B', model: 'glm-4', isActive: false, reasoning: { mode: 'off', effort: 'medium' }, reasoningSupport: { familyId: 'glm', familyName: 'GLM', allowedModes: ['auto', 'off'], allowedEfforts: ['medium'], helpText: 'GLM', supportsExplicitMode: true, supportsEffort: false, isModelLockedOn: false } }),
    ];
    const slowReasoning = deferred<Response>();
    mockFetch((m, p, body) => {
      if (m === 'GET' && p === '/api/ai/models') return failGetModels ? json({ error: '列表刷新超时' }, 500) : json(models);
      if (m === 'GET' && p === '/api/ai/providers') return failGetProviders ? json({ error: '服务商刷新失败' }, 500) : json([makeProvider()]);
      if (m === 'GET' && p === '/api/ai/persistence-health') return json(OK_HEALTH);
      if (m === 'POST' && p === '/api/ai/endpoint-preview') return json(OK_PREVIEW);
      if (m === 'POST' && p === '/api/ai/reasoning-support') return ++reasoningCalls === 1 ? json(gpt5Support) : slowReasoning.promise;
      if (m === 'PUT' && p === '/api/ai/models/m_1') { const req = body as Record<string, unknown>; models = models.map((x) => (x.id === 'm_1' ? { ...x, model: String(req.model), reasoning: req.reasoning as AiModelItem['reasoning'], reasoningSupport: gpt5Support } : x)); failGetModels = true; return json({ message: '已保存' }); }
      if (m === 'POST' && p === '/api/ai/models/m_1/test') { models = models.map((x) => (x.id === 'm_1' ? { ...x, lastTestStatus: 'ok', lastTestLatencyMs: 92 } : x)); return json({ connectionOk: true, success: true, latencyMs: 92, sanitizedMessage: 'OK', message: 'OK', provider: 'OpenAI Compatible', modelName: 'gpt-5.4', protocol: 'openai_compatible', wireApi: 'chat_completions' }); }
      return json({}, 404);
    });

    const tab = mount(AiSettingsTab, MOUNT_OPTS); await flushPromises();
    // 1) 改 gpt-5.4 + effort:xhigh 保存，PUT 成功但 GET 失败：保留 reasoningSupportPreview 与 xhigh 草稿并显示非阻断横幅
    await tab.get('[data-testid="ai-input-model"]').setValue('gpt-5.4');
    await vi.advanceTimersByTimeAsync(180); await flushPromises();
    await tab.get('[data-testid="ai-input-reasoning-effort"]').setValue('xhigh');
    await tab.get('[data-testid="ai-model-detail-form"]').trigger('submit'); await flushPromises();
    expect([tab.find('[data-testid="ai-error-banner"]').exists(), tab.get('[data-testid="ai-list-sync-banner"]').text().includes('配置已写入，但刷新模型列表失败'), (tab.get('[data-testid="ai-input-reasoning-effort"]').element as HTMLSelectElement).value]).toEqual([false, true, 'xhigh']);

    // 2) /ai/models 200 但 /ai/providers 500：保留已有 providers 不清空且维持 listSyncError
    failGetModels = false; failGetProviders = true;
    await clickFlush(tab, 'btn-ai-reload');
    if (tab.find('[data-testid="btn-ai-reload-confirm"]').exists()) await clickFlush(tab, 'btn-ai-reload-confirm');
    expect([useAiModelsStore().providers.length, Boolean(useAiModelsStore().listSyncError)]).toEqual([1, true]);
    failGetProviders = false;
    await clickFlush(tab, 'btn-ai-reload');
    expect(tab.find('[data-testid="ai-list-sync-banner"]').exists()).toBe(false);

    // 3) 列表快速测试保留未保存备注；切换模型丢弃迟到 reasoning-support 不污染 m_2
    await tab.get('[data-testid="ai-input-remark"]').setValue('未保存的重要草稿');
    await clickFlush(tab, 'btn-test-m_1');
    expect((tab.get('[data-testid="ai-input-remark"]').element as HTMLTextAreaElement).value).toBe('未保存的重要草稿');

    await tab.get('[data-testid="ai-input-model"]').setValue('o3-mini');
    await vi.advanceTimersByTimeAsync(180); await flushPromises();
    await tab.get('[data-testid="btn-select-model-m_2"]').trigger('click'); await flushPromises();
    slowReasoning.resolve(json({ familyId: 'openai-o', familyName: 'OpenAI o-series', allowedModes: ['on'], allowedEfforts: ['high'], helpText: 'o', supportsExplicitMode: true, supportsEffort: true, isModelLockedOn: true }));
    await flushPromises();
    expect([useAiModelsStore().reasoningSupportPreview, tab.get('[data-testid="ai-reasoning-family"]').text().includes('GLM'), (tab.get('[data-testid="ai-input-reasoning-mode"]').element as HTMLSelectElement).value]).toEqual([null, true, 'off']);
    tab.unmount();
  });
});
