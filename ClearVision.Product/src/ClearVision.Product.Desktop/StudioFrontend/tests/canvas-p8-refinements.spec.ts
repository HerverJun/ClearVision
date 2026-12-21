import { describe, it, expect, vi } from 'vitest';
import { ref } from 'vue';
import { mount } from '@vue/test-utils';
import { useWorkspacePanelFocus, type CollapsiblePanelHandle } from '@/lib/useWorkspacePanelFocus';
import { resolveNodeVisiblePorts } from '@/lib/flowPortVisibility';
import { estimateNodeLayoutSize, computeAutoLayoutNodes } from '@/lib/flowAutoLayout';
import { getOperatorPreviewCostPolicy } from '@/lib/previewCostPolicy';
import { resolveNodeRoiState } from '@/lib/roiEditorModel';
import ParameterPanel from '@/components/workspace/ParameterPanel.vue';
import NodePreviewPanel from '@/components/workspace/NodePreviewPanel.vue';
import type { OperatorNodeData, StudioFlowNode } from '@/lib/flowGraphBridge';
import type { FlowOperatorNode, OperatorMetadata } from '@/types/studio';

function createMockPanel(initialSize: number, onCollapse: () => void, onExpand: () => void) {
  let size = initialSize;
  let collapsed = initialSize === 0;
  let beforeCollapse = initialSize || 20;
  const handle: CollapsiblePanelHandle = {
    collapse: vi.fn(() => {
      if (!collapsed) beforeCollapse = size;
      collapsed = true;
      size = 0;
      onCollapse();
    }),
    expand: vi.fn(() => {
      collapsed = false;
      size = beforeCollapse;
      onExpand();
    }),
    getSize: () => size,
    resize: vi.fn((next: number) => {
      size = next;
      collapsed = next === 0;
    }),
  };
  return {
    handle,
    get currentSize() { return size; },
    get isCollapsed() { return collapsed; },
    setSize(next: number) { size = next; },
  };
}

