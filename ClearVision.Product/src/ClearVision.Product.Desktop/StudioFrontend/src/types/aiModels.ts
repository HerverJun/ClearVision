export type AiProtocol =
  | 'openai_compatible'
  | 'anthropic'
  | 'azure_openai'
  | 'ollama_native';

export type AiWireApi = 'chat_completions' | 'responses';

export type AiAuthMode = 'bearer' | 'header_key' | 'none';

export type AiApiKeyOperation = 'keep' | 'replace' | 'clear' | 'new';

export type AiReasoningMode = 'auto' | 'off' | 'on';

export type AiReasoningEffort = 'low' | 'medium' | 'high' | 'xhigh';

export type AiModelRole =
  | 'generation'
  | 'planner'
  | 'vision-agent-shadow-eval'
  | 'reasoning'
  | 'fallback'
  | 'validation'
  | 'vision';

export interface AiModelCapabilities {
  supportsStreaming?: boolean;
  supportsStreamOptions?: boolean;
  supportsVisionInput?: boolean;
  supportsReasoningStream?: boolean;
  supportsJsonMode?: boolean;
  supportsToolCall?: boolean;
  supportsSystemPrompt?: boolean;
  maxImageCount?: number;
  maxImageBytes?: number;
}

export interface AiReasoningSettings {
  mode: AiReasoningMode;
  effort: AiReasoningEffort;
}

export interface AiReasoningSupportRequest {
  provider?: string;
  model?: string;
  baseUrl?: string;
  protocol?: string | null;
}

export interface AiReasoningSupportResponse {
  familyId: string;
  familyName: string;
  allowedModes: AiReasoningMode[];
  allowedEfforts: AiReasoningEffort[];
  helpText: string;
  supportsExplicitMode: boolean;
  supportsEffort: boolean;
  isModelLockedOn: boolean;
}

/** 非 Admin 安全子集投影（GET /api/ai/models 非管理员响应） */
export interface AiModelSafeItem {
  id: string;
  displayName?: string | null;
  provider: string;
  model: string;
  modelRole?: string | null;
  isEnabled: boolean;
  isActive: boolean;
  capabilities?: AiModelCapabilities | null;
}

/** Admin 完整投影（兼容非 Admin 安全子集，管理员专有字段为可选） */
export interface AiModelItem extends AiModelSafeItem {
  name?: string;
  providerId?: string | null;
  hasApiKey?: boolean;
  apiKeyMasked?: string;
  baseUrl?: string;
  timeoutMs?: number;
  protocol?: AiProtocol | string | null;
  wireApi?: AiWireApi | string | null;
  authMode?: AiAuthMode | string | null;
  authHeaderName?: string | null;
  extraHeaders?: Record<string, string> | null;
  extraQuery?: Record<string, string> | null;
  extraBody?: Record<string, unknown> | null;
  roleBindings?: string[] | null;
  priority?: number | null;
  remark?: string | null;
  createdAt?: string | null;
  updatedAt?: string | null;
  lastTestStatus?: string | null;
  lastTestAt?: string | null;
  lastTestLatencyMs?: number | null;
  reasoning?: AiReasoningSettings | null;
  reasoningSupport?: AiReasoningSupportResponse | null;
}

export interface AiProviderSummary {
  id: string;
  name: string;
  provider: string;
  protocol?: AiProtocol | string | null;
  baseUrl: string;
  authMode?: AiAuthMode | string | null;
  authHeaderName?: string | null;
  hasApiKey: boolean;
  apiKeyMasked: string;
  extraHeaders?: Record<string, string> | null;
  extraQuery?: Record<string, string> | null;
  extraBody?: Record<string, unknown> | null;
  modelCount: number;
  createdAt?: string | null;
  updatedAt?: string | null;
}

export interface AiModelCreateRequest {
  name?: string;
  displayName?: string;
  provider?: string;
  providerId?: string | null;
  apiKey?: string;
  apiKeyOperation?: AiApiKeyOperation;
  model?: string;
  baseUrl?: string;
  timeoutMs: number;
  protocol?: AiProtocol | string;
  wireApi?: AiWireApi | string;
  authMode?: AiAuthMode | string;
  authHeaderName?: string;
  extraHeaders?: Record<string, string> | null;
  extraQuery?: Record<string, string> | null;
  extraBody?: Record<string, unknown> | null;
  reasoning?: AiReasoningSettings;
  roleBindings?: string[];
  modelRole?: string;
  priority?: number;
  isEnabled?: boolean;
  remark?: string;
  capabilities?: AiModelCapabilities;
}

export interface AiModelUpdateRequest extends Omit<AiModelCreateRequest, 'providerId'> {
  name: string;
  provider: string;
  apiKeyOperation: AiApiKeyOperation;
}

export interface AiModelCreateResponse {
  message?: string;
  id: string;
}

export interface AiModelActionResponse {
  message?: string;
  role?: string;
}

export interface AiTestConnectionResult {
  connectionOk: boolean;
  success: boolean;
  statusCode?: number | null;
  errorCode?: string | null;
  latencyMs: number;
  sanitizedMessage: string;
  message: string;
  provider: string;
  modelName: string;
  protocol: string;
  wireApi: string;
}

export interface AiEndpointPreviewRequest {
  provider?: string;
  protocol?: string;
  baseUrl?: string;
  wireApi?: string;
}

export interface AiEndpointPreviewResponse {
  protocol: string;
  chatUrl: string | null;
  modelsUrl: string | null;
  modelsSupported: boolean;
}

export interface AiPersistenceRetryableEvent {
  authority: string;
  operation: string;
  errorCode: string;
  occurredAtUtc: string;
  retryable: boolean;
}

export interface AiPersistenceHealth {
  degraded: boolean;
  activeFailures: AiPersistenceRetryableEvent[];
  recentRetryableEvents: AiPersistenceRetryableEvent[];
  lastRecoveredAtUtc: string | null;
}

export interface AiDiscoverConnectionSnapshot {
  provider: string;
  protocol: string;
  baseUrl: string;
  authMode: string;
  authHeaderName: string;
}

export interface AiDiscoverModelsRequest {
  useSavedCredentials: boolean;
  providerId?: string | null;
  name?: string;
  provider?: string;
  protocol?: string;
  baseUrl?: string;
  authMode?: string;
  authHeaderName?: string;
  apiKey?: string;
}

export interface AiDiscoveredModelItem {
  id: string;
  displayName?: string | null;
  ownedBy?: string | null;
  createdAt?: number | string | null;
  contextLength?: number | null;
  supportsVision?: boolean | null;
  supportsTools?: boolean | null;
  supportsReasoning?: boolean | null;
}

export interface AiDiscoverModelsResponse {
  ok: boolean;
  errorCode?: string | null;
  message?: string | null;
  statusCode?: number | null;
  latencyMs: number;
  resolvedUrl?: string | null;
  models: AiDiscoveredModelItem[];
}

export interface AiBatchAddModelItem {
  model: string;
  name?: string | null;
  displayName?: string | null;
}

export interface AiBatchAddModelsRequest {
  wireApi?: AiWireApi | string | null;
  models: AiBatchAddModelItem[];
}

export interface AiBatchAddModelsResponse {
  added: AiModelItem[];
  skipped: number;
}
