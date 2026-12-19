import { describe, expect, it } from 'vitest';
import {
  buildResultCardsFromOutputData,
  inferPortDataType,
  normalizeAnalysisCard,
  renderPortDataTypeValue,
  summarizeResultField,
} from '@/engine/features/results/portDataTypeRenderer.mjs';
import {
  collectEffectiveRequiredParameterErrors,
  getOperatorOutputAvailabilityStates,
  getOperatorParameterValue,
  getOutputAvailabilityState,
  getParameterEffectiveState,
  isEmptyParameterValue,
  isPendingParameterSentinel,
} from '@/engine/shared/parameterDependencyRules.js';

function makeImageAcquisition(parameters: Record<string, unknown>[]) {
  return {
    type: 'ImageAcquisition',
    parameterConstraints: [
      {
        parameter: 'CameraId',
        requiredPolicy: 'optional',
        requiredWhen: { all: [{ parameter: 'SourceType', comparison: 'equals', value: 'Camera' }] },
        disabledWhen: { all: [{ parameter: 'SourceType', comparison: 'equals', value: 'File' }] },
        atLeastOneGroup: 'image-camera-source',
      },
      { parameter: 'CameraBindingId', requiredPolicy: 'optional', aliasFor: 'CameraId', deprecated: true },
      { parameter: 'cameraId', requiredPolicy: 'optional', aliasFor: 'CameraId', deprecated: true },
    ],
    parameters,
  };
}

