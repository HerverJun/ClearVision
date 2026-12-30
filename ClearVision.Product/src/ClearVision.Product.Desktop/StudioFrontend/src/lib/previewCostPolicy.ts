import { normalizeAcquisitionSourceType } from '@/engine/shared/parameterDependencyRules.js';

export interface OperatorPreviewCostPolicy {
  level: 'light' | 'high';
  autoPreviewAllowed: boolean;
  reason: string | null;
  timeoutMs: number;
}

const DEFAULT_PREVIEW_TIMEOUT_MS = 15000;
const HIGH_COST_PREVIEW_TIMEOUT_MS = 30000;

const EXTERNAL_IO_OPERATOR_TYPES = new Set([
  'TcpCommunication',
  'ModbusCommunication',
  'SiemensS7Communication',
  'MitsubishiMcCommunication',
  'OmronFinsCommunication',
  'SerialCommunication',
  'HttpRequest',
]);

const HIGH_COST_OPERATOR_TYPES = new Set([
  'DeepLearning',
  'OnnxInference',
  'SemanticSegmentation',
  'SurfaceDefectDetection',
  'AnomalyDetection',
  'OcrRecognition',
  'TemplateMatch',
  'TemplateMatching',
  'ShapeMatching',
  'PlanarMatching',
  'AkazeFeatureMatch',
  'OrbFeatureMatch',
  'LocalDeformableMatching',
  'PPFMatch',
  'RansacPlaneSegmentation',
  'PPFEstimation',
]);

const LIGHT_AUTO_PREVIEW_OPERATOR_TYPES = new Set([
  'BlobLabeling',
  'BoxFilter',
  'BoxNms',
  'CaliperTool',
  'DetectionSequenceJudge',
  'DualModalVoting',
  'EdgePairDefect',
  'FrequencyFilter',
  'GeometricTolerance',
  'GlcmTexture',
  'HistogramAnalysis',
  'LineMeasurement',
  'ParallelLineFind',
  'PhaseClosure',
  'QuadrilateralFind',
]);

const HIGH_COST_METADATA_TOKENS = new Set([
  'ai-model',
  'onnx',
  'deep-learning',
  'ocr-model',
  'yolo-model',
  'template-matching',
  'feature-matching',
]);

function getParameterValue(parameters: unknown, ...candidateNames: string[]): unknown {
  if (!Array.isArray(parameters)) return undefined;
  const normalized = candidateNames.map((n) => n.toLowerCase());
  for (const param of parameters) {
    if (!param || typeof param !== 'object') continue;
    const record = param as Record<string, unknown>;
    const name = String(record.name ?? record.Name ?? '').toLowerCase();
    if (normalized.includes(name)) {
      return record.value ?? record.Value ?? record.defaultValue ?? record.DefaultValue;
    }
  }
  return undefined;
}

function isCameraAcquisitionSourceNode(node: Record<string, unknown>): boolean {
  if (node.type !== 'ImageAcquisition') return false;
  const sourceTypeRaw = getParameterValue(node.parameters, 'SourceType', 'sourceType');
  return normalizeAcquisitionSourceType(sourceTypeRaw) === 'camera';
}

function normalizeText(value: unknown): string {
  return String(value ?? '').trim().toLowerCase();
}

function normalizeMetadataToken(value: unknown): string {
  return normalizeText(value)
    .replace(/[_\s]+/g, '-')
    .replace(/^-+|-+$/g, '');
}

function collectMetadataTokenValues(value: unknown, tokens: Set<string>): void {
  if (value === null || value === undefined) return;
  if (Array.isArray(value)) {
    value.forEach((item) => collectMetadataTokenValues(item, tokens));
    return;
  }
  const text = normalizeText(value);
  if (!text) return;
  tokens.add(normalizeMetadataToken(text));
  text
    .split(/[;,|/]+/u)
    .map(normalizeMetadataToken)
    .filter(Boolean)
    .forEach((token) => tokens.add(token));
}

function getMetadataTokens(metadata: Record<string, unknown> | null | undefined): Set<string> {
  const tokens = new Set<string>();
  const tags = metadata?.tags ?? metadata?.Tags ?? [];
  const keywords = metadata?.keywords ?? metadata?.Keywords ?? [];
  [
    metadata?.type,
    metadata?.Type,
    metadata?.category,
    metadata?.Category,
    tags,
    keywords,
  ].forEach((value) => collectMetadataTokenValues(value, tokens));
  return tokens;
}

