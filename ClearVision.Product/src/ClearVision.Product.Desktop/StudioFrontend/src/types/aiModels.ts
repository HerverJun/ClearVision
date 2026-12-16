export type AiProtocol = 'openai_compatible' | 'anthropic' | 'azure_openai' | 'ollama_native';

export type AiWireApi = 'chat_completions' | 'responses';

export type AiCustomApiFormat =
  | 'openai_chat'
  | 'openai_responses'
  | 'anthropic_messages'
  | 'ollama_native';

export type AiApiKeyOperation = 'keep' | 'replace' | 'clear';

export type AiReasoningMode = 'auto' | 'off' | 'on';

export type AiReasoningEffort = 'low' | 'medium' | 'high' | 'xhigh';

export interface AiModelCapabilities {
  supportsStreaming?: boolean;
  supportsStreamOptions?: boolean;
  supportsVisionInput?: boolean;
  supportsReasoningStream?: boolean;
  supportsJsonMode?: boolean;
  supportsToolCall?: boolean;
  supportsSystemPrompt?: boolean;
}

export interface AiReasoningSettings {
  mode: AiReasoningMode;
  effort: AiReasoningEffort;
}

export interface AiProviderCatalogItem {
  id: string;
  name: string;
  category: 'cloud' | 'local' | string;
  provider: string;
  protocol: AiProtocol | string;
  defaultWireApi: AiWireApi | string;
  defaultBaseUrl: string;
  authMode: string;
  requiresApiKey: boolean;
  supportsModelDiscovery: boolean;
  supportsAgentV2: boolean;
  suggestedModels: string[];
}

export interface AiCustomProtocolOption {
  id: AiCustomApiFormat | string;
  label: string;
  provider: string;
  protocol: AiProtocol | string;
  wireApi: AiWireApi | string;
  authMode: string;
  requiresApiKey: boolean;
  supportsModelDiscovery: boolean;
  supportsAgentV2: boolean;
}

export interface AiCatalogResponse {
  presets: AiProviderCatalogItem[];
  customProtocols: AiCustomProtocolOption[];
}

export interface AiProviderSummary {
  id: string;
  presetId?: string | null;
  name: string;
  provider: string;
  protocol: AiProtocol | string;
  defaultWireApi: AiWireApi | string;
  apiFormat: AiCustomApiFormat | string;
  baseUrl: string;
  authMode?: string | null;
  authHeaderName?: string | null;
  hasApiKey: boolean;
  apiKeyMasked: string;
  supportsModelDiscovery: boolean;
  supportsAgentV2: boolean;
  modelCount: number;
  createdAt?: string | null;
  updatedAt?: string | null;
}

export interface AiProviderWriteRequest {
  presetId?: string | null;
  apiFormat?: AiCustomApiFormat | string | null;
  name?: string;
  baseUrl?: string;
  apiKey?: string;
  apiKeyOperation?: AiApiKeyOperation;
}

/** 非管理员安全子集投影（GET /api/ai/models） */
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

/** 管理员完整模型投影 */
export interface AiModelItem extends AiModelSafeItem {
  name?: string;
  providerId?: string | null;
  hasApiKey?: boolean;
  baseUrl?: string;
  timeoutMs?: number;
  protocol?: AiProtocol | string | null;
  wireApi?: AiWireApi | string | null;
  remark?: string | null;
  lastTestStatus?: string | null;
  lastTestAt?: string | null;
  lastTestLatencyMs?: number | null;
  reasoning?: AiReasoningSettings | null;
  supportsAgentV2?: boolean;
}

export interface AiModelUpdateRequest {
  name?: string;
  displayName?: string;
  model?: string;
  timeoutMs?: number;
  isEnabled?: boolean;
  reasoning?: AiReasoningSettings;
}

export interface AiRoleRouting {
  activeModelId: string | null;
  plannerModelId: string | null;
  fallbackModelId: string | null;
}

export interface AiRoleRoutingUpdateRequest {
  activeModelId?: string | null;
  updatePlanner?: boolean;
  plannerModelId?: string | null;
  updateFallback?: boolean;
  fallbackModelId?: string | null;
}

export interface AiDiscoverModelsRequest {
  useSavedCredentials: boolean;
  providerId?: string | null;
  presetId?: string | null;
  apiFormat?: AiCustomApiFormat | string | null;
  baseUrl?: string;
  apiKey?: string;
}

export interface AiDiscoveredModelItem {
  id: string;
  displayName?: string | null;
  ownedBy?: string | null;
  contextLength?: number | null;
  supportsVision?: boolean | null;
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

export interface AiBatchAddModelsResponse {
  added: AiModelItem[];
  skipped: number;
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
