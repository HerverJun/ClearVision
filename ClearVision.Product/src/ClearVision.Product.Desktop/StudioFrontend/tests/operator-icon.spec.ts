import { describe, it, expect } from 'vitest';
import { createApp, nextTick } from 'vue';
import {
  getCategoryIconPath,
  getOperatorColor,
  getOperatorIconPath,
  OPERATOR_ICON_PATHS,
  CATEGORY_ICON_PATHS,
} from '@/engine/shared/operatorVisuals.js';
import OperatorIcon from '@/components/ui/OperatorIcon.vue';

describe('OperatorIcon preserves legacy ClearVision SVG assets', () => {
  it('resolves distinct built-in SVG paths for core vision operators and categories', () => {
    expect(Object.keys(OPERATOR_ICON_PATHS).length).toBeGreaterThanOrEqual(150);
    expect(Object.keys(CATEGORY_ICON_PATHS).length).toBeGreaterThanOrEqual(40);

    const acq = getOperatorIconPath('ImageAcquisition', '采集');
    const thr = getOperatorIconPath('Thresholding', '分割与区域');
    const blob = getOperatorIconPath('BlobAnalysis', '分割与区域');
    const match = getOperatorIconPath('TemplateMatching', '匹配与定位');

    expect(new Set([acq, thr, blob, match]).size).toBe(4);
    expect(getCategoryIconPath('采集')).not.toBe(getCategoryIconPath('测量'));
    expect(getOperatorColor('ImageAcquisition', '采集')).toMatch(/^#[0-9a-f]{6}$/i);
  });

  it('renders native inline SVG path with badged tint in OperatorIcon component', async () => {
    const container = document.createElement('div');
    const app = createApp(OperatorIcon, {
      type: 'Thresholding',
      category: '分割与区域',
      badged: true,
    });
    app.mount(container);
    await nextTick();

    const pathEl = container.querySelector('svg path');
    expect(pathEl).not.toBeNull();
    expect(pathEl?.getAttribute('d')).toBe(getOperatorIconPath('Thresholding', '分割与区域'));

    app.unmount();
  });
});
