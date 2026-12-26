import type { Component } from 'vue';
import {
  Activity,
  Box,
  Camera,
  CheckCircle2,
  Code2,
  Cpu,
  Crosshair,
  Database,
  Eye,
  Focus,
  GitBranch,
  Layers,
  Palette,
  Ruler,
  ScanSearch,
  Send,
  SlidersHorizontal,
  Sparkles,
  Variable,
  Wrench,
} from 'lucide-vue-next';
import { resolvePortTypeName } from '@/engine/core/canvas/portTypeCompatibility.mjs';
import {
  resolveCategoryIconDef,
  resolveOperatorIconDef,
  type OperatorSvgIconDef,
} from '@/lib/operatorIcons';
import type { NodePreviewResult, OperatorParameter } from '@/types/studio';

export interface NodeRuntimeStatus {
  state: 'idle' | 'running' | 'success' | 'error';
  executionTimeMs?: number | null;
  executionOrder?: number | null;
  errorMessage?: string | null;
}

export interface NodeVisualPreset {
  accent: string;
  softBg: string;
  icon: Component;
  svgIcon: OperatorSvgIconDef;
  groupLabel: string;
}

const makeGroup = (token: string, icon: Component, groupLabel: string): NodeVisualPreset => ({
  accent: `var(--cv-op-${token})`,
  softBg: `color-mix(in srgb, var(--cv-op-${token}) 14%, transparent)`,
  icon,
  svgIcon: resolveCategoryIconDef(groupLabel),
  groupLabel,
});

const VISUAL_GROUPS = {
  acquisition: makeGroup('acquisition', Camera, '采集'),
  preprocess: makeGroup('preprocess', SlidersHorizontal, '预处理'),
  color: makeGroup('color', Palette, '颜色'),
  region: makeGroup('region', Layers, '区域'),
  locate: makeGroup('locate', Crosshair, '定位'),
  measure: makeGroup('measure', Ruler, '测量'),
  detect: makeGroup('detect', ScanSearch, '检测'),
  ai: makeGroup('ai', Sparkles, 'AI 推理'),
  calibration: makeGroup('calibration', Focus, '标定'),
  cloud3d: makeGroup('cloud3d', Box, '3D 点云'),
  logic: makeGroup('logic', GitBranch, '流程控制'),
  variable: makeGroup('variable', Variable, '变量'),
  comm: makeGroup('comm', Send, '通信'),
  judgment: makeGroup('judgment', CheckCircle2, '判定输出'),
  script: makeGroup('script', Code2, '脚本'),
  storage: makeGroup('storage', Database, '存储'),
  frequency: makeGroup('frequency', Activity, '频域'),
  generic: makeGroup('generic', Wrench, '算子'),
} as const satisfies Record<string, NodeVisualPreset>;

export function resolveCategoryVisualPreset(category?: string | null): NodeVisualPreset {
  const cat = String(category || '').trim();
  const svgIcon = resolveCategoryIconDef(cat);

  if (/采集|输入/.test(cat)) return { ...VISUAL_GROUPS.acquisition, svgIcon };
  if (/AI|推理|深度学习/i.test(cat)) return { ...VISUAL_GROUPS.ai, svgIcon };
  if (/检测|缺陷|识别|特征/.test(cat)) return { ...VISUAL_GROUPS.detect, svgIcon };
  if (/定位|匹配/.test(cat)) return { ...VISUAL_GROUPS.locate, svgIcon };
  if (/测量|几何/.test(cat)) return { ...VISUAL_GROUPS.measure, svgIcon };
  if (/标定|坐标/.test(cat)) return { ...VISUAL_GROUPS.calibration, svgIcon };
  if (/区域|分割|形态/.test(cat)) return { ...VISUAL_GROUPS.region, svgIcon };
  if (/颜色/.test(cat)) return { ...VISUAL_GROUPS.color, svgIcon };
  if (/通信/.test(cat)) return { ...VISUAL_GROUPS.comm, svgIcon };
  if (/控制|逻辑/.test(cat)) return { ...VISUAL_GROUPS.logic, svgIcon };
  if (/变量/.test(cat)) return { ...VISUAL_GROUPS.variable, svgIcon };
  if (/输出|判定/.test(cat)) return { ...VISUAL_GROUPS.judgment, svgIcon };
  if (/脚本/.test(cat)) return { ...VISUAL_GROUPS.script, svgIcon };
  if (/存储|保存|数据/.test(cat)) return { ...VISUAL_GROUPS.storage, svgIcon };
  if (/频域/.test(cat)) return { ...VISUAL_GROUPS.frequency, svgIcon };
  if (/3D|点云/i.test(cat)) return { ...VISUAL_GROUPS.cloud3d, svgIcon };
  if (/预处理|图像|纹理/.test(cat)) return { ...VISUAL_GROUPS.preprocess, svgIcon };

  return { ...VISUAL_GROUPS.generic, icon: Cpu, svgIcon };
}

