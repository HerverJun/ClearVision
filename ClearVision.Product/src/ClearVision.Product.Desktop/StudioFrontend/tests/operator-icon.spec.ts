import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { describe, it, expect } from 'vitest';
import { createApp, nextTick } from 'vue';
import {
  resolveCategoryVisualPreset,
  resolveNodeVisualPreset,
} from '@/lib/flowNodeVisuals';
import {
  CATEGORY_ICON_REGISTRY,
  OPERATOR_ICON_REGISTRY,
  OPERATOR_ICON_TYPE_ALIASES,
  resolveCanonicalOperatorIconKey,
  resolveOperatorIconDef,
  type OperatorSvgIconDef,
} from '@/lib/operatorIcons';
import OperatorIcon from '@/components/ui/OperatorIcon.vue';

interface CatalogJson {
  totalCount: number;
  operators: Array<{ id: string; category: string }>;
}

const CATALOG_PATH = resolve(__dirname, '../../../../../docs/operators/catalog.json');
const catalog: CatalogJson = JSON.parse(readFileSync(CATALOG_PATH, 'utf-8'));

function iconFingerprint(def: OperatorSvgIconDef): string {
  return JSON.stringify(def);
}

function assertValidDuotoneSvg(name: string, def: OperatorSvgIconDef): void {
  expect(def.length, `${name} should contain at least 3 primitives`).toBeGreaterThanOrEqual(3);
  const hasPrimary = def.some((el) => (el.role ?? 'primary') === 'primary');
  const hasTint = def.some((el) => el.role === 'tint' || el.fillOpacity !== undefined);
  expect(hasPrimary, `${name} should have a primary stroke layer`).toBe(true);
  expect(hasTint, `${name} should have a duotone tint fill layer`).toBe(true);

  for (const el of def) {
    if (el.d !== undefined) {
      expect(el.d.trim().length, `${name} path d must be non-empty`).toBeGreaterThan(0);
      expect(el.d, `${name} path d must not contain NaN`).not.toContain('NaN');
    }
    for (const coord of [el.x, el.y, el.cx, el.cy, el.x1, el.y1, el.x2, el.y2]) {
      if (coord !== undefined) {
        expect(Number.isFinite(coord), `${name} coordinate must be finite`).toBe(true);
        expect(coord, `${name} coordinate out of [0,24]: ${coord}`).toBeGreaterThanOrEqual(0);
        expect(coord, `${name} coordinate out of [0,24]: ${coord}`).toBeLessThanOrEqual(24);
      }
    }
    if (el.x !== undefined && el.width !== undefined) {
      expect(el.x + el.width, `${name} rect right edge out of bounds`).toBeLessThanOrEqual(24);
    }
    if (el.y !== undefined && el.height !== undefined) {
      expect(el.y + el.height, `${name} rect bottom edge out of bounds`).toBeLessThanOrEqual(24);
    }
    if (el.cx !== undefined && el.r !== undefined) {
      expect(el.cx - el.r, `${name} circle left edge out of bounds`).toBeGreaterThanOrEqual(0);
      expect(el.cx + el.r, `${name} circle right edge out of bounds`).toBeLessThanOrEqual(24);
    }
    if (el.cy !== undefined && el.r !== undefined) {
      expect(el.cy - el.r, `${name} circle top edge out of bounds`).toBeGreaterThanOrEqual(0);
      expect(el.cy + el.r, `${name} circle bottom edge out of bounds`).toBeLessThanOrEqual(24);
    }
  }
}

