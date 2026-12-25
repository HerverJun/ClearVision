import type { AgentV2Attachment, AgentV2Turn } from '@/types/agentV2';
import type { ProjectFlowData } from '@/types/studio';

export {
  analyzeFlowHardwareDiff,
  preservePrimaryCameraBindingInFlow,
  type FlowHardwareDiffResult,
} from '@/lib/agentV2ApplyGuard';

export interface AgentV2UnavailabilityBanner {
  title: string;
  detail: string;
  showSettingsAction?: boolean;
  showRetryAction?: boolean;
}

export function resolveUnavailabilityBanner(
  state: 'loading' | 'forbidden' | 'offline' | 'no-models' | 'no-v2-models' | 'ready',
  modelsError: string | null
): AgentV2UnavailabilityBanner | null {
  if (state === 'forbidden') {
    return {
      title: '当前账号无权使用 AI 视觉助手',
      detail: '当前角色仅支持只读查看，无权创建 AI 会话或上传样本图，如需使用请联系管理员。',
      showSettingsAction: false,
      showRetryAction: false,
    };
  }
  if (state === 'offline') {
    return {
      title: '无法连接 AI 模型服务',
      detail: modelsError || '加载模型列表失败，请确认本地服务在线或前往 AI 模型设置检查配置。',
      showSettingsAction: true,
      showRetryAction: true,
    };
  }
  if (state === 'no-models') {
    return {
      title: '尚未配置可用 AI 模型',
      detail: '请先前往「设置 → AI 模型」添加并启用视觉模型。',
      showSettingsAction: true,
    };
  }
  if (state === 'no-v2-models') {
    return {
      title: '未启用兼容的视觉模型',
      detail: '请前往「设置 → AI 模型」启用支持图像理解的兼容模型。',
      showSettingsAction: true,
    };
  }
  return null;
}

export function getTurnBoundImageIds(turn: Pick<AgentV2Turn, 'imageId' | 'imageIds'> | null | undefined): string[] {
  if (!turn) return [];
  if (Array.isArray(turn.imageIds) && turn.imageIds.length > 0) return turn.imageIds;
  return turn.imageId ? [turn.imageId] : [];
}

export function pickTurnAttachments(
  attachments: AgentV2Attachment[],
  activeAttachment: AgentV2Attachment | null,
  maxCount = 6
): AgentV2Attachment[] {
  if (attachments.length <= maxCount) return attachments;
  const recent = attachments.slice(-maxCount);
  if (activeAttachment && !recent.some((a) => a.imageId === activeAttachment.imageId)) {
    return [...recent.slice(1), activeAttachment];
  }
  return recent;
}

export function resolveTurnAttachmentSelection(
  attachments: AgentV2Attachment[],
  activeAttachment: AgentV2Attachment | null,
  options: { imageId?: string | null; imageIds?: string[] },
  maxCount = 6
): { selected: AgentV2Attachment[]; primary: AgentV2Attachment | null } {
  let selected: AgentV2Attachment[] = [];
  if (Array.isArray(options.imageIds)) {
    selected = options.imageIds
      .map((id) => attachments.find((a) => a.imageId === id))
      .filter((a): a is AgentV2Attachment => Boolean(a));
  } else if (options.imageId !== undefined) {
    const matched = options.imageId ? attachments.find((a) => a.imageId === options.imageId) ?? null : null;
    selected = matched ? [matched] : [];
  } else {
    selected = pickTurnAttachments(attachments, activeAttachment, maxCount);
  }
  const primary = activeAttachment && selected.some((a) => a.imageId === activeAttachment.imageId)
    ? activeAttachment
    : (selected[0] ?? null);
  return { selected, primary };
}

export type AgentV2QuickPromptIcon = 'count' | 'circle' | 'compare' | 'tune';

export interface AgentV2QuickPrompt {
  label: string;
  suggestion: string;
  text: string;
  icon: AgentV2QuickPromptIcon;
  requiresProject?: boolean;
}

export const QUICK_PROMPTS: readonly AgentV2QuickPrompt[] = Object.freeze([
  {
    label: '计数并滤除噪点',
    suggestion: '统计图中零件数量，滤除噪点并复核标注图',
    text: '请分析这张样本图，搭建一套稳定的视觉检测流程统计图中目标零件的数量，先试跑看结果图，如有误检或漏检请调整参数并复跑确认。',
    icon: 'count',
  },
  {
    label: '检测圆形并测量尺寸',
    suggestion: '检测圆形目标，输出数量与圆心尺寸参数',
    text: '请在样本图上检测圆形目标并输出数量与关键位置/尺寸参数，搭好流程后实际试跑并查看标注图验证效果。',
    icon: 'circle',
  },
  {
    label: '双图对比查缺陷',
    suggestion: '对比参考图与待测图，排查差异与缺陷区域',
    text: '请对比我上传的参考图与待测图，搭建图像对齐或差分检测流程，定位差异与异常区域，试跑后把标注叠加图发给我复核。',
    icon: 'compare',
  },
  {
    label: '基于当前画布调优',
    suggestion: '基于当前画布流程试跑诊断并优化参数',
    text: '请先读取当前画布上的已有流程，在这张样本图上试跑并查看结果图，诊断存在的问题并优化参数。',
    icon: 'tune',
    requiresProject: true,
  },
]);

