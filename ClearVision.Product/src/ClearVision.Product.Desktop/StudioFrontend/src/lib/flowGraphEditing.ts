import type { Connection } from '@vue-flow/core';
import {
  arePortTypesCompatible,
  getPortTypeMismatchMessage,
  resolveCanonicalPortType,
} from '@/engine/core/canvas/portTypeCompatibility.mjs';
import { getRefinedPortColor, type NodeRuntimeStatus } from '@/lib/flowNodeVisuals';
import type { ActiveConnectionContext, NodeConnectedPorts } from '@/lib/flowPortVisibility';
import type { OperatorMetadata, OperatorParameter } from '@/types/studio';
import {
  clonePlain,
  generateFlowUuid,
  type FlowGraphSnapshot,
  type NodeGlobalVarBadges,
  type StudioFlowEdge,
  type StudioFlowNode,
} from '@/lib/flowGraphBridge';

export interface StudioCanvasOverlayContext {
  decisionSourceNodeId: { readonly value: string | null };
  globalVarBadges: { readonly value: Map<string, NodeGlobalVarBadges> };
  readOnly: { readonly value: boolean };
  connectedPortIndex: { readonly value: Map<string, NodeConnectedPorts> };
  expandedNodeIds: { readonly value: ReadonlySet<string> };
  activeConnection: { readonly value: ActiveConnectionContext | null };
  hoveredNodeId: { readonly value: string | null };
  nodeRuntimeStatuses: { readonly value: ReadonlyMap<string, NodeRuntimeStatus> };
  onToggleExpand: (nodeId: string) => void;
  onRefreshNodeInternals: (nodeId: string) => void;
  onSelectNodeIntent?: (nodeId: string, event: MouseEvent) => void;
  onRunNode: (nodeId: string) => void;
  onToggleDisabled: (nodeId: string) => void;
  onDuplicateNode: (nodeId: string) => void;
  onDeleteNode: (nodeId: string) => void;
  onOpenHelp: (nodeId: string) => void;
  onDeleteEdge: (edgeId: string) => void;
}

export const STUDIO_CANVAS_OVERLAY_KEY = Symbol('cv-studio-canvas-overlay');

export function clampCanvasMenuPos(
  clientX: number,
  clientY: number,
  rect: { left: number; top: number; width: number; height: number } | null | undefined
): { x: number; y: number } {
  if (!rect) return { x: 16, y: 16 };
  return {
    x: Math.max(8, Math.min(clientX - rect.left, Math.max(8, rect.width - 196))),
    y: Math.max(8, Math.min(clientY - rect.top, Math.max(8, rect.height - 230))),
  };
}

export function inferParamDataType(value: unknown): string {
  if (typeof value === 'boolean') return 'boolean';
  if (Number.isInteger(value)) return 'int';
  if (typeof value === 'number') return 'double';
  return 'string';
}

export function patchNodeParametersInGraph(
  nodes: StudioFlowNode[],
  nodeId: string,
  patch: Record<string, unknown>,
  parameterDefinitions?: Record<string, unknown>[]
): { updated: boolean; nodes: StudioFlowNode[]; updatedNode: StudioFlowNode | null } {
  const index = nodes.findIndex((n) => n.id === nodeId);
  if (index === -1) return { updated: false, nodes, updatedNode: null };

  const target = nodes[index]!;
  const params = clonePlain(target.data?.parameters ?? []);
  let changed = false;

  for (const [name, value] of Object.entries(patch)) {
    const keyLower = name.toLowerCase();
    const existing = params.find((p) => String(p.name ?? '').toLowerCase() === keyLower);
    if (!existing) {
      const def = parameterDefinitions?.find(
        (d) => String(d.name ?? d.Name ?? '').toLowerCase() === keyLower
      );
      const existingDefId = String(def?.id ?? def?.Id ?? '').trim();
      const created: OperatorParameter = def
        ? {
            ...(clonePlain(def) as OperatorParameter),
            id: existingDefId || generateFlowUuid(),
            name: String(def.name ?? def.Name ?? name),
            value: clonePlain(value),
          }
        : {
            id: generateFlowUuid(),
            name,
            displayName: name,
            dataType: inferParamDataType(value),
            defaultValue: clonePlain(value),
            value: clonePlain(value),
          };
      params.push(created);
      changed = true;
      continue;
    }
    if (!Object.is(existing.value, value)) {
      existing.value = clonePlain(value);
      changed = true;
    }
  }

  if (!changed) return { updated: false, nodes, updatedNode: target };

  const updatedNode: StudioFlowNode = {
    ...target,
    data: { ...target.data!, parameters: params },
  };
  const nextNodes = nodes.slice();
  nextNodes[index] = updatedNode;
  return { updated: true, nodes: nextNodes, updatedNode };
}

