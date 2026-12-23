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
  groupLabel: string;
}

const VISUAL_GROUPS = {
  acquisition: { accent: '#1f8f73', softBg: 'rgba(31, 143, 115, 0.12)', icon: Camera, groupLabel: '采集' },
  preprocess: { accent: '#3d6f96', softBg: 'rgba(61, 111, 150, 0.12)', icon: SlidersHorizontal, groupLabel: '预处理' },
  color: { accent: '#b86c36', softBg: 'rgba(184, 108, 54, 0.12)', icon: Palette, groupLabel: '颜色' },
  region: { accent: '#2f7f8c', softBg: 'rgba(47, 127, 140, 0.12)', icon: Layers, groupLabel: '区域' },
  locate: { accent: '#b06d24', softBg: 'rgba(176, 109, 36, 0.12)', icon: Crosshair, groupLabel: '定位' },
  measure: { accent: '#4d6499', softBg: 'rgba(77, 100, 153, 0.12)', icon: Ruler, groupLabel: '测量' },
  detect: { accent: '#b6453c', softBg: 'rgba(182, 69, 60, 0.12)', icon: ScanSearch, groupLabel: '检测' },
  ai: { accent: '#8f4768', softBg: 'rgba(143, 71, 104, 0.12)', icon: Sparkles, groupLabel: 'AI 推理' },
  calibration: { accent: '#446d8c', softBg: 'rgba(68, 109, 140, 0.12)', icon: Focus, groupLabel: '标定' },
  cloud3d: { accent: '#5a6a7d', softBg: 'rgba(90, 106, 125, 0.13)', icon: Box, groupLabel: '3D 点云' },
  logic: { accent: '#6d5c94', softBg: 'rgba(109, 92, 148, 0.12)', icon: GitBranch, groupLabel: '流程控制' },
  variable: { accent: '#566494', softBg: 'rgba(86, 100, 148, 0.12)', icon: Variable, groupLabel: '变量' },
  comm: { accent: '#2e7d82', softBg: 'rgba(46, 125, 130, 0.12)', icon: Send, groupLabel: '通信' },
  judgment: { accent: '#16866f', softBg: 'rgba(22, 134, 111, 0.12)', icon: CheckCircle2, groupLabel: '判定输出' },
  script: { accent: '#5d6775', softBg: 'rgba(93, 103, 117, 0.13)', icon: Code2, groupLabel: '脚本' },
  storage: { accent: '#5d6775', softBg: 'rgba(93, 103, 117, 0.13)', icon: Database, groupLabel: '存储' },
  frequency: { accent: '#3d7294', softBg: 'rgba(61, 114, 148, 0.12)', icon: Activity, groupLabel: '频域' },
  generic: { accent: '#5b6675', softBg: 'rgba(91, 102, 117, 0.12)', icon: Wrench, groupLabel: '算子' },
} as const satisfies Record<string, NodeVisualPreset>;

export function resolveCategoryVisualPreset(category?: string | null): NodeVisualPreset {
  const cat = String(category || '').trim();

  if (/采集|输入/.test(cat)) return VISUAL_GROUPS.acquisition;
  if (/AI|推理|深度学习/i.test(cat)) return VISUAL_GROUPS.ai;
  if (/检测|缺陷|识别|特征/.test(cat)) return VISUAL_GROUPS.detect;
  if (/定位|匹配/.test(cat)) return VISUAL_GROUPS.locate;
  if (/测量|几何/.test(cat)) return VISUAL_GROUPS.measure;
  if (/标定|坐标/.test(cat)) return VISUAL_GROUPS.calibration;
  if (/区域|分割|形态/.test(cat)) return VISUAL_GROUPS.region;
  if (/颜色/.test(cat)) return VISUAL_GROUPS.color;
  if (/通信/.test(cat)) return VISUAL_GROUPS.comm;
  if (/控制|逻辑/.test(cat)) return VISUAL_GROUPS.logic;
  if (/变量/.test(cat)) return VISUAL_GROUPS.variable;
  if (/输出|判定/.test(cat)) return VISUAL_GROUPS.judgment;
  if (/脚本/.test(cat)) return VISUAL_GROUPS.script;
  if (/存储|保存|数据/.test(cat)) return VISUAL_GROUPS.storage;
  if (/频域/.test(cat)) return VISUAL_GROUPS.frequency;
  if (/3D|点云/i.test(cat)) return VISUAL_GROUPS.cloud3d;
  if (/预处理|图像|纹理/.test(cat)) return VISUAL_GROUPS.preprocess;

  return { ...VISUAL_GROUPS.generic, icon: Cpu };
}

export function resolveNodeVisualPreset(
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

/**
 * 收敛版端口/连线色板（5 大清晰语义族，替换原本 17 种高饱和乱色）
 */
export function getRefinedPortColor(portType: unknown): string {
  const name = resolvePortTypeName(portType);
  if (name === 'Image') return '#1f9d7a';
  if (
    name === 'Region' ||
    name === 'Contour' ||
    name === 'Point' ||
    name === 'Rectangle' ||
    name === 'PointList' ||
    name === 'CircleData' ||
    name === 'LineData'
  ) {
    return '#3e7ca3';
  }
  if (
    name === 'DetectionList' ||
    name === 'DetectionResult' ||
    name === 'BlobList' ||
    name === 'BlobFeatureList'
  ) {
    return '#c27b2b';
  }
  if (name === 'Boolean') return '#b6453c';
  return '#748294';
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
}): ReadonlyMap<string, NodeRuntimeStatus> {
  const map = new Map<string, NodeRuntimeStatus>();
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
  if (options.previewLoading && options.selectedNodeId) {
    map.set(options.selectedNodeId, { state: 'running' });
  } else if (options.previewError && options.selectedNodeId && !map.has(options.selectedNodeId)) {
    map.set(options.selectedNodeId, { state: 'error', errorMessage: options.previewError });
  }
  return map;
}
