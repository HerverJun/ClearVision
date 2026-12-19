import {
  geometryFromParams,
  geometryToParams,
  getOperatorRoiConfig,
  type OperatorRoiConfig,
} from '@/engine/features/flow-editor/roiEditorSupport.mjs';
import {
  roundRect,
  validatePolygonGeometry,
  type RoiGeometry,
  type RoiImageBounds,
} from '@/engine/features/flow-editor/roiGeometry.mjs';
import type { RoiOverlayChangePhase } from '@/engine/core/canvas/imageCanvas.js';
import type { FlowOperatorNode, OperatorMetadata } from '@/types/studio';

export const CALIPER_READONLY_MESSAGE =
  'CaliperTool.SearchRegion 通过上游 RectangleRegion 节点连线配置；当前版本暂不支持自动增删连线，请在画布中编辑关联的 RectangleRegion 节点。';

export const ROI_MISSING_IMAGE_MESSAGE = '请先点击预览或选择测试图像作为底图';

export interface ResolveNodeRoiOptions {
  bounds?: RoiImageBounds | null;
  circleSearchV2ToolEnabled?: boolean;
}

export interface RoiMetricItem {
  label: string;
  value: string;
}

export interface NodeRoiSupportState {
  supported: boolean;
  editable: boolean;
  canClear: boolean;
  isCaliperReadOnly: boolean;
  shape: string;
  shapeLabel: string;
  config: OperatorRoiConfig;
  values: Record<string, unknown>;
  geometry: RoiGeometry | null;
  summary: string;
  subtitle: string;
  readonlyMessage: string;
  description: string | null;
}

const SHAPE_LABELS: Record<string, string> = {
  Rectangle: '矩形',
  Circle: '圆形',
  Polygon: '多边形',
  Annulus: '环形',
  Arc: '弧形',
  CircleSearchV2: '搜索圆环',
};

export function readNodeParameterValues(
  node: FlowOperatorNode | null | undefined,
  metadata?: OperatorMetadata | null
): Record<string, unknown> {
  const values: Record<string, unknown> = {};
  const keyMap = new Map<string, string>();
  for (const param of metadata?.parameters ?? []) {
    const rec = param as Record<string, unknown>;
    const key = String(rec.name ?? rec.Name ?? '').trim();
    if (!key) continue;
    keyMap.set(key.toLowerCase(), key);
    const val = rec.defaultValue ?? rec.DefaultValue ?? rec.value ?? rec.Value;
    if (val !== undefined) values[key] = val;
  }
  for (const param of node?.parameters ?? []) {
    const rec = param as Record<string, unknown>;
    const key = String(rec.name ?? rec.Name ?? '').trim();
    if (!key) continue;
    const canonical = keyMap.get(key.toLowerCase()) ?? key;
    keyMap.set(key.toLowerCase(), canonical);
    const val = rec.value ?? rec.Value ?? rec.defaultValue ?? rec.DefaultValue;
    if (val !== undefined) values[canonical] = val;
  }
  return values;
}

export function formatShapeLabel(shape: string): string {
  return SHAPE_LABELS[shape] ?? shape;
}

export function normalizeBase64ImageSrc(raw: string | null | undefined): string | null {
  if (typeof raw !== 'string') return null;
  const trimmed = raw.trim();
  if (!trimmed) return null;
  if (trimmed.startsWith('data:') || trimmed.startsWith('blob:') || /^https?:\/\//i.test(trimmed)) {
    return trimmed;
  }
  return `data:image/png;base64,${trimmed}`;
}

export function formatRoiMetrics(geometry: RoiGeometry | null): RoiMetricItem[] {
  if (!geometry) return [];
  if (geometry.kind === 'rectangle') {
    const r = roundRect(geometry);
    return [
      { label: 'X', value: String(r.x) }, { label: 'Y', value: String(r.y) },
      { label: 'W', value: String(r.width) }, { label: 'H', value: String(r.height) },
    ];
  }
  if (geometry.kind === 'circle') {
    return [
      { label: 'CX', value: String(Math.round(geometry.centerX)) },
      { label: 'CY', value: String(Math.round(geometry.centerY)) },
      { label: 'R', value: String(Math.round(geometry.radius)) },
    ];
  }
  if (geometry.kind === 'polygon') {
    return [{ label: '顶点数', value: String(geometry.points.length) }];
  }
  if (geometry.kind === 'annulus' || geometry.kind === 'arc') {
    return [
      { label: '圆心', value: `(${Math.round(geometry.centerX)}, ${Math.round(geometry.centerY)})` },
      { label: '半径', value: `${Math.round(geometry.innerRadius)}~${Math.round(geometry.outerRadius)}` },
      { label: '角度', value: `${Math.round(geometry.startAngle)}°~${Math.round(geometry.endAngle)}°` },
    ];
  }
  if (geometry.kind === 'circleSearchV2') {
    return [
      { label: '圆心', value: `(${Math.round(geometry.centerX)}, ${Math.round(geometry.centerY)})` },
      { label: 'MinR', value: String(geometry.minRadius) },
      { label: 'NomR', value: String(geometry.nominalRadius) },
      { label: 'MaxR', value: String(geometry.maxRadius) },
    ];
  }
  return [];
}

