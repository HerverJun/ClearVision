import dagre from '@dagrejs/dagre';
import type { StudioFlowEdge, StudioFlowNode } from '@/lib/flowGraphBridge';
import {
  buildConnectedPortIndex,
  resolveNodeVisiblePorts,
} from '@/lib/flowPortVisibility';

export interface AutoLayoutOptions {
  direction?: 'LR' | 'TB';
  nodeSep?: number;
  rankSep?: number;
  gridSize?: number;
  expandedNodeIds?: ReadonlySet<string>;
  measuredDimensions?: ReadonlyMap<string, { width: number; height: number }>;
}

const DEFAULT_NODE_WIDTH = 244;
const HEADER_HEIGHT = 58;
const PORT_ROW_HEIGHT = 24;
const PORT_SECTION_PADDING = 14;
const EXPAND_FOOTER_HEIGHT = 28;

function snapToGrid(value: number, gridSize: number): number {
  if (gridSize <= 1) return Math.round(value);
  return Math.round(value / gridSize) * gridSize;
}

export function estimateNodeLayoutSize(
  node: StudioFlowNode,
  connectedIndex: ReturnType<typeof buildConnectedPortIndex>,
  expandedNodeIds?: ReadonlySet<string>,
  measuredDimensions?: ReadonlyMap<string, { width: number; height: number }>
): { width: number; height: number } {
  const measured = measuredDimensions?.get(node.id);
  if (
    measured &&
    Number.isFinite(measured.width) &&
    Number.isFinite(measured.height) &&
    measured.width >= 120 &&
    measured.height >= 48
  ) {
    return { width: Math.ceil(measured.width), height: Math.ceil(measured.height) };
  }

  const data = node.data;
  if (!data) {
    return { width: DEFAULT_NODE_WIDTH, height: 112 };
  }

  const resolved = resolveNodeVisiblePorts(node.id, data, {
    connected: connectedIndex.get(node.id) ?? null,
    expanded: Boolean(expandedNodeIds?.has(node.id)),
  });
  const rows = Math.max(resolved.visibleInputs.length, resolved.visibleOutputs.length, 1);
  const hasFooter = resolved.totalHiddenCount > 0 || resolved.isExpanded;
  const height =
    HEADER_HEIGHT +
    PORT_SECTION_PADDING +
    rows * PORT_ROW_HEIGHT +
    (hasFooter ? EXPAND_FOOTER_HEIGHT : 0);

  return { width: DEFAULT_NODE_WIDTH, height };
}

/**
 * 使用 Dagre 自动计算无重叠的流程节点坐标（支持 LR / TB，返回新节点数组，不修改原数组）。
 */
export function computeAutoLayoutNodes(
  nodes: readonly StudioFlowNode[],
  edges: readonly StudioFlowEdge[],
  options: AutoLayoutOptions = {}
): StudioFlowNode[] {
  if (nodes.length <= 1) {
    return nodes.slice();
  }

  const direction = options.direction ?? 'LR';
  const nodeSep = options.nodeSep ?? 48;
  const rankSep = options.rankSep ?? 96;
  const gridSize = options.gridSize ?? 16;

  const connectedIndex = buildConnectedPortIndex(edges);
  const graph = new dagre.graphlib.Graph();
  graph.setDefaultEdgeLabel(() => ({}));
  graph.setGraph({
    rankdir: direction,
    nodesep: nodeSep,
    ranksep: rankSep,
    marginx: 40,
    marginy: 40,
  });

  const sizeMap = new Map<string, { width: number; height: number }>();
  for (const node of nodes) {
    const size = estimateNodeLayoutSize(
      node,
      connectedIndex,
      options.expandedNodeIds,
      options.measuredDimensions
    );
    sizeMap.set(node.id, size);
    graph.setNode(node.id, { width: size.width, height: size.height });
  }

  const nodeIdSet = new Set(nodes.map((n) => n.id));
  for (const edge of edges) {
    if (nodeIdSet.has(edge.source) && nodeIdSet.has(edge.target) && edge.source !== edge.target) {
      graph.setEdge(edge.source, edge.target);
    }
  }

  dagre.layout(graph);

  return nodes.map((node) => {
    const laidOut = graph.node(node.id);
    const size = sizeMap.get(node.id) ?? { width: DEFAULT_NODE_WIDTH, height: 112 };
    if (!laidOut || !Number.isFinite(laidOut.x) || !Number.isFinite(laidOut.y)) {
      return node;
    }
    return {
      ...node,
      position: {
        x: snapToGrid(laidOut.x - size.width / 2, gridSize),
        y: snapToGrid(laidOut.y - size.height / 2, gridSize),
      },
    };
  });
}
