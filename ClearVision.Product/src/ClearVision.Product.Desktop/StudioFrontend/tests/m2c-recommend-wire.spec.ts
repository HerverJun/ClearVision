import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import ParameterPanel from '@/components/workspace/ParameterPanel.vue';
import NodePreviewPanel from '@/components/workspace/NodePreviewPanel.vue';
import ParameterRecommendBar from '@/components/workspace/ParameterRecommendBar.vue';
import WireSequenceAssistBar from '@/components/workspace/WireSequenceAssistBar.vue';
import { apiClient, ApiError } from '@/lib/apiClient';
import { RECOMMENDABLE_OPERATORS, computeRecommendationDiff, isRecommendableOperator } from '@/lib/parameterRecommendation';
import type { FlowOperatorNode, ProjectFlowData } from '@/types/studio';

const UUID_RE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const PROJECT_ID = '11111111-1111-4111-8111-111111111111';
const THRESHOLD_NODE: FlowOperatorNode = {
  id: 'node-th-1',
  type: 'Thresholding',
  parameters: [
    { name: 'Threshold', dataType: 'double', value: 128 },
    { name: 'MaxValue', dataType: 'double', value: 255 },
    { name: 'Type', dataType: 'enum', value: '0' },
    { name: 'UseOtsu', dataType: 'bool', value: false },
  ],
};
const WIRE_NODE: FlowOperatorNode = { id: 'node-judge', type: 'DetectionSequenceJudge', parameters: [] };
const WIRE_FLOW: ProjectFlowData = {
  id: '22222222-2222-4222-8222-222222222222',
  operators: [
    { id: 'node-dl', type: 'DeepLearning', parameters: [{ name: 'Confidence', value: 0.5 }] },
    { id: 'node-nms', type: 'BoxNms', parameters: [{ name: 'IouThreshold', value: 0.5 }] },
    { id: 'node-judge', type: 'DetectionSequenceJudge', parameters: [] },
  ],
  connections: [
    { id: 'c1', sourceOperatorId: 'node-dl', targetOperatorId: 'node-nms' },
    { id: 'c2', sourceOperatorId: 'node-nms', targetOperatorId: 'node-judge' },
  ],
};

