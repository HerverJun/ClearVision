import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import { flushPromises, mount } from '@vue/test-utils';
import { syncApiSessionBinding } from '@/lib/apiClient';
import UiButton from '@/components/ui/UiButton.vue';
import SettingsView from '@/views/SettingsView.vue';
import StationsView from '@/views/StationsView.vue';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('UI polish batch 2', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-b2');
    syncApiSessionBinding('tok-b2');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(json({ stations: [], summary: null }))));
  });

  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('uses neutral disabled styling on primary UiButton instead of faded red', () => {
    const wrapper = mount(UiButton, { props: { variant: 'primary', disabled: true } });
    expect(wrapper.classes()).toContain('disabled:bg-surface-2');
    expect(wrapper.classes()).not.toContain('disabled:opacity-45');
  });

  it('renders 3 grouped sections covering all 9 compact settings tabs without footer filler hint', async () => {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [{ path: '/settings', name: 'settings', component: SettingsView }],
    });
    await router.push('/settings');
    await router.isReady();
    const wrapper = mount(SettingsView, {
      global: { plugins: [router], stubs: { GeneralSettingsTab: { template: '<div />' } } },
    });
    await flushPromises();
    expect(wrapper.findAll('[data-testid^="settings-nav-group-"]')).toHaveLength(3);
    expect(wrapper.findAll('[data-testid^="settings-tab-"]')).toHaveLength(9);
    expect(wrapper.find('[data-testid="settings-footer-hint"]').exists()).toBe(false);
    wrapper.unmount();
  });

  it('hides internal ingest hub path in StationsView empty state and links to station settings', async () => {
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/stations', name: 'stations', component: StationsView },
        { path: '/settings', name: 'settings', component: { template: '<div />' } },
      ],
    });
    await router.push('/stations');
    await router.isReady();
    const wrapper = mount(StationsView, {
      global: { plugins: [router], stubs: { StationInspectorDrawer: { template: '<div />' }, StationCommandConfirmDialog: { template: '<div />' } } },
    });
    await flushPromises();
    expect(wrapper.get('[data-testid="stations-empty-state"]').text()).not.toContain('/hubs/station-ingest');
    await wrapper.get('[data-testid="btn-stations-goto-settings"]').trigger('click');
    await flushPromises();
    expect(router.currentRoute.value.fullPath).toBe('/settings?tab=station');
    wrapper.unmount();
  });
});
