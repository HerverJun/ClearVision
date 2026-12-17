import { describe, it, expect } from 'vitest';
import { createApp, nextTick, reactive } from 'vue';
import FlowCanvasHost from '@/components/workspace/FlowCanvasHost.vue';
import {
  deserializeFlowToGraph,
  duplicateSubgraph,
  FlowHistoryStack,
  serializeGraphToFlow,
  validateAndBuildEdge,
} from '@/lib/flowGraphBridge';
import type { OperatorMetadata, ProjectFlowData } from '@/types/studio';

const SAMPLE_FLOW: ProjectFlowData = {
  operators: [
    {
      id: 'op-1',
      name: '图像采集',
      type: 'ImageAcquisition',
      x: 100,
      y: 120,
      isEnabled: true,
      inputPorts: [],
      outputPorts: [{ id: 'p-img-out', name: 'Image', dataType: 'Image' }],
      parameters: [{ name: 'SourceType', dataType: 'string', value: 'File' }],
    },
    {
      id: 'op-2',
      name: '全局阈值处理',
      type: 'Thresholding',
      x: 380,
      y: 120,
      isEnabled: true,
      inputPorts: [{ id: 'p-img-in', name: 'Image', dataType: 'Image', isRequired: true }],
      outputPorts: [
        { id: 'p-bin-out', name: 'Image', dataType: 'Image' },
        { id: 'p-cnt-out', name: 'Count', dataType: 'Integer' },
      ],
      parameters: [{ name: 'Threshold', dataType: 'double', value: 128 }],
    },
  ],
  connections: [
    {
      id: 'conn-1',
      sourceOperatorId: 'op-1',
      sourcePortId: 'p-img-out',
      targetOperatorId: 'op-2',
      targetPortId: 'p-img-in',
    },
  ],
  decisionConfiguration: {
    finalDecisionBinding: { sourceOperatorId: 'op-2', sourceOutputPortId: 'p-cnt-out' },
  },
};

