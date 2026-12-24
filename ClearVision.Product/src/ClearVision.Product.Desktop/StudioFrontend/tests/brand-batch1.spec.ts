import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { flushPromises, mount } from '@vue/test-utils';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import ClearVisionLogo from '@/components/ui/ClearVisionLogo.vue';
import LoginView from '@/views/LoginView.vue';
import ProjectsView from '@/views/ProjectsView.vue';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('UI brand batch 1: unified snowflake logo, login stage & projects empty stage', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-b1');
    syncApiSessionBinding('tok-b1');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(json([]))));
  });

  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('renders unified 6-fold snowflake ClearVisionLogo with cinnabar core', () => {
    const wrapper = mount(ClearVisionLogo, { props: { class: 'size-8' } });
    expect(wrapper.findAll('[data-logo-arm]')).toHaveLength(6);
    expect(wrapper.findAll('polygon')).toHaveLength(2);
    expect(wrapper.find('circle').classes()).toContain('fill-action');
  });

  it('renders optical aura, reticle grid and snowflake emblem on LoginView', async () => {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [{ path: '/login', name: 'login', component: LoginView }],
    });
    await router.push('/login');
    await router.isReady();
    const wrapper = mount(LoginView, { global: { plugins: [router] } });
    expect(wrapper.find('.cv-optical-aura').exists()).toBe(true);
    expect(wrapper.find('.cv-optical-grid').exists()).toBe(true);
    expect(wrapper.find('[data-testid="login-brand-logo"] svg polygon').exists()).toBe(true);
    wrapper.unmount();
  });

  it('deduplicates empty-state actions on ProjectsView, keeps dialogs mounted, and routes to /ai', async () => {
    const auth = useAuthStore();
    auth.token = 'tok-b1';
    auth.user = { username: 'eng', role: 'Engineer', capabilities: [Capabilities.PROJECT_EDIT] };
    const projects = useProjectsStore();
    vi.spyOn(projects, 'fetchProjects').mockResolvedValue([]);

    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/projects', name: 'projects', component: ProjectsView },
        { path: '/ai', name: 'ai', component: { template: '<div data-testid="ai-stub" />' } },
      ],
    });
    await router.push('/projects');
    await router.isReady();
    const wrapper = mount(ProjectsView, {
      global: {
        plugins: [router],
        stubs: { DialogPortal: { template: '<div><slot /></div>' } },
      },
    });
    await flushPromises();

    expect(wrapper.find('[data-testid="projects-empty-state"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="projects-search-input"]').exists()).toBe(false);
    expect(wrapper.findAll('[data-testid="btn-create-project"]')).toHaveLength(1);
    expect(wrapper.findAll('[data-testid="btn-import-project"]')).toHaveLength(1);

    // 验证 CreateProjectDialog 在空态下已正确挂载，点击后可打开
    await wrapper.get('[data-testid="btn-create-project"]').trigger('click');
    await flushPromises();
    expect(wrapper.find('[role="dialog"]').exists()).toBe(true);

    // 点击「用 AI 从样本图设计」跳转至 /ai
    await wrapper.get('[data-testid="btn-empty-goto-ai"]').trigger('click');
    await flushPromises();
    expect(router.currentRoute.value.path).toBe('/ai');
    wrapper.unmount();
  });
});
