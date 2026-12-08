<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue';
import { assertValidation, validateAiModelDraftPayload } from '@legacy/features/settings/settingsValidators.js';
import { AlertTriangle, Eye, EyeOff, KeyRound, Link2, Loader2, Save, Search, Sparkles } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import {
  AI_AUTH_MODE_OPTIONS, AI_PRIMARY_ROLES, AI_PROTOCOL_OPTIONS, AI_PROVIDER_PRESETS,
  AI_PROVIDER_TYPE_OPTIONS, AI_WIRE_API_OPTIONS, applyProviderPresetToDraft,
  buildAiModelUpdatePayload, createAiModelFormDraft, getAiReasoningNote,
  hasUnsavedConnectionChanges, hasUnsavedDraftChanges, isAdminModelProjection, normalizeAiReasoningSupport,
  type AiApiKeyFormMode, type AiModelFormDraft,
} from '@/lib/aiSettingsModel';
import type {
  AiEndpointPreviewRequest, AiEndpointPreviewResponse, AiModelItem, AiModelRole,
  AiModelUpdateRequest, AiProviderSummary, AiReasoningEffort, AiReasoningMode,
  AiReasoningSupportRequest, AiReasoningSupportResponse, AiTestConnectionResult,
} from '@/types/aiModels';

const INPUT_CLS =
  'h-8 w-full rounded-md border border-border bg-surface px-2.5 text-xs text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60';
const REASONING_MODES: ReadonlyArray<{ value: AiReasoningMode; label: string }> = [
  { value: 'auto', label: 'Auto' }, { value: 'off', label: 'Off' }, { value: 'on', label: 'On' },
];
const REASONING_EFFORTS: ReadonlyArray<{ value: AiReasoningEffort; label: string }> = [
  { value: 'low', label: 'Low' }, { value: 'medium', label: 'Medium' }, { value: 'high', label: 'High' }, { value: 'xhigh', label: 'XHigh' },
];

const props = defineProps<{
  model: AiModelItem;
  provider: AiProviderSummary | null;
  sharedModelCount: number;
  canUpdate: boolean;
  canTest: boolean;
  canDiscover: boolean;
  saving: boolean;
  testing: boolean;
  lastTestResult: AiTestConnectionResult | null;
  endpointPreview: AiEndpointPreviewResponse | null;
  reasoningSupport: AiReasoningSupportResponse | null;
  hydrateVersion?: number;
}>();

const emit = defineEmits<{
  save: [payload: AiModelUpdateRequest];
  test: [payload: AiModelUpdateRequest];
  'preview-endpoint': [payload: { modelId: string; request: AiEndpointPreviewRequest }];
  'invalidate-endpoint': [];
  'query-reasoning': [payload: { modelId: string; request: AiReasoningSupportRequest }];
  'invalidate-reasoning': [];
  'open-discover': [draft: AiModelFormDraft];
  'connection-dirty': [dirty: boolean];
}>();

const draft = ref<AiModelFormDraft>(createAiModelFormDraft(props.model));
const selectedPreset = ref('');
const showApiKey = ref(false);
const validationError = ref('');
let endpointTimer: ReturnType<typeof setTimeout> | null = null;
let reasoningTimer: ReturnType<typeof setTimeout> | null = null;
let lastEndpointKey = '';
let lastReasoningKey = '';

const endpointKeyOf = (d: AiModelFormDraft) => `${d.provider}|${d.protocol}|${d.wireApi}|${d.baseUrl}`;
const reasoningKeyOf = (d: AiModelFormDraft) => `${d.provider}|${d.protocol}|${d.model}|${d.baseUrl}`;

const isFullAdminProjection = computed(() => props.canUpdate || isAdminModelProjection(props.model));
const effectiveReasoningSupport = computed(() => normalizeAiReasoningSupport(props.reasoningSupport ?? props.model.reasoningSupport));
const reasoningNote = computed(() => getAiReasoningNote(effectiveReasoningSupport.value));
const reasoningModeDisabled = computed(() => !props.canUpdate || props.saving || effectiveReasoningSupport.value.allowedModes.length <= 1);
const reasoningEffortDisabled = computed(
  () => !props.canUpdate || props.saving || draft.value.reasoning.mode === 'off' || effectiveReasoningSupport.value.allowedEfforts.length <= 1
);
const providerTypeOptions = computed(() => {
  const current = draft.value.provider.trim();
  if (!current || AI_PROVIDER_TYPE_OPTIONS.some((opt) => opt.value === current)) {
    return AI_PROVIDER_TYPE_OPTIONS;
  }
  return [{ value: current, label: current }, ...AI_PROVIDER_TYPE_OPTIONS];
});
const maskedKeyText = computed(() => (props.model.hasApiKey ? props.model.apiKeyMasked || '••••••••' : '未配置'));

