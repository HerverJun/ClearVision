import { normalizeAcquisitionSourceType } from '@/engine/shared/parameterDependencyRules.js';

export interface OperatorPreviewCostPolicy {
  level: 'light' | 'high';
  autoPreviewAllowed: boolean;
  reason: string | null;
  timeoutMs: number;
}

const DEFAULT_PREVIEW_TIMEOUT_MS = 15000;
const HIGH_COST_PREVIEW_TIMEOUT_MS = 30000;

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
      reason: '相机采集会访问真实设备，自动预览已暂停；请使用手动预览或运行流程。',
      timeoutMs: HIGH_COST_PREVIEW_TIMEOUT_MS,
    };
  }

  const type = String(node.type || metadata?.type || metadata?.Type || '');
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
      reason: '该算子可能执行 AI、OCR、模板或特征匹配等高成本计算，请点击“手动预览”执行。',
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
