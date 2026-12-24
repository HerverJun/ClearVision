import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { flushPromises, mount } from '@vue/test-utils';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { QUICK_PROMPTS } from '@/lib/agentV2Format';
import { Capabilities } from '@/lib/permissions';
import { useAuthStore } from '@/stores/auth';
import { useAiAgentStore } from '@/stores/aiAgent';
import AiAssistantView from '@/views/AiAssistantView.vue';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const mountView = async () => {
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
    attachTo: document.body,
    global: { plugins: [router], stubs: { DialogPortal: { template: '<div><slot /></div>' } } },
  });
  await flushPromises();
  return wrapper;
};

describe('AI Assistant welcome stage', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-welcome');
    syncApiSessionBinding('tok-welcome');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      if (String(input).endsWith('/ai-v2/models')) {
        return Promise.resolve(json({
          models: [{ id: 'm1', name: 'Vision-1', model: 'gpt-4o', protocol: 'openai_compatible', wireApi: 'chat_completions', isActive: true, supportedByV2: true }],
        }));
      }
      return Promise.resolve(json({}, 404));
    }));
  });

  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('renders welcome hero headline, aura, and 4 quick prompts that populate & focus input without auto-sending', async () => {
    const auth = useAuthStore();
    auth.token = 'tok-welcome';
    auth.user = { username: 'eng', role: 'Engineer', capabilities: [Capabilities.PROJECT_EDIT] };
    const wrapper = await mountView();
    const store = useAiAgentStore();

    expect(wrapper.find('.cv-ai-hero-aura').exists()).toBe(true);
    expect(wrapper.find('.cv-ai-hero-grid').exists()).toBe(true);
    expect(wrapper.get('h1').text()).toBe('需要设计什么方案？');
    expect(wrapper.findAll('[data-testid^="ai-quick-prompt-"]')).toHaveLength(QUICK_PROMPTS.length);
    expect(wrapper.get('[data-testid="ai-quick-prompt-tune"]').text()).toContain('需打开工程');
    expect(wrapper.get('[data-testid="ai-model-select"]').text()).toContain('Vision-1');

    await wrapper.get('[data-testid="ai-quick-prompt-compare"]').trigger('click');
    await flushPromises();
    const input = wrapper.get('[data-testid="ai-prompt-input"]').element as HTMLTextAreaElement;
    expect(input.value).toBe(QUICK_PROMPTS[2]!.text);
    expect(document.activeElement).toBe(input);
    expect(store.turns).toHaveLength(0);

    // 切入对话态后隐藏欢迎舞台与光晕层
    store.turns.push({
      id: 'u-1', role: 'user', status: 'done', text: '测试', steps: [], timeline: [],
      parameterChanges: [], runs: [], images: [], errorMessage: '', retryable: false,
      modelName: '', commitId: null, flow: null, appliedProjectId: null,
    });
    await flushPromises();
    expect(wrapper.find('.cv-ai-hero-aura').exists()).toBe(false);
    expect(wrapper.find('[data-testid="ai-quick-prompt-compare"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="ai-model-select"]').exists()).toBe(true);
    wrapper.unmount();
  });

  it('disables quick prompts and composer when account is forbidden', async () => {
    const auth = useAuthStore();
    auth.token = 'tok-welcome';
    auth.user = { username: 'viewer', role: 'Viewer', capabilities: [] };
    vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(json({ error: 'forbidden' }, 403))));
    const wrapper = await mountView();

    expect((wrapper.get('[data-testid="ai-quick-prompt-count"]').element as HTMLButtonElement).disabled).toBe(true);
    expect((wrapper.get('[data-testid="ai-prompt-input"]').element as HTMLTextAreaElement).disabled).toBe(true);
    expect((wrapper.get('[data-testid="btn-pick-sample-image"]').element as HTMLButtonElement).disabled).toBe(true);
    wrapper.unmount();
  });
});
