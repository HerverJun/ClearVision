import { describe, it, expect, vi } from 'vitest';
import { createApp, nextTick } from 'vue';
import FlowCanvasHost from '@/components/workspace/FlowCanvasHost.vue';
import { deserializeFlowToGraph, validateAndBuildEdge, type OperatorNodeData } from '@/lib/flowGraphBridge';
import {
  buildConnectedPortIndex,
  isPortCompatibleWithActiveConnection,
  resolveNodeVisiblePorts,
} from '@/lib/flowPortVisibility';
import { computeAutoLayoutNodes } from '@/lib/flowAutoLayout';
import { ImageCanvas } from '@/engine/core/canvas/imageCanvas.js';
import type { ProjectFlowData } from '@/types/studio';

function makeDeepLearningData(taskType: string): OperatorNodeData {
  const names = [
    ['Image', 'Image'], ['OriginalImage', 'Image'], ['DetectionList', 'DetectionList'],
    ['Defects', 'DetectionList'], ['DefectCount', 'Integer'], ['Objects', 'DetectionList'],
    ['ObjectCount', 'Integer'], ['TaskType', 'String'], ['RequestedTaskType', 'String'],
    ['TopClassLabel', 'String'], ['TopClassConfidence', 'Float'],
    ['SegmentationMap', 'Image'], ['ClassMasks', 'Any'], ['PostprocessDiagnostics', 'Any'],
  ] as const;
  return {
    title: '深度学习',
    operatorType: 'DeepLearning',
    category: 'AI推理',
    color: '#8f4768',
    disabled: false,
    inputs: [{ id: 'in-img', name: 'Image', displayName: '输入图像', description: '', type: 'Image', dataType: 'Image', isRequired: true }],
    outputs: names.map(([name, dataType]) => ({
      id: `out-${name}`, name, displayName: name, description: '', type: dataType, dataType, isRequired: false,
    })),
    parameters: [{ name: 'TaskType', dataType: 'string', value: taskType }],
  };
}

