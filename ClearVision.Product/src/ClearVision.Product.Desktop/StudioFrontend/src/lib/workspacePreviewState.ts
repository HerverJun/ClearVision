import type { NodeRuntimeStatus } from '@/lib/flowNodeVisuals';
import type { FlowOperatorNode, NodePreviewResult, OperatorParameter, ProjectFlowData } from '@/types/studio';

export const NODE_PREVIEW_CACHE_LIMIT = 12;

export interface CachedNodePreview {
  nodeId: string;
  result: NodePreviewResult | null;
  error: string | null;
  lastUpdatedAt: string | null;
  flowRevision: number;
  inputImage: string | null;
}

export function isCachedPreviewFresh(
  entry: CachedNodePreview,
  flowRevision: number,
  inputImage: string | null
): boolean {
  return entry.flowRevision === flowRevision && entry.inputImage === inputImage;
}

export function setLruNodePreview(
  cache: Map<string, CachedNodePreview>,
  entry: CachedNodePreview,
  maxEntries = NODE_PREVIEW_CACHE_LIMIT
): void {
  if (cache.has(entry.nodeId)) {
    cache.delete(entry.nodeId);
  }
  cache.set(entry.nodeId, entry);
  while (cache.size > maxEntries) {
    const oldestKey = cache.keys().next().value;
    if (oldestKey === undefined) break;
    cache.delete(oldestKey);
  }
}

export function touchLruNodePreview(
  cache: Map<string, CachedNodePreview>,
  nodeId: string
): CachedNodePreview | null {
  const existing = cache.get(nodeId);
  if (!existing) return null;
  cache.delete(nodeId);
  cache.set(nodeId, existing);
  return existing;
}

export function resolveFlowOperatorNode(
  flow: ProjectFlowData | null | undefined,
  nodeId: string
): FlowOperatorNode | null {
  const operators = Array.isArray(flow?.operators) ? flow.operators : [];
  const raw = operators.find((op) => String(op.id ?? op.Id ?? '') === nodeId);
  if (!raw) return null;
  return {
    id: String(raw.id ?? raw.Id ?? nodeId),
    type: String(raw.type ?? raw.Type ?? ''),
    name: String(raw.name ?? raw.Name ?? raw.title ?? ''),
    title: String(raw.title ?? raw.name ?? raw.Name ?? ''),
    parameters: Array.isArray(raw.parameters ?? raw.Parameters)
      ? ((raw.parameters ?? raw.Parameters) as OperatorParameter[])
      : [],
  };
}

export function extractPreviewParameters(node: FlowOperatorNode | null): Record<string, unknown> {
  const parameters: Record<string, unknown> = {};
  for (const param of Array.isArray(node?.parameters) ? node.parameters : []) {
    const key = String(param.name ?? param.Name ?? '');
    if (key) parameters[key] = param.value ?? param.Value ?? param.defaultValue;
  }
  return parameters;
}

export function mergeExecutedNodeStatuses(
  current: ReadonlyMap<string, NodeRuntimeStatus>,
  response: NodePreviewResult
): Map<string, NodeRuntimeStatus> {
  const next = new Map(current);
  if (response.executedOperators?.length) {
    for (const op of response.executedOperators) {
      next.set(op.operatorId, {
        state: op.isSuccess ? 'success' : 'error',
        executionTimeMs: op.executionTimeMs,
        executionOrder: op.executionOrder,
        errorMessage: op.isSuccess ? null : (response.errorMessage ?? null),
      });
    }
  } else if (response.targetNodeId) {
    next.set(response.targetNodeId, {
      state: response.success ? 'success' : 'error',
      executionTimeMs: response.executionTimeMs,
      errorMessage: response.errorMessage ?? null,
    });
  }
  return next;
}
