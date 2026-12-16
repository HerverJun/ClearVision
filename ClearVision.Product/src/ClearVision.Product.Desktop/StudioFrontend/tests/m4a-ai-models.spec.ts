import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { flushPromises, mount } from '@vue/test-utils';
import AiSettingsTab from '@/components/settings/AiSettingsTab.vue';
import { ApiError, syncApiSessionBinding } from '@/lib/apiClient';
import {
  FALLBACK_CUSTOM_PROTOCOLS,
  formatAiSettingsError,
  validateApiKeyInput,
  validateBaseUrlInput,
} from '@/lib/aiSettingsModel';
import { Capabilities } from '@/lib/permissions';
import { clearToasts } from '@/lib/toast';
import { useAuthStore } from '@/stores/auth';
import type { AiCatalogResponse, AiModelItem, AiProviderSummary, AiRoleRouting } from '@/types/aiModels';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const MOUNT_OPTS = { attachTo: document.body, global: { stubs: { DialogPortal: { template: '<div><slot /></div>' } } } };
const ADMIN_CAPS = [
  Capabilities.USERS_READ,
  Capabilities.AI_MODELS_CREATE,
  Capabilities.AI_MODELS_UPDATE,
  Capabilities.AI_MODELS_DELETE,
  Capabilities.AI_MODELS_ACTIVATE,
  Capabilities.AI_MODELS_SET_DEFAULT,
  Capabilities.AI_MODELS_TEST,
];

const CATALOG: AiCatalogResponse = {
  presets: [
    {
      id: 'deepseek',
      name: 'DeepSeek',
      category: 'cloud',
      provider: 'OpenAI Compatible',
      protocol: 'openai_compatible',
      defaultWireApi: 'chat_completions',
      defaultBaseUrl: 'https://api.deepseek.com',
      authMode: 'bearer',
      requiresApiKey: true,
      supportsModelDiscovery: true,
      supportsAgentV2: true,
      suggestedModels: ['deepseek-chat', 'deepseek-reasoner'],
    },
    {
      id: 'ollama',
      name: 'Ollama（本地）',
      category: 'local',
      provider: 'OpenAI Compatible',
      protocol: 'ollama_native',
      defaultWireApi: 'chat_completions',
      defaultBaseUrl: 'http://127.0.0.1:11434',
      authMode: 'none',
      requiresApiKey: false,
      supportsModelDiscovery: true,
      supportsAgentV2: false,
      suggestedModels: ['qwen2.5:14b'],
    },
  ],
  customProtocols: [...FALLBACK_CUSTOM_PROTOCOLS],
};

const makeProvider = (o: Partial<AiProviderSummary> = {}): AiProviderSummary => ({
  id: 'prov_1',
  presetId: 'deepseek',
  name: 'DeepSeek',
  provider: 'OpenAI Compatible',
  protocol: 'openai_compatible',
  defaultWireApi: 'chat_completions',
  apiFormat: 'openai_chat',
  baseUrl: 'https://api.deepseek.com',
  authMode: 'bearer',
  hasApiKey: true,
  apiKeyMasked: 'sk-***89',
  supportsModelDiscovery: true,
  supportsAgentV2: true,
  modelCount: 1,
  ...o,
});

const makeModel = (o: Partial<AiModelItem> = {}): AiModelItem => ({
  id: 'm_1',
  name: 'deepseek-chat',
  displayName: 'DeepSeek Chat',
  provider: 'OpenAI Compatible',
  providerId: 'prov_1',
  hasApiKey: true,
  model: 'deepseek-chat',
  baseUrl: 'https://api.deepseek.com',
  timeoutMs: 120000,
  isActive: true,
  isEnabled: true,
  protocol: 'openai_compatible',
  wireApi: 'chat_completions',
  lastTestStatus: 'untested',
  reasoning: { mode: 'auto', effort: 'medium' },
  supportsAgentV2: true,
  ...o,
});

const seedAuth = (role: 'Admin' | 'Operator', capabilities: string[]) => {
  const auth = useAuthStore();
  auth.token = 'tok-ai';
  auth.user = { id: 'u1', username: role.toLowerCase(), displayName: role, role, capabilities };
};

const mockFetch = (handler: (m: string, p: string, b: unknown) => Response | Promise<Response>) =>
  vi.stubGlobal(
    'fetch',
    vi.fn((input: RequestInfo | URL, init?: RequestInit) =>
      handler(
        init?.method ?? 'GET',
        String(input).replace('http://localhost:5000', ''),
        typeof init?.body === 'string' ? JSON.parse(init.body) : undefined
      )
    )
  );

