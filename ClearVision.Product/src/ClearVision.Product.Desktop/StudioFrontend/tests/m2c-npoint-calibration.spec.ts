import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import NPointCalibrationWorkbench from '@/components/workspace/NPointCalibrationWorkbench.vue';
import { apiClient, ApiError } from '@/lib/apiClient';
import {
  NPOINT_WORKBENCH_FEATURE_FLAG, applyPointSequenceCommit, buildMappedPointSequence,
  extractUpstreamPointCandidates, generateNinePointTemplate, isNPointWorkbenchEnabled, parsePastedPointSamples,
} from '@/lib/npointCalibrationModel';
import { useWorkspaceStore } from '@/stores/workspace';
import type { NPointSample, NPointSaveAssetResponse, NPointSolveResponse } from '@/types/npointCalibration';
import type { FlowOperatorNode } from '@/types/studio';

let lastCanvasOpts: { onOverlayChanged?: (g: unknown, phase: string) => void } = {};
let lastPrimary = { selectedPointIndex: -1 };
const canvasSpies = { setEditable: vi.fn(), setGroup: vi.fn(), clearGroup: vi.fn(), destroy: vi.fn() };
vi.mock('@/engine/core/canvas/imageCanvas.js', () => ({
  default: class MockImageCanvas {
    canvas = document.createElement('canvas'); image: { width: number; height: number } | null = null;
    scale = 1; offset = { x: 0, y: 0 }; handleSize = 10;
    constructor(_id: string, opts: { onOverlayChanged?: (g: unknown, phase: string) => void } = {}) { lastCanvasOpts = opts; }
    loadImage() { this.image = { width: 400, height: 300 }; return Promise.resolve(this.image); }
    resize() {} fitToWindow() {} actualSize() {} resetView() {}
    getImageBounds() { return { width: 400, height: 300 }; }
    getPrimaryEditableOverlay() { return lastPrimary; }
    setEditableGeometry(g: unknown, opts?: unknown) { canvasSpies.setEditable(g, opts); return {}; }
    setOverlayGroup(id: string, items: unknown[]) { canvasSpies.setGroup(id, items); return items; }
    clearOverlayGroup(id: string) { canvasSpies.clearGroup(id); }
    getImagePointFromEvent() { return { x: 120, y: 80 }; }
    destroy() { canvasSpies.destroy(); }
  },
}));

const PROJECT_A = '11111111-1111-4111-8111-111111111111';
const PROJECT_B = '33333333-3333-4333-8333-333333333333';
const NODE_ID = '22222222-2222-4222-8222-222222222222';
const NPOINT_NODE: FlowOperatorNode = {
  id: NODE_ID, type: 'NPointCalibration', name: '九点标定',
  parameters: [{ name: 'CalibrationMode', value: 'Affine' }, { name: 'CalibrationUnit', value: 'mm' }, { name: 'PointPairs', value: JSON.stringify([{ ImageX: 10, ImageY: 20, WorldX: 1, WorldY: 2 }]) }],
};
const MOUNT_OPTS = { attachTo: document.body, global: { stubs: { DialogPortal: { template: '<div><slot /></div>' } } } };

const makeSolveRes = (accepted = true): NPointSolveResponse => ({
  sessionId: 'calibration-draft-1', projectId: PROJECT_A, targetNodeId: NODE_ID, mode: 'Affine', unit: 'mm',
  status: 'Solved', success: true, draftOnly: true, notSavedToProjectAssets: true,
  samples: [
    { sampleId: 's1', order: 1, pixelX: 10, pixelY: 20, worldX: 1, worldY: 2, source: 'Imported', enabled: true, valid: true, inlier: true, reprojectionX: 10.3, reprojectionY: 20.2, error: 0.36, note: '' },
    { sampleId: 's2', order: 2, pixelX: 110, pixelY: 20, worldX: 11, worldY: 2, source: 'Imported', enabled: true, valid: true, inlier: false, reprojectionX: 112.1, reprojectionY: 21.5, error: 2.58, note: '' },
  ],
  lastSolveResult: {
    success: true, transformModel: 'Affine', matrix: [[0.1, 0, 0], [0, 0.1, 0]],
    meanError: 0.42, maxError: 0.91, inlierMeanError: 0.36, inlierMaxError: 0.36,
    allSampleMeanError: 1.47, allSampleMaxError: 2.58, inlierCount: 3, totalSampleCount: 4, inlierRatio: 0.75,
    accepted, diagnostics: accepted ? [] : ['Reprojection error exceeds limit'],
  },
  candidateBundleJson: JSON.stringify({ calibrationVersion: 'v2', quality: { accepted } }),
  artifacts: [{ artifactId: 'art-solve-1', kind: 'calibrationSolveBundle', role: 'calibration-solve-provenance.v1' }],
  diagnostics: [],
});

