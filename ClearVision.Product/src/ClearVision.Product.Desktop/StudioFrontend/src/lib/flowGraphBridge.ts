import type { Edge, Node } from '@vue-flow/core';
import {
  arePortTypesCompatible,
  findIncompatibleFlowEdges,
  getPortTypeMismatchMessage,
  normalizePortType,
  resolveCanonicalPortType,
  type IncompatibleFlowEdgeDiagnostic,
} from '@/engine/core/canvas/portTypeCompatibility.mjs';
import { getRefinedPortColor } from '@/lib/flowNodeVisuals';
import {
  buildOperatorNodeConfig,
  getOperatorColor,
} from '@/engine/shared/operatorVisuals.js';
import type {
  FlowOperatorNode,
  OperatorMetadata,
  OperatorParameter,
  ProjectFlowData,
} from '@/types/studio';

export interface FlowPortData {
  id: string;
  name: string;
  displayName: string;
  description: string;
  type: string;
  dataType: string;
  isRequired: boolean;
}

export interface OperatorNodeData {
  title: string;
  operatorType: string;
  category: string;
  color: string;
  iconName?: string | null;
  iconPath?: string | null;
  disabled: boolean;
  inputs: FlowPortData[];
  outputs: FlowPortData[];
  parameters: OperatorParameter[];
  metadata?: Record<string, unknown>;
  systemNode?: boolean;
}

export interface FlowEdgeData {
  sourcePortName: string;
  targetPortName: string;
  dataType: string;
  targetDataType?: string;
  isCompatible?: boolean;
  incompatibilityMessage?: string;
}

export type StudioFlowNode = Node<OperatorNodeData, Record<string, never>, 'operator'> & {
  selected?: boolean;
};

export type StudioFlowEdge = Edge<FlowEdgeData> & {
  selected?: boolean;
};

export interface FlowGraphSnapshot {
  nodes: StudioFlowNode[];
  edges: StudioFlowEdge[];
}

export interface FlowClipboardPayload {
  nodes: StudioFlowNode[];
  edges: StudioFlowEdge[];
}

export interface NodeGlobalVarBadges {
  reads: string[];
  writes: string[];
}

const LEGACY_OPERATOR_TYPE_ALIASES: Record<string, string> = {
  Preprocessing: 'Filtering',
  GaussianBlur: 'Filtering',
  OnnxInference: 'DeepLearning',
};

const EMPTY_GUID = '00000000-0000-0000-0000-000000000000';

export function generateFlowUuid(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (c) => {
    const r = (Math.random() * 16) | 0;
    const v = c === 'x' ? r : (r & 0x3) | 0x8;
    return v.toString(16);
  });
}

export function clonePlain<T>(value: T): T {
  if (value === null || value === undefined || typeof value !== 'object') {
    return value;
  }
  return JSON.parse(JSON.stringify(value)) as T;
}

export function normalizeOperatorType(type: unknown): string {
  const raw = String(type ?? '').trim();
  if (!raw) return raw;
  return LEGACY_OPERATOR_TYPE_ALIASES[raw] ?? raw;
}

function normalizePort(
  operatorType: string,
  rawPort: Record<string, unknown>,
  direction: 'input' | 'output'
): FlowPortData {
  const name = String(rawPort.name ?? rawPort.Name ?? '');
  const declaredType = rawPort.type ?? rawPort.Type ?? rawPort.dataType ?? rawPort.DataType ?? 0;
  const canonicalType = resolveCanonicalPortType(operatorType, name, direction, declaredType);
  return {
    id: String(rawPort.id ?? rawPort.Id ?? generateFlowUuid()),
    name,
    displayName: String(rawPort.displayName ?? rawPort.DisplayName ?? name),
    description: String(rawPort.description ?? rawPort.Description ?? ''),
    type: canonicalType,
    dataType: canonicalType,
    isRequired: Boolean(rawPort.isRequired ?? rawPort.IsRequired ?? false),
  };
}

function normalizeNodeParameters(rawParameters: unknown): OperatorParameter[] {
  if (!Array.isArray(rawParameters)) return [];
  return clonePlain(rawParameters as OperatorParameter[]).map((param) => {
    const rec = param as Record<string, unknown>;
    const existingId = String(rec.id ?? rec.Id ?? '').trim();
    const id = existingId || generateFlowUuid();
    if ('Id' in rec && !('id' in rec)) delete rec.Id;
    return { ...param, id };
  });
}