export function validateAndBuildEdge(
  connection: Connection,
  nodes: StudioFlowNode[],
  edges: StudioFlowEdge[]
): { ok: true; edge: StudioFlowEdge; replacedEdgeIds: string[] } | { ok: false; message: string } {
  if (!connection.source || !connection.target || !connection.sourceHandle || !connection.targetHandle) {
    return { ok: false, message: '连接缺少有效的源端口或目标端口' };
  }
  if (connection.source === connection.target) {
    return { ok: false, message: '不能将算子连接到自身' };
  }

  const sourceNode = nodes.find((n) => n.id === connection.source);
  const targetNode = nodes.find((n) => n.id === connection.target);
  const sourcePort = sourceNode?.data?.outputs.find((p) => p.id === connection.sourceHandle);
  const targetPort = targetNode?.data?.inputs.find((p) => p.id === connection.targetHandle);
  if (!sourcePort || !targetPort) {
    return { ok: false, message: '未找到对应的输入或输出端口' };
  }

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
  if (!arePortTypesCompatible(sourceType, targetType)) {
    return {
      ok: false,
      message: getPortTypeMismatchMessage(sourceType, targetType),
    };
  }

  const duplicate = edges.some(
    (e) =>
      e.source === connection.source &&
      e.target === connection.target &&
      e.sourceHandle === connection.sourceHandle &&
      e.targetHandle === connection.targetHandle
  );
  if (duplicate) {
    return { ok: false, message: '该端口连接已存在' };
  }

  const replacedEdgeIds = edges
    .filter((e) => e.target === connection.target && e.targetHandle === connection.targetHandle)
    .map((e) => e.id);

  const stroke = getRefinedPortColor(sourceType);
  return {
    ok: true,
    replacedEdgeIds,
    edge: {
      id: generateFlowUuid(),
      source: connection.source,
      target: connection.target,
      sourceHandle: sourcePort.id,
      targetHandle: targetPort.id,
      type: 'studio',
      animated: false,
      style: { stroke, strokeWidth: 2 },
      data: {
        sourcePortName: sourcePort.name,
        targetPortName: targetPort.name,
        dataType: sourceType,
        targetDataType: targetType,
        isCompatible: true,
      },
    },
  };
}

export function duplicateSubgraph(
  sourceNodes: StudioFlowNode[],
  sourceEdges: StudioFlowEdge[],
  offsetX = 48,
  offsetY = 48
): { nodes: StudioFlowNode[]; edges: StudioFlowEdge[] } {
  const nodeIdMap = new Map<string, string>();
  const portIdMap = new Map<string, string>();
  const selectedIds = new Set(sourceNodes.map((n) => n.id));

  const clonedNodes: StudioFlowNode[] = sourceNodes.map((node) => {
    const newNodeId = generateFlowUuid();
    nodeIdMap.set(node.id, newNodeId);
    const data = clonePlain(node.data!);
    data.inputs = data.inputs.map((p) => {
      const nextId = generateFlowUuid();
      portIdMap.set(p.id, nextId);
      return { ...p, id: nextId };
    });
    data.outputs = data.outputs.map((p) => {
      const nextId = generateFlowUuid();
      portIdMap.set(p.id, nextId);
      return { ...p, id: nextId };
    });
    data.parameters = data.parameters.map((p) => ({ ...p, id: generateFlowUuid() }));
    return {
      id: newNodeId,
      type: 'operator',
      selected: true,
      position: {
        x: Math.round(node.position.x + offsetX),
        y: Math.round(node.position.y + offsetY),
      },
      data,
    };
  });

  const clonedEdges: StudioFlowEdge[] = [];
  for (const e of sourceEdges) {
    if (!selectedIds.has(e.source) || !selectedIds.has(e.target)) continue;
    const nextSource = nodeIdMap.get(e.source);
    const nextTarget = nodeIdMap.get(e.target);
    const nextSourceHandle = e.sourceHandle ? portIdMap.get(e.sourceHandle) : undefined;
    const nextTargetHandle = e.targetHandle ? portIdMap.get(e.targetHandle) : undefined;
    if (!nextSource || !nextTarget || !nextSourceHandle || !nextTargetHandle) continue;
    clonedEdges.push({
      ...clonePlain(e),
      id: generateFlowUuid(),
      selected: false,
      source: nextSource,
      target: nextTarget,
      sourceHandle: nextSourceHandle,
      targetHandle: nextTargetHandle,
    });
  }

  return { nodes: clonedNodes, edges: clonedEdges };
}

