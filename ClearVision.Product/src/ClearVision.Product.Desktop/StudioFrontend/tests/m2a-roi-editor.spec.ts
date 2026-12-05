import { describe, it, expect } from 'vitest';
import {
  CALIPER_READONLY_MESSAGE,
  buildRoiClearPatch,
  buildRoiCommitPatch,
  normalizeBase64ImageSrc,
  resolveNodeRoiState,
} from '@/lib/roiEditorModel';
import type { FlowOperatorNode } from '@/types/studio';

function makeNode(type: string, params: Record<string, unknown>, id = `node-${type}`): FlowOperatorNode {
  return {
    id,
    type,
    name: type,
    parameters: Object.entries(params).map(([name, value]) => ({ name, value })),
  };
}

describe('M2-A ROI editor model & parameter commit contract', () => {
  it('supports RoiManager Rectangle / Circle / Polygon geometry extraction and commit patches', () => {
    const rectNode = makeNode('RoiManager', { Shape: 'Rectangle', X: 12, Y: 24, Width: 160, Height: 90 });
    const rectState = resolveNodeRoiState(rectNode);
    expect(rectState.supported).toBe(true);
    expect(rectState.editable).toBe(true);
    expect(rectState.shape).toBe('Rectangle');
    expect(rectState.geometry).toEqual({ kind: 'rectangle', x: 12, y: 24, width: 160, height: 90 });
    expect(buildRoiCommitPatch(rectState.geometry, rectState.config, 'dragging')).toBeNull();
    expect(buildRoiCommitPatch(rectState.geometry, rectState.config, 'cancel')).toBeNull();
    expect(
      buildRoiCommitPatch({ kind: 'rectangle', x: 30.4, y: 40.6, width: 120.2, height: 80.7 }, rectState.config, 'commit')
    ).toEqual({ X: 30, Y: 41, Width: 120, Height: 81 });

    const circleNode = makeNode('RoiManager', { Shape: 'Circle', CenterX: 150, CenterY: 120, Radius: 48 });
    const circleState = resolveNodeRoiState(circleNode);
    expect(circleState.editable).toBe(true);
    expect(circleState.geometry).toEqual({ kind: 'circle', centerX: 150, centerY: 120, radius: 48 });
    expect(
      buildRoiCommitPatch({ kind: 'circle', centerX: 155.2, centerY: 118.8, radius: 52.4 }, circleState.config, 'commit')
    ).toEqual({ CenterX: 155, CenterY: 119, Radius: 52 });

    const polyPoints = '[[10,10],[110,10],[90,80],[20,70]]';
    const polyNode = makeNode('RoiManager', { Shape: 'Polygon', PolygonPoints: polyPoints });
    const polyState = resolveNodeRoiState(polyNode, null, { bounds: { width: 320, height: 240 } });
    expect(polyState.editable).toBe(true);
    expect(polyState.geometry).toEqual({
      kind: 'polygon',
      points: [
        { x: 10, y: 10 },
        { x: 110, y: 10 },
        { x: 90, y: 80 },
        { x: 20, y: 70 },
      ],
    });
    expect(buildRoiCommitPatch(polyState.geometry, polyState.config, 'commit')).toEqual({
      PolygonPoints: polyPoints,
    });
    expect(
      buildRoiCommitPatch({ kind: 'polygon', points: [{ x: 1, y: 1 }, { x: 2, y: 2 }] }, polyState.config, 'commit')
    ).toBeNull();

    const fallbackPoly = resolveNodeRoiState(
      makeNode('RoiManager', { Shape: 'Polygon', PolygonPoints: 'invalid-json' }),
      null,
      { bounds: { width: 200, height: 100 } }
    );
    expect(fallbackPoly.geometry?.kind).toBe('polygon');
    expect(fallbackPoly.geometry?.kind === 'polygon' && fallbackPoly.geometry.points.length).toBe(4);
  });

  it('supports TemplateMatching UseRoi toggle, commitValues merge and clear ROI patch', () => {
    const disabledNode = makeNode('TemplateMatching', {
      UseRoi: false, RoiX: 0, RoiY: 0, RoiWidth: 0, RoiHeight: 0,
    });
    const disabledState = resolveNodeRoiState(disabledNode);
    expect(disabledState.supported).toBe(true);
    expect(disabledState.editable).toBe(true);
    expect(disabledState.canClear).toBe(true);
    expect(disabledState.geometry).toBeNull();

    const commitPatch = buildRoiCommitPatch(
      { kind: 'rectangle', x: 50, y: 60, width: 140, height: 100 },
      disabledState.config,
      'commit'
    );
    expect(commitPatch).toEqual({
      UseRoi: true, RoiX: 50, RoiY: 60, RoiWidth: 140, RoiHeight: 100,
    });

    const enabledNode = makeNode('TemplateMatching', {
      UseRoi: true, RoiX: 50, RoiY: 60, RoiWidth: 140, RoiHeight: 100,
    });
    const enabledState = resolveNodeRoiState(enabledNode);
    expect(enabledState.geometry).toEqual({ kind: 'rectangle', x: 50, y: 60, width: 140, height: 100 });
    expect(buildRoiClearPatch(enabledState.config)).toEqual({
      UseRoi: false, RoiX: 0, RoiY: 0, RoiWidth: 0, RoiHeight: 0,
    });
  });

  it('distinguishes BoxFilter FilterMode=Region vs non-Region', () => {
    const regionNode = makeNode('BoxFilter', {
      FilterMode: 'Region', RegionX: 15, RegionY: 25, RegionW: 200, RegionH: 150,
    });
    const regionState = resolveNodeRoiState(regionNode);
    expect(regionState.supported).toBe(true);
    expect(regionState.editable).toBe(true);
    expect(regionState.geometry).toEqual({ kind: 'rectangle', x: 15, y: 25, width: 200, height: 150 });
    expect(buildRoiCommitPatch(regionState.geometry, regionState.config, 'commit')).toEqual({
      RegionX: 15, RegionY: 25, RegionW: 200, RegionH: 150,
    });

    const areaNode = makeNode('BoxFilter', { FilterMode: 'Area', MinArea: 100 });
    const areaState = resolveNodeRoiState(areaNode);
    expect(areaState.supported).toBe(true);
    expect(areaState.editable).toBe(false);
    expect(areaState.geometry).toBeNull();
    expect(areaState.readonlyMessage).toContain('Region');
    expect(buildRoiCommitPatch({ kind: 'rectangle', x: 1, y: 1, width: 10, height: 10 }, areaState.config, 'commit')).toBeNull();
  });

  it('supports PolarUnwrap Annulus / Arc and validates radius constraints', () => {
    const arcNode = makeNode('PolarUnwrap', {
      CenterX: 160, CenterY: 120, InnerRadius: 20, OuterRadius: 80, StartAngle: 30, EndAngle: 150,
    });
    const arcState = resolveNodeRoiState(arcNode);
    expect(arcState.supported).toBe(true);
    expect(arcState.editable).toBe(true);
    expect(arcState.shape).toBe('Arc');
    expect(arcState.geometry).toMatchObject({
      kind: 'arc', centerX: 160, centerY: 120, innerRadius: 20, outerRadius: 80, startAngle: 30, endAngle: 150,
    });
    expect(buildRoiCommitPatch(arcState.geometry, arcState.config, 'commit')).toEqual({
      CenterX: 160, CenterY: 120, InnerRadius: 20, OuterRadius: 80, StartAngle: 30, EndAngle: 150,
    });

    const annulusNode = makeNode('PolarUnwrap', {
      CenterX: 100, CenterY: 100, InnerRadius: 10, OuterRadius: 60, StartAngle: 0, EndAngle: 360,
    });
    expect(resolveNodeRoiState(annulusNode).shape).toBe('Annulus');

    const invalidPolar = resolveNodeRoiState(
      makeNode('PolarUnwrap', { CenterX: 50, CenterY: 50, InnerRadius: 60, OuterRadius: 40 })
    );
    expect(invalidPolar.supported).toBe(true);
    expect(invalidPolar.editable).toBe(false);
  });

  it('supports CircleMeasurement CaliperFitV2 and rejects non-CaliperFitV2 methods', () => {
    const v2Node = makeNode('CircleMeasurement', {
      Method: 'CaliperFitV2', SearchCenterMode: 'ImageCenter',
      SearchCenterX: 0, SearchCenterY: 0, MinRadius: 20, NominalRadius: 40, MaxRadius: 60,
    });
    const v2State = resolveNodeRoiState(v2Node, null, {
      bounds: { width: 201, height: 101 },
      circleSearchV2ToolEnabled: true,
    });
    expect(v2State.supported).toBe(true);
    expect(v2State.editable).toBe(true);
    expect(v2State.shape).toBe('CircleSearchV2');
    expect(v2State.geometry).toEqual({
      kind: 'circleSearchV2', searchCenterMode: 'ImageCenter',
      centerX: 100, centerY: 50, minRadius: 20, nominalRadius: 40, maxRadius: 60,
    });
    expect(buildRoiCommitPatch(v2State.geometry, v2State.config, 'commit')).toEqual({
      SearchCenterMode: 'Explicit', SearchCenterX: 100, SearchCenterY: 50,
      MinRadius: 20, NominalRadius: 40, MaxRadius: 60,
    });

    const houghState = resolveNodeRoiState(makeNode('CircleMeasurement', { Method: 'HoughCircle' }));
    expect(houghState.supported).toBe(false);
    expect(houghState.editable).toBe(false);
  });

  it('returns read-only notice for CaliperTool without auto-wiring patches and excludes NPointCalibration', () => {
    const caliperState = resolveNodeRoiState(makeNode('CaliperTool', { MeasureMode: 'EdgePair' }));
    expect(caliperState.supported).toBe(true);
    expect(caliperState.editable).toBe(false);
    expect(caliperState.isCaliperReadOnly).toBe(true);
    expect(caliperState.readonlyMessage).toBe(CALIPER_READONLY_MESSAGE);
    expect(
      buildRoiCommitPatch({ kind: 'rectangle', x: 10, y: 10, width: 50, height: 50 }, caliperState.config, 'commit')
    ).toBeNull();
    expect(buildRoiClearPatch(caliperState.config)).toBeNull();

    const npointState = resolveNodeRoiState(makeNode('NPointCalibration', { PointPairs: '[]' }));
    expect(npointState.supported).toBe(false);
    expect(normalizeBase64ImageSrc('iVBORw0KGgo=')).toBe('data:image/png;base64,iVBORw0KGgo=');
    expect(normalizeBase64ImageSrc('data:image/jpeg;base64,abc')).toBe('data:image/jpeg;base64,abc');
    expect(normalizeBase64ImageSrc('  ')).toBeNull();
  });
});
