import type { AgentV2Turn } from '@/types/agentV2';
import type { ProjectFlowData } from '@/types/studio';

export interface AgentV2QuickPrompt {
  label: string;
  text: string;
}

export const QUICK_PROMPTS: readonly AgentV2QuickPrompt[] = Object.freeze([
  {
    label: '计数并滤除噪点',
    text: '请分析这张样本图，搭建一套稳定的视觉检测流程统计图中目标零件的数量，先试跑看结果图，如有误检或漏检请调整参数并复跑确认。',
  },
  {
    label: '检测圆形并测量尺寸',
    text: '请在样本图上检测圆形目标并输出数量与关键位置/尺寸参数，搭好流程后实际试跑并查看标注图验证效果。',
  },
  {
    label: '基于当前画布调优',
    text: '请先读取当前画布上的已有流程，在这张样本图上试跑并查看结果图，诊断存在的问题并优化参数。',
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
  const cloned = cloneAgentFlowData(flow);
  const trimmedPath = String(filePath ?? '').trim();
  const operators = readFlowOperators(cloned as unknown as LooseRecord);
  if (!trimmedPath || !operators) {
    return { flow: cloned, updated: false };
  }

  let updated = false;
  for (const op of operators) {
    if (!isUnboundFileAcquisition(op)) continue;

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
      if ('Value' in fileParam && !('value' in fileParam)) fileParam.Value = trimmedPath;
      else fileParam.value = trimmedPath;
    } else {
      params.push({
        name: 'FilePath',
        displayName: '文件路径',
        dataType: 'file',
        value: trimmedPath,
        defaultValue: '',
      });
    }
    updated = true;
  }

  return { flow: cloned, updated };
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