function clearTimers(): void {
  if (endpointTimer) { clearTimeout(endpointTimer); endpointTimer = null; }
  if (reasoningTimer) { clearTimeout(reasoningTimer); reasoningTimer = null; }
}

function scheduleEndpointPreview(immediate = false): void {
  if (!props.canUpdate) return;
  if (endpointTimer) { clearTimeout(endpointTimer); endpointTimer = null; }
  const modelId = props.model.id;
  const dispatch = () => emit('preview-endpoint', {
    modelId,
    request: {
      provider: draft.value.provider, protocol: draft.value.protocol,
      baseUrl: draft.value.baseUrl, wireApi: draft.value.wireApi,
    },
  });
  if (immediate) { dispatch(); return; }
  endpointTimer = setTimeout(dispatch, 180);
}

function scheduleReasoningQuery(): void {
  if (!isFullAdminProjection.value) return;
  if (reasoningTimer) { clearTimeout(reasoningTimer); reasoningTimer = null; }
  const modelId = props.model.id;
  reasoningTimer = setTimeout(() => emit('query-reasoning', {
    modelId,
    request: {
      provider: draft.value.provider, model: draft.value.model,
      baseUrl: draft.value.baseUrl, protocol: draft.value.protocol,
    },
  }), 150);
}

watch(
  [() => props.model.id, () => props.hydrateVersion ?? 0] as const,
  ([nextId], prev) => {
    const prevId = prev?.[0];
    const next = props.model;
    clearTimers();
    const nextDraft = createAiModelFormDraft(next);
    draft.value = nextDraft;
    lastEndpointKey = endpointKeyOf(nextDraft);
    lastReasoningKey = reasoningKeyOf(nextDraft);
    selectedPreset.value = '';
    showApiKey.value = false;
    validationError.value = '';
    if (props.canUpdate && (!prev || prevId !== nextId || !props.endpointPreview)) {
      scheduleEndpointPreview(true);
    }
  },
  { immediate: true }
);

watch(() => props.model, (next, prev) => {
  if (!prev || prev.id !== next.id) return;
  const prevDraft = createAiModelFormDraft(prev);
  const nextDraft = createAiModelFormDraft(next);
  if (draft.value.roleBindings.join(',') === prevDraft.roleBindings.join(',')) {
    draft.value.roleBindings = nextDraft.roleBindings;
  }
  if (Number(draft.value.priority) === Number(prevDraft.priority)) {
    draft.value.priority = nextDraft.priority;
  }
  if (draft.value.isEnabled === prevDraft.isEnabled) {
    draft.value.isEnabled = nextDraft.isEnabled;
  }
});

watch(() => endpointKeyOf(draft.value), (key) => {
  if (key === lastEndpointKey) return;
  lastEndpointKey = key;
  emit('invalidate-endpoint');
  scheduleEndpointPreview(false);
});
watch(() => reasoningKeyOf(draft.value), (key) => {
  if (key === lastReasoningKey) return;
  lastReasoningKey = key;
  emit('invalidate-reasoning');
  scheduleReasoningQuery();
});
watch(() => hasUnsavedConnectionChanges(draft.value, props.model), (dirty) => {
  emit('connection-dirty', dirty);
}, { immediate: true });
watch(effectiveReasoningSupport, (support) => {
  if (!support.allowedModes.includes(draft.value.reasoning.mode)) draft.value.reasoning.mode = support.allowedModes[0] ?? 'auto';
  if (!support.allowedEfforts.includes(draft.value.reasoning.effort)) draft.value.reasoning.effort = support.allowedEfforts[0] ?? 'medium';
}, { immediate: true });
onBeforeUnmount(clearTimers);

