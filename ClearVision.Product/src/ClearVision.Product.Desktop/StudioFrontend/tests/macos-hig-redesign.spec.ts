import { readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { mount } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { defineComponent, nextTick, onMounted, ref } from 'vue';
import AppShell from '@/components/shell/AppShell.vue';
import AgentComposer from '@/components/ai/AgentComposer.vue';
import { applyUiStyle, getCurrentUiStyle } from '@/lib/uiStyle';
import { handleCardPointerLeave, handleCardPointerMove } from '@/lib/pointerGlow';
import { useWorkspaceStore } from '@/stores/workspace';

const SRC_ROOT = resolve(import.meta.dirname, '../src');

function createTestRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/projects', name: 'projects', component: { template: '<div />' } },
      { path: '/workspace/:id', name: 'workspace', component: { template: '<div />' } },
      { path: '/ai', name: 'ai', component: { template: '<div />' } },
      { path: '/inspection', name: 'inspection', component: { template: '<div />' } },
      { path: '/results', name: 'results', component: { template: '<div />' } },
      { path: '/stations', name: 'stations', component: { template: '<div />' } },
      { path: '/unsupervised', name: 'unsupervised', component: { template: '<div />' } },
      { path: '/settings', name: 'settings', component: { template: '<div />' } },
    ],
  });
}

