import type { FlowOperatorNode, OperatorParameter, OperatorParameterOption } from '@/types/studio';

export const PICK_FILE_COMMAND = 'PickFileCommand';
export const FILE_PICKED_EVENT = 'FilePickedEvent';
export const PICK_FILE_COMMAND_RESULT = 'PickFileCommandResult';
export const WEB_MESSAGE_REJECTED = 'WebMessageRejected';

export const IMAGE_FILE_FILTER = 'Image Files|*.bmp;*.jpg;*.png;*.jpeg;*.tif;*.tiff|All Files|*.*';
export const ONNX_MODEL_FILTER = 'ONNX Model|*.onnx|All Files|*.*';
export const VARIATION_MODEL_FILTER = 'Variation Model|*.cvvar|All Files|*.*';
export const JSON_CONFIG_FILTER = 'JSON Files|*.json|All Files|*.*';
export const ALL_FILES_FILTER = 'All Files|*.*';

export interface PendingFilePickRequest {
  requestSeq: number;
  projectId: string;
  nodeId: string;
  nodeType: string;
  parameterName: string;
}

export interface FilePickerParameterLike {
  name?: string;
  Name?: string;
  displayName?: string;
  DisplayName?: string;
  description?: string;
  Description?: string;
  dataType?: string;
  DataType?: string;
}

function normalizeName(raw: unknown): string {
  return String(raw ?? '')
    .trim()
    .toLowerCase();
}

/**
 * 与旧前端 propertyPanel.js 保持一致的路径型参数判定规则。
 */
export function isPathLikeParameter(param: FilePickerParameterLike | null | undefined): boolean {
  if (!param) return false;
  const rawType = normalizeName(param.dataType ?? param.DataType ?? 'string');
  if (rawType === 'file') {
    return true;
  }
  if (rawType !== 'string' && rawType !== 'text' && rawType !== '') {
    return false;
  }

  const normalizedName = normalizeName(param.name ?? param.Name);
  // 排除非本地文件路径类参数（如 JsonExtractor.JsonPath 是 JSONPath 查询表达式）
  if (!normalizedName || normalizedName === 'ipaddress' || normalizedName === 'jsonpath') {
    return false;
  }

  return (
    normalizedName === 'filepath' ||
    normalizedName === 'outputpath' ||
    normalizedName === 'savepath' ||
    normalizedName.endsWith('filepath') ||
    normalizedName.endsWith('templatepath') ||
    normalizedName.endsWith('modelpath') ||
    normalizedName.endsWith('catalogpath') ||
    normalizedName.endsWith('labelspath') ||
    normalizedName.endsWith('bankpath') ||
    normalizedName.endsWith('path')
  );
}

/**
 * 根据算子类型与参数用途选择 Windows OpenFileDialog 过滤器，所有分支均保留 All Files|*.*。
 */
export function resolveFilePickerFilter(
  param: FilePickerParameterLike | null | undefined,
  operatorType?: string | null
): string {
  const opType = normalizeName(operatorType);
  const name = normalizeName(param?.name ?? param?.Name);
  const desc = `${param?.displayName ?? param?.DisplayName ?? ''} ${param?.description ?? param?.Description ?? ''}`.toLowerCase();

  // 0. 统计黄金模板 / 颜色异常模型路径
  if (opType === 'variationmodel' || desc.includes('.cvvar')) {
    return VARIATION_MODEL_FILTER;
  }
  if (opType === 'coloranomaly' || desc.includes('.cvcolor')) {
    return JSON_CONFIG_FILTER;
  }

  // 1. 明确的 ONNX 模型路径
  if (
    name.includes('onnx') ||
    name.endsWith('modelpath') ||
    name === 'modelpath' ||
    desc.includes('.onnx') ||
    desc.includes('onnx')
  ) {
    return ONNX_MODEL_FILTER;
  }

  // 2. 明确的 JSON / 标定 / 配置文件路径
  if (
    name.includes('json') ||
    name.endsWith('configpath') ||
    name.endsWith('catalogpath') ||
    name.includes('calibration') ||
    desc.includes('.json')
  ) {
    return JSON_CONFIG_FILTER;
  }

  // 3. 图像采集或明确的图像/模板路径
  if (
    opType === 'imageacquisition' ||
    name.includes('image') ||
    name.endsWith('templatepath') ||
    name.includes('maskpath') ||
    name.includes('referencepath')
  ) {
    return IMAGE_FILE_FILTER;
  }

  // 4. 用途不明确时（如 OutputPath / SavePath / 通用 FilePath）默认显示所有文件
  return ALL_FILES_FILTER;
}

