import { ApiError, describeApiError } from '@/lib/apiClient';
import type {
  AiApiKeyOperation, AiAuthMode, AiModelCreateRequest, AiModelItem, AiModelRole,
  AiModelUpdateRequest, AiProtocol, AiProviderSummary, AiReasoningEffort,
  AiReasoningMode, AiReasoningSettings, AiReasoningSupportResponse, AiWireApi,
} from '@/types/aiModels';

export interface AiProviderPreset {
  readonly id: string;
  readonly label: string;
  readonly provider: string;
  readonly protocol: AiProtocol;
  readonly baseUrl: string;
  readonly authMode: AiAuthMode;
}

/** 10 个服务商预设：只填充协议 / 地址 / 鉴权，不修改 API Key。 */
export const AI_PROVIDER_PRESETS: readonly AiProviderPreset[] = Object.freeze([
  { id: 'openai', label: 'OpenAI', provider: 'OpenAI API', protocol: 'openai_compatible', baseUrl: 'https://api.openai.com/v1', authMode: 'bearer' },
  { id: 'anthropic', label: 'Anthropic Claude', provider: 'Anthropic Claude', protocol: 'anthropic', baseUrl: 'https://api.anthropic.com', authMode: 'header_key' },
  { id: 'deepseek', label: 'DeepSeek', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://api.deepseek.com', authMode: 'bearer' },
  { id: 'moonshot', label: 'Moonshot Kimi', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://api.moonshot.cn/v1', authMode: 'bearer' },
  { id: 'zhipu', label: '智谱 GLM', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://open.bigmodel.cn/api/paas/v4', authMode: 'bearer' },
  { id: 'dashscope', label: '阿里云百炼（通义千问）', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://dashscope.aliyuncs.com/compatible-mode/v1', authMode: 'bearer' },
  { id: 'siliconflow', label: '硅基流动', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://api.siliconflow.cn/v1', authMode: 'bearer' },
  { id: 'openrouter', label: 'OpenRouter', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://openrouter.ai/api/v1', authMode: 'bearer' },
  { id: 'ollama', label: 'Ollama（本地）', provider: 'OpenAI Compatible', protocol: 'ollama_native', baseUrl: 'http://127.0.0.1:11434', authMode: 'none' },
  { id: 'lmstudio', label: 'LM Studio（本地）', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'http://127.0.0.1:1234/v1', authMode: 'none' },
]);

export const AI_PROVIDER_TYPE_OPTIONS = [{ value: 'OpenAI API', label: 'OpenAI API' }, { value: 'Anthropic Claude', label: 'Anthropic Claude' }, { value: 'OpenAI Compatible', label: 'OpenAI 兼容服务' }] as const;
export const AI_PROTOCOL_OPTIONS: ReadonlyArray<{ value: AiProtocol; label: string }> = [{ value: 'openai_compatible', label: 'OpenAI Compatible' }, { value: 'anthropic', label: 'Anthropic' }, { value: 'azure_openai', label: 'Azure OpenAI' }, { value: 'ollama_native', label: 'Ollama Native' }];
export const AI_WIRE_API_OPTIONS: ReadonlyArray<{ value: AiWireApi; label: string }> = [{ value: 'chat_completions', label: 'Chat Completions' }, { value: 'responses', label: 'Responses' }];
export const AI_AUTH_MODE_OPTIONS: ReadonlyArray<{ value: AiAuthMode; label: string }> = [{ value: 'bearer', label: 'Bearer' }, { value: 'header_key', label: 'Header Key' }, { value: 'none', label: 'None' }];
export const AI_PRIMARY_ROLES: ReadonlyArray<{ value: AiModelRole; label: string }> = [{ value: 'generation', label: 'generation' }, { value: 'planner', label: 'planner' }, { value: 'vision-agent-shadow-eval', label: 'shadow eval' }];

export type AiApiKeyFormMode = 'keep' | 'replace' | 'clear';

export interface AiModelFormDraft {
  name: string;
  displayName: string;
  provider: string;
  protocol: AiProtocol;
  wireApi: AiWireApi;
  authMode: AiAuthMode;
  authHeaderName: string;
  model: string;
  baseUrl: string;
  apiKeyMode: AiApiKeyFormMode;
  apiKeyInput: string;
  timeoutMs: number;
  roleBindings: AiModelRole[];
  priority: number;
  isEnabled: boolean;
  remark: string;
  reasoning: AiReasoningSettings;
}

export interface AiProviderModelGroup {
  key: string;
  providerId: string | null;
  provider: AiProviderSummary | null;
  title: string;
  subtitle: string;
  hasApiKey: boolean;
  models: AiModelItem[];
}

export interface AiEffectiveRolesSummary {
  active: AiModelItem | null;
  planner: AiModelItem | null;
  shadowEval: AiModelItem | null;
}

const VALID_PROTOCOLS = new Set<AiProtocol>(['openai_compatible', 'anthropic', 'azure_openai', 'ollama_native']);
const VALID_AUTH_MODES = new Set<AiAuthMode>(['bearer', 'header_key', 'none']);
const VALID_ROLES = new Set<AiModelRole>(['generation', 'planner', 'vision-agent-shadow-eval', 'reasoning', 'fallback', 'validation', 'vision']);
const VALID_MODES = new Set<AiReasoningMode>(['auto', 'off', 'on']);
const VALID_EFFORTS = new Set<AiReasoningEffort>(['low', 'medium', 'high', 'xhigh']);

export function normalizeAiProtocol(protocol?: string | null, provider = ''): AiProtocol {
  const normalized = String(protocol ?? '').trim().toLowerCase() as AiProtocol;
  if (VALID_PROTOCOLS.has(normalized)) return normalized;
  const p = String(provider ?? '').toLowerCase();
  if (p.includes('anthropic')) return 'anthropic';
  if (p.includes('azure')) return 'azure_openai';
  if (p.includes('ollama')) return 'ollama_native';
  return 'openai_compatible';
}

export function normalizeAiWireApi(wireApi?: string | null): AiWireApi {
  const n = String(wireApi ?? 'chat_completions').trim().toLowerCase().replace(/[-/]/g, '_');
  return n === 'responses' || n === 'response' ? 'responses' : 'chat_completions';
}

export function normalizeAiAuthMode(authMode?: string | null, protocol: AiProtocol = 'openai_compatible'): AiAuthMode {
  const n = String(authMode ?? '').trim().toLowerCase() as AiAuthMode;
  if (VALID_AUTH_MODES.has(n)) return n;
  if (protocol === 'ollama_native') return 'none';
  return protocol === 'anthropic' || protocol === 'azure_openai' ? 'header_key' : 'bearer';
}

export function normalizeAiRoleName(role?: string | null): AiModelRole {
  const n = String(role ?? 'generation').trim().toLowerCase().replace(/_/g, '-');
  if (n === 'shadow-eval' || n === 'shadoweval') return 'vision-agent-shadow-eval';
  return VALID_ROLES.has(n as AiModelRole) ? (n as AiModelRole) : 'generation';
}

export function normalizeAiRoleBindings(roles?: readonly string[] | null, modelRole?: string | null): AiModelRole[] {
  const source: string[] = Array.isArray(roles) ? [...roles] : [];
  if (modelRole) source.push(modelRole);
  const unique = Array.from(new Set(source.filter(Boolean).map((role) => normalizeAiRoleName(role))));
  return unique.length > 0 ? unique : ['generation'];
}

export function normalizeAiReasoning(reasoning?: Partial<AiReasoningSettings> | null): AiReasoningSettings {
  const mode = String(reasoning?.mode ?? 'auto').trim().toLowerCase() as AiReasoningMode;
  const effort = String(reasoning?.effort ?? 'medium').trim().toLowerCase() as AiReasoningEffort;
  return { mode: VALID_MODES.has(mode) ? mode : 'auto', effort: VALID_EFFORTS.has(effort) ? effort : 'medium' };
}

export function getDefaultAiReasoningSupport(): AiReasoningSupportResponse {
  return {
    familyId: 'unknown', familyName: 'Unknown', allowedModes: ['auto'], allowedEfforts: ['medium'],
    supportsExplicitMode: false, supportsEffort: false, isModelLockedOn: false,
    helpText: '当前模型族未识别，建议保持 Auto，以免覆盖厂商默认行为。',
  };
}

export function normalizeAiReasoningSupport(support?: Partial<AiReasoningSupportResponse> | null): AiReasoningSupportResponse {
  const fallback = getDefaultAiReasoningSupport();
  const rawModes = Array.isArray(support?.allowedModes) ? support.allowedModes : fallback.allowedModes;
  const rawEfforts = Array.isArray(support?.allowedEfforts) ? support.allowedEfforts : fallback.allowedEfforts;
  const modes = Array.from(new Set(rawModes.map((m) => String(m ?? '').toLowerCase() as AiReasoningMode).filter((m) => VALID_MODES.has(m))));
  const efforts = Array.from(new Set(rawEfforts.map((e) => String(e ?? '').toLowerCase() as AiReasoningEffort).filter((e) => VALID_EFFORTS.has(e))));
  const allowedModes = modes.length > 0 ? modes : fallback.allowedModes;
  const allowedEfforts = efforts.length > 0 ? efforts : fallback.allowedEfforts;
  return {
    familyId: support?.familyId || fallback.familyId, familyName: support?.familyName || fallback.familyName,
    allowedModes, allowedEfforts,
    supportsExplicitMode: Boolean(support?.supportsExplicitMode), supportsEffort: Boolean(support?.supportsEffort),
    isModelLockedOn: Boolean(support?.isModelLockedOn), helpText: support?.helpText || fallback.helpText,
  };
}

export function getAiReasoningNote(support: AiReasoningSupportResponse): string {
  const modeLabels: Record<AiReasoningMode, string> = { auto: 'Auto', off: 'Off', on: 'On' };
  const effortLabels: Record<AiReasoningEffort, string> = { low: 'Low', medium: 'Medium', high: 'High', xhigh: 'XHigh' };
  if (support.allowedModes.length === 1 && support.allowedModes[0] === 'auto') return '当前模型族仅支持 Auto。';
  const modeText = support.allowedModes.map((m) => modeLabels[m]).join(' / ');
  const effortText = support.allowedEfforts.map((e) => effortLabels[e]).join(' / ');
  return support.allowedEfforts.length === 1
    ? `可选模式：${modeText}；强度固定为 ${effortText}。`
    : `可选模式：${modeText}；可选强度：${effortText}。`;
}

export function formatAiSettingsError(err: unknown, fallback: string): string {
  if (err instanceof ApiError && err.status === 503) {
    const pm = typeof err.payload?.publicMessage === 'string' ? err.payload.publicMessage.trim() : '';
    if (pm) return err.code ? `${pm} (${err.code})` : pm;
  }
  return describeApiError(err, fallback);
}

export function createNewAiModelPayload(): AiModelCreateRequest {
  return {
    name: '新建模型', provider: 'OpenAI Compatible', model: '', baseUrl: '', apiKey: '', apiKeyOperation: 'new',
    protocol: 'openai_compatible', wireApi: 'chat_completions', authMode: 'bearer', authHeaderName: 'Authorization',
    roleBindings: ['generation'], modelRole: 'generation', priority: 100, isEnabled: true, remark: '', timeoutMs: 120000,
  };
}

export function createAiModelFormDraft(model: AiModelItem): AiModelFormDraft {
  const provider = model.provider || 'OpenAI Compatible';
  const protocol = normalizeAiProtocol(model.protocol, provider);
  const authMode = normalizeAiAuthMode(model.authMode, protocol);
  return {
    name: model.name ?? model.displayName ?? '', displayName: model.displayName ?? '', provider, protocol,
    wireApi: normalizeAiWireApi(model.wireApi), authMode, authHeaderName: model.authHeaderName ?? '',
    model: model.model ?? '', baseUrl: model.baseUrl ?? '', apiKeyMode: 'keep', apiKeyInput: '',
    timeoutMs: Number.isFinite(Number(model.timeoutMs)) ? Number(model.timeoutMs) : 120000,
    roleBindings: normalizeAiRoleBindings(model.roleBindings, model.modelRole),
    priority: Number.isFinite(Number(model.priority)) ? Number(model.priority) : 100,
    isEnabled: model.isEnabled !== false, remark: model.remark ?? '', reasoning: normalizeAiReasoning(model.reasoning),
  };
}

export function applyProviderPresetToDraft(draft: AiModelFormDraft, presetId: string): AiModelFormDraft {
  const preset = AI_PROVIDER_PRESETS.find((item) => item.id === presetId);
  if (!preset) return draft;
  const fillName = !draft.name.trim() || draft.name.trim() === '新建模型';
  const authHeaderName = preset.authMode === 'bearer' ? 'Authorization' : '';
  return { ...draft, provider: preset.provider, protocol: preset.protocol, authMode: preset.authMode, authHeaderName, baseUrl: preset.baseUrl, name: fillName ? preset.label : draft.name };
}

/** 构造模型更新请求体；类型不含 providerId，由后端将连接字段写穿至所属服务商。 */
export function buildAiModelUpdatePayload(draft: AiModelFormDraft, model: AiModelItem): AiModelUpdateRequest {
  const apiKeyOperation: AiApiKeyOperation =
    draft.apiKeyMode === 'clear' ? 'clear' : draft.apiKeyMode === 'replace' ? (model.hasApiKey ? 'replace' : 'new') : 'keep';
  const roleBindings = normalizeAiRoleBindings(draft.roleBindings);
  const protocol = normalizeAiProtocol(draft.protocol, draft.provider);
  const authMode = normalizeAiAuthMode(draft.authMode, protocol);
  const authHeaderName = draft.authHeaderName.trim();
  return {
    name: draft.name, displayName: draft.displayName, provider: draft.provider || 'OpenAI Compatible', protocol,
    wireApi: normalizeAiWireApi(draft.wireApi), authMode,
    ...(authMode !== 'none' && authHeaderName ? { authHeaderName } : {}),
    model: draft.model, baseUrl: draft.baseUrl, apiKey: draft.apiKeyMode === 'replace' ? draft.apiKeyInput : '',
    apiKeyOperation, timeoutMs: Number(draft.timeoutMs), roleBindings, modelRole: roleBindings[0] ?? 'generation',
    priority: Number(draft.priority), isEnabled: draft.isEnabled, remark: draft.remark, reasoning: normalizeAiReasoning(draft.reasoning),
  };
}

export function hasUnsavedConnectionChanges(draft: AiModelFormDraft, model: AiModelItem): boolean {
  const saved = createAiModelFormDraft(model);
  return (
    draft.apiKeyMode !== 'keep' ||
    draft.provider !== saved.provider ||
    draft.protocol !== saved.protocol ||
    draft.wireApi !== saved.wireApi ||
    draft.authMode !== saved.authMode ||
    draft.authHeaderName.trim() !== saved.authHeaderName.trim() ||
    draft.baseUrl.trim() !== saved.baseUrl.trim()
  );
}

export function hasUnsavedDraftChanges(draft: AiModelFormDraft, model: AiModelItem): boolean {
  if (hasUnsavedConnectionChanges(draft, model)) return true;
  const saved = createAiModelFormDraft(model);
  return (
    draft.name !== saved.name ||
    draft.displayName !== saved.displayName ||
    draft.model !== saved.model ||
    Number(draft.timeoutMs) !== Number(saved.timeoutMs) ||
    Number(draft.priority) !== Number(saved.priority) ||
    draft.isEnabled !== saved.isEnabled ||
    draft.remark !== saved.remark ||
    draft.reasoning.mode !== saved.reasoning.mode ||
    draft.reasoning.effort !== saved.reasoning.effort ||
    draft.roleBindings.join(',') !== saved.roleBindings.join(',')
  );
}

const normalizeHeaderNameForCompare = (headerName: string | null | undefined, protocol: AiProtocol): string => {
  const trimmed = String(headerName ?? '').trim();
  if (trimmed) return trimmed.toLowerCase();
  return protocol === 'azure_openai' ? 'api-key' : 'x-api-key';
};

const normalizeBaseUrlForCompare = (baseUrl?: string | null): string =>
  String(baseUrl ?? '').trim().replace(/\/+$/, '').toLowerCase();

export function hasSavedProviderCredentials(provider: AiProviderSummary | null | undefined): boolean {
  if (!provider?.id) return false;
  if (provider.hasApiKey) return true;
  if (provider.extraHeaders && Object.keys(provider.extraHeaders).length > 0) return true;
  if (provider.extraQuery && Object.keys(provider.extraQuery).length > 0) return true;
  return false;
}

export function matchesSavedProviderConnection(
  conn: { provider?: string; protocol?: string | null; baseUrl?: string | null; authMode?: string | null; authHeaderName?: string | null },
  saved: AiProviderSummary | null | undefined
): boolean {
  if (!saved?.id) return false;
  const connProtocol = normalizeAiProtocol(conn.protocol, conn.provider ?? '');
  const savedProtocol = normalizeAiProtocol(saved.protocol, saved.provider ?? '');
  if (connProtocol !== savedProtocol) return false;
  if (normalizeBaseUrlForCompare(conn.baseUrl) !== normalizeBaseUrlForCompare(saved.baseUrl)) return false;
  const connAuth = normalizeAiAuthMode(conn.authMode, connProtocol);
  const savedAuth = normalizeAiAuthMode(saved.authMode, savedProtocol);
  if (connAuth !== savedAuth) return false;
  if (connAuth === 'header_key') {
    return normalizeHeaderNameForCompare(conn.authHeaderName, connProtocol) === normalizeHeaderNameForCompare(saved.authHeaderName, savedProtocol);
  }
  return true;
}

export function getAiModelDisplayLabel(model: AiModelItem): string {
  return model.name?.trim() || model.displayName?.trim() || model.model?.trim() || model.id;
}

export function isAdminModelProjection(model: AiModelItem): boolean {
  return model.hasApiKey !== undefined || model.timeoutMs !== undefined || model.providerId !== undefined;
}

export function hasAiModelRole(model: AiModelItem, role: 'planner' | 'vision-agent-shadow-eval'): boolean {
  return normalizeAiRoleBindings(model.roleBindings, model.modelRole).includes(role);
}

export function resolveEffectiveRoleModels(models: readonly AiModelItem[]): AiEffectiveRolesSummary {
  const pickRole = (role: 'planner' | 'vision-agent-shadow-eval'): AiModelItem | null =>
    models
      .filter((m) => m.isEnabled !== false && hasAiModelRole(m, role))
      .sort((a, b) => (a.priority ?? 100) - (b.priority ?? 100))[0] ?? null;
  return { active: models.find((m) => m.isActive) ?? null, planner: pickRole('planner'), shadowEval: pickRole('vision-agent-shadow-eval') };
}

export function groupAiModelsByProvider(models: readonly AiModelItem[], providers: readonly AiProviderSummary[]): AiProviderModelGroup[] {
  const providerMap = new Map(providers.map((p) => [p.id, p]));
  const groups = new Map<string, AiProviderModelGroup>();
  for (const model of models) {
    const pid = model.providerId?.trim() || null;
    const provider = pid ? (providerMap.get(pid) ?? null) : null;
    const key = pid ? `provider:${pid}` : `type:${model.provider || '未分组服务商'}`;
    let group = groups.get(key);
    if (!group) {
      group = {
        key, providerId: pid, provider,
        title: provider?.name || model.provider || '未分组服务商',
        subtitle: provider?.baseUrl || model.baseUrl || provider?.protocol || model.provider || '',
        hasApiKey: Boolean(provider?.hasApiKey ?? model.hasApiKey), models: [],
      };
      groups.set(key, group);
    }
    group.models.push(model);
  }
  return Array.from(groups.values());
}
