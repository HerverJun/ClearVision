import { defineComponent, h, nextTick, ref } from 'vue';
import { mount } from '@vue/test-utils';
import { afterEach, describe, expect, it, vi } from 'vitest';
import UiErrorBoundary from '@/components/ui/UiErrorBoundary.vue';

describe('审计批次 3：UiErrorBoundary 错误隔离与复位契约', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('captures child render errors, isolates failure, and recovers on retry', async () => {
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => {});
    const shouldCrash = ref(true);

    const FlakyChild = defineComponent({
      name: 'FlakyChild',
      setup() {
        return () => {
          if (shouldCrash.value) {
            throw new Error('Synthetic view render failure');
          }
          return h('div', { 'data-testid': 'healthy-child' }, 'recovered');
        };
      },
    });

    const wrapper = mount(UiErrorBoundary, {
      props: { resetKey: '/workspace/p1', showHomeAction: true },
      slots: { default: () => h(FlakyChild) },
    });

    await nextTick();
    expect(wrapper.find('[data-testid="ui-error-boundary"]').exists()).toBe(true);
    expect(wrapper.get('[data-testid="error-boundary-message"]').text()).toContain('Synthetic view render failure');
    expect(consoleError).toHaveBeenCalled();

    await wrapper.get('[data-testid="btn-error-home"]').trigger('click');
    expect(wrapper.emitted('go-home')).toHaveLength(1);

    shouldCrash.value = false;
    await wrapper.get('[data-testid="btn-error-retry"]').trigger('click');
    await nextTick();

    expect(wrapper.find('[data-testid="ui-error-boundary"]').exists()).toBe(false);
    expect(wrapper.get('[data-testid="healthy-child"]').text()).toBe('recovered');
    wrapper.unmount();
  });

  it('resets automatically when resetKey changes across route navigation', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {});
    const shouldCrash = ref(true);

    const RouteChild = defineComponent({
      name: 'RouteChild',
      setup() {
        return () => {
          if (shouldCrash.value) {
            throw new Error('Route A exploded');
          }
          return h('div', { 'data-testid': 'route-b-view' }, 'route-b');
        };
      },
    });

    const wrapper = mount(UiErrorBoundary, {
      props: { resetKey: '/results?projectId=a' },
      slots: { default: () => h(RouteChild) },
    });

    await nextTick();
    expect(wrapper.find('[data-testid="ui-error-boundary"]').exists()).toBe(true);

    shouldCrash.value = false;
    await wrapper.setProps({ resetKey: '/projects' });
    await nextTick();

    expect(wrapper.find('[data-testid="ui-error-boundary"]').exists()).toBe(false);
    expect(wrapper.get('[data-testid="route-b-view"]').text()).toBe('route-b');
    wrapper.unmount();
  });
});