export function deserializeFlowToGraph(
  flow: ProjectFlowData | Record<string, unknown> | null | undefined,
  operatorMap?: Map<string, OperatorMetadata>
): {
  nodes: StudioFlowNode[];
  edges: StudioFlowEdge[];
  decisionConfiguration: Record<string, unknown> | null;
} {
  if (!flow || typeof flow !== 'object') {
    return { nodes: [], edges: [], decisionConfiguration: null };
  }

  const root = flow as Record<string, unknown>;
  const projectObj = root.project as Record<string, unknown> | undefined;
  const flowData = (projectObj?.flow ?? root.flow ?? root) as Record<string, unknown>;
  const decisionConfiguration =
    (flowData.decisionConfiguration ?? flowData.DecisionConfiguration ?? null) as Record<string, unknown> | null;

  const rawOperators = (flowData.operators ?? flowData.Operators ?? flowData.nodes ?? []) as Record<string, unknown>[];
  const rawConnections = (flowData.connections ?? flowData.Connections ?? []) as Record<string, unknown>[];

  const nodes: StudioFlowNode[] = [];
  const nodeMap = new Map<string, StudioFlowNode>();

  for (const op of rawOperators) {
    const id = String(op.id ?? op.Id ?? generateFlowUuid());
    const operatorType = normalizeOperatorType(op.type ?? op.Type);
    const meta = operatorMap?.get(operatorType);
    const title = String(op.name ?? op.Name ?? op.title ?? meta?.displayName ?? operatorType);
    const rawInputs = (op.inputPorts ?? op.InputPorts ?? op.inputs ?? []) as Record<string, unknown>[];
    const rawOutputs = (op.outputPorts ?? op.OutputPorts ?? op.outputs ?? []) as Record<string, unknown>[];
    const inputs = rawInputs.map((p) => normalizePort(operatorType, p, 'input'));
    const outputs = rawOutputs.map((p) => normalizePort(operatorType, p, 'output'));
    const parameters = normalizeNodeParameters(op.parameters ?? op.Parameters ?? []);
    const metadata = (op.metadata ?? op.Metadata) as Record<string, unknown> | undefined;
    const isEnabled = op.isEnabled ?? op.IsEnabled;
    const disabled = isEnabled === false || op.disabled === true;
    const color = String(
      op.color ??
        meta?.color ??
        (operatorType === 'ImageAcquisition'
          ? '#52c41a'
          : operatorType === 'ResultOutput'
            ? '#595959'
            : getOperatorColor(operatorType, meta?.category))
    );

    const node: StudioFlowNode = {
      id,
      type: 'operator',
      position: {
        x: Number(op.x ?? op.X ?? 0) || 0,
        y: Number(op.y ?? op.Y ?? 0) || 0,
      },
      data: {
        title,
        operatorType,
        category: String(meta?.category ?? ''),
        color,
        iconName: meta?.iconName ?? null,
        iconPath: (op.iconPath as string | undefined) ?? meta?.iconPath ?? null,
        disabled,
        inputs,
        outputs,
        parameters,
        ...(metadata && typeof metadata === 'object' ? { metadata: clonePlain(metadata) } : {}),
        systemNode: Boolean(op._systemNode),
      },
    };
    nodes.push(node);
    nodeMap.set(id, node);
  }

  const edges: StudioFlowEdge[] = [];
  for (const conn of rawConnections) {
    const id = String(conn.id ?? conn.Id ?? generateFlowUuid());
    const sourceId = String(conn.sourceOperatorId ?? conn.SourceOperatorId ?? conn.source ?? '');
    const targetId = String(conn.targetOperatorId ?? conn.TargetOperatorId ?? conn.target ?? '');
    if (!sourceId || !targetId || sourceId === EMPTY_GUID || targetId === EMPTY_GUID) continue;

    const sourceNode = nodeMap.get(sourceId);
    const targetNode = nodeMap.get(targetId);
    const rawSourcePortId = conn.sourcePortId ?? conn.SourcePortId;
    const rawTargetPortId = conn.targetPortId ?? conn.TargetPortId;

    let sourcePort: FlowPortData | undefined;
    if (rawSourcePortId) {
      if (!sourceNode) {
        throw new Error(`[FlowGraph] Cannot restore connection ${id}: source operator ${sourceId} is missing.`);
      }
      sourcePort = sourceNode.data?.outputs.find((p) => p.id === String(rawSourcePortId));
      if (!sourcePort) {
        throw new Error(`[FlowGraph] Cannot restore connection ${id}: source port ${String(rawSourcePortId)} was not found on operator ${sourceId}.`);
      }
    } else {
      sourcePort = sourceNode?.data?.outputs[Number(conn.sourcePort ?? 0)];
    }

    let targetPort: FlowPortData | undefined;
    if (rawTargetPortId) {
      if (!targetNode) {
        throw new Error(`[FlowGraph] Cannot restore connection ${id}: target operator ${targetId} is missing.`);
      }
      targetPort = targetNode.data?.inputs.find((p) => p.id === String(rawTargetPortId));
      if (!targetPort) {
        throw new Error(`[FlowGraph] Cannot restore connection ${id}: target port ${String(rawTargetPortId)} was not found on operator ${targetId}.`);
      }
    } else {
      targetPort = targetNode?.data?.inputs[Number(conn.targetPort ?? 0)];
    }

    if (!sourcePort || !targetPort) continue;

    const sourceType = resolveCanonicalPortType(
      sourceNode?.data?.operatorType ?? '',
      sourcePort.name,
      'output',
      sourcePort.dataType
    );
    const targetType = resolveCanonicalPortType(
      targetNode?.data?.operatorType ?? '',
      targetPort.name,
      'input',
      targetPort.dataType
    );
    const isCompatible = arePortTypesCompatible(sourceType, targetType);
    const incompatibilityMessage = isCompatible
      ? ''
      : getPortTypeMismatchMessage(sourceType, targetType);
    const stroke = isCompatible
      ? getRefinedPortColor(sourceType)
      : '#d12f3f';
    edges.push({
      id,
      source: sourceId,
      target: targetId,
      sourceHandle: sourcePort.id,
      targetHandle: targetPort.id,
      type: 'studio',
      animated: false,
      style: isCompatible
        ? { stroke, strokeWidth: 2 }
        : { stroke, strokeWidth: 2, strokeDasharray: '6 4' },
      data: {
        sourcePortName: sourcePort.name,
        targetPortName: targetPort.name,
        dataType: sourceType,
        targetDataType: targetType,
        isCompatible,
        ...(incompatibilityMessage ? { incompatibilityMessage } : {}),
      },
    });
  }

  return {
    nodes,
    edges,
    decisionConfiguration: decisionConfiguration ? clonePlain(decisionConfiguration) : null,
  };
}