function resolveNodeGroupVisualPreset(
  operatorType: string,
  category?: string | null
): NodeVisualPreset {
  const type = String(operatorType || '').trim();
  const cat = String(category || '').trim();

  if (type === 'ImageAcquisition' || type === 'TriggerModule' || type === 'FrameChangeTrigger') {
    return VISUAL_GROUPS.acquisition;
  }
  if (type === 'ResultJudgment' || type === 'ResultOutput' || type === 'DetectionSequenceJudge') {
    return VISUAL_GROUPS.judgment;
  }
  if (type === 'DeepLearning' || type === 'SemanticSegmentation' || type === 'AnomalyDetection') {
    return VISUAL_GROUPS.ai;
  }
  if (type === 'OcrRecognition' || type === 'CodeRecognition') {
    return { ...VISUAL_GROUPS.detect, icon: Eye };
  }
  if (type === 'ScriptOperator') return VISUAL_GROUPS.script;
  if (type === 'DatabaseWrite' || type === 'ImageSave' || type === 'TextSave') return VISUAL_GROUPS.storage;
  if (/Variable|CycleCounter|TimerStatistics/i.test(type)) return VISUAL_GROUPS.variable;
  if (/Calibration|Undistort|CoordinateTransform|PixelToWorld|HandEye/i.test(type)) return VISUAL_GROUPS.calibration;
  if (/Tcp|Modbus|Serial|SiemensS7|MitsubishiMc|OmronFins|HttpRequest|Mqtt/i.test(type)) return VISUAL_GROUPS.comm;
  if (/Match|Align|PositionCorrection|PointCorrection/i.test(type)) return VISUAL_GROUPS.locate;
  if (/Measure|Distance|Caliper|GeometricTolerance|Width|Gap|Angle|Circle|Line/i.test(type)) return VISUAL_GROUPS.measure;
  if (/Region|Morpholog|Threshold|Blob|Contour/i.test(type)) return VISUAL_GROUPS.region;
  if (/Color/i.test(type)) return VISUAL_GROUPS.color;
  if (/FFT|Frequency|PhaseClosure/i.test(type)) return VISUAL_GROUPS.frequency;
  if (/PPF|Voxel|Ransac|EuclideanCluster|StatisticalOutlier/i.test(type)) return VISUAL_GROUPS.cloud3d;
  if (/Branch|ForEach|TryCatch|Logic|Comparator|Delay|Aggregator|DualModalVoting/i.test(type)) return VISUAL_GROUPS.logic;
  if (/Filter|Blur|Sharpen|Clahe|Histogram|Normalize|Crop|Resize|Rotate|Affine|Perspective|Stitch|Tiling|Blend|Diff|Add|Subtract|Shading|Polar/i.test(type)) {
    return VISUAL_GROUPS.preprocess;
  }

  return resolveCategoryVisualPreset(cat);
}

export function resolveNodeVisualPreset(
  operatorType: string,
  category?: string | null
): NodeVisualPreset {
  const base = resolveNodeGroupVisualPreset(operatorType, category);
  return {
    ...base,
    svgIcon: resolveOperatorIconDef(operatorType, category),
  };
}

/**
 * 收敛版端口/连线色板（5 大清晰语义族，替换原本 17 种高饱和乱色）
 */
export function getRefinedPortColor(portType: unknown): string {
  const name = resolvePortTypeName(portType);
  if (name === 'Image') return 'var(--cv-port-image, #1f9d7a)';
  if (
    name === 'Region' ||
    name === 'Contour' ||
    name === 'Point' ||
    name === 'Rectangle' ||
    name === 'PointList' ||
    name === 'CircleData' ||
    name === 'LineData'
  ) {
    return 'var(--cv-port-geom, #3e7ca3)';
  }
  if (
    name === 'DetectionList' ||
    name === 'DetectionResult' ||
    name === 'BlobList' ||
    name === 'BlobFeatureList'
  ) {
    return 'var(--cv-port-detect, #c27b2b)';
  }
  if (name === 'Boolean') return 'var(--cv-port-bool, #b6453c)';
  return 'var(--cv-port-neutral, #748294)';
}

