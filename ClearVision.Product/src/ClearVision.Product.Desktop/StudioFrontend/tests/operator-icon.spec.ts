import { describe, it, expect } from 'vitest';
import { createApp, nextTick } from 'vue';
import {
  resolveCategoryVisualPreset,
  resolveNodeVisualPreset,
} from '@/lib/flowNodeVisuals';
import OperatorIcon from '@/components/ui/OperatorIcon.vue';

describe('OperatorIcon unified visual preset authority', () => {
  it('resolves distinct Lucide presets and refined accents for core operators and categories', () => {
    const acq = resolveNodeVisualPreset('ImageAcquisition', '采集');
    const thr = resolveNodeVisualPreset('Thresholding', '分割与区域');
    const match = resolveNodeVisualPreset('TemplateMatching', '匹配与定位');
    const ai = resolveNodeVisualPreset('DeepLearning', 'AI推理');

    expect(new Set([acq.icon, thr.icon, match.icon, ai.icon]).size).toBe(4);
    expect(new Set([acq.accent, thr.accent, match.accent, ai.accent]).size).toBe(4);
    expect(acq.accent).toMatch(/^var\(--cv-op-[a-z0-9-]+\)$/);

    const catAcq = resolveCategoryVisualPreset('采集');
    const catMeasure = resolveCategoryVisualPreset('测量');
    expect(catAcq.icon).not.toBe(catMeasure.icon);
    expect(catAcq.accent).not.toBe(catMeasure.accent);
  });

  it('renders unified linear Lucide SVG with badged tint matching flowNodeVisuals', async () => {
    const container = document.createElement('div');
    const app = createApp(OperatorIcon, {
      type: 'Thresholding',
      category: '分割与区域',
      badged: true,
    });
    app.mount(container);
    await nextTick();

    const badge = container.querySelector('span');
    const svg = container.querySelector('svg');
    expect(badge).not.toBeNull();
    expect(svg).not.toBeNull();
    expect(svg?.getAttribute('fill')).toBe('none');
    expect(svg?.getAttribute('stroke')).toBe('currentColor');

    app.unmount();
  });

  it('keeps custom SVG iconPath fallback when explicitly provided', async () => {
    const customPath = 'M4 4h16v16H4z';
    const container = document.createElement('div');
    const app = createApp(OperatorIcon, {
      type: 'CustomExtOp',
      iconPath: customPath,
      badged: true,
    });
    app.mount(container);
    await nextTick();

    const pathEl = container.querySelector('svg path');
    expect(pathEl?.getAttribute('d')).toBe(customPath);

    app.unmount();
  });
});