describe('OperatorIcon duotone SVG authority & catalog coverage', () => {
  it('covers 100% of catalog operators with unique, valid duotone SVG definitions', () => {
    const missing: string[] = [];
    const fingerprints = new Map<string, string>();
    const duplicates: string[] = [];

    for (const op of catalog.operators) {
      const def = OPERATOR_ICON_REGISTRY[op.id];
      if (!def) {
        missing.push(op.id);
        continue;
      }
      assertValidDuotoneSvg(op.id, def);
      const fp = iconFingerprint(def);
      const prev = fingerprints.get(fp);
      if (prev) {
        duplicates.push(`${op.id} === ${prev}`);
      } else {
        fingerprints.set(fp, op.id);
      }
    }

    expect(missing).toEqual([]);
    expect(duplicates).toEqual([]);
    expect(Object.keys(OPERATOR_ICON_REGISTRY).length).toBe(catalog.operators.length);
  });

  it('covers all catalog categories with distinct duotone SVG icons and valid aliases', () => {
    const categories = Array.from(new Set(catalog.operators.map((op) => op.category)));
    const catFingerprints = new Set<string>();

    for (const cat of categories) {
      const def = CATEGORY_ICON_REGISTRY[cat];
      expect(def, `missing category icon: ${cat}`).toBeDefined();
      assertValidDuotoneSvg(`category:${cat}`, def);
      catFingerprints.add(iconFingerprint(def));
    }
    expect(catFingerprints.size).toBe(categories.length);

    for (const [alias, target] of Object.entries(OPERATOR_ICON_TYPE_ALIASES)) {
      expect(OPERATOR_ICON_REGISTRY[target], `alias ${alias} -> unknown ${target}`).toBeDefined();
      expect(resolveCanonicalOperatorIconKey(alias)).toBe(target);
    }
    expect(resolveOperatorIconDef('Preprocessing')).toBe(OPERATOR_ICON_REGISTRY.Filtering);
    expect(resolveOperatorIconDef('adaptive-threshold')).toBe(OPERATOR_ICON_REGISTRY.AdaptiveThreshold);
  });

  it('keeps distinct semantic presets and unique svgIcons across operators in the same category', () => {
    const crop = resolveNodeVisualPreset('ImageCrop', '图像预处理');
    const rotate = resolveNodeVisualPreset('ImageRotate', '图像预处理');
    const caliper = resolveNodeVisualPreset('CaliperTool', '测量');
    const width = resolveNodeVisualPreset('WidthMeasurement', '测量');

    expect(crop.svgIcon).not.toBe(rotate.svgIcon);
    expect(caliper.svgIcon).not.toBe(width.svgIcon);
    expect(crop.accent).toMatch(/^var\(--cv-op-[a-z0-9-]+\)$/);

    const catAcq = resolveCategoryVisualPreset('采集');
    const catMeasure = resolveCategoryVisualPreset('测量');
    expect(catAcq.svgIcon).not.toBe(catMeasure.svgIcon);
    expect(catAcq.accent).not.toBe(catMeasure.accent);
  });

  it('renders duotone SVG layers with badged tint, monochrome disabled state, and custom iconPath fallback', async () => {
    const container = document.createElement('div');
    const app = createApp(OperatorIcon, {
      type: 'Thresholding',
      category: '分割与区域',
      badged: true,
    });
    app.mount(container);
    await nextTick();

    const svg = container.querySelector('svg');
    expect(svg?.getAttribute('viewBox')).toBe('0 0 24 24');
    expect(svg?.getAttribute('stroke-linecap')).toBe('round');
    expect(svg?.querySelector('[fill-opacity]')).not.toBeNull();
    expect(svg?.querySelector('[stroke="currentColor"]')).not.toBeNull();
    app.unmount();

    const monoBox = document.createElement('div');
    const monoApp = createApp(OperatorIcon, {
      type: 'CaliperTool',
      category: '测量',
      badged: true,
      monochrome: true,
    });
    monoApp.mount(monoBox);
    await nextTick();
    expect(monoBox.querySelector('span')?.getAttribute('style')).toContain('var(--cv-fg-subtle)');
    monoApp.unmount();

    const customPath = 'M4 4h16v16H4z';
    const extBox = document.createElement('div');
    const extApp = createApp(OperatorIcon, {
      type: 'CustomExtOp',
      iconPath: customPath,
      badged: true,
    });
    extApp.mount(extBox);
    await nextTick();
    expect(extBox.querySelector('svg path')?.getAttribute('d')).toBe(customPath);
    extApp.unmount();
  });
});