describe('Vue Flow canvas bridge, history & host lifecycle', () => {
  it('round-trips ProjectFlowData <-> Vue Flow graph losslessly with port compatibility checks', () => {
    const { nodes, edges, decisionConfiguration } = deserializeFlowToGraph(SAMPLE_FLOW);
    expect(nodes).toHaveLength(2);
    expect(edges).toHaveLength(1);
    expect(edges[0]?.sourceHandle).toBe('p-img-out');
    expect(edges[0]?.targetHandle).toBe('p-img-in');

    // Incompatible Integer -> Image rejected
    const bad = validateAndBuildEdge(
      { source: 'op-2', target: 'op-1', sourceHandle: 'p-cnt-out', targetHandle: 'missing' },
      nodes,
      edges
    );
    expect(bad.ok).toBe(false);

    // Duplicate existing edge rejected
    const dup = validateAndBuildEdge(
      { source: 'op-1', target: 'op-2', sourceHandle: 'p-img-out', targetHandle: 'p-img-in' },
      nodes,
      edges
    );
    expect(dup.ok).toBe(false);

    // Lossless serialize back to backend DTO
    const serialized = serializeGraphToFlow(nodes, edges, decisionConfiguration);
    expect(serialized.operators).toHaveLength(2);
    expect(serialized.connections).toEqual([
      {
        id: 'conn-1',
        sourceOperatorId: 'op-1',
        sourcePortId: 'p-img-out',
        targetOperatorId: 'op-2',
        targetPortId: 'p-img-in',
      },
    ]);
    expect(serialized.decisionConfiguration).toEqual(SAMPLE_FLOW.decisionConfiguration);
  });

  it('duplicates connected subgraph with fresh UUIDs and remapped internal edges & supports Undo/Redo', () => {
    const { nodes, edges } = deserializeFlowToGraph(SAMPLE_FLOW);
    const cloned = duplicateSubgraph(nodes, edges, 60, 40);

    expect(cloned.nodes).toHaveLength(2);
    expect(cloned.edges).toHaveLength(1);
    expect(cloned.nodes[0]!.id).not.toBe(nodes[0]!.id);
    expect(cloned.nodes[0]!.position).toEqual({ x: 160, y: 160 });
    expect(cloned.edges[0]!.source).toBe(cloned.nodes[0]!.id);
    expect(cloned.edges[0]!.target).toBe(cloned.nodes[1]!.id);

    const history = new FlowHistoryStack(10);
    history.push({ nodes, edges });
    const afterAdd = { nodes: [...nodes, ...cloned.nodes], edges: [...edges, ...cloned.edges] };
    const undone = history.undo(afterAdd);
    expect(undone?.nodes).toHaveLength(2);
    expect(history.canRedo).toBe(true);
    const redone = history.redo(undone!);
    expect(redone?.nodes).toHaveLength(4);
  });

  it('mounts FlowCanvasHost with Vue reactive Proxy flow, supports Undo/Redo/Delete and cleans up on unmount', async () => {
    const container = document.createElement('div');
    document.body.appendChild(container);
    const reactiveFlow = reactive<ProjectFlowData>(JSON.parse(JSON.stringify(SAMPLE_FLOW)));
    const opMeta: OperatorMetadata = {
      type: 'BlobAnalysis',
      displayName: 'Blob分析',
      category: '特征提取',
      inputPorts: [{ name: 'Image', dataType: 'Image' }],
      outputPorts: [{ name: 'Count', dataType: 'Integer' }],
      parameters: [],
    };

    const app = createApp(FlowCanvasHost, {
      flow: reactiveFlow,
      operatorMap: new Map([[opMeta.type, opMeta]]),
    });

    try {
      const vm = app.mount(container) as unknown as {
        serializeFlow: () => ProjectFlowData | null;
        addOperator: (op: OperatorMetadata) => { id: string } | null;
        undo: () => boolean;
        redo: () => boolean;
        selectNode: (id: string | null) => boolean;
        deleteSelection: () => boolean;
      };
      await nextTick();
      expect(vm.serializeFlow()?.operators).toHaveLength(2);

      const added = vm.addOperator(opMeta);
      expect(added?.id).toBeTruthy();
      expect(vm.serializeFlow()?.operators).toHaveLength(3);

      // Undo reverts to 2, Redo restores 3
      expect(vm.undo()).toBe(true);
      expect(vm.serializeFlow()?.operators).toHaveLength(2);
      expect(vm.redo()).toBe(true);
      expect(vm.serializeFlow()?.operators).toHaveLength(3);

      // Delete shortcut removes selected node once
      vm.selectNode(added!.id);
      window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Delete', bubbles: true }));
      await nextTick();
      expect(vm.serializeFlow()?.operators).toHaveLength(2);
    } finally {
      app.unmount();
      container.remove();
    }
  });

  it('renders incompatible-edge diagnostic banner on legacy mismatched connections', async () => {
    const container = document.createElement('div');
    container.style.width = '800px';
    container.style.height = '500px';
    document.body.appendChild(container);

    const badFlow: ProjectFlowData = {
      operators: [
        {
          id: 'op-img',
          name: '采图',
          type: 'ImageAcquisition',
          x: 40,
          y: 40,
          isEnabled: true,
          inputPorts: [],
          outputPorts: [{ id: 'p-out', name: 'Image', dataType: 'Image' }],
          parameters: [],
        },
        {
          id: 'op-reg',
          name: '区域腐蚀',
          type: 'RegionErosion',
          x: 320,
          y: 40,
          isEnabled: true,
          inputPorts: [{ id: 'p-in', name: 'Region', dataType: 'Region', isRequired: true }],
          outputPorts: [],
          parameters: [],
        },
      ],
      connections: [
        { id: 'conn-bad', sourceOperatorId: 'op-img', sourcePortId: 'p-out', targetOperatorId: 'op-reg', targetPortId: 'p-in' },
      ],
    };

    const app = createApp(FlowCanvasHost, { flow: badFlow, operatorMap: new Map() });
    try {
      app.mount(container);
      await nextTick();
      const banner = container.querySelector('[data-testid="canvas-incompatible-edges-banner"]');
      expect(banner).not.toBeNull();
      expect(banner?.textContent).toContain('不兼容连线 (1)');
      expect(banner?.textContent).toContain('BinaryImageToRegion');
    } finally {
      app.unmount();
      container.remove();
    }
  });
});