describe('P1-P5 Canvas n8n upgrade contracts', () => {
  it('selects DeepLearning primary outputs by TaskType while keeping connected & required ports visible', () => {
    const det = resolveNodeVisiblePorts('dl', makeDeepLearningData('ObjectDetection'));
    expect(det.visibleOutputs.map((p) => p.name)).toEqual(['Image', 'DetectionList', 'ObjectCount']);
    expect(det.hiddenOutputCount).toBe(11);

    const cls = resolveNodeVisiblePorts('dl', makeDeepLearningData('ImageClassification'));
    expect(cls.visibleOutputs.map((p) => p.name)).toEqual(['Image', 'TopClassLabel', 'TopClassConfidence']);

    const seg = resolveNodeVisiblePorts('dl', makeDeepLearningData('SemanticSegmentation'));
    expect(seg.visibleOutputs.map((p) => p.name)).toEqual(['Image', 'SegmentationMap', 'ClassMasks']);

    // Connected non-primary port (DefectCount) stays visible
    const connected = { inputs: new Set<string>(), outputs: new Set(['out-DefectCount']) };
    const withConn = resolveNodeVisiblePorts('dl', makeDeepLearningData('ObjectDetection'), { connected });
    expect(withConn.visibleOutputs.map((p) => p.name)).toContain('DefectCount');

    // Dragging from another node's target Float handle temporarily reveals compatible hidden Float port
    const dragging = resolveNodeVisiblePorts('dl', makeDeepLearningData('ObjectDetection'), {
      activeConnection: { nodeId: 'other', handleId: 'x', handleType: 'target', dataType: 'Float' },
    });
    expect(dragging.isTemporarilyRevealing).toBe(true);
    expect(dragging.visibleOutputs.map((p) => p.name)).toContain('TopClassConfidence');
    expect(
      isPortCompatibleWithActiveConnection('dl', 'DeepLearning', makeDeepLearningData('ObjectDetection').outputs[0]!, 'output', {
        nodeId: 'other', handleId: 'x', handleType: 'target', dataType: 'Float',
      })
    ).toBe(false);
  });

  it('produces arrowless studio bezier edges, non-overlapping Dagre layout, undoable edge delete, and clean serialization', async () => {
    const flow: ProjectFlowData = {
      operators: [
        {
          id: 'n1', name: '采图', type: 'ImageAcquisition', x: 100, y: 100, isEnabled: true,
          inputPorts: [], outputPorts: [{ id: 'p1', name: 'Image', dataType: 'Image' }], parameters: [],
        },
        {
          id: 'n2', name: '深度学习', type: 'DeepLearning', x: 110, y: 105, isEnabled: true,
          inputPorts: [{ id: 'p2', name: 'Image', dataType: 'Image', isRequired: true }],
          outputPorts: makeDeepLearningData('ObjectDetection').outputs.map((p) => ({
            id: p.id, name: p.name, displayName: p.displayName, dataType: p.dataType,
          })),
          parameters: [{ name: 'TaskType', dataType: 'string', value: 'ObjectDetection' }],
        },
      ],
      connections: [{ id: 'e1', sourceOperatorId: 'n1', sourcePortId: 'p1', targetOperatorId: 'n2', targetPortId: 'p2' }],
    };

    const parsed = deserializeFlowToGraph(flow);
    expect(parsed.edges).toHaveLength(1);
    expect(parsed.edges[0]?.type).toBe('studio');
    expect(parsed.edges[0]?.markerEnd).toBeUndefined();
    const built = validateAndBuildEdge(
      { source: 'n1', target: 'n2', sourceHandle: 'p1', targetHandle: 'p2' },
      parsed.nodes,
      []
    );
    expect(built.ok).toBe(true);
    if (built.ok) {
      expect(built.edge.type).toBe('studio');
      expect(built.edge.sourceHandle).toBe('p1');
      expect(built.edge.targetHandle).toBe('p2');
      expect(built.edge.markerEnd).toBeUndefined();
    }
    expect(buildConnectedPortIndex(parsed.edges).get('n2')?.inputs.has('p2')).toBe(true);

    const laidOut = computeAutoLayoutNodes(parsed.nodes, parsed.edges);
    const dx = Math.abs(laidOut[1]!.position.x - laidOut[0]!.position.x);
    expect(dx).toBeGreaterThanOrEqual(236);

    const container = document.createElement('div');
    document.body.appendChild(container);
    const app = createApp(FlowCanvasHost, { flow, operatorMap: new Map() });
    try {
      const vm = app.mount(container) as unknown as {
        toggleNodeExpanded: (id: string) => void;
        autoLayout: () => boolean;
        deleteEdgeById: (id: string) => boolean;
        undo: () => boolean;
        serializeFlow: () => ProjectFlowData | null;
      };
      await nextTick();

      // Expand state stays in frontend memory only
      vm.toggleNodeExpanded('n2');
      const snapAfterExpand = vm.serializeFlow()!;
      expect(JSON.stringify(snapAfterExpand)).not.toContain('expanded');

      // Auto-layout is undoable
      const origX = snapAfterExpand.operators[1]!.x;
      expect(vm.autoLayout()).toBe(true);
      expect(vm.serializeFlow()!.operators[1]!.x).not.toBe(origX);
      expect(vm.undo()).toBe(true);
      expect(vm.serializeFlow()!.operators[1]!.x).toBe(origX);

      // Edge delete via quick button callback is undoable
      expect(vm.deleteEdgeById('e1')).toBe(true);
      expect(vm.serializeFlow()!.connections).toHaveLength(0);
      expect(vm.undo()).toBe(true);
      expect(vm.serializeFlow()!.connections).toHaveLength(1);
    } finally {
      app.unmount();
      container.remove();
    }
  });

  it('suppresses legacy drawInfo box by default on ImageCanvas darkroom stage while preserving ROI geometry & view callback', () => {
    const canvas = document.createElement('canvas');
    canvas.id = 'p5-darkroom-canvas';
    const parent = document.createElement('div');
    parent.appendChild(canvas);
    document.body.appendChild(parent);
    const fillStyles: string[] = [];
    const fillText = vi.fn();
    const ctx = {
      clearRect: vi.fn(), fillRect: vi.fn(), strokeRect: vi.fn(), setTransform: vi.fn(),
      save: vi.fn(), restore: vi.fn(), translate: vi.fn(), scale: vi.fn(), drawImage: vi.fn(),
      beginPath: vi.fn(), rect: vi.fn(), arc: vi.fn(), moveTo: vi.fn(), lineTo: vi.fn(),
      stroke: vi.fn(), fill: vi.fn(), setLineDash: vi.fn(), fillText,
      set fillStyle(v: string) { fillStyles.push(v); },
      get fillStyle() { return fillStyles.at(-1) ?? ''; },
      set strokeStyle(_v: string) {},
      set lineWidth(_v: number) {},
      set font(_v: string) {},
      set textBaseline(_v: string) {},
    };
    vi.spyOn(canvas, 'getContext').mockReturnValue(ctx as unknown as CanvasRenderingContext2D);
    vi.stubGlobal('requestAnimationFrame', (cb: FrameRequestCallback) => { cb(0); return 1; });
    vi.stubGlobal('cancelAnimationFrame', vi.fn());

    const viewChanges: number[] = [];
    const ic = new ImageCanvas('p5-darkroom-canvas', {
      interactionMode: 'roi-rect',
      stageTone: 'darkroom',
      onViewStateChange: (s) => viewChanges.push(s.scale),
    });
    ic.image = { width: 400, height: 300 } as HTMLImageElement;
    ic.setViewState({ scale: 1.5, offset: { x: 10, y: 20 } });
    const overlay = ic.setEditableRectangle({ x: 20, y: 30, width: 120, height: 80 });
    expect(fillStyles).toContain('#0b0e14');
    expect(fillText).not.toHaveBeenCalled();
    expect(viewChanges).toContain(1.5);
    expect(ic.readOverlayGeometry(overlay)).toEqual({ kind: 'rectangle', x: 20, y: 30, width: 120, height: 80 });
    ic.destroy();
    parent.remove();
  });
});