describe('Provider-First AI settings contract', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    clearToasts();
    window.sessionStorage.setItem('cv_auth_token', 'tok-ai');
    syncApiSessionBinding('tok-ai');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('validates API keys, base URLs, and 503 persistence error formatting', () => {
    expect(validateApiKeyInput('')).toBeNull();
    expect(validateApiKeyInput('sk-live-abc123==')).toBeNull();
    expect(validateApiKeyInput('"sk-quoted"')).toContain('引号');
    expect(validateApiKeyInput('OPENAI_API_KEY=sk-123')).toContain('环境变量');
    expect(validateApiKeyInput('sk with space')).toContain('空格');
    expect(validateBaseUrlInput('', true)).toContain('Base URL');
    expect(validateBaseUrlInput('ftp://bad', false)).toContain('http://');
    expect(validateBaseUrlInput('https://api.deepseek.com/v1', true)).toBeNull();
    const err = new ApiError('fail', { status: 503, code: 'AI_MODEL_COMMIT_FAILED', payload: { publicMessage: '持久化失败' } });
    expect(formatAiSettingsError(err, 'fallback')).toBe('持久化失败 (AI_MODEL_COMMIT_FAILED)');
  });

  it('renders read-only projection for non-admin without calling admin provider or catalog endpoints', async () => {
    seedAuth('Operator', []);
    const paths: string[] = [];
    mockFetch((m, p) => {
      paths.push(`${m} ${p}`);
      if (p === '/api/ai/models') return json([{ id: 'm_1', displayName: 'DeepSeek', provider: 'OpenAI Compatible', model: 'deepseek-chat', isEnabled: true, isActive: true }]);
      if (p === '/api/ai/routing') return json({ activeModelId: 'm_1', plannerModelId: null, fallbackModelId: null });
      return json({}, 404);
    });

    const tab = mount(AiSettingsTab, MOUNT_OPTS);
    await flushPromises();
    expect(paths.sort()).toEqual(['GET /api/ai/models', 'GET /api/ai/routing']);
    expect(tab.find('[data-testid="ai-readonly-banner"]').exists()).toBe(true);
    expect(tab.find('[data-testid="ai-provider-workspace"]').exists()).toBe(false);
    expect((tab.get('[data-testid="ai-default-model-select"]').element as HTMLSelectElement).disabled).toBe(true);
    tab.unmount();
  });

  it('supports catalog creation, 4-protocol custom form, inline discover, model options, routing, and cascade delete', async () => {
    seedAuth('Admin', ADMIN_CAPS);
    let providers: AiProviderSummary[] = [makeProvider()];
    let models: AiModelItem[] = [makeModel()];
    let routing: AiRoleRouting = { activeModelId: 'm_1', plannerModelId: null, fallbackModelId: null };
    const createReqs: unknown[] = [];
    const providerPutReqs: Record<string, unknown>[] = [];
    const discoverReqs: unknown[] = [];
    const modelPutReqs: Record<string, unknown>[] = [];
    const routingPutReqs: unknown[] = [];
    const deletedPaths: string[] = [];

    mockFetch((m, p, b) => {
      if (m === 'GET' && p === '/api/ai/catalog') return json(CATALOG);
      if (m === 'GET' && p === '/api/ai/providers') return json(providers);
      if (m === 'GET' && p === '/api/ai/models') return json(models);
      if (m === 'GET' && p === '/api/ai/routing') return json(routing);
      if (m === 'POST' && p === '/api/ai/providers') {
        createReqs.push(b);
        const created = makeProvider({ id: 'prov_new', presetId: null, name: 'Custom Gateway', authMode: 'header_key', authHeaderName: 'X-Custom-Key', modelCount: 0 });
        providers = [...providers, created];
        return json(created);
      }
      if (m === 'PUT' && p === '/api/ai/providers/prov_new') {
        providerPutReqs.push(b as Record<string, unknown>);
        const updated = makeProvider({ id: 'prov_new', presetId: null, name: 'Custom Gateway 2', authMode: 'header_key', authHeaderName: 'X-Custom-Key', updatedAt: '2026-12-16T10:00:00Z', modelCount: 0 });
        providers = providers.map((x) => (x.id === 'prov_new' ? updated : x));
        return json(updated);
      }
      if (m === 'POST' && p === '/api/ai/providers/prov_new/models/batch') {
        const added = makeModel({ id: 'm_new', providerId: 'prov_new', model: 'deepseek-chat', isActive: false });
        models = [...models, added];
        return json({ added: [added], skipped: 0 });
      }
      if (m === 'POST' && p === '/api/ai/providers/discover') {
        discoverReqs.push(b);
        return json({ ok: true, latencyMs: 18, models: [{ id: 'deepseek-reasoner', displayName: 'DeepSeek R1' }] });
      }
      if (m === 'POST' && p === '/api/ai/providers/prov_1/models/batch') {
        const added = makeModel({ id: 'm_2', model: 'deepseek-reasoner', displayName: 'DeepSeek R1', isActive: false });
        models = [...models, added];
        return json({ added: [added], skipped: 0 });
      }
      if (m === 'PUT' && p === '/api/ai/models/m_1') {
        modelPutReqs.push(b as Record<string, unknown>);
        return json({ message: 'ok' });
      }
      if (m === 'PUT' && p === '/api/ai/routing') {
        routingPutReqs.push(b);
        routing = { ...routing, ...(b as Partial<AiRoleRouting>) };
        return json(routing);
      }
      if (m === 'DELETE' && p.startsWith('/api/ai/providers/')) {
        deletedPaths.push(p);
        providers = providers.filter((x) => !p.includes(x.id));
        models = models.filter((x) => !p.includes(x.providerId ?? ''));
        return json({ message: 'deleted' });
      }
      return json({}, 404);
    });

    const tab = mount(AiSettingsTab, MOUNT_OPTS);
    await flushPromises();

    // 1) 内联发现（含草稿未保存 Key 不复用已存凭据）并批量添加
    await tab.get('[data-testid="ai-workspace-apikey"]').setValue('sk-draft-temp');
    await tab.get('[data-testid="btn-fetch-upstream-models"]').trigger('click');
    await flushPromises();
    expect(discoverReqs[0]).toMatchObject({ useSavedCredentials: false, apiKey: 'sk-draft-temp' });
    await tab.get('[data-testid="ai-discover-check-deepseek-reasoner"]').setValue(true);
    await tab.get('[data-testid="btn-add-discovered-models"]').trigger('click');
    await flushPromises();
    expect(models.some((x) => x.model === 'deepseek-reasoner')).toBe(true);

    // 2) 展开单模型设置保存推理选项（纯模型更新不含连接字段）
    await tab.get('[data-testid="btn-expand-model-m_1"]').trigger('click');
    await tab.get('[data-testid="ai-model-opt-reasoning-mode"]').setValue('on');
    await tab.get('[data-testid="ai-model-opt-reasoning-effort"]').setValue('high');
    await tab.get('[data-testid="btn-save-model-options"]').trigger('click');
    await flushPromises();
    expect(modelPutReqs[0]).toMatchObject({ reasoning: { mode: 'on', effort: 'high' } });
    expect(modelPutReqs[0]).not.toHaveProperty('apiKey');
    expect(modelPutReqs[0]).not.toHaveProperty('baseUrl');

    // 3) 折叠高级路由设置 Planner
    await tab.get('[data-testid="btn-toggle-advanced-routing"]').trigger('click');
    await tab.get('[data-testid="ai-planner-model-select"]').setValue('m_2');
    await flushPromises();
    expect(routingPutReqs[0]).toEqual({ updatePlanner: true, plannerModelId: 'm_2' });

    // 4) 目录添加服务商 + 自定义仅 4 个协议选项
    await tab.get('[data-testid="btn-add-provider"]').trigger('click');
    await tab.get('[data-testid="ai-preset-card-custom"]').trigger('click');
    expect(tab.findAll('[data-testid="ai-create-api-format"] option').length).toBe(4);
    await tab.get('[data-testid="ai-preset-card-deepseek"]').trigger('click');
    await tab.get('[data-testid="ai-create-apikey"]').setValue('OPENAI_API_KEY=bad');
    await tab.get('[data-testid="ai-provider-create-form"]').trigger('submit');
    expect(tab.find('[data-testid="ai-create-validation-error"]').exists()).toBe(true);
    await tab.get('[data-testid="ai-create-apikey"]').setValue('sk-valid-key');
    await tab.get('[data-testid="ai-provider-create-form"]').trigger('submit');
    await flushPromises();
    expect(createReqs[0]).toMatchObject({ presetId: 'deepseek', apiKey: 'sk-valid-key' });

    // 4b) 自定义 header_key 服务商仅改名保存时不发送 apiFormat，保留原有自定义鉴权头
    await tab.get('[data-testid="ai-workspace-name"]').setValue('Custom Gateway 2');
    await tab.get('[data-testid="btn-save-provider"]').trigger('click');
    await flushPromises();
    expect(providerPutReqs[0]).toMatchObject({ name: 'Custom Gateway 2', apiKeyOperation: 'keep' });
    expect(providerPutReqs[0]).not.toHaveProperty('apiFormat');

    // 5) 级联删除服务商
    await tab.get('[data-testid="btn-delete-provider"]').trigger('click');
    await tab.get('[data-testid="btn-confirm-delete-provider"]').trigger('click');
    await flushPromises();
    expect(deletedPaths[0]).toBe('/api/ai/providers/prov_new?cascade=true');
    tab.unmount();
  });
});