function findParamValue(
  parameters: OperatorParameter[] | undefined,
  ...names: string[]
): unknown {
  if (!Array.isArray(parameters)) return undefined;
  for (const name of names) {
    const lower = name.toLowerCase();
    const matched = parameters.find(
      (p) => String(p.name ?? p.Name ?? '').toLowerCase() === lower
    );
    if (matched) {
      const val = matched.value ?? matched.Value ?? matched.defaultValue ?? matched.DefaultValue;
      if (val !== undefined && val !== null && String(val).trim() !== '') {
        return val;
      }
    }
  }
  return undefined;
}

const TASK_TYPE_LABELS: Record<string, string> = {
  objectdetection: '目标检测',
  imageclassification: '图像分类',
  semanticsegmentation: '语义分割',
  auto: '自动识别',
};

/**
 * 为节点生成一行极简可读摘要（替代裸英文 operatorType）
 */
export function buildNodeCompactSummary(
  operatorType: string,
  category: string | undefined,
  parameters: OperatorParameter[] | undefined
): string {
  if (operatorType === 'DeepLearning') {
    const taskRaw = String(findParamValue(parameters, 'TaskType') ?? 'ObjectDetection');
    const taskLabel = TASK_TYPE_LABELS[taskRaw.toLowerCase()] ?? taskRaw;
    const conf = findParamValue(parameters, 'Confidence');
    return conf !== undefined ? `${taskLabel} · 置信度 ${conf}` : taskLabel;
  }
  if (operatorType === 'TemplateMatching' || operatorType === 'ShapeMatching' || operatorType === 'PlanarMatching') {
    const score = findParamValue(parameters, 'MinScore', 'Threshold', 'ScoreThreshold');
    if (score !== undefined) return `阈值 ≥ ${score}`;
  }
  if (operatorType === 'Filtering') {
    const k = findParamValue(parameters, 'KernelSize');
    const method = findParamValue(parameters, 'FilterType', 'Method');
    if (method && k) return `${method} · ${k}×${k}`;
    if (k) return `核尺寸 ${k}×${k}`;
  }
  if (operatorType === 'Thresholding') {
    const th = findParamValue(parameters, 'Threshold');
    if (th !== undefined) return `阈值 ${th}`;
  }
  if (operatorType === 'ImageAcquisition') {
    const src = String(findParamValue(parameters, 'SourceType') ?? '');
    if (src.toLowerCase() === 'camera') return '相机采集';
    if (src.toLowerCase() === 'file') return '文件图像';
  }
  return category?.trim() || operatorType;
}

export function buildNodeRuntimeStatuses(options: {
  previewResult: NodePreviewResult | null;
  previewLoading: boolean;
  previewError: string | null;
  selectedNodeId: string | null;
  previewTargetNodeId?: string | null;
  persistedStatuses?: ReadonlyMap<string, NodeRuntimeStatus> | null;
}): ReadonlyMap<string, NodeRuntimeStatus> {
  const map = new Map<string, NodeRuntimeStatus>(options.persistedStatuses ?? undefined);
  const res = options.previewResult;
  if (res?.executedOperators?.length) {
    for (const op of res.executedOperators) {
      map.set(op.operatorId, {
        state: op.isSuccess ? 'success' : 'error',
        executionTimeMs: op.executionTimeMs,
        executionOrder: op.executionOrder,
        errorMessage: op.isSuccess ? null : (res.errorMessage ?? null),
      });
    }
  } else if (res?.targetNodeId) {
    map.set(res.targetNodeId, {
      state: res.success ? 'success' : 'error',
      executionTimeMs: res.executionTimeMs,
      errorMessage: res.errorMessage ?? null,
    });
  }
  const activeRunningId = options.previewTargetNodeId ?? options.selectedNodeId;
  if (options.previewLoading && activeRunningId) {
    map.set(activeRunningId, { state: 'running' });
  } else if (options.previewError && options.selectedNodeId && !map.has(options.selectedNodeId)) {
    map.set(options.selectedNodeId, { state: 'error', errorMessage: options.previewError });
  }
  return map;
}