export function serializeGraphToFlow(
  nodes: StudioFlowNode[],
  edges: StudioFlowEdge[],
  decisionConfiguration: Record<string, unknown> | null
): ProjectFlowData {
  const nodeMap = new Map<string, StudioFlowNode>();
  const operators = nodes.map((node) => {
    nodeMap.set(node.id, node);
    const data = node.data!;
    const meta = data.metadata && Object.keys(data.metadata).length > 0 ? clonePlain(data.metadata) : null;
    return {
      id: node.id,
      name: data.title,
      type: normalizeOperatorType(data.operatorType),
      x: Math.round(node.position.x),
      y: Math.round(node.position.y),
      ...(meta ? { metadata: meta } : {}),
      inputPorts: data.inputs.map((p) => ({
        id: p.id || generateFlowUuid(),
        name: p.name,
        displayName: p.displayName || p.name,
        description: p.description || '',
        dataType: normalizePortType(p.type || p.dataType),
        direction: 0,
        isRequired: Boolean(p.isRequired),
      })),
      outputPorts: data.outputs.map((p) => ({
        id: p.id || generateFlowUuid(),
        name: p.name,
        displayName: p.displayName || p.name,
        description: p.description || '',
        dataType: normalizePortType(p.type || p.dataType),
        direction: 1,
        isRequired: false,
      })),
      parameters: (data.parameters || []).map((p) => {
        const rec = p as Record<string, unknown>;
        return {
          id: String(rec.id ?? rec.Id ?? generateFlowUuid()),
          name: String(rec.name ?? rec.Name ?? ''),
          displayName: String(rec.displayName ?? rec.DisplayName ?? rec.name ?? ''),
          description: (rec.description ?? rec.Description ?? null) as string | null,
          value: rec.value !== undefined ? clonePlain(rec.value) : clonePlain(rec.defaultValue ?? null),
          defaultValue: clonePlain(rec.defaultValue ?? rec.DefaultValue ?? null),
          minValue: rec.minValue ?? rec.MinValue ?? rec.min ?? rec.Min ?? null,
          maxValue: rec.maxValue ?? rec.MaxValue ?? rec.max ?? rec.Max ?? null,
          dataType: rec.dataType ?? rec.DataType ?? rec.type ?? rec.Type,
          isRequired: Boolean(rec.isRequired ?? rec.IsRequired ?? false),
          options: clonePlain(rec.options ?? rec.Options ?? null),
        };
      }),
      isEnabled: data.disabled !== true,
    };
  });

  const connections = edges
    .filter((edge) => edge.source && edge.target && edge.source !== EMPTY_GUID && edge.target !== EMPTY_GUID)
    .map((edge) => {
      const sourceNode = nodeMap.get(edge.source);
      const targetNode = nodeMap.get(edge.target);
      const sourcePort = sourceNode?.data?.outputs.find((p) => p.id === edge.sourceHandle);
      const targetPort = targetNode?.data?.inputs.find((p) => p.id === edge.targetHandle);
      if (!sourcePort || !targetPort) return null;
      return {
        id: edge.id || generateFlowUuid(),
        sourceOperatorId: edge.source,
        sourcePortId: sourcePort.id,
        targetOperatorId: edge.target,
        targetPortId: targetPort.id,
      };
    })
    .filter((conn): conn is NonNullable<typeof conn> => conn !== null);

  return {
    operators,
    connections,
    decisionConfiguration: decisionConfiguration ? clonePlain(decisionConfiguration) : null,
  };
}