describe('Shared @legacy底座: portDataTypeRenderer & parameterDependencyRules', () => {
  it('infers scalar/geometry port types and renders bounded detection payloads safely', () => {
    expect(inferPortDataType('Score', 0.984)).toBe('Float');
    expect(inferPortDataType('Count', 3)).toBe('Integer');
    expect(inferPortDataType('IsOk', true)).toBe('Boolean');
    expect(inferPortDataType('Center', { x: 10, y: 20 })).toBe('Point');
    expect(inferPortDataType('Box', { x: 1, y: 2, width: 30, height: 40 })).toBe('Rectangle');
    expect(inferPortDataType('Circle', { centerX: 4, centerY: 5, radius: 6 })).toBe('CircleData');
    expect(inferPortDataType('Line', { startX: 1, startY: 2, endX: 3, endY: 4 })).toBe('LineData');

    const truncatedValue = {
      Detections: {
        items: [
          { label: 'Wire_Red', confidence: 0.931, box: { x: 1, y: 2, width: 3, height: 4 } },
          { className: 'Wire_Black', score: 88.2 },
        ],
        __truncated: true,
        __shownCount: 2,
        __limit: 2,
        __totalCount: 300,
      },
      Count: 300,
    };
    const html = renderPortDataTypeValue({ key: 'Detections', value: truncatedValue, dataType: 'DetectionList' });
    expect(html).toMatch(/Wire_Red/);
    expect(html).toMatch(/Wire_Black/);
    expect(summarizeResultField({ key: 'Detections', value: truncatedValue, dataType: 'DetectionList' })).toBe('2 detections');

    const longText = 'A'.repeat(320);
    const textHtml = renderPortDataTypeValue({ key: 'Text', value: longText });
    expect(textHtml).not.toContain(longText);
    expect(summarizeResultField({ key: 'Text', value: longText })).toMatch(/\.\.\.$/);
  });

  it('filters base64 image payloads from result cards and preserves Info status without OK badge', () => {
    const cards = buildResultCardsFromOutputData({
      outputImageBase64: 'A'.repeat(180),
      PreviewImage: 'B'.repeat(180),
      OutputImage: 'data:image/png;base64,abc',
      Width: 42,
      IsOk: false,
      Detections: [{ label: 'Scratch' }],
    }, { status: 'NG' });
    const keys = cards.flatMap((c) => c.fields).map((f) => f.key);
    expect(keys).toContain('Width');
    expect(keys).not.toContain('OutputImage');
    expect(keys).not.toContain('outputImageBase64');
    expect(keys).not.toContain('PreviewImage');

    const normalizedInfoCard = normalizeAnalysisCard({
      id: 'box-filter-card',
      category: 'detection',
      title: 'BoxFilter Candidates',
      status: 'Info',
      fields: [{ key: 'Detections', label: 'Candidates', value: [{ label: 'wire_black', confidence: 0.04 }], dataType: 'DetectionList' }],
    });
    expect(normalizedInfoCard.status).toBe('Info');
    expect(normalizedInfoCard.status).not.toBe('OK');
  });

  it('distinguishes <pending-...> sentinels from business values and prioritizes canonical parameters over aliases', () => {
    for (const v of ['<pending>', '<pending-camera-binding>', ' <PENDING-model-resource> ']) {
      expect(isPendingParameterSentinel(v)).toBe(true);
      expect(isEmptyParameterValue(v)).toBe(true);
    }
    for (const v of ['<pending-camera binding>', 'todo-line-camera', 'customer-todo-approved']) {
      expect(isPendingParameterSentinel(v)).toBe(false);
      expect(isEmptyParameterValue(v)).toBe(false);
    }

    const aliasOnly = makeImageAcquisition([
      { name: 'SourceType', value: 'Camera', defaultValue: 'File' },
      { name: 'CameraBindingId', value: 'binding-camera' },
    ]);
    expect(getOperatorParameterValue(aliasOnly, 'CameraId')).toBe('binding-camera');

    const canonicalEmpty = makeImageAcquisition([
      { name: 'SourceType', value: 'Camera', defaultValue: 'File' },
      { name: 'CameraId', value: '', defaultValue: '' },
      { name: 'CameraBindingId', value: 'binding-camera' },
    ]);
    expect(getOperatorParameterValue(canonicalEmpty, 'CameraId')).toBe('');

    const pendingOp = makeImageAcquisition([
      { name: 'SourceType', value: 'Camera', defaultValue: 'File' },
      { name: 'CameraId', value: '<pending-camera-binding>', defaultValue: '' },
    ]);
    expect(collectEffectiveRequiredParameterErrors(pendingOp)).toHaveLength(1);

    const todoOp = makeImageAcquisition([
      { name: 'SourceType', value: 'Camera', defaultValue: 'File' },
      { name: 'CameraId', value: 'todo-line-camera', defaultValue: '' },
    ]);
    expect(collectEffectiveRequiredParameterErrors(todoOp)).toEqual([]);
  });

  it('evaluates conditional visible/ignored/disabled parameter states and output availability rules', () => {
    const modeOp = {
      type: 'ModeAware',
      parameterConstraints: [
        {
          parameter: 'AdvancedValue',
          requiredPolicy: 'required',
          visibleWhen: { all: [{ parameter: 'Mode', comparison: 'equals', value: 'Advanced' }] },
          ignoredWhen: { all: [{ parameter: 'Mode', comparison: 'not-equals', value: 'Advanced' }] },
        },
      ],
      parameters: [
        { name: 'Mode', value: 'Basic', defaultValue: 'Basic' },
        { name: 'AdvancedValue', value: '', defaultValue: '' },
      ],
    };

    const basic = getParameterEffectiveState(modeOp, 'AdvancedValue');
    expect([basic.effectiveVisible, basic.effectiveIgnored, basic.effectiveDisabled, basic.effectiveRequired])
      .toEqual([false, true, true, false]);
    expect(collectEffectiveRequiredParameterErrors(modeOp)).toEqual([]);

    modeOp.parameters[0]!.value = 'Advanced';
    const adv = getParameterEffectiveState(modeOp, 'AdvancedValue');
    expect([adv.effectiveVisible, adv.effectiveIgnored, adv.effectiveRequired]).toEqual([true, false, true]);
    expect(collectEffectiveRequiredParameterErrors(modeOp)).toHaveLength(1);

    const measureOp = {
      type: 'Measurement',
      parameters: [{ name: 'MeasureType', defaultValue: 'PointToPoint' }],
      outputPorts: [{ name: 'Distance' }, { name: 'Angle' }, { name: 'Image' }],
      outputAvailabilityRules: [
        { output: 'Distance', availableWhen: { any: [{ parameter: 'MeasureType', comparison: 'equals', value: 'PointToPoint' }] } },
        { output: 'Angle', availableWhen: { any: [{ parameter: 'MeasureType', comparison: 'equals', value: 'ThreePointAngle' }] } },
      ],
    };
    const states = getOperatorOutputAvailabilityStates(measureOp);
    expect(states.get('distance')?.isAvailable).toBe(true);
    expect(states.get('angle')?.isAvailable).toBe(false);
    expect(states.get('image')?.isGuaranteed).toBe(true);

    (measureOp.parameters[0] as Record<string, unknown>).value = 'ThreePointAngle';
    expect(getOutputAvailabilityState(measureOp, 'Distance').isAvailable).toBe(false);
    expect(getOutputAvailabilityState(measureOp, 'Angle').isAvailable).toBe(true);
  });
});