describe('P8 canvas & workspace refinements', () => {
  it('focus mode collapses and restores dual/single panels with exact widths without persisting collapsed state', () => {
    const saved = new Map<string, string>();
    const inspectorRef = ref<CollapsiblePanelHandle | null>(null);
    const previewRef = ref<CollapsiblePanelHandle | null>(null);
    const focus = useWorkspacePanelFocus({
      inspectorPanelRef: inspectorRef,
      previewPanelRef: previewRef,
      baseStorage: {
        getItem: (k) => saved.get(k) ?? null,
        setItem: (k, v) => { saved.set(k, v); },
      },
    });
    const left = createMockPanel(24, focus.handleInspectorCollapse, focus.handleInspectorExpand);
    const right = createMockPanel(29, focus.handlePreviewCollapse, focus.handlePreviewExpand);
    inspectorRef.value = left.handle;
    previewRef.value = right.handle;

    // 1. Both panels expanded -> enter focus -> storage writes blocked -> exit restores widths
    focus.panelStorage.setItem('layout', '24,47,29');
    focus.toggleFocusMode();
    expect(focus.isFocusMode.value).toBe(true);
    expect(left.isCollapsed).toBe(true);
    expect(right.isCollapsed).toBe(true);
    focus.panelStorage.setItem('layout', '0,100,0');
    expect(saved.get('layout')).toBe('24,47,29');

    focus.toggleFocusMode();
    expect(focus.isFocusMode.value).toBe(false);
    expect(left.isCollapsed).toBe(false);
    expect(right.isCollapsed).toBe(false);
    expect(left.currentSize).toBe(24);
    expect(right.currentSize).toBe(29);

    // 2. Single panel expanded (left only) -> enter focus -> exit restores only left
    focus.togglePreviewPanel();
    expect(right.isCollapsed).toBe(true);
    left.setSize(27);
    focus.toggleFocusMode();
    expect(focus.isFocusMode.value).toBe(true);
    expect(left.isCollapsed).toBe(true);
    focus.toggleFocusMode();
    expect(focus.isFocusMode.value).toBe(false);
    expect(left.isCollapsed).toBe(false);
    expect(left.currentSize).toBe(27);
    expect(right.isCollapsed).toBe(true);

    // 3. Manually expanding a panel during focus mode cleanly exits focus mode
    focus.toggleFocusMode();
    expect(focus.isFocusMode.value).toBe(true);
    focus.toggleInspectorPanel();
    expect(focus.isFocusMode.value).toBe(false);
    expect(left.isCollapsed).toBe(false);
  });

  it('keeps Filtering default output to Image only, never pads diagnostic outputs, and keeps connected diagnostic port visible', () => {
    const filteringData: OperatorNodeData = {
      title: '滤波',
      operatorType: 'Filtering',
      category: '图像预处理',
      color: '#3d6f96',
      disabled: false,
      inputs: [{ id: 'in-1', name: 'Image', displayName: '图像', description: '', type: 'Image', dataType: 'Image', isRequired: true }],
      outputs: [
        { id: 'out-img', name: 'Image', displayName: '图像', description: '', type: 'Image', dataType: 'Image', isRequired: false },
        { id: 'out-mode', name: 'FilterMode', displayName: '滤波模式', description: '', type: 'String', dataType: 'String', isRequired: false },
        { id: 'out-diag', name: 'FilterDiagnostics', displayName: '滤波诊断', description: '', type: 'Any', dataType: 'Any', isRequired: false },
      ],
      parameters: [],
    };
    const collapsed = resolveNodeVisiblePorts('f1', filteringData);
    expect(collapsed.visibleOutputs.map((p) => p.name)).toEqual(['Image']);
    expect(collapsed.hiddenOutputCount).toBe(2);

    const withConnectedDiag = resolveNodeVisiblePorts('f1', filteringData, {
      connected: { inputs: new Set(), outputs: new Set(['out-diag']) },
    });
    expect(withConnectedDiag.visibleOutputs.map((p) => p.name)).toEqual(['Image', 'FilterDiagnostics']);
    expect(withConnectedDiag.hiddenOutputCount).toBe(1);

    // Non-filtering operator with 2 core outputs + 3 diagnostic outputs: never pads to 3 with diagnostics
    const calibData: OperatorNodeData = {
      ...filteringData,
      title: '相机标定',
      operatorType: 'CameraCalibration',
      outputs: [
        { id: 'c1', name: 'Image', displayName: '图像', description: '', type: 'Image', dataType: 'Image', isRequired: false },
        { id: 'c2', name: 'CalibrationData', displayName: '标定数据', description: '', type: 'String', dataType: 'String', isRequired: false },
        { id: 'c3', name: 'CalibrationAssetId', displayName: '资产ID', description: '', type: 'String', dataType: 'String', isRequired: false },
        { id: 'c4', name: 'CalibrationContentHash', displayName: '哈希', description: '', type: 'String', dataType: 'String', isRequired: false },
      ],
    };
    expect(resolveNodeVisiblePorts('c', calibData).visibleOutputs.map((p) => p.name)).toEqual([
      'Image',
      'CalibrationData',
    ]);
  });

  it('uses 212px fallback node width in auto-layout without overlap', () => {
    const mk = (id: string, x: number): StudioFlowNode => ({
      id,
      type: 'operator',
      position: { x, y: 0 },
      data: {
        title: id, operatorType: 'Filtering', category: '图像预处理', color: '#3d6f96', disabled: false,
        inputs: [{ id: `${id}-in`, name: 'Image', displayName: 'Image', description: '', type: 'Image', dataType: 'Image', isRequired: true }],
        outputs: [{ id: `${id}-out`, name: 'Image', displayName: 'Image', description: '', type: 'Image', dataType: 'Image', isRequired: false }],
        parameters: [],
      },
    });
    const n1 = mk('n1', 0);
    const n2 = mk('n2', 10);
    expect(estimateNodeLayoutSize(n1, new Map()).width).toBe(212);
    const laidOut = computeAutoLayoutNodes([n1, n2], [{ id: 'e1', source: 'n1', target: 'n2' }]);
    expect(Math.abs(laidOut[1]!.position.x - laidOut[0]!.position.x)).toBeGreaterThanOrEqual(212 + 80);
  });

  it('removes right-side English parameter labels while keeping tooltip & bilingual search, trims preview chips and verbose notices', async () => {
    const params = Array.from({ length: 6 }, (_, i) => ({
      name: i === 0 ? 'ThresholdScore' : `Param${i}`,
      displayName: i === 0 ? '匹配分数阈值' : `参数${i}`,
      dataType: 'double',
      defaultValue: 0.8,
    }));
    const node: FlowOperatorNode = {
      id: 'tm-1',
      type: 'TemplateMatching',
      parameters: params.map((p) => ({ name: p.name, value: p.defaultValue })),
    };
    const meta: OperatorMetadata = { type: 'TemplateMatching', displayName: '模板匹配', category: '定位', parameters: params };

    const panel = mount(ParameterPanel, { props: { node, metadata: meta } });
    const row = panel.get('[data-param-name="ThresholdScore"]');
    expect(row.get('label').attributes('title')).toBe('匹配分数阈值 (ThresholdScore)');
    expect(row.text()).not.toContain('ThresholdScore');

    await panel.get('[data-testid="param-filter-input"]').setValue('ThresholdScore');
    expect(panel.findAll('[data-param-name]').length).toBe(1);
    panel.unmount();

    const policy = getOperatorPreviewCostPolicy(node);
    expect(policy.autoPreviewAllowed).toBe(false);
    expect((policy.reason ?? '').length).toBeLessThanOrEqual(24);
    expect(policy.reason).toContain('手动预览');

    const preview = mount(NodePreviewPanel, {
      props: {
        node, loading: false, pendingDebounce: false, stale: false, autoPreviewEnabled: true,
        costPolicy: policy, result: { success: true, projectId: 'p', targetNodeId: 'tm-1', executionTimeMs: 18 },
        error: null, previewWarning: null, imageSourceKind: 'summary-only', lastUpdatedAt: '10:00:00',
      },
    });
    expect(preview.text()).not.toContain('当前算子');
    expect(preview.text()).toContain('18 ms');
    expect(preview.find('[data-testid="btn-preview-selected-node"]').exists()).toBe(true);
    preview.unmount();

    const roiState = resolveNodeRoiState(node);
    expect(roiState.subtitle.length).toBeLessThanOrEqual(24);
    expect(roiState.description).toBe('使用搜索图坐标，不修改模板原点。');
  });
});