export function escapeHtml(text: unknown): string {
  return String(text ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

export function stableCanonicalStringify(value: unknown): string {
  if (value === null || value === undefined) {
    return 'null';
  }
  if (typeof value !== 'object') {
    return JSON.stringify(value);
  }
  if (Array.isArray(value)) {
    return `[${value.map((item) => stableCanonicalStringify(item)).join(',')}]`;
  }
  const rec = value as Record<string, unknown>;
  const keys = Object.keys(rec).sort();
  return `{${keys.map((k) => `${JSON.stringify(k)}:${stableCanonicalStringify(rec[k])}`).join(',')}}`;
}

export function computeSimpleHash(str: string): string {
  let hash = 2166136261;
  for (let i = 0; i < str.length; i += 1) {
    hash ^= str.charCodeAt(i);
    hash = Math.imul(hash, 16777619);
  }
  return (hash >>> 0).toString(16);
}

export function computeCanvasFlowHash(flow: unknown): string {
  return computeSimpleHash(stableCanonicalStringify(flow ?? {}));
}

export interface AgentV2RoleLabelInfo {
  text: string;
  tone: 'overlay' | 'output' | 'input';
}

export function roleLabel(role?: string | null): AgentV2RoleLabelInfo {
  const normalized = String(role ?? '').trim().toLowerCase();
  if (normalized === 'renderedoverlay') {
    return { text: '标注叠加图', tone: 'overlay' };
  }
  if (normalized === 'actualoutput') {
    return { text: '实际输出图', tone: 'output' };
  }
  return { text: '样本原图', tone: 'input' };
}

export function formatOutputsSummary(outputs?: Record<string, unknown> | null): string {
  if (!outputs || typeof outputs !== 'object') {
    return '';
  }
  const entries = Object.entries(outputs)
    .filter(([, val]) => val !== null && val !== undefined && typeof val !== 'object')
    .slice(0, 5);
  return entries.map(([k, v]) => `${k}=${String(v)}`).join(' · ');
}

export function cloneAgentFlowData(flow: ProjectFlowData | null | undefined): ProjectFlowData {
  return JSON.parse(JSON.stringify(flow ?? { operators: [], connections: [] })) as ProjectFlowData;
}

type LooseRecord = Record<string, unknown>;

function getParamName(param: LooseRecord): string {
  return String(param.name ?? param.Name ?? '').trim().toLowerCase();
}

function getParamValue(param: LooseRecord): string {
  const raw = param.value !== undefined ? param.value : param.Value;
  return raw === null || raw === undefined ? '' : String(raw).trim();
}

function isUnboundFileAcquisition(op: LooseRecord): boolean {
  const isEnabled = op.isEnabled ?? op.IsEnabled;
  if (isEnabled === false || op.disabled === true) return false;
  const opType = String(op.type ?? op.Type ?? '').trim().toLowerCase();
  if (opType !== 'imageacquisition') return false;
  const params = (Array.isArray(op.parameters) ? op.parameters : Array.isArray(op.Parameters) ? op.Parameters : []) as LooseRecord[];
  const sourceParam = params.find((p) => getParamName(p) === 'sourcetype');
  const sourceVal = sourceParam ? getParamValue(sourceParam).toLowerCase() : '';
  if (sourceVal && sourceVal !== 'file') return false;
  const fileParam = params.find((p) => getParamName(p) === 'filepath');
  return !fileParam || !getParamValue(fileParam);
}

function readFlowOperators(flow: LooseRecord | null | undefined): LooseRecord[] | null {
  if (!flow || typeof flow !== 'object') return null;
  if (Array.isArray(flow.operators)) return flow.operators as LooseRecord[];
  if (Array.isArray(flow.Operators)) return flow.Operators as LooseRecord[];
  return null;
}

/** 判断流程是否包含采用 File 模式但未配置 FilePath 的图像采集算子（兼容 camelCase/PascalCase）。 */
export function needsSampleImageBinding(flow: ProjectFlowData | null | undefined): boolean {
  const operators = readFlowOperators(flow as LooseRecord | null | undefined);
  if (!operators) return false;
  return operators.some((op) => isUnboundFileAcquisition(op));
}

/** 判断流程是否包含使用 Camera 实时采集源的 ImageAcquisition 节点（用于跨工程覆盖警示）。 */
export function flowHasCameraSource(flow: ProjectFlowData | null | undefined): boolean {
  const operators = readFlowOperators(flow as LooseRecord | null | undefined);
  if (!operators) return false;
  return operators.some((op) => {
    const typeName = String(op.type ?? op.Type ?? '').trim().toLowerCase();
    if (typeName !== 'imageacquisition') return false;
    const rawParams = op.parameters ?? op.Parameters;
    if (!Array.isArray(rawParams)) return false;
    const sourceParam = (rawParams as LooseRecord[]).find((p) => getParamName(p) === 'sourcetype');
    return Boolean(sourceParam) && getParamValue(sourceParam!).toLowerCase() === 'camera';
  });
}

/** 仅向 File 模式且 FilePath 为空的 ImageAcquisition 节点回填样本路径，绝不覆盖 Camera 或已有路径。 */
export function injectSampleImagePathIntoFlow(
  flow: ProjectFlowData,
  filePath: string
): { flow: ProjectFlowData; updated: boolean } {
  const { flow: nextFlow, updated } = injectSampleImagePathsIntoFlow(flow, undefined, filePath);
  return { flow: nextFlow, updated };
}

/**
 * 按节点 ID 精准回填多个 ImageAcquisition 节点的 FilePath（支持双图/多图对比流程），
 * 未在映射中命中的空采集节点可按 fallbackFilePath 兜底，绝不覆盖 Camera 或已有路径。
 */
export function injectSampleImagePathsIntoFlow(
  flow: ProjectFlowData,
  pathByNodeId?: Record<string, string> | null,
  fallbackFilePath?: string | null
): { flow: ProjectFlowData; updated: boolean; boundCount: number } {
  const cloned = cloneAgentFlowData(flow);
  const operators = readFlowOperators(cloned as unknown as LooseRecord);
  const normalizedFallback = String(fallbackFilePath ?? '').trim();
  const normalizedMap = new Map<string, string>();
  if (pathByNodeId) {
    for (const [k, v] of Object.entries(pathByNodeId)) {
      const nodeKey = String(k ?? '').trim().toLowerCase();
      const pathVal = String(v ?? '').trim();
      if (nodeKey && pathVal) normalizedMap.set(nodeKey, pathVal);
    }
  }
  if (!operators || (normalizedMap.size === 0 && !normalizedFallback)) {
    return { flow: cloned, updated: false, boundCount: 0 };
  }

  let boundCount = 0;
  for (const op of operators) {
    if (!isUnboundFileAcquisition(op)) continue;

    const opId = String(op.id ?? op.Id ?? '').trim().toLowerCase();
    const resolvedPath = (opId ? normalizedMap.get(opId) : undefined) || normalizedFallback;
    if (!resolvedPath) continue;

    const paramsKey = Array.isArray(op.Parameters) && !Array.isArray(op.parameters) ? 'Parameters' : 'parameters';
    const params = Array.isArray(op[paramsKey]) ? (op[paramsKey] as LooseRecord[]) : [];
    op[paramsKey] = params;

    const sourceParam = params.find((p) => getParamName(p) === 'sourcetype');
    if (sourceParam && !getParamValue(sourceParam)) {
      if ('Value' in sourceParam && !('value' in sourceParam)) sourceParam.Value = 'File';
      else sourceParam.value = 'File';
    }

    const fileParam = params.find((p) => getParamName(p) === 'filepath');
    if (fileParam) {
      if ('Value' in fileParam && !('value' in fileParam)) fileParam.Value = resolvedPath;
      else fileParam.value = resolvedPath;
    } else {
      params.push({
        name: 'FilePath',
        displayName: '文件路径',
        dataType: 'file',
        value: resolvedPath,
        defaultValue: '',
      });
    }
    boundCount += 1;
  }

  return { flow: cloned, updated: boundCount > 0, boundCount };
}

/** 统计流程中未配置 FilePath 的 File 模式 ImageAcquisition 节点 ID 列表。 */
export function listUnboundFileAcquisitionNodeIds(flow: ProjectFlowData | null | undefined): string[] {
  const operators = readFlowOperators(flow as LooseRecord | null | undefined);
  if (!operators) return [];
  return operators
    .filter((op) => isUnboundFileAcquisition(op))
    .map((op) => String(op.id ?? op.Id ?? '').trim())
    .filter(Boolean);
}

let turnCounter = 0;
export function createAgentV2Turn(role: 'user' | 'assistant', overrides: Partial<AgentV2Turn>): AgentV2Turn {
  return {
    id: `${role === 'user' ? 'u' : 'a'}_${Date.now()}_${++turnCounter}`,
    role, status: role === 'user' ? 'done' : 'streaming', text: '', steps: [], timeline: [],
    parameterChanges: [], runs: [], images: [], errorMessage: '', retryable: false,
    modelName: '', commitId: null, flow: null, appliedProjectId: null,
    draftRevision: 0, effectiveParameters: [], lintWarnings: [],
    completionStatus: undefined, completionNotice: null,
    toolIterationsUsed: 0, maxToolIterations: 0, sourceProjectId: null,
    ...overrides,
  };
}