export function getOperatorPreviewCostPolicy(
  node: Record<string, unknown> | null | undefined,
  metadata: Record<string, unknown> | null = null
): OperatorPreviewCostPolicy {
  if (!node) {
    return {
      level: 'light',
      autoPreviewAllowed: true,
      reason: null,
      timeoutMs: DEFAULT_PREVIEW_TIMEOUT_MS,
    };
  }

  if (isCameraAcquisitionSourceNode(node)) {
    return {
      level: 'high',
      autoPreviewAllowed: false,
      reason: '相机采集已暂停自动预览，请手动预览。',
      timeoutMs: HIGH_COST_PREVIEW_TIMEOUT_MS,
    };
  }

  const type = String(node.type || metadata?.type || metadata?.Type || '');
  if (EXTERNAL_IO_OPERATOR_TYPES.has(type)) {
    return {
      level: 'high',
      autoPreviewAllowed: false,
      reason: '通讯算子已暂停自动预览，配置连接后请手动预览。',
      timeoutMs: DEFAULT_PREVIEW_TIMEOUT_MS,
    };
  }
  if (LIGHT_AUTO_PREVIEW_OPERATOR_TYPES.has(type)) {
    return {
      level: 'light',
      autoPreviewAllowed: true,
      reason: null,
      timeoutMs: DEFAULT_PREVIEW_TIMEOUT_MS,
    };
  }

  const metadataTokens = getMetadataTokens(metadata);
  const isHighCost =
    HIGH_COST_OPERATOR_TYPES.has(type) ||
    Array.from(metadataTokens).some((token) => HIGH_COST_METADATA_TOKENS.has(token));

  if (isHighCost) {
    return {
      level: 'high',
      autoPreviewAllowed: false,
      reason: '高成本算子已暂停自动预览，请手动预览。',
      timeoutMs: HIGH_COST_PREVIEW_TIMEOUT_MS,
    };
  }

  return {
    level: 'light',
    autoPreviewAllowed: true,
    reason: null,
    timeoutMs: DEFAULT_PREVIEW_TIMEOUT_MS,
  };
}

/**
 * 校验目标节点及其整个启用上游依赖子图是否全部允许自动预览（无相机采集、无高成本 AI/匹配算子）。
 * 用于节点间切换时的智能衔接自动预览门控，防止选中轻量下游节点时意外触发上游高成本算子。
 */
export function isUpstreamChainAutoPreviewSafe(
  targetNodeId: string,
  flow: { operators?: Record<string, unknown>[]; connections?: Record<string, unknown>[] } | null | undefined,
  operatorMap: ReadonlyMap<string, Record<string, unknown>> | null | undefined,
  fallbackNode?: Record<string, unknown> | null
): boolean {
  const operators = Array.isArray(flow?.operators) ? flow.operators : [];
  if (!targetNodeId || operators.length === 0) {
    if (!fallbackNode) return false;
    const type = String(fallbackNode.type ?? '');
    return getOperatorPreviewCostPolicy(fallbackNode, operatorMap?.get(type) ?? null).autoPreviewAllowed;
  }

  const opById = new Map<string, Record<string, unknown>>();
  for (const op of operators) {
    const id = String(op.id ?? op.Id ?? '').trim();
    if (id) opById.set(id, op);
  }

  if (!opById.has(targetNodeId)) {
    if (!fallbackNode) return false;
    const type = String(fallbackNode.type ?? '');
    return getOperatorPreviewCostPolicy(fallbackNode, operatorMap?.get(type) ?? null).autoPreviewAllowed;
  }

  const incomingByTarget = new Map<string, string[]>();
  const connections = Array.isArray(flow?.connections) ? flow.connections : [];
  for (const conn of connections) {
    const src = String(conn.sourceOperatorId ?? conn.SourceOperatorId ?? conn.source ?? '').trim();
    const tgt = String(conn.targetOperatorId ?? conn.TargetOperatorId ?? conn.target ?? '').trim();
    if (!src || !tgt) continue;
    const list = incomingByTarget.get(tgt);
    if (list) list.push(src);
    else incomingByTarget.set(tgt, [src]);
  }

  const visited = new Set<string>();
  const stack = [targetNodeId];
  while (stack.length > 0) {
    const currentId = stack.pop()!;
    if (visited.has(currentId)) continue;
    visited.add(currentId);

    const op = opById.get(currentId);
    if (!op) continue;
    const isEnabled = op.isEnabled ?? op.IsEnabled;
    const disabled = isEnabled === false || op.disabled === true;
    if (!disabled) {
      const type = String(op.type ?? op.Type ?? '');
      const normalizedOp = {
        ...op,
        type,
        parameters: op.parameters ?? op.Parameters,
      };
      const policy = getOperatorPreviewCostPolicy(normalizedOp, operatorMap?.get(type) ?? null);
      if (!policy.autoPreviewAllowed) {
        return false;
      }
    }

    const sources = incomingByTarget.get(currentId);
    if (sources) {
      for (const srcId of sources) {
        if (!visited.has(srcId)) stack.push(srcId);
      }
    }
  }

  return true;
}