export function toFlowOperatorNode(node: StudioFlowNode | null | undefined): FlowOperatorNode | null {
  if (!node || !node.data) return null;
  const data = node.data;
  return {
    id: node.id,
    type: data.operatorType,
    title: data.title,
    name: data.title,
    color: data.color,
    iconPath: data.iconPath ?? undefined,
    x: Math.round(node.position.x),
    y: Math.round(node.position.y),
    disabled: data.disabled,
    isEnabled: !data.disabled,
    inputs: clonePlain(data.inputs) as unknown as Record<string, unknown>[],
    outputs: clonePlain(data.outputs) as unknown as Record<string, unknown>[],
    parameters: clonePlain(data.parameters),
    ...(data.metadata ? { metadata: clonePlain(data.metadata) } : {}),
  };
}

export function createOperatorFlowNode(
  operator: OperatorMetadata,
  worldX: number,
  worldY: number
): StudioFlowNode {
  const plainOp = clonePlain(operator) as Record<string, unknown>;
  const config = buildOperatorNodeConfig(operator.type, plainOp) as Record<string, unknown>;
  const canonicalType = normalizeOperatorType(operator.type);
  const rawInputs = (config.inputs ?? operator.inputPorts ?? []) as Record<string, unknown>[];
  const rawOutputs = (config.outputs ?? operator.outputPorts ?? []) as Record<string, unknown>[];

  return {
    id: generateFlowUuid(),
    type: 'operator',
    position: { x: Math.round(worldX), y: Math.round(worldY) },
    data: {
      title: String(config.title ?? operator.displayName ?? canonicalType),
      operatorType: canonicalType,
      category: String(operator.category ?? ''),
      color: String(config.color ?? operator.color ?? getOperatorColor(canonicalType, operator.category)),
      iconName: operator.iconName ?? null,
      iconPath: (config.iconPath as string | undefined) ?? operator.iconPath ?? null,
      disabled: false,
      inputs: rawInputs.map((p) => normalizePort(canonicalType, p, 'input')),
      outputs: rawOutputs.map((p) => normalizePort(canonicalType, p, 'output')),
      parameters: normalizeNodeParameters(config.parameters ?? operator.parameters ?? []),
    },
  };
}

export { findIncompatibleFlowEdges, resolveCanonicalPortType, type IncompatibleFlowEdgeDiagnostic };

export {
  buildNodeHelpText,
  clampCanvasMenuPos,
  computeGlobalVarBadgeMap,
  duplicateSubgraph,
  extractFinalDecisionSourceNodeId,
  FlowHistoryStack,
  patchNodeParametersInGraph,
  STUDIO_CANVAS_OVERLAY_KEY,
  validateAndBuildEdge,
  type StudioCanvasOverlayContext,
} from '@/lib/flowGraphEditing';