/**
 * 判断当前是否处于真实的 WebView2 桌面宿主环境。
 */
export function isWebView2HostAvailable(bridgeMockMode?: boolean): boolean {
  if (bridgeMockMode === true) {
    return false;
  }
  const win = typeof window !== 'undefined' ? (window as unknown as { chrome?: { webview?: unknown } }) : null;
  return Boolean(win?.chrome?.webview);
}

function normalizeSourceTypeValue(raw: unknown): string {
  return String(raw ?? '')
    .split('|')[0]
    .trim()
    .toLowerCase();
}

/**
 * 构造文件选中后的参数更新补丁：
 * ImageAcquisition 选定 FilePath 且当前 SourceType 非 File 时，将 FilePath 与 SourceType=File 合并为同一次编辑提交。
 */
export function buildFilePickedParameterPatch(options: {
  node: FlowOperatorNode;
  parameterName: string;
  filePath: string;
  parameterDefinitions?: Array<{
    name: string;
    value?: unknown;
    options?: OperatorParameterOption[];
  }>;
}): Record<string, unknown> {
  const { node, parameterName, filePath, parameterDefinitions } = options;
  const patch: Record<string, unknown> = {
    [parameterName]: filePath,
  };

  if (
    normalizeName(node.type) === 'imageacquisition' &&
    normalizeName(parameterName) === 'filepath'
  ) {
    const nodeParams: OperatorParameter[] = Array.isArray(node.parameters) ? node.parameters : [];
    const nodeSourceParam = nodeParams.find(
      (item) => normalizeName(item.name ?? (item as Record<string, unknown>).Name) === 'sourcetype'
    );
    const defSourceParam = parameterDefinitions?.find(
      (item) => normalizeName(item.name) === 'sourcetype'
    );

    const sourceParamName = String(
      nodeSourceParam?.name ??
        (nodeSourceParam as Record<string, unknown> | undefined)?.Name ??
        defSourceParam?.name ??
        'SourceType'
    );
    const currentSourceValue =
      nodeSourceParam?.value ??
      (nodeSourceParam as Record<string, unknown> | undefined)?.Value ??
      defSourceParam?.value;

    if (normalizeSourceTypeValue(currentSourceValue) !== 'file') {
      const matchedOption = defSourceParam?.options?.find(
        (opt) => normalizeSourceTypeValue(opt.value) === 'file'
      );
      patch[sourceParamName] = matchedOption?.value || 'File';
    }
  }

  return patch;
}

/**
 * 解包 WebMessageBridge 回调载荷（兼容直接 payload / 外层包裹两种形态）。
 */
export function unwrapBridgePayload(event: Record<string, unknown> | null | undefined): Record<string, unknown> {
  if (!event || typeof event !== 'object') return {};
  const nested = event.payload ?? event.data;
  if (nested && typeof nested === 'object') {
    return nested as Record<string, unknown>;
  }
  return event;
}

/**
 * 从 FilePickedEvent 载荷中提取选中的全部本地文件路径（优先 FilePaths 数组，向后兼容单个 FilePath）。
 */
export function extractPickedFilePaths(payload: Record<string, unknown> | null | undefined): string[] {
  if (!payload || typeof payload !== 'object') return [];
  const rawList = payload.FilePaths ?? payload.filePaths;
  const result: string[] = [];
  const seen = new Set<string>();
  const pushUnique = (raw: unknown) => {
    const trimmed = typeof raw === 'string' ? raw.trim() : '';
    if (!trimmed) return;
    const key = trimmed.toLowerCase();
    if (seen.has(key)) return;
    seen.add(key);
    result.push(trimmed);
  };
  if (Array.isArray(rawList)) {
    for (const item of rawList) pushUnique(item);
  }
  if (result.length === 0) {
    pushUnique(payload.FilePath ?? payload.filePath);
  }
  return result;
}

/**
 * 判断一条 WebMessageRejected 事件是否对应本次 PickFileCommand。
 */
export function isPickFileRejectedMessage(event: Record<string, unknown> | null | undefined): boolean {
  const payload = unwrapBridgePayload(event);
  const msgType = String(
    payload.messageType ??
      payload.MessageType ??
      event?.messageType ??
      event?.MessageType ??
      ''
  ).trim();
  return msgType === PICK_FILE_COMMAND;
}
