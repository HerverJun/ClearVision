import { afterEach, describe, expect, it } from 'vitest';
import { mount } from '@vue/test-utils';
import { nextTick } from 'vue';
import OperatorSidebar from '@/components/workspace/OperatorSidebar.vue';
import FlowCanvasOverlayControls from '@/components/workspace/FlowCanvasOverlayControls.vue';
import FinalDecisionDialog from '@/components/workspace/FinalDecisionDialog.vue';
import UnsupervisedModelList from '@/components/unsupervised/UnsupervisedModelList.vue';
import type { OperatorMetadata } from '@/types/studio';
import type { UnsupervisedModelRecord } from '@/types/unsupervised';

const SAMPLE_OPERATORS: OperatorMetadata[] = [
  { type: 'ImageAcquisition', displayName: '图像采集', category: '采集' },
  { type: 'GaussianBlur', displayName: '高斯滤波', category: '预处理' },
  { type: 'Thresholding', displayName: '阈值分割', category: '检测' },
];

const SAMPLE_MODEL: UnsupervisedModelRecord = {
  id: 'm1',
  name: '黄金模板样例',
  description: '测试模型',
  scenario: 'variation_model',
  operatorType: 'VariationModel',
  artifactFileName: 'm1.cvvm',
  artifactPath: '/tmp/m1.cvvm',
  artifactSha256: 'abc',
  artifactSizeBytes: 2048,
  recommendedThreshold: 0.5,
  activeThreshold: 0.5,
  trainingSampleCount: 10,
  parameters: {},
  createdAtUtc: '2026-01-01T00:00:00Z',
  updatedAtUtc: '2026-01-01T00:00:00Z',
};

describe('Apple HIG Slice 3: Workbench polish & adaptive controls', () => {
  afterEach(() => {
    document.body.innerHTML = '';
  });

  it('toggles top and bottom scroll edge hints on OperatorSidebar as rail scrolls', async () => {
    const wrapper = mount(OperatorSidebar, {
      props: { operators: SAMPLE_OPERATORS, loading: false, readOnly: false },
    });

    const scrollEl = wrapper.find('aside > div.overflow-y-auto').element as HTMLElement;
    let scrollTop = 0;
    Object.defineProperty(scrollEl, 'scrollHeight', { configurable: true, get: () => 900 });
    Object.defineProperty(scrollEl, 'clientHeight', { configurable: true, get: () => 320 });
    Object.defineProperty(scrollEl, 'scrollTop', {
      configurable: true,
      get: () => scrollTop,
      set: (v: number) => { scrollTop = v; },
    });

    scrollEl.dispatchEvent(new Event('scroll'));
    await nextTick();
    expect(wrapper.find('[data-testid="operator-rail-scroll-top-hint"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="operator-rail-scroll-bottom-hint"]').exists()).toBe(true);

    scrollTop = 180;
    scrollEl.dispatchEvent(new Event('scroll'));
    await nextTick();
    expect(wrapper.find('[data-testid="operator-rail-scroll-top-hint"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="operator-rail-scroll-bottom-hint"]').exists()).toBe(true);

    scrollTop = 580;
    scrollEl.dispatchEvent(new Event('scroll'));
    await nextTick();
    expect(wrapper.find('[data-testid="operator-rail-scroll-top-hint"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="operator-rail-scroll-bottom-hint"]').exists()).toBe(false);

    wrapper.unmount();
  });

  it('folds secondary FlowCanvasOverlayControls tools into overflow menu on narrow canvas without horizontal clipping', async () => {
    const baseProps = {
      readOnly: false,
      canUndo: true,
      canRedo: false,
      canPaste: false,
      canAutoLayout: true,
      boxSelectMode: false,
      zoomPercent: 100,
      showMinimap: true,
      minimapUserVisible: true,
      contextMenu: { open: false, kind: 'pane' as const, x: 0, y: 0, nodeId: null },
      contextNode: null,
      helpOpen: false,
      helpTitle: '',
      helpSubtitle: '',
      helpContent: '',
      canvasWidth: 900,
    };

    const wrapper = mount(FlowCanvasOverlayControls, { props: baseProps });
    const bar = wrapper.get('[data-testid="canvas-zoom-controls"]');
    expect(bar.classes()).not.toContain('overflow-x-auto');
    expect(wrapper.find('[data-testid="canvas-btn-auto-layout"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="canvas-btn-minimap"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="canvas-btn-more-tools"]').exists()).toBe(false);

    await wrapper.setProps({ canvasWidth: 540, showMinimap: true });
    expect(wrapper.find('[data-testid="canvas-btn-more-tools"]').exists()).toBe(true);
    expect(wrapper.find('[data-testid="canvas-btn-auto-layout"]').exists()).toBe(false);

    await wrapper.setProps({ canvasWidth: 540, showMinimap: false });
    expect(wrapper.find('[data-testid="canvas-btn-more-tools"]').exists()).toBe(false);
    expect(wrapper.find('[data-testid="canvas-btn-minimap"]').exists()).toBe(true);

    await wrapper.setProps({ canvasWidth: 420, showMinimap: false });
    expect(wrapper.find('[data-testid="canvas-btn-more-tools"]').exists()).toBe(true);
    wrapper.unmount();
  });

  it('renders FinalDecisionDialog as a right-side slide-over drawer preserving native select contract', () => {
    const wrapper = mount(FinalDecisionDialog, {
      props: {
        open: true,
        projectId: 'proj-1',
        decisionConfiguration: null,
        flow: { operators: [], connections: [] },
        readOnly: false,
      },
      global: { stubs: { DialogPortal: { template: '<div><slot /></div>' } } },
    });

    const drawer = wrapper.get('[data-testid="final-decision-dialog"]');
    expect(drawer.classes()).toContain('cv-drawer-right-anim');
    expect(drawer.classes()).toContain('cv-modal-surface');
    expect(wrapper.find('.cv-modal-backdrop').exists()).toBe(true);
    expect(wrapper.get('[data-testid="decision-source-select"]').element.tagName).toBe('SELECT');
    wrapper.unmount();
  });

  it('keeps UnsupervisedModelList delete button accessible for keyboard focus and touch devices', () => {
    const wrapper = mount(UnsupervisedModelList, {
      props: { models: [SAMPLE_MODEL], selectedModelId: 'm1', loading: false, canEdit: true },
    });

    const deleteBtn = wrapper.get('button[aria-label="删除模型 黄金模板样例"]');
    expect(deleteBtn.classes()).toContain('focus-visible:opacity-100');
    expect(deleteBtn.classes()).toContain('group-focus-within:opacity-100');
    expect(deleteBtn.classes()).toContain('[@media(hover:none)]:opacity-100');
    wrapper.unmount();
  });
});