export function formatRoiSummary(geometry: RoiGeometry | null, config: OperatorRoiConfig): string {
  if (!geometry) {
    return config.geometryAdapter.kind === 'rectangle' && config.geometryAdapter.enabledParamName
      ? '未启用搜索 ROI（当前为全图搜索）'
      : '尚未配置 ROI 区域';
  }
  return formatRoiMetrics(geometry).map((item) => `${item.label}: ${item.value}`).join(' · ');
}

export function getRoiHeaderNote(shape: string): string {
  if (shape === 'Circle') return '拖拽调整圆形区域，确认后写入参数';
  if (shape === 'Polygon') return '拖拽编辑多边形顶点，确认后写入参数';
  if (shape === 'Annulus' || shape === 'Arc') return '拖拽调整环形或弧形区域，确认后写入参数';
  if (shape === 'CircleSearchV2') return '拖拽调整搜索圆环与半径，确认后写入参数';
  return '框选或拖拽调整区域，确认后写入参数';
}

export function getRoiInteractionHint(shape: string): string {
  if (shape === 'Polygon') return '拖拽顶点 · 点击边线/Alt+点击插入顶点 · Delete 删除选中顶点 · 右键平移 · 滚轮缩放';
  if (shape === 'Annulus' || shape === 'Arc') return '拖拽圆心/内外半径/起止角度手柄 · 右键平移 · 滚轮缩放 · 双击适应窗口';
  if (shape === 'CircleSearchV2') return '拖拽圆心及 Min/Nominal/Max 半径手柄 · 右键平移 · 滚轮缩放';
  return '左键框选或拖拽手柄 · 方向键微调（Shift×10） · Ctrl+Z 撤销 · 右键平移 · 滚轮缩放';
}

export function resolveNodeRoiState(
  node: FlowOperatorNode | null | undefined,
  metadata?: OperatorMetadata | null,
  options: ResolveNodeRoiOptions = {}
): NodeRoiSupportState {
  if (!node) {
    const emptyConfig = getOperatorRoiConfig(null, { nPointCalibrationWorkbenchEnabled: false });
    return {
      supported: false, editable: false, canClear: false, isCaliperReadOnly: false,
      shape: emptyConfig.shape, shapeLabel: formatShapeLabel(emptyConfig.shape),
      config: emptyConfig, values: {}, geometry: null, summary: '',
      subtitle: emptyConfig.subtitle, readonlyMessage: emptyConfig.readonlyMessage, description: null,
    };
  }

  const values = readNodeParameterValues(node, metadata);
  const rawConfig = getOperatorRoiConfig(
    { id: node.id, type: node.type, parameters: Object.entries(values).map(([name, value]) => ({ name, value })) },
    { circleSearchV2ToolEnabled: options.circleSearchV2ToolEnabled, nPointCalibrationWorkbenchEnabled: false }
  );

  if (String(node.type || '').trim() === 'CaliperTool') {
    const caliperConfig: OperatorRoiConfig = {
      ...rawConfig, supported: true, editable: false,
      commitValues: undefined, clearValues: undefined, readonlyMessage: CALIPER_READONLY_MESSAGE,
    };
    return {
      supported: true, editable: false, canClear: false, isCaliperReadOnly: true,
      shape: caliperConfig.shape, shapeLabel: '只读提示', config: caliperConfig,
      values, geometry: null, summary: '通过上游 RectangleRegion 连线定义搜索区域',
      subtitle: caliperConfig.subtitle, readonlyMessage: CALIPER_READONLY_MESSAGE,
      description: caliperConfig.description ?? null,
    };
  }

  const geometry = rawConfig.supported && rawConfig.editable
    ? geometryFromParams(values, rawConfig, options.bounds ?? null)
    : null;

  const compactDescription =
    String(node.type || '').trim() === 'TemplateMatching'
      ? '使用搜索图坐标，不修改模板原点。'
      : (rawConfig.description ?? null);

  return {
    supported: rawConfig.supported, editable: rawConfig.editable,
    canClear: Boolean(rawConfig.supported && rawConfig.editable && rawConfig.clearValues),
    isCaliperReadOnly: false, shape: rawConfig.shape, shapeLabel: formatShapeLabel(rawConfig.shape),
    config: rawConfig, values, geometry, summary: formatRoiSummary(geometry, rawConfig),
    subtitle: getRoiHeaderNote(rawConfig.shape), readonlyMessage: rawConfig.readonlyMessage,
    description: compactDescription,
  };
}

export function extractNodeRoiGeometry(
  node: FlowOperatorNode | null | undefined,
  config: OperatorRoiConfig,
  metadata?: OperatorMetadata | null,
  bounds: RoiImageBounds | null = null
): RoiGeometry | null {
  if (!node || !config.supported || !config.editable) return null;
  return geometryFromParams(readNodeParameterValues(node, metadata), config, bounds);
}

export function buildRoiCommitPatch(
  geometry: RoiGeometry | null | undefined,
  config: OperatorRoiConfig | null | undefined,
  phase: RoiOverlayChangePhase
): Record<string, unknown> | null {
  if (phase !== 'commit' || !geometry || !config?.supported || !config.editable) return null;
  if (geometry.kind === 'polygon' && !validatePolygonGeometry(geometry).valid) return null;
  const params = geometryToParams(geometry, config);
  if (!params || Object.keys(params).length === 0) return null;
  return { ...(config.commitValues ?? {}), ...params };
}

export function buildRoiClearPatch(
  config: OperatorRoiConfig | null | undefined
): Record<string, unknown> | null {
  if (!config?.supported || !config.editable || !config.clearValues) return null;
  return { ...config.clearValues };
}
