import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { mount } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import NodePreviewPanel from '@/components/workspace/NodePreviewPanel.vue';
import UiDialog from '@/components/ui/UiDialog.vue';

const SRC_ROOT = resolve(import.meta.dirname, '../src');

function collectVueFiles(dir: string): string[] {
  const out: string[] = [];
  for (const name of readdirSync(dir)) {
    const full = join(dir, name);
    if (statSync(full).isDirectory()) out.push(...collectVueFiles(full));
    else if (name.endsWith('.vue')) out.push(full);
  }
  return out;
}

describe('Apple HIG Slice 2: Materials separation, unified overlays & inspector de-boxing', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
  });

  afterEach(() => {
    document.body.innerHTML = '';
  });

  it('enforces Liquid Glass strictly on floating controls with reduced-transparency fallback and clean content cards', () => {
    const tokens = readFileSync(join(SRC_ROOT, 'styles/tokens.css'), 'utf-8');
    const mainCss = readFileSync(join(SRC_ROOT, 'styles/main.css'), 'utf-8');

    expect(tokens).toContain('--cv-radius-panel: 12px');
    expect(tokens).toContain('--cv-z-overlay: 150');
    expect(tokens).toContain('--cv-z-modal-popover: 180');
    expect(mainCss).toContain('.cv-modal-backdrop');
    expect(mainCss).toContain('.cv-modal-surface');
    expect(mainCss).toContain('@media (prefers-reduced-transparency: reduce)');
    expect(mainCss).not.toMatch(/html\s*\{[^}]*font-size:\s*16px/);

    const contentCardBlock = mainCss.match(/\.cv-optical-glass-card\s*\{[^}]*\}/)?.[0] ?? '';
    const promptCardBlock = mainCss.match(/\.cv-ai-prompt-card\s*\{[^}]*\}/)?.[0] ?? '';
    expect(contentCardBlock).not.toContain('backdrop-filter');
    expect(promptCardBlock).not.toContain('backdrop-filter');
  });

  it('converges all DialogOverlay instances onto .cv-modal-backdrop and removes legacy rounded-[10px] modal shells', () => {
    const vueFiles = collectVueFiles(SRC_ROOT);
    const badOverlays: string[] = [];
    const legacyModalRadii: string[] = [];

    for (const file of vueFiles) {
      const content = readFileSync(file, 'utf-8');
      for (const line of content.split(/\r?\n/)) {
        if (line.includes('<DialogOverlay') && !line.includes('cv-modal-backdrop')) {
          badOverlays.push(`${file}: ${line.trim()}`);
        }
        if (line.includes('cv-dialog-anim') && line.includes('rounded-[10px]')) {
          legacyModalRadii.push(`${file}: ${line.trim()}`);
        }
      }
    }

    expect(badOverlays).toEqual([]);
    expect(legacyModalRadii).toEqual([]);
  });

  it('renders UiDialog with unified backdrop and surface classes', () => {
    const wrapper = mount(UiDialog, {
      props: { open: true, title: '测试弹窗', testId: 'slice2-dialog' },
      global: { stubs: { DialogPortal: { template: '<div><slot /></div>' } } },
    });

    expect(wrapper.find('.cv-modal-backdrop').exists()).toBe(true);
    expect(wrapper.get('[data-testid="slice2-dialog"]').classes()).toContain('cv-modal-surface');
    wrapper.unmount();
  });

  it('deduplicates preview status inside NodePreviewPanel module result section while keeping metrics intact', () => {
    const wrapper = mount(NodePreviewPanel, {
      props: {
        node: { id: 'n1', name: '阈值分割', type: 'Thresholding', parameters: [] },
        loading: false,
        pendingDebounce: false,
        stale: false,
        autoPreviewEnabled: true,
        costPolicy: { level: 'light', autoPreviewAllowed: true, reason: null, timeoutMs: 15000 },
        result: {
          success: true,
          projectId: 'p1',
          targetNodeId: 'n1',
          executionTimeMs: 12.4,
          outputData: { Count: 5 },
        },
        error: null,
        previewWarning: null,
        imageSourceKind: 'output',
        lastUpdatedAt: '15:30:00',
      },
    });

    expect(wrapper.get('[data-testid="preview-status-badge"]').text()).toContain('预览成功');
    const resultSection = wrapper.get('[data-testid="preview-module-result"]').text();
    expect(resultSection).not.toContain('预览成功');
    expect(resultSection).toContain('阈值分割');
    expect(resultSection).toContain('Count');
    wrapper.unmount();
  });
});