function seedWorkspace(id = PROJECT_A, revision = 5) {
  const store = useWorkspaceStore();
  store.currentProject = { id, name: 'CalibProj', persistenceRevision: revision, flow: { operators: [], connections: [] } };
  store.persistenceRevision = revision; store.flowRevision = 2; store.dirty = false;
  return store;
}
function setFlag(value: unknown) {
  const win = window as unknown as { __CLEARVISION_STARTUP__?: { featureFlags?: Record<string, unknown> } };
  if (value === undefined) delete win.__CLEARVISION_STARTUP__;
  else win.__CLEARVISION_STARTUP__ = { featureFlags: { [NPOINT_WORKBENCH_FEATURE_FLAG]: value } };
}

describe('M2C-B NPointCalibration workbench', () => {
  beforeEach(() => {
    setActivePinia(createPinia()); vi.restoreAllMocks(); lastCanvasOpts = {}; lastPrimary = { selectedPointIndex: -1 };
    Object.values(canvasSpies).forEach((fn) => fn.mockClear()); setFlag(undefined);
    vi.stubGlobal('requestAnimationFrame', (cb: FrameRequestCallback) => { cb(0); return 1; });
    vi.stubGlobal('cancelAnimationFrame', vi.fn());
  });
  afterEach(() => { setFlag(undefined); vi.unstubAllGlobals(); });

  it('respects feature flag default/false/true and renders only for NPointCalibration nodes', () => {
    expect(isNPointWorkbenchEnabled()).toBe(true);
    setFlag(false); expect(isNPointWorkbenchEnabled()).toBe(false);
    const disabled = mount(NPointCalibrationWorkbench, { props: { node: NPOINT_NODE } });
    expect(disabled.find('[data-testid="npoint-workbench-card"]').exists()).toBe(false); disabled.unmount();
    setFlag(true);
    const other = mount(NPointCalibrationWorkbench, { props: { node: { id: 'th', type: 'Thresholding', parameters: [] } } });
    expect(other.find('[data-testid="npoint-workbench-card"]').exists()).toBe(false); other.unmount();
    const active = mount(NPointCalibrationWorkbench, { props: { node: NPOINT_NODE } });
    expect(active.find('[data-testid="npoint-workbench-card"]').exists()).toBe(true); active.unmount();
  });

  it('handles 9-point template, CSV/JSON paste, upstream extraction, and lossless pointSequence commits', () => {
    const grid = generateNinePointTemplate({ width: 101, height: 201 });
    expect(grid).toHaveLength(9);
    expect(grid[0]).toMatchObject({ pixelX: 20, pixelY: 40, worldX: null, source: 'Template' });
    expect(parsePastedPointSamples('pixelX,pixelY,worldX,worldY\n10,20,1.5,2.5\n30,40,3.5,4.5')[1]).toMatchObject({ pixelX: 30, worldY: 4.5 });
    expect(parsePastedPointSamples(JSON.stringify([{ ImageX: 50, ImageY: 60, WorldX: 5, WorldY: 6 }]))[0]).toMatchObject({ pixelX: 50, worldY: 6 });
    expect(extractUpstreamPointCandidates({ Points: [{ x: 15, y: 25 }], Circles: [{ center: { X: 500, Y: 80 } }] }, { width: 400, height: 300 }))
      .toEqual([{ pixelX: 15, pixelY: 25, source: 'UpstreamPoint' }, { pixelX: 399, pixelY: 80, source: 'UpstreamCircleCenter' }]);

    const rows: NPointSample[] = [
      { sampleId: 'a', order: 1, pixelX: 10, pixelY: 20, worldX: 1, worldY: 2, source: 'Imported', enabled: true, note: '' },
      { sampleId: 'empty', order: 2, pixelX: null, pixelY: null, worldX: 9, worldY: 9, source: 'Imported', enabled: true, note: '' },
      { sampleId: 'b', order: 3, pixelX: 30, pixelY: 40, worldX: 3, worldY: 4, source: 'Imported', enabled: true, note: '' },
    ];
    const { geometry, mappedIndices } = buildMappedPointSequence(rows);
    expect(mappedIndices).toEqual([0, 2]);
    expect(applyPointSequenceCommit(rows, mappedIndices, geometry.points, [...geometry.points], 1).changed).toBe(false);
    const dragged = applyPointSequenceCommit(rows, mappedIndices, geometry.points, [{ ...geometry.points[0]!, x: 15 }, geometry.points[1]!], 0);
    expect(dragged.samples[0]).toMatchObject({ pixelX: 15, worldX: 1 });
    expect(dragged.samples[1]).toMatchObject({ pixelX: null, pixelY: null, worldX: 9 });
    expect(applyPointSequenceCommit(rows, mappedIndices, geometry.points, [geometry.points[1]!], 0).samples.map((s) => `${s.sampleId}:${s.worldX}`)).toEqual(['empty:9', 'b:3']);
    expect(applyPointSequenceCommit(rows, mappedIndices, geometry.points, [geometry.points[1]!, geometry.points[0]!], 1).samples.map((s) => `${s.sampleId}:${s.worldX}`)).toEqual(['b:3', 'empty:9', 'a:1']);
  });

  it('solves draft, preserves solve state on no-op point click, draws overlays, and exports JSON', async () => {
    const store = seedWorkspace(PROJECT_A, 5);
    const postSpy = vi.spyOn(apiClient, 'post').mockResolvedValue(makeSolveRes(true));
    const createUrl = vi.fn(() => 'blob:candidate'); const revokeUrl = vi.fn();
    Object.assign(URL, { createObjectURL: createUrl, revokeObjectURL: revokeUrl });
    const clickSpy = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => {});

    const wrapper = mount(NPointCalibrationWorkbench, { ...MOUNT_OPTS, props: { node: NPOINT_NODE, projectId: PROJECT_A, sourceImageBase64: 'iVBORw0KGgo=' } });
    await wrapper.get('[data-testid="btn-open-npoint-workbench"]').trigger('click'); await flushPromises();
    await wrapper.get('[data-testid="btn-npoint-solve"]').trigger('click'); await flushPromises();

    expect(postSpy.mock.calls[0]?.[0]).toBe('/calibration/npoint-draft/solve');
    expect(postSpy.mock.calls[0]?.[1]).toMatchObject({ projectId: PROJECT_A, targetNodeId: NODE_ID, debugSessionId: store.debugSessionId, flowRevision: 2, mode: 'Affine', unit: 'mm' });
    expect(wrapper.get('[data-testid="npoint-solve-metrics"]').text()).toMatch(/Accepted.*0\.42/s);
    expect(wrapper.get('[data-testid="npoint-row-inlier-0"]').text()).toBe('内点');
    expect(wrapper.get('[data-testid="npoint-row-inlier-1"]').text()).toBe('外点');
    expect(wrapper.get('[data-testid="npoint-row-error-0"]').text()).toBe('0.36');
    expect(canvasSpies.setGroup).toHaveBeenCalledWith('calibration-draft-result', expect.arrayContaining([expect.objectContaining({ type: 'point', x: 10.3, y: 20.2 })]));

    lastPrimary.selectedPointIndex = 1;
    lastCanvasOpts.onOverlayChanged?.({ kind: 'pointSequence', points: [{ x: 10, y: 20, worldX: 1, worldY: 2, enabled: true }, { x: 110, y: 20, worldX: 11, worldY: 2, enabled: true }] }, 'commit');
    await flushPromises();
    expect(wrapper.get('[data-testid="btn-npoint-formal-save"]').attributes('disabled')).toBeUndefined();

    await wrapper.get('[data-testid="btn-npoint-export"]').trigger('click');
    expect(createUrl).toHaveBeenCalled(); expect(clickSpy).toHaveBeenCalled(); expect(revokeUrl).toHaveBeenCalledWith('blob:candidate');
    wrapper.unmount(); expect(canvasSpies.destroy).toHaveBeenCalled();
  });

  it('enforces Formal Save gates, prevents cross-project pollution, syncs revision cleanly, and shows 409/422', async () => {
    const store = seedWorkspace(PROJECT_A, 5);
    const savedRes: NPointSaveAssetResponse = {
      projectId: PROJECT_A, persistenceRevision: 6, assetsHash: 'sha256:abc',
      asset: { assetId: 'calib-line-1', projectRevision: 6 }, assets: { schemaVersion: 1, calibrationAssets: [{ assetId: 'calib-line-1' }] },
    };
    let resolveInFlight!: (v: NPointSaveAssetResponse) => void;
    const postSpy = vi.spyOn(apiClient, 'post')
      .mockResolvedValueOnce(makeSolveRes(false)).mockResolvedValueOnce(makeSolveRes(true)).mockResolvedValueOnce(savedRes)
      .mockRejectedValueOnce(new ApiError('Project is currently running.', { status: 409, code: 'GV031' }))
      .mockRejectedValueOnce(new ApiError('Revision mismatch', { status: 409, code: 'PSV011' }))
      .mockRejectedValueOnce(new ApiError('Calibration quality not accepted', { status: 422, code: 'validation-error' }))
      .mockImplementationOnce(() => new Promise((r) => { resolveInFlight = r; }));

    const wrapper = mount(NPointCalibrationWorkbench, { ...MOUNT_OPTS, props: { node: NPOINT_NODE, projectId: PROJECT_A, readOnly: false } });
    await wrapper.get('[data-testid="btn-open-npoint-workbench"]').trigger('click');
    await wrapper.get('[data-testid="btn-npoint-solve"]').trigger('click'); await flushPromises();
    expect(wrapper.get('[data-testid="btn-npoint-formal-save"]').attributes('disabled')).toBeDefined();

    await wrapper.get('[data-testid="btn-npoint-solve"]').trigger('click'); await flushPromises();
    await wrapper.setProps({ readOnly: true }); expect(wrapper.get('[data-testid="btn-npoint-formal-save"]').attributes('disabled')).toBeDefined();
    await wrapper.setProps({ readOnly: false });

    await wrapper.get('[data-testid="npoint-asset-id-input"]').setValue('calib-line-1');
    await wrapper.get('[data-testid="btn-npoint-formal-save"]').trigger('click'); await flushPromises();
    expect(postSpy.mock.calls[2]).toEqual([
      `/projects/${PROJECT_A}/calibration-assets/from-draft`,
      expect.objectContaining({ expectedPersistenceRevision: 5, assetId: 'calib-line-1', targetNodeId: NODE_ID, solveArtifactId: 'art-solve-1' }),
      undefined,
    ]);
    expect(store.persistenceRevision).toBe(6); expect(store.currentProject?.assets?.calibrationAssets).toHaveLength(1);
    expect(store.dirty).toBe(false); expect(wrapper.emitted('saved')?.[0]?.[0]).toEqual(savedRes);
    expect(wrapper.emitted('update-parameters')).toBeUndefined();

    for (const expected of ['运行检测中', '版本冲突', 'Calibration quality']) {
      await wrapper.get('[data-testid="btn-npoint-formal-save"]').trigger('click'); await flushPromises();
      expect(wrapper.get('[data-testid="npoint-save-error"]').text()).toContain(expected);
    }

    await wrapper.get('[data-testid="btn-npoint-formal-save"]').trigger('click');
    seedWorkspace(PROJECT_B, 1); await wrapper.setProps({ projectId: PROJECT_B });
    resolveInFlight({ ...savedRes, persistenceRevision: 7 }); await flushPromises();
    expect(store.currentProject?.id).toBe(PROJECT_B); expect(store.persistenceRevision).toBe(1);
    expect(store.currentProject?.assets).toBeUndefined();
    wrapper.unmount();
  });
});