function handleAuthModeChange(): void {
  if (draft.value.authMode === 'none') {
    draft.value.authHeaderName = '';
  } else if (draft.value.authMode === 'bearer') {
    draft.value.authHeaderName = 'Authorization';
  } else if (draft.value.authHeaderName.trim().toLowerCase() === 'authorization') {
    draft.value.authHeaderName = '';
  }
}

function handleApplyPreset(presetId: string): void {
  if (!presetId) return;
  draft.value = applyProviderPresetToDraft(draft.value, presetId);
  selectedPreset.value = '';
  validationError.value = '';
}

function setApiKeyMode(mode: AiApiKeyFormMode): void {
  draft.value.apiKeyMode = mode;
  if (mode !== 'replace') { draft.value.apiKeyInput = ''; showApiKey.value = false; }
  validationError.value = '';
}

function toggleRole(role: AiModelRole, checked: boolean): void {
  const next = checked ? Array.from(new Set([...draft.value.roleBindings, role])) : draft.value.roleBindings.filter((item) => item !== role);
  draft.value.roleBindings = next.length > 0 ? next : ['generation'];
}

function buildValidatedPayload(): AiModelUpdateRequest | null {
  validationError.value = '';
  const payload = buildAiModelUpdatePayload(draft.value, props.model);
  try {
    return assertValidation(validateAiModelDraftPayload(payload));
  } catch (err) {
    validationError.value = err instanceof Error ? err.message : '配置校验失败。';
    return null;
  }
}

function handleSave(): void { const payload = buildValidatedPayload(); if (payload) emit('save', payload); }
function handleSaveAndTest(): void { const payload = buildValidatedPayload(); if (payload) emit('test', payload); }
interface DiscoveredConnectionPayload {
  provider?: string;
  protocol?: string;
  baseUrl?: string;
  authMode?: string;
  authHeaderName?: string;
  apiKey?: string;
}

function applyModelId(modelId: string, connection?: DiscoveredConnectionPayload): void {
  draft.value.model = modelId;
  if (!draft.value.name.trim() || draft.value.name.trim() === '新建模型') draft.value.name = modelId;
  if (connection) {
    if (connection.provider?.trim()) draft.value.provider = connection.provider.trim();
    if (connection.protocol) draft.value.protocol = connection.protocol as AiModelFormDraft['protocol'];
    if (connection.baseUrl?.trim()) draft.value.baseUrl = connection.baseUrl.trim();
    if (connection.authMode) draft.value.authMode = connection.authMode as AiModelFormDraft['authMode'];
    if (connection.authHeaderName !== undefined) draft.value.authHeaderName = connection.authHeaderName.trim();
    if (connection.apiKey?.trim()) {
      draft.value.apiKeyMode = 'replace';
      draft.value.apiKeyInput = connection.apiKey.trim();
    }
  }
  validationError.value = '';
}

defineExpose({
  applyModelId,
  getDraft: () => draft.value,
  isDirty: () => hasUnsavedDraftChanges(draft.value, props.model),
});
</script>

