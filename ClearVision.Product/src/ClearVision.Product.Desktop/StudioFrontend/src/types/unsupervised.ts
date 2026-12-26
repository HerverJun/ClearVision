export type UnsupervisedScenarioId = 'variation_model' | 'patchcore' | 'color_anomaly';

export interface UnsupervisedScenarioMeta {
  id: UnsupervisedScenarioId;
  title: string;
  subtitle: string;
  operatorType: 'VariationModel' | 'AnomalyDetection' | 'ColorAnomaly';
  minOkSamples: number;
  typicalLatency: string;
  suitableFor: string;
}

export const UNSUPERVISED_SCENARIOS: readonly UnsupervisedScenarioMeta[] = [
  {
    id: 'variation_model',
    title: '统计黄金模板（Variation Model）',
    subtitle: '固定图案、丝印字符、结构件漏装错装高速比对',
    operatorType: 'VariationModel',
    minOkSamples: 2,
    typicalLatency: 'CPU 1~5 ms',
    suitableFor: '仅需 10~50 张对齐 OK 图，自动容忍边缘亚像素抖动，零 ONNX 模型依赖',
  },
  {
    id: 'patchcore',
    title: '表面纹理异常检测（PatchCore）',
    subtitle: '金属/玻璃/塑料/织物复杂表面划痕、污渍、异物与压伤',
    operatorType: 'AnomalyDetection',
    minOkSamples: 1,
    typicalLatency: 'CPU 15~60 ms',
    suitableFor: '支持免模型 Lab 梯度特征开箱即用，也支持挂载共享 ONNX 整图多尺度特征提取器',
  },
  {
    id: 'color_anomaly',
    title: '颜色与材质分布异常（Lab 马氏包络）',
    subtitle: '涂胶、药片、线束色差、混料与均匀表面脏污泛黄',
    operatorType: 'ColorAnomaly',
    minOkSamples: 1,
    typicalLatency: 'CPU 2~6 ms',
    suitableFor: '自动在 CIE Lab 空间拟合 6 维色彩与局部纹理正常分布，告别手调 HSV 阈值',
  },
] as const;

export function getScenarioMeta(scenario: string): UnsupervisedScenarioMeta {
  return (
    UNSUPERVISED_SCENARIOS.find((item) => item.id === scenario) ?? UNSUPERVISED_SCENARIOS[0]!
  );
}

export interface UnsupervisedRoiRect {
  x: number;
  y: number;
  width: number;
  height: number;
}

export interface UnsupervisedValidationSummary {
  okCount: number;
  ngCount: number;
  okPassRate: number;
  ngDetectionRate: number | null;
  okMaxScore: number;
  ngMinScore: number | null;
  recommendedThreshold: number;
  strategy: string;
  evaluatedAtUtc: string;
}

export interface UnsupervisedModelRecord {
  id: string;
  name: string;
  description: string;
  scenario: UnsupervisedScenarioId;
  operatorType: string;
  artifactFileName: string;
  artifactPath: string;
  artifactSha256: string;
  artifactSizeBytes: number;
  companionModelPath?: string | null;
  companionManifestPath?: string | null;
  featureExtractorId?: string | null;
  recommendedThreshold: number;
  activeThreshold: number;
  trainingSampleCount: number;
  parameters: Record<string, unknown>;
  validationSummary?: UnsupervisedValidationSummary | null;
  createdAtUtc: string;
  updatedAtUtc: string;
}

export interface ScannedSampleImage {
  filePath: string;
  fileName: string;
  sizeBytes: number;
}

export interface UnsupervisedTrainRequest {
  name: string;
  description?: string;
  scenario: UnsupervisedScenarioId;
  okImagePaths: string[];
  validationOkImagePaths?: string[];
  validationNgImagePaths?: string[];
  roi?: UnsupervisedRoiRect | null;
  // VariationModel
  estimationMode?: 'median_mad' | 'mean_std';
  edgeToleranceDilateRadius?: number;
  useColor?: boolean;
  enablePhaseAlignment?: boolean;
  absThreshold?: number;
  varThreshold?: number;
  // PatchCore
  featureExtractorId?: 'lab_gradient_stats' | 'onnx_feature_map' | 'onnx_embedding';
  embeddingModelPath?: string;
  embeddingManifestPath?: string;
  patchSize?: number;
  patchStride?: number;
  coresetRatio?: number;
  // ColorAnomaly
  colorPatchSize?: number;
  colorPatchStride?: number;
}

export interface ThresholdRecommendation {
  recommendedThreshold: number;
  okMaxScore: number;
  okMeanScore: number;
  ngMinScore: number | null;
  ngMeanScore: number | null;
  okPassRate: number;
  ngDetectionRate: number | null;
  strategy: string;
}

export interface UnsupervisedSampleEvaluationItem {
  filePath: string;
  fileName: string;
  expectedLabel: 'OK' | 'NG' | string;
  score: number;
  predictedAnomaly: boolean;
  defectCount: number;
  abnormalAreaRatio?: number | null;
  previewImageBase64?: string | null;
  heatmapImageBase64?: string | null;
  error?: string | null;
}

export interface UnsupervisedEvaluateResponse {
  modelId: string;
  scenario: UnsupervisedScenarioId;
  thresholdUsed: number;
  recommendation: ThresholdRecommendation;
  samples: UnsupervisedSampleEvaluationItem[];
}

export interface UnsupervisedJobStatus {
  jobId: string;
  scenario: UnsupervisedScenarioId;
  name: string;
  status: 'queued' | 'running' | 'completed' | 'failed' | 'cancelled';
  progressPercent: number;
  stageMessage: string;
  errorMessage?: string | null;
  model?: UnsupervisedModelRecord | null;
  initialEvaluation?: UnsupervisedEvaluateResponse | null;
  createdAtUtc: string;
  updatedAtUtc: string;
}
