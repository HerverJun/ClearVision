import { CALIBRATION_3D_ICONS } from './calibration3d';
import {
  CATEGORY_ICON_REGISTRY,
  DEFAULT_OPERATOR_ICON,
  resolveCategoryIconDef,
} from './categories';
import { CONTROL_COMM_OUTPUT_ICONS } from './controlCommOutput';
import { DATA_PROCESSING_ICONS } from './dataProcessing';
import { FEATURE_DEFECT_AI_ICONS } from './featureDefectAi';
import { LOCATE_MATCH_ICONS } from './locateMatch';
import { MEASUREMENT_ICONS } from './measurement';
import { PREPROCESS_FILTER_ICONS } from './preprocessFilter';
import { PREPROCESS_GEOMETRY_ICONS } from './preprocessGeometry';
import { REGION_MORPHOLOGY_ICONS } from './regionMorphology';
import type { OperatorIconMap, OperatorSvgIconDef } from './types';

export {
  CATEGORY_ICON_REGISTRY,
  DEFAULT_OPERATOR_ICON,
  resolveCategoryIconDef,
};
export { resolveSvgPrimitiveAttrs } from './types';
export type {
  OperatorIconMap,
  OperatorSvgIconDef,
  SvgLayerRole,
  SvgPrimitive,
  SvgPrimitiveTag,
} from './types';

/**
 * 全量 159 个目录算子的专属双层线性 SVG 权威注册表（1 算子 1 独立图标）
 */
export const OPERATOR_ICON_REGISTRY: OperatorIconMap = Object.freeze({
  ...PREPROCESS_GEOMETRY_ICONS,
  ...PREPROCESS_FILTER_ICONS,
  ...REGION_MORPHOLOGY_ICONS,
  ...LOCATE_MATCH_ICONS,
  ...MEASUREMENT_ICONS,
  ...FEATURE_DEFECT_AI_ICONS,
  ...CALIBRATION_3D_ICONS,
  ...DATA_PROCESSING_ICONS,
  ...CONTROL_COMM_OUTPUT_ICONS,
});

/**
 * 兼容历史 OperatorType 别名、已禁用历史哨兵及常见 IconName 短名映射
 */
export const OPERATOR_ICON_TYPE_ALIASES: Readonly<Record<string, string>> = Object.freeze({
  // OperatorType LegacyAlias & Disabled sentinels
  Preprocessing: 'Filtering',
  GaussianBlur: 'Filtering',
  OnnxInference: 'DeepLearning',
  ModbusRtuCommunication: 'ModbusCommunication',
  MqttPublish: 'HttpRequest',

  // Historical / UI shorthand aliases
  ReadImage: 'ImageAcquisition',
  TemplateMatch: 'TemplateMatching',
  Threshold: 'Thresholding',
  BlobDetection: 'BlobAnalysis',
  CannyEdge: 'EdgeDetection',
  FindContours: 'ContourDetection',
  MeasureDistance: 'Measurement',
  BoundingBoxFilter: 'BoxFilter',
  Script: 'ScriptOperator',
  SemanticSegmentation_local: 'SemanticSegmentation',

  // Common backend IconName short keys
  camera: 'ImageAcquisition',
  filter: 'Filtering',
  edge: 'EdgeDetection',
  'edge-subpixel': 'SubpixelEdgeDetection',
  threshold: 'Thresholding',
  blob: 'BlobAnalysis',
  template: 'TemplateMatching',
  barcode: 'CodeRecognition',
  ai: 'DeepLearning',
  output: 'ResultOutput',
  caliper: 'CaliperTool',
  ruler: 'WidthMeasurement',
  modbus: 'ModbusCommunication',
  tcp: 'TcpCommunication',
  serial: 'SerialCommunication',
  s7: 'SiemensS7Communication',
  'mc-plc': 'MitsubishiMcCommunication',
  fins: 'OmronFinsCommunication',
  http: 'HttpRequest',
  database: 'DatabaseWrite',
  save: 'ImageSave',
  'save-text': 'TextSave',
  roi: 'RoiManager',
  'roi-track': 'RoiTransform',
  trigger: 'TriggerModule',
  branch: 'ConditionalBranch',
  loop: 'ForEach',
  merge: 'Aggregator',
  calc: 'MathOperation',
  logic: 'LogicGate',
  text: 'StringFormat',
  json: 'JsonExtractor',
  stats: 'Statistics',
  timer: 'TimerStatistics',
  counter: 'VariableIncrement',
  focus: 'SharpnessEvaluation',
  texture: 'GlcmTexture',
  shading: 'ShadingCorrection',
  polar: 'PolarUnwrap',
  voxel: 'VoxelDownsample',
  plane: 'RansacPlaneSegmentation',
  cluster: 'EuclideanClusterExtraction',
  ppf: 'PPFEstimation',
  match3d: 'PPFMatch',
  'text-recognition': 'OcrRecognition',
});

function normalizeLookupKey(raw: string): string {
  return raw.replace(/[-_\s]/g, '').toLowerCase();
}

const NORMALIZED_OPERATOR_KEY_INDEX: Readonly<Record<string, string>> = (() => {
  const index: Record<string, string> = {};
  for (const canonicalKey of Object.keys(OPERATOR_ICON_REGISTRY)) {
    index[normalizeLookupKey(canonicalKey)] = canonicalKey;
  }
  for (const [alias, target] of Object.entries(OPERATOR_ICON_TYPE_ALIASES)) {
    if (OPERATOR_ICON_REGISTRY[target]) {
      index[normalizeLookupKey(alias)] = target;
    }
  }
  return Object.freeze(index);
})();

/**
 * 解析规范算子图标键（命中 159 个注册算子之一则返回规范键，否则返回 null）
 */
export function resolveCanonicalOperatorIconKey(
  type?: string | null,
  iconName?: string | null
): string | null {
  for (const candidate of [type, iconName]) {
    const trimmed = String(candidate || '').trim();
    if (!trimmed) continue;

    if (OPERATOR_ICON_REGISTRY[trimmed]) return trimmed;

    const directAlias = OPERATOR_ICON_TYPE_ALIASES[trimmed];
    if (directAlias && OPERATOR_ICON_REGISTRY[directAlias]) return directAlias;

    const normalized = NORMALIZED_OPERATOR_KEY_INDEX[normalizeLookupKey(trimmed)];
    if (normalized && OPERATOR_ICON_REGISTRY[normalized]) return normalized;
  }

  return null;
}

/**
 * 解析算子双层线性 SVG 图标定义：
 * 专属算子图标 -> 别名映射图标 -> 分类专属图标 -> 默认兜底图标
 */
export function resolveOperatorIconDef(
  type?: string | null,
  category?: string | null,
  iconName?: string | null
): OperatorSvgIconDef {
  const canonicalKey = resolveCanonicalOperatorIconKey(type, iconName);
  if (canonicalKey) {
    return OPERATOR_ICON_REGISTRY[canonicalKey];
  }
  if (category && category.trim()) {
    return resolveCategoryIconDef(category);
  }
  return DEFAULT_OPERATOR_ICON;
}