<template>
  <!-- 非 Admin 安全子集只读视图 -->
  <section v-if="!isFullAdminProjection" class="rounded-lg border border-border bg-surface p-4 cv-shadow-card" data-testid="ai-model-safe-detail">
    <div class="flex items-center justify-between gap-2 border-b border-border pb-3">
      <div>
        <h3 class="text-sm font-semibold text-fg">{{ model.displayName || model.model || model.id }}</h3>
        <p class="mt-0.5 text-xs text-fg-muted">只读安全投影（连接地址、密钥与路由编辑仅管理员可用）</p>
      </div>
      <span class="rounded-full border px-2 py-0.5 text-[11px] font-medium" :class="model.isEnabled ? 'border-ok/30 bg-ok-soft text-ok-soft-fg' : 'border-border bg-toolbar text-fg-muted'">
        {{ model.isEnabled ? '已启用' : '已停用' }}
      </span>
    </div>
    <dl class="mt-3 grid grid-cols-1 gap-3 text-xs sm:grid-cols-2">
      <div class="rounded-md border border-border bg-toolbar/60 px-3 py-2"><dt class="text-[11px] text-fg-subtle">服务商</dt><dd class="mt-0.5 font-medium text-fg">{{ model.provider || '--' }}</dd></div>
      <div class="rounded-md border border-border bg-toolbar/60 px-3 py-2"><dt class="text-[11px] text-fg-subtle">模型标识</dt><dd class="mt-0.5 font-mono text-fg">{{ model.model || '--' }}</dd></div>
      <div class="rounded-md border border-border bg-toolbar/60 px-3 py-2"><dt class="text-[11px] text-fg-subtle">主角色</dt><dd class="mt-0.5 font-mono text-fg">{{ model.modelRole || 'generation' }}</dd></div>
      <div class="rounded-md border border-border bg-toolbar/60 px-3 py-2">
        <dt class="text-[11px] text-fg-subtle">能力摘要</dt>
        <dd class="mt-0.5 flex flex-wrap gap-1.5 text-[11px]">
          <span v-if="model.capabilities?.supportsVisionInput" class="rounded border border-info/30 bg-info-soft px-1.5 py-0.5 text-info-soft-fg">视觉输入</span>
          <span v-if="model.capabilities?.supportsReasoningStream" class="rounded border border-action/30 bg-action-soft px-1.5 py-0.5 text-action-soft-fg">推理流</span>
          <span v-if="model.capabilities?.supportsToolCall" class="rounded border border-border bg-surface px-1.5 py-0.5 text-fg-muted">工具调用</span>
          <span v-if="!model.capabilities" class="text-fg-subtle">默认文本能力</span>
        </dd>
      </div>
    </dl>
  </section>

  <!-- Admin 完整详情配置表单 -->
  <form v-else class="flex flex-col gap-4 rounded-lg border border-border bg-surface p-4 cv-shadow-card" data-testid="ai-model-detail-form" @submit.prevent="handleSave">
    <div class="flex flex-wrap items-center justify-between gap-2 border-b border-border pb-3">
      <div class="flex flex-wrap items-center gap-2 min-w-0">
        <label for="ai-preset-select" class="text-xs font-medium text-fg-muted">服务商预设</label>
        <select id="ai-preset-select" v-model="selectedPreset" :disabled="!canUpdate || saving" data-testid="ai-preset-select" class="h-8 rounded-md border border-border bg-surface px-2.5 text-xs text-fg focus:border-action focus:outline-none disabled:opacity-60" @change="handleApplyPreset(selectedPreset)">
          <option value="">选择预设一键填充（不改 Key）…</option>
          <option v-for="preset in AI_PROVIDER_PRESETS" :key="preset.id" :value="preset.id">{{ preset.label }}</option>
        </select>
      </div>
      <div v-if="provider || model.providerId" class="flex flex-wrap items-center gap-2 text-[11px]" data-testid="ai-shared-provider-badge">
        <span class="rounded border border-action/30 bg-action-soft px-2 py-0.5 font-medium text-action-soft-fg">
          共享连接：{{ provider?.name || model.providerId }} · {{ sharedModelCount }} 个模型
        </span>
        <span v-if="sharedModelCount > 1" class="text-fg-subtle">保存连接与密钥时将同步至同服务商全部模型</span>
      </div>
    </div>

    <div v-if="validationError" class="flex items-start gap-2 rounded-md border border-ng/30 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg" role="alert" data-testid="ai-form-validation-error">
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" /><span>{{ validationError }}</span>
    </div>

    <div class="grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-4">
      <label class="grid gap-1">
        <span class="text-[11px] font-medium text-fg-muted">服务商类型</span>
        <select v-model="draft.provider" :disabled="!canUpdate || saving" data-testid="ai-input-provider" :class="INPUT_CLS">
          <option v-for="opt in providerTypeOptions" :key="opt.value" :value="opt.value">{{ opt.label }}</option>
        </select>
      </label>
      <label class="grid gap-1">
        <span class="text-[11px] font-medium text-fg-muted">通信协议</span>
        <select v-model="draft.protocol" :disabled="!canUpdate || saving" data-testid="ai-input-protocol" :class="INPUT_CLS">
          <option v-for="opt in AI_PROTOCOL_OPTIONS" :key="opt.value" :value="opt.value">{{ opt.label }}</option>
        </select>
      </label>
      <label class="grid gap-1">
        <span class="text-[11px] font-medium text-fg-muted">Wire API</span>
        <select v-model="draft.wireApi" :disabled="!canUpdate || saving" data-testid="ai-input-wireapi" :class="INPUT_CLS">
          <option v-for="opt in AI_WIRE_API_OPTIONS" :key="opt.value" :value="opt.value">{{ opt.label }}</option>
        </select>
      </label>
      <label class="grid gap-1">
        <span class="text-[11px] font-medium text-fg-muted">鉴权方式</span>
        <select v-model="draft.authMode" :disabled="!canUpdate || saving" data-testid="ai-input-authmode" :class="INPUT_CLS" @change="handleAuthModeChange">
          <option v-for="opt in AI_AUTH_MODE_OPTIONS" :key="opt.value" :value="opt.value">{{ opt.label }}</option>
        </select>
      </label>
    </div>

    <label v-if="draft.authMode === 'header_key'" class="grid gap-1">
      <span class="text-[11px] font-medium text-fg-muted">自定义鉴权请求头 (Auth Header Name)</span>
      <input
        v-model="draft.authHeaderName"
        type="text"
        :disabled="!canUpdate || saving"
        :placeholder="draft.protocol === 'azure_openai' ? '留空默认 api-key' : '留空默认 x-api-key（如 X-Gateway-Key）'"
        data-testid="ai-input-auth-header-name"
        :class="[INPUT_CLS, 'font-mono']"
      />
    </label>

    <div class="grid gap-1.5">
      <label for="ai-input-baseurl" class="text-[11px] font-medium text-fg-muted">API 地址 (Base URL)</label>
      <input id="ai-input-baseurl" v-model="draft.baseUrl" type="text" :disabled="!canUpdate || saving" :placeholder="draft.protocol === 'ollama_native' ? '例如 http://localhost:11434（留空默认本机 Ollama）' : '例如 https://api.deepseek.com/v1 或 http://10.x.x.x:8000/v1（必填）'" data-testid="ai-input-baseurl" :class="[INPUT_CLS, 'font-mono']" />
      <div v-if="endpointPreview" class="rounded-md border border-border bg-toolbar/70 px-3 py-2 text-[11px] text-fg-muted space-y-1" data-testid="ai-endpoint-preview">
        <div class="flex flex-wrap items-center gap-1.5"><span class="text-fg-subtle">请求地址：</span><code class="font-mono text-fg">{{ endpointPreview.chatUrl || '由 Deployment 决定' }}</code></div>
        <div class="flex flex-wrap items-center gap-1.5">
          <span class="text-fg-subtle">模型列表：</span>
          <code v-if="endpointPreview.modelsSupported" class="font-mono text-fg">{{ endpointPreview.modelsUrl }}</code>
          <span v-else class="text-fg-subtle">该协议不支持上游模型列表</span>
        </div>
      </div>
    </div>

    <!-- 脱敏密钥 keep / replace / clear 切换 -->
    <div class="rounded-md border border-border bg-toolbar/50 p-3 space-y-2.5" data-testid="ai-apikey-section">
      <div class="flex flex-wrap items-center justify-between gap-2">
        <div class="flex items-center gap-2 text-xs">
          <KeyRound class="size-3.5 text-action" /><span class="font-medium text-fg">API Key</span>
          <span class="rounded border border-border bg-surface px-1.5 py-0.5 font-mono text-[11px] text-fg-muted" data-testid="ai-apikey-masked">{{ maskedKeyText }}</span>
        </div>
        <div class="inline-flex rounded-md border border-border bg-surface p-0.5 text-[11px]">
          <button type="button" class="rounded px-2 py-0.5 cursor-pointer disabled:opacity-45" :class="draft.apiKeyMode === 'keep' ? 'bg-action-soft font-medium text-action-soft-fg' : 'text-fg-muted'" :disabled="!canUpdate || saving" data-testid="btn-apikey-keep" @click="setApiKeyMode('keep')">保留</button>
          <button type="button" class="rounded px-2 py-0.5 cursor-pointer disabled:opacity-45" :class="draft.apiKeyMode === 'replace' ? 'bg-action-soft font-medium text-action-soft-fg' : 'text-fg-muted'" :disabled="!canUpdate || saving" data-testid="btn-apikey-replace" @click="setApiKeyMode('replace')">{{ model.hasApiKey ? '替换密钥' : '设置密钥' }}</button>
          <button type="button" class="rounded px-2 py-0.5 cursor-pointer disabled:opacity-45" :class="draft.apiKeyMode === 'clear' ? 'bg-ng-soft font-medium text-ng-soft-fg' : 'text-fg-muted'" :disabled="!canUpdate || saving || !model.hasApiKey" data-testid="btn-apikey-clear" @click="setApiKeyMode('clear')">清空密钥</button>
        </div>
      </div>
      <div v-if="draft.apiKeyMode === 'replace'" class="flex items-center gap-2">
        <input v-model="draft.apiKeyInput" :type="showApiKey ? 'text' : 'password'" :disabled="!canUpdate || saving" placeholder="请输入新的 API Key" data-testid="ai-input-apikey" :class="[INPUT_CLS, 'font-mono']" />
        <UiButton variant="secondary" size="sm" :aria-label="showApiKey ? '隐藏密钥' : '显示密钥'" data-testid="btn-apikey-toggle-visibility" @click="showApiKey = !showApiKey">
          <EyeOff v-if="showApiKey" class="size-3.5" /><Eye v-else class="size-3.5" />
        </UiButton>
      </div>
      <p v-else-if="draft.apiKeyMode === 'clear'" class="text-[11px] text-ng-soft-fg">保存后将清空当前服务商已保存的 API Key。</p>
    </div>

    <div class="grid grid-cols-1 gap-3 sm:grid-cols-2">
      <div class="grid gap-1 sm:col-span-2">
        <label for="ai-input-model" class="text-[11px] font-medium text-fg-muted">模型标识 (Model ID)</label>
        <div class="flex items-center gap-2">
          <input id="ai-input-model" v-model="draft.model" type="text" :disabled="!canUpdate || saving" placeholder="例如 deepseek-chat / gpt-4o" data-testid="ai-input-model" :class="[INPUT_CLS, 'font-mono']" />
          <UiButton variant="secondary" size="sm" :disabled="!canDiscover" data-testid="btn-open-discover-from-form" @click="emit('open-discover', draft)">
            <Search class="size-3.5" /><span>上游发现</span>
          </UiButton>
        </div>
      </div>
      <label class="grid gap-1"><span class="text-[11px] font-medium text-fg-muted">模型名称</span><input v-model="draft.name" type="text" :disabled="!canUpdate || saving" data-testid="ai-input-name" :class="INPUT_CLS" /></label>
      <label class="grid gap-1"><span class="text-[11px] font-medium text-fg-muted">显示名称</span><input v-model="draft.displayName" type="text" :disabled="!canUpdate || saving" data-testid="ai-input-display-name" :class="INPUT_CLS" /></label>
      <label class="grid gap-1"><span class="text-[11px] font-medium text-fg-muted">请求超时 (1000–600000 ms)</span><input v-model.number="draft.timeoutMs" type="number" min="1000" max="600000" :disabled="!canUpdate || saving" data-testid="ai-input-timeout" :class="[INPUT_CLS, 'font-mono tabular-nums']" /></label>
      <label class="grid gap-1"><span class="text-[11px] font-medium text-fg-muted">优先级 (1–10000，越小越优先)</span><input v-model.number="draft.priority" type="number" min="1" max="10000" :disabled="!canUpdate || saving" data-testid="ai-input-priority" :class="[INPUT_CLS, 'font-mono tabular-nums']" /></label>
    </div>

    <div class="flex flex-wrap items-center justify-between gap-3 rounded-md border border-border bg-toolbar/40 px-3 py-2 text-xs">
      <div class="flex flex-wrap items-center gap-3">
        <span class="font-medium text-fg-muted">角色绑定</span>
        <label v-for="role in AI_PRIMARY_ROLES" :key="role.value" class="inline-flex items-center gap-1.5 cursor-pointer">
          <input type="checkbox" :checked="draft.roleBindings.includes(role.value)" :disabled="!canUpdate || saving" :data-testid="`ai-role-check-${role.value}`" @change="toggleRole(role.value, ($event.target as HTMLInputElement).checked)" />
          <span class="font-mono text-[11px] text-fg">{{ role.label }}</span>
        </label>
      </div>
      <label class="inline-flex items-center gap-1.5 cursor-pointer">
        <input v-model="draft.isEnabled" type="checkbox" :disabled="!canUpdate || saving" data-testid="ai-input-enabled" /><span class="text-fg">启用该模型</span>
      </label>
    </div>

    <!-- 推理 / Thinking 配置 -->
    <div class="rounded-md border border-border bg-toolbar/40 p-3 space-y-2.5" data-testid="ai-reasoning-section">
      <div class="flex flex-wrap items-center justify-between gap-2">
        <div class="flex items-center gap-1.5 text-xs font-medium text-fg"><Sparkles class="size-3.5 text-action" /><span>推理 / Thinking</span></div>
        <span class="rounded border border-border bg-surface px-2 py-0.5 font-mono text-[11px] text-fg-muted" data-testid="ai-reasoning-family">
          {{ effectiveReasoningSupport.familyName }} ({{ effectiveReasoningSupport.familyId }})
        </span>
      </div>
      <div class="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <label class="grid gap-1">
          <span class="text-[11px] font-medium text-fg-muted">推理模式</span>
          <select v-model="draft.reasoning.mode" :disabled="reasoningModeDisabled" data-testid="ai-input-reasoning-mode" :class="INPUT_CLS">
            <option v-for="opt in REASONING_MODES" :key="opt.value" :value="opt.value" :disabled="!effectiveReasoningSupport.allowedModes.includes(opt.value)">{{ opt.label }}</option>
          </select>
        </label>
        <label class="grid gap-1">
          <span class="text-[11px] font-medium text-fg-muted">思考强度</span>
          <select v-model="draft.reasoning.effort" :disabled="reasoningEffortDisabled" data-testid="ai-input-reasoning-effort" :class="INPUT_CLS">
            <option v-for="opt in REASONING_EFFORTS" :key="opt.value" :value="opt.value" :disabled="!effectiveReasoningSupport.allowedEfforts.includes(opt.value)">{{ opt.label }}</option>
          </select>
        </label>
      </div>
      <div class="text-[11px] text-fg-muted" data-testid="ai-reasoning-note">{{ reasoningNote }}</div>
      <div class="text-[11px] text-fg-subtle" data-testid="ai-reasoning-help">{{ effectiveReasoningSupport.helpText }}</div>
    </div>

    <label class="grid gap-1">
      <span class="text-[11px] font-medium text-fg-muted">备注</span>
      <textarea v-model="draft.remark" rows="2" :disabled="!canUpdate || saving" placeholder="可选备注说明" data-testid="ai-input-remark" class="w-full rounded-md border border-border bg-surface px-2.5 py-1.5 text-xs text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60" />
    </label>

    <footer class="flex flex-wrap items-center justify-between gap-3 border-t border-border pt-3">
      <div class="min-w-0 text-[11px] text-fg-muted space-y-0.5">
        <div>
          最近测试：<strong class="font-mono text-fg">{{ model.lastTestStatus || 'untested' }}</strong>
          <span v-if="model.lastTestLatencyMs != null" class="ml-2 font-mono">{{ model.lastTestLatencyMs }} ms</span>
        </div>
        <div v-if="lastTestResult" class="font-medium" :class="lastTestResult.connectionOk ? 'text-ok-soft-fg' : 'text-ng-soft-fg'" data-testid="ai-test-result">
          {{ lastTestResult.connectionOk ? '连接正常' : (lastTestResult.errorCode || '测试失败') }}：{{ lastTestResult.sanitizedMessage || lastTestResult.message }} ({{ lastTestResult.latencyMs }} ms)
        </div>
      </div>
      <div class="flex items-center gap-2">
        <UiButton variant="secondary" size="sm" :disabled="!canTest || !canUpdate || saving || testing" data-testid="btn-ai-test-current" @click="handleSaveAndTest">
          <Loader2 v-if="testing" class="size-3.5 animate-spin" /><Link2 v-else class="size-3.5" /><span>{{ testing ? '测试中...' : '保存并测试连接' }}</span>
        </UiButton>
        <UiButton type="submit" variant="primary" size="sm" :disabled="!canUpdate || saving || testing" data-testid="btn-ai-save">
          <Loader2 v-if="saving" class="size-3.5 animate-spin" /><Save v-else class="size-3.5" /><span>{{ saving ? '保存中...' : '保存配置' }}</span>
        </UiButton>
      </div>
    </footer>
  </form>
</template>