describe('Direction B macOS Redesign & Classic UI Rollback', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.localStorage.clear();
    applyUiStyle('macos', { persist: false });
  });

  afterEach(() => {
    document.body.innerHTML = '';
    window.localStorage.clear();
    applyUiStyle('macos', { persist: false });
  });

  it('scopes Apple system blue tokens strictly under [data-ui-style="macos"] while preserving classic tokens', () => {
    const mainCss = readFileSync(join(SRC_ROOT, 'styles/main.css'), 'utf-8');
    const macosCss = readFileSync(join(SRC_ROOT, 'styles/macos-theme.css'), 'utf-8');
    const controlsCss = readFileSync(join(SRC_ROOT, 'styles/macos-controls.css'), 'utf-8');
    const motionCss = readFileSync(join(SRC_ROOT, 'styles/macos-motion.css'), 'utf-8');
    const classicTokens = readFileSync(join(SRC_ROOT, 'styles/tokens.css'), 'utf-8');

    expect(mainCss).toContain('@custom-variant dark');
    expect(macosCss).toContain(':root[data-ui-style="macos"]');
    expect(macosCss).toContain('--cv-action: #007aff');
    expect(macosCss).toContain('--cv-action: #0a84ff');
    expect(macosCss).toContain('@media (prefers-reduced-transparency: reduce)');
    expect(controlsCss).not.toContain('data-testid');
    expect(motionCss).toContain('@media (prefers-reduced-motion: reduce)');
    expect(motionCss).toContain('cv-vt-circle-reveal');
    expect(motionCss).toContain('cv-ai-glow-spin');
    expect(classicTokens).toContain('--cv-action: #b6453c');
  });

  it('activates Apple Intelligence streaming aura on AgentComposer and tracks pointer specular coordinates', async () => {
    const composer = mount(AgentComposer, {
      props: {
        modelValue: '',
        mode: 'hero',
        isForbidden: false,
        streaming: false,
        attachmentBusy: false,
        canSend: false,
        models: [],
        selectedModelId: '',
        modelsLoading: false,
        modelsLoaded: true,
        supportedModelsCount: 0,
        attachments: [],
        activeAttachment: null,
        quickPrompts: [],
      },
    });

    expect(composer.get('.cv-ai-composer-shell').attributes('data-streaming')).toBe('false');
    await composer.setProps({ streaming: true });
    expect(composer.get('.cv-ai-composer-shell').attributes('data-streaming')).toBe('true');
    composer.unmount();

    const card = document.createElement('div');
    card.getBoundingClientRect = () => ({ left: 10, top: 20, width: 200, height: 100 } as DOMRect);
    handleCardPointerMove({ currentTarget: card, clientX: 60, clientY: 50 } as unknown as PointerEvent);
    expect(card.style.getPropertyValue('--cv-px')).toBe('50.0px');
    expect(card.style.getPropertyValue('--cv-py')).toBe('30.0px');
    handleCardPointerLeave({ currentTarget: card } as unknown as PointerEvent);
    expect(card.style.getPropertyValue('--cv-px')).toBe('');

    // Classic mode skips pointer glow completely to avoid needless style recalculations
    applyUiStyle('classic', { persist: false });
    handleCardPointerMove({ currentTarget: card, clientX: 80, clientY: 60 } as unknown as PointerEvent);
    expect(card.style.getPropertyValue('--cv-px')).toBe('');
    applyUiStyle('macos', { persist: false });
  });

  it('renders macOS chrome by default, auto-slims sidebar on workspace, and preserves active route instance on style toggle', async () => {
    const router = createTestRouter();
    await router.push('/projects');
    await router.isReady();

    const workspace = useWorkspaceStore();
    workspace.currentProject = {
      id: 'proj-1',
      name: 'Apple 视觉样例',
      flow: { operators: [], connections: [] },
    } as never;
    workspace.dirty = true;

    let slotMountCount = 0;
    const StatefulRouteSlot = defineComponent({
      setup() {
        const unsavedEdits = ref(0);
        onMounted(() => {
          slotMountCount += 1;
        });
        return { unsavedEdits };
      },
      template: '<button data-testid="slot-edit-btn" @click="unsavedEdits++">edits:{{ unsavedEdits }}</button>',
    });

    const wrapper = mount(AppShell, {
      slots: {
        default: StatefulRouteSlot,
      },
      global: {
        plugins: [router],
        stubs: {
          AccountMenu: { template: '<div data-testid="stub-account" />' },
          CommandPalette: { template: '<div />' },
          UiTooltip: { template: '<div><slot /></div>' },
        },
      },
    });
    await nextTick();

    expect(wrapper.find('[data-testid="macos-app-shell"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="classic-app-shell"]').exists()).toBe(false);
    expect(wrapper.get('[data-testid="macos-sidebar"]').classes()).toContain('w-[224px]');

    await router.push('/workspace/proj-1');
    await nextTick();
    expect(wrapper.get('[data-testid="macos-sidebar"]').classes()).toContain('w-[66px]');
    // Collapsed rail keeps sr-only labels so E2E nav locators & screen readers remain functional
    expect(wrapper.get('[data-testid="nav-projects"]').text()).toContain('工程');
    expect(wrapper.get('[data-testid="nav-workspace"]').text()).toContain('流程');

    await router.push('/settings');
    await nextTick();
    expect(wrapper.get('[data-testid="macos-sidebar"]').classes()).toContain('w-[66px]');

    await router.push('/workspace/proj-1');
    await nextTick();

    await wrapper.get('[data-testid="slot-edit-btn"]').trigger('click');
    expect(wrapper.get('[data-testid="slot-edit-btn"]').text()).toBe('edits:1');
    expect(slotMountCount).toBe(1);

    await wrapper.get('[data-testid="btn-toggle-sidebar"]').trigger('click');
    await nextTick();
    expect(wrapper.get('[data-testid="macos-sidebar"]').classes()).toContain('w-[224px]');

    // Toggle to classic and back: slotted route component MUST NOT unmount or lose unsaved state
    await wrapper.get('[data-testid="btn-shell-toggle-ui-style"]').trigger('click');
    await nextTick();
    expect(getCurrentUiStyle()).toBe('classic');
    expect(document.documentElement.dataset.uiStyle).toBe('classic');
    expect(window.localStorage.getItem('cv_ui_style')).toBe('classic');
    expect(wrapper.find('[data-testid="classic-app-shell"]').exists()).toBe(true);
    expect(wrapper.find('#studio-topbar-actions').exists()).toBe(true);
    expect(slotMountCount).toBe(1);
    expect(wrapper.get('[data-testid="slot-edit-btn"]').text()).toBe('edits:1');
    expect(workspace.dirty).toBe(true);

    await wrapper.get('[data-testid="btn-shell-toggle-ui-style"]').trigger('click');
    await nextTick();
    expect(getCurrentUiStyle()).toBe('macos');
    expect(wrapper.find('[data-testid="macos-app-shell"]').exists()).toBe(true);
    expect(wrapper.find('#studio-topbar-actions').exists()).toBe(true);
    expect(slotMountCount).toBe(1);
    expect(wrapper.get('[data-testid="slot-edit-btn"]').text()).toBe('edits:1');
    expect(workspace.dirty).toBe(true);

    wrapper.unmount();
  });
});
