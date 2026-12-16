import { ApiError, describeApiError } from '@/lib/apiClient';
import type {
  AiCustomProtocolOption,
  AiModelItem,
  AiReasoningEffort,
  AiReasoningMode,
  AiReasoningSettings,
} from '@/types/aiModels';

const PRINTABLE_ASCII_KEY = /^[\x21-\x7E]+$/;
const ENV_ASSIGNMENT_PREFIX = /^[A-Z][A-Z0-9_]{2,}=/;

export const REASONING_MODE_OPTIONS: ReadonlyArray<{ value: AiReasoningMode; label: string }> = [
  { value: 'auto', label: '自动（默认）' },
  { value: 'on', label: '开启思考' },
  { value: 'off', label: '关闭思考' },
];

export const REASONING_EFFORT_OPTIONS: ReadonlyArray<{ value: AiReasoningEffort; label: string }> = [
  { value: 'low', label: '低 (Low)' },
  { value: 'medium', label: '中 (Medium)' },
  { value: 'high', label: '高 (High)' },
  { value: 'xhigh', label: '极高 (XHigh)' },
];

export const FALLBACK_CUSTOM_PROTOCOLS: readonly AiCustomProtocolOption[] = [
  {
    id: 'openai_chat',
    label: 'OpenAI Chat Completions',
    provider: 'OpenAI Compatible',
    protocol: 'openai_compatible',
    wireApi: 'chat_completions',
    authMode: 'bearer',
    requiresApiKey: true,
    supportsModelDiscovery: true,
    supportsAgentV2: true,
  },
  {
    id: 'openai_responses',
    label: 'OpenAI Responses',
    provider: 'OpenAI Compatible',
    protocol: 'openai_compatible',
    wireApi: 'responses',
    authMode: 'bearer',
    requiresApiKey: true,
    supportsModelDiscovery: true,
    supportsAgentV2: true,
  },
  {
    id: 'anthropic_messages',
    label: 'Anthropic Messages',
    provider: 'Anthropic Claude',
    protocol: 'anthropic',
    wireApi: 'chat_completions',
    authMode: 'header_key',
    requiresApiKey: true,
    supportsModelDiscovery: true,
    supportsAgentV2: false,
  },
  {
    id: 'ollama_native',
    label: 'Ollama Native',
    provider: 'OpenAI Compatible',
    protocol: 'ollama_native',
    wireApi: 'chat_completions',
    authMode: 'none',
    requiresApiKey: false,
    supportsModelDiscovery: true,
    supportsAgentV2: false,
  },
];

export function validateApiKeyInput(raw: string): string | null {
  const trimmed = raw.trim();
  if (!trimmed) return null;
  if (
    (trimmed.startsWith('"') && trimmed.endsWith('"')) ||
    (trimmed.startsWith("'") && trimmed.endsWith("'"))
  ) {
    return 'API Key 不能包含首尾引号，请仅粘贴密钥本身。';
  }
  if (ENV_ASSIGNMENT_PREFIX.test(trimmed)) {
    return '检测到环境变量赋值格式（如 KEY=value），请仅粘贴密钥本身。';
  }
  if (!PRINTABLE_ASCII_KEY.test(trimmed)) {
    return 'API Key 包含空格或非 ASCII 字符，请检查是否误粘贴了多余内容。';
  }
  return null;
}

export function validateBaseUrlInput(raw: string, required: boolean): string | null {
  const trimmed = raw.trim();
  if (!trimmed) {
    return required ? '请填写 API 地址 (Base URL)。' : null;
  }
  try {
    const parsed = new URL(trimmed);
    if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') {
      return 'API 地址必须以 http:// 或 https:// 开头。';
    }
    return null;
  } catch {
    return 'API 地址不是有效的 URL。';
  }
}

export function normalizeReasoning(reasoning?: Partial<AiReasoningSettings> | null): AiReasoningSettings {
  const mode = String(reasoning?.mode ?? 'auto').trim().toLowerCase();
  const effort = String(reasoning?.effort ?? 'medium').trim().toLowerCase();
  return {
    mode: mode === 'on' || mode === 'off' ? mode : 'auto',
    effort: effort === 'low' || effort === 'high' || effort === 'xhigh' ? effort : 'medium',
  };
}

export function getAiModelDisplayLabel(model: AiModelItem): string {
  return model.displayName?.trim() || model.name?.trim() || model.model?.trim() || model.id;
}

export function formatAiSettingsError(err: unknown, fallback: string): string {
  if (err instanceof ApiError && err.status === 503) {
    const pm = typeof err.payload?.publicMessage === 'string' ? err.payload.publicMessage.trim() : '';
    if (pm) return err.code ? `${pm} (${err.code})` : pm;
  }
  return describeApiError(err, fallback);
}