export function buildNodeHelpText(
  node: StudioFlowNode,
  metadata?: OperatorMetadata | null
): string {
  const data = node.data!;
  const displayName = metadata?.displayName || data.title || data.operatorType;
  const description = metadata?.description || '暂无说明';
  const category = metadata?.category || data.category || '未分类';
  const inputs = data.inputs.length > 0
    ? data.inputs.map((p) => `${p.displayName || p.name}(${p.dataType || 'Any'})`).join('，')
    : '无';
  const outputs = data.outputs.length > 0
    ? data.outputs.map((p) => `${p.displayName || p.name}(${p.dataType || 'Any'})`).join('，')
    : '无';
  const requiredParams = (metadata?.parameters ?? data.parameters ?? [])
    .filter((p) => Boolean(p.isRequired))
    .map((p) => p.displayName || p.name)
    .filter(Boolean);

  return [
    `算子：${displayName}`,
    `类型：${data.operatorType}`,
    `分类：${category}`,
    `用途：${description}`,
    `输入：${inputs}`,
    `输出：${outputs}`,
    `必填参数：${requiredParams.length > 0 ? requiredParams.join('，') : '无'}`,
  ].join('\n');
}

export function computeGlobalVarBadgeMap(
  schema: Record<string, unknown> | null | undefined
): Map<string, NodeGlobalVarBadges> {
  const map = new Map<string, NodeGlobalVarBadges>();
  if (!schema || typeof schema !== 'object') return map;

  const varNames = new Map<string, string>();
  const variables = (schema.variables ?? schema.Variables ?? []) as Record<string, unknown>[];
  for (const v of variables) {
    const id = String(v.id ?? v.Id ?? '').trim();
    if (id) varNames.set(id.toLowerCase(), String(v.name ?? v.Name ?? id));
  }

  const ensure = (opId: string) => {
    const key = opId.trim().toLowerCase();
    let entry = map.get(key);
    if (!entry) {
      entry = { reads: [], writes: [] };
      map.set(key, entry);
    }
    return entry;
  };

  const sources = (schema.sourceBindings ?? schema.SourceBindings ?? []) as Record<string, unknown>[];
  for (const b of sources) {
    const opId = String(b.operatorId ?? b.OperatorId ?? b.sourceOperatorId ?? '').trim();
    const varId = String(b.variableId ?? b.VariableId ?? '').trim();
    if (opId) ensure(opId).writes.push(varNames.get(varId.toLowerCase()) || varId || '变量');
  }

  const targets = (schema.targetBindings ?? schema.TargetBindings ?? []) as Record<string, unknown>[];
  for (const b of targets) {
    const opId = String(b.operatorId ?? b.OperatorId ?? b.targetOperatorId ?? '').trim();
    const varId = String(b.variableId ?? b.VariableId ?? '').trim();
    if (opId) ensure(opId).reads.push(varNames.get(varId.toLowerCase()) || varId || '变量');
  }

  return map;
}

export function extractFinalDecisionSourceNodeId(
  decisionConfig: Record<string, unknown> | null | undefined
): string | null {
  if (!decisionConfig || typeof decisionConfig !== 'object') return null;
  const binding = (decisionConfig.finalDecisionBinding ??
    decisionConfig.FinalDecisionBinding) as Record<string, unknown> | undefined;
  const opId = binding?.sourceOperatorId ?? binding?.SourceOperatorId;
  return typeof opId === 'string' && opId.trim() ? opId.trim() : null;
}

export class FlowHistoryStack {
  private past: FlowGraphSnapshot[] = [];
  private future: FlowGraphSnapshot[] = [];
  private readonly maxDepth: number;

  constructor(maxDepth = 40) {
    this.maxDepth = maxDepth;
  }

  get canUndo(): boolean {
    return this.past.length > 0;
  }

  get canRedo(): boolean {
    return this.future.length > 0;
  }

  push(snapshot: FlowGraphSnapshot): void {
    this.past.push(clonePlain(snapshot));
    if (this.past.length > this.maxDepth) this.past.shift();
    this.future = [];
  }

  undo(current: FlowGraphSnapshot): FlowGraphSnapshot | null {
    const previous = this.past.pop();
    if (!previous) return null;
    this.future.push(clonePlain(current));
    return previous;
  }

  redo(current: FlowGraphSnapshot): FlowGraphSnapshot | null {
    const next = this.future.pop();
    if (!next) return null;
    this.past.push(clonePlain(current));
    return next;
  }

  clear(): void {
    this.past = [];
    this.future = [];
  }
}