describe('M2C-A parameter recommendation & wire sequence assist', () => {
  beforeEach(() => { vi.restoreAllMocks(); });
  afterEach(() => { vi.restoreAllMocks(); });

  it('enforces the 5-operator whitelist and normalizes enum/case-insensitive diff', () => {
    for (const op of RECOMMENDABLE_OPERATORS) expect(isRecommendableOperator(op)).toBe(true);
    expect(RECOMMENDABLE_OPERATORS).toHaveLength(5);
    expect(isRecommendableOperator('ImageAcquisition')).toBe(false);
    expect(isRecommendableOperator('DetectionSequenceJudge')).toBe(false);

    // enum Type='0' vs 推荐整数 0 不误判变化；Type 变化为 1 时写回字符串 '1'
    expect(computeRecommendationDiff(THRESHOLD_NODE, { threshold: 112.5, MAXVALUE: 255, Type: 0, useotsu: true, UnknownParam: 99 }))
      .toEqual({ patch: { Threshold: 112.5, UseOtsu: true }, previousValues: { Threshold: 128, UseOtsu: false }, changedKeys: ['Threshold', 'UseOtsu'] });
    expect(computeRecommendationDiff(THRESHOLD_NODE, { Type: 1 }))
      .toEqual({ patch: { Type: '1' }, previousValues: { Type: '0' }, changedKeys: ['Type'] });
  });

  it('applies recommendation, reverts in one click, clears state on accept/node switch, and enforces gates', async () => {
    const postSpy = vi.spyOn(apiClient, 'post').mockResolvedValue({
      operatorType: 'Thresholding', parameters: { threshold: 96, MaxValue: 255, Type: 0, useotsu: true },
    });

    const hidden = mount(ParameterRecommendBar, { props: { node: WIRE_NODE, imageBase64: 'AAA=' } });
    expect(hidden.find('[data-testid="parameter-recommend-bar"]').exists()).toBe(false);
    hidden.unmount();

    const noImg = mount(ParameterRecommendBar, { props: { node: THRESHOLD_NODE, imageBase64: null } });
    expect(noImg.get('[data-testid="recommend-no-image-hint"]').text()).toContain('导入测试图');
    await noImg.get('[data-testid="btn-recommend-parameters"]').trigger('click');
    expect(postSpy).not.toHaveBeenCalled();
    noImg.unmount();

    const ro = mount(ParameterRecommendBar, { props: { node: THRESHOLD_NODE, imageBase64: 'AAA=', readOnly: true } });
    expect(ro.get('[data-testid="btn-recommend-parameters"]').attributes('disabled')).toBeDefined();
    ro.unmount();

    const wrapper = mount(ParameterRecommendBar, { props: { node: THRESHOLD_NODE, imageBase64: 'IMG_B64' } });
    await wrapper.get('[data-testid="btn-recommend-parameters"]').trigger('click');
    await flushPromises();
    expect(postSpy).toHaveBeenCalledWith('/operators/Thresholding/recommend-parameters', { imageBase64: 'IMG_B64' }, undefined);
    expect(wrapper.emitted('update-parameters')?.[0]).toEqual([{ nodeId: 'node-th-1', patch: { Threshold: 96, UseOtsu: true } }]);
    expect(wrapper.get('[data-testid="recommendation-undo-bar"]').text()).toContain('已应用 2 项推荐');

    await wrapper.get('[data-testid="btn-revert-recommendation"]').trigger('click');
    expect(wrapper.emitted('update-parameters')?.[1]).toEqual([{ nodeId: 'node-th-1', patch: { Threshold: 128, UseOtsu: false } }]);
    expect(wrapper.find('[data-testid="recommendation-undo-bar"]').exists()).toBe(false);

    await wrapper.get('[data-testid="btn-recommend-parameters"]').trigger('click');
    await flushPromises();
    await wrapper.get('[data-testid="btn-accept-recommendation"]').trigger('click');
    expect(wrapper.find('[data-testid="recommendation-undo-bar"]').exists()).toBe(false);

    await wrapper.get('[data-testid="btn-recommend-parameters"]').trigger('click');
    await flushPromises();
    await wrapper.setProps({ node: { ...THRESHOLD_NODE, id: 'node-th-2' } });
    expect(wrapper.find('[data-testid="recommendation-undo-bar"]').exists()).toBe(false);

    postSpy.mockResolvedValueOnce({ parameters: { Threshold: 128, MaxValue: 255, Type: 0, UseOtsu: false } });
    await wrapper.get('[data-testid="btn-recommend-parameters"]').trigger('click');
    await flushPromises();
    expect(wrapper.get('[data-testid="recommend-status-message"]').text()).toContain('最优');
    wrapper.unmount();
  });

  it('gates WireSequenceAssistBar, sends authority headers, handles 400 scenario payload, and emits upstream patches', async () => {
    const other = mount(WireSequenceAssistBar, { props: { node: THRESHOLD_NODE, flow: WIRE_FLOW } });
    expect(other.find('[data-testid="wire-sequence-assist-bar"]').exists()).toBe(false);
    other.unmount();

    const ro = mount(WireSequenceAssistBar, {
      props: { node: WIRE_NODE, projectId: PROJECT_ID, expectedProjectRevision: 3, flow: WIRE_FLOW, imageBase64: 'IMG', readOnly: true },
    });
    expect(ro.get('[data-testid="btn-wire-analyze"]').attributes('disabled')).toBeDefined();
    expect(ro.get('[data-testid="btn-wire-autotune"]').attributes('disabled')).toBeDefined();
    ro.unmount();

    const postSpy = vi.spyOn(apiClient, 'post')
      .mockResolvedValueOnce({
        success: true, diagnosticCodes: ['WIRE_MISSING_LABEL'], missingResources: [], metrics: { overallScore: 0.82 },
        suggestions: [{ parameterName: 'DeepLearning.Confidence', reason: '降低置信度避免漏检' }],
      })
      .mockResolvedValueOnce({
        success: true, scenarioKey: 'wire-sequence-terminal', finalParameters: { 'DeepLearning.Confidence': 0.35 },
        totalIterations: 3, totalExecutionTimeMs: 420, diagnosticCodes: ['WIRE_LOW_CONFIDENCE'], missingResources: [],
      })
      .mockResolvedValueOnce({
        success: true, scenarioKey: 'wire-sequence-terminal',
        finalParameters: { 'BoxNms.IouThreshold': 0.45, 'BoxNms.ScoreThreshold': 0.25 },
        totalIterations: 2, totalExecutionTimeMs: 310, diagnosticCodes: [], missingResources: [],
      })
      .mockRejectedValueOnce(new ApiError('请求失败 (HTTP 400)', {
        status: 400,
        payload: {
          success: false, scenarioKey: 'wire-sequence-terminal', errorMessage: '5 轮迭代未收敛：仍缺少蓝色导线',
          diagnosticCodes: ['WIRE_UNCONVERGED'], finalParameters: { 'DeepLearning.Confidence': 0.25 },
          totalIterations: 5, totalExecutionTimeMs: 900, missingResources: [],
          finalPreview: { suggestions: [{ parameterName: 'DeepLearning.Confidence', reason: '继续下调置信度' }] },
        },
      }));

    const writeText = vi.fn().mockResolvedValue(undefined);
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    const wrapper = mount(WireSequenceAssistBar, {
      props: { node: WIRE_NODE, projectId: PROJECT_ID, expectedProjectRevision: 7, flow: WIRE_FLOW, imageBase64: 'WIRE_IMG' },
    });

    await wrapper.get('[data-testid="btn-wire-analyze"]').trigger('click');
    await flushPromises();
    const [analyzePath, analyzeBody] = postSpy.mock.calls[0] as [string, Record<string, unknown>];
    expect(analyzePath).toBe('/autotune/flow-node/preview');
    expect(analyzeBody).toMatchObject({ projectId: PROJECT_ID, expectedProjectRevision: 7, targetNodeId: 'node-judge', inputImageBase64: 'WIRE_IMG' });
    expect(analyzeBody).not.toHaveProperty('declaredCapabilities');
    expect(String(analyzeBody.confirmationId)).toMatch(UUID_RE);
    expect(String(analyzeBody.auditId)).toMatch(UUID_RE);
    expect(analyzeBody.confirmationId).not.toBe(analyzeBody.auditId);
    expect(wrapper.get('[data-testid="wire-followup-hint"]').text()).toContain('WIRE_MISSING_LABEL');

    await wrapper.get('[data-testid="btn-copy-wire-hint"]').trigger('click');
    expect(writeText).toHaveBeenCalledWith(expect.stringContaining('wire-sequence-terminal'));

    await wrapper.get('[data-testid="btn-wire-autotune"]').trigger('click');
    await flushPromises();
    expect(postSpy.mock.calls[1]?.[0]).toBe('/autotune/scenario');
    expect(postSpy.mock.calls[1]?.[1]).toMatchObject({ projectId: PROJECT_ID, expectedProjectRevision: 7, scenarioKey: 'wire-sequence-terminal', maxIterations: 5, inputImageBase64: 'WIRE_IMG' });
    expect(postSpy.mock.calls[1]?.[1]).not.toHaveProperty('declaredCapabilities');
    expect(wrapper.emitted('apply-upstream-patch')?.[0]?.[0]).toMatchObject({ operatorId: 'node-dl', parameters: { Confidence: 0.35 } });

    await wrapper.get('[data-testid="btn-wire-autotune"]').trigger('click');
    await flushPromises();
    expect(wrapper.emitted('apply-upstream-patch')?.[1]?.[0]).toMatchObject({ operatorId: 'node-nms', parameters: { IouThreshold: 0.45, ScoreThreshold: 0.25 } });

    // HTTP 400 未收敛 ScenarioAutoTuneResponse 保留真实 errorMessage、诊断码、建议与 followupHint
    await wrapper.get('[data-testid="btn-wire-autotune"]').trigger('click');
    await flushPromises();
    expect(wrapper.find('[data-testid="wire-assist-error"]').exists()).toBe(false);
    expect(wrapper.get('[data-testid="wire-assist-summary"]').text()).toContain('5 轮迭代未收敛：仍缺少蓝色导线');
    expect(wrapper.get('[data-testid="wire-suggestions-list"]').text()).toContain('继续下调置信度');
    expect(wrapper.get('[data-testid="wire-followup-hint"]').text()).toContain('WIRE_UNCONVERGED');
    expect(wrapper.emitted('apply-upstream-patch')).toHaveLength(2);
    wrapper.unmount();
  });

  it('exposes parameter-actions and assist-bar slots on inspector and preview panels', () => {
    const paramWrapper = mount(ParameterPanel, {
      props: { node: THRESHOLD_NODE, metadata: undefined, readOnly: true },
      slots: { 'parameter-actions': '<div data-testid="slot-pa">{{ params.node.id }}:{{ params.readOnly }}</div>' },
    });
    expect(paramWrapper.get('[data-testid="slot-pa"]').text()).toBe('node-th-1:true');
    paramWrapper.unmount();

    const previewWrapper = mount(NodePreviewPanel, {
      props: {
        node: WIRE_NODE, loading: false, pendingDebounce: false, stale: false, autoPreviewEnabled: true,
        costPolicy: { level: 'light', autoPreviewAllowed: true, reason: null, timeoutMs: 5000 },
        result: null, error: null, previewWarning: null, imageSourceKind: 'summary-only', lastUpdatedAt: null,
      },
      slots: { 'assist-bar': '<div data-testid="slot-ab">{{ params.node.type }}</div>' },
    });
    expect(previewWrapper.get('[data-testid="slot-ab"]').text()).toBe('DetectionSequenceJudge');
    previewWrapper.unmount();
  });
});
