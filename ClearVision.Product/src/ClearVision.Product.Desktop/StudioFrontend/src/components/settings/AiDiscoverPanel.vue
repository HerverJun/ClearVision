<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { AlertTriangle, Check, Loader2, Plus, RefreshCw, Search, Sparkles, X } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import {
  AI_AUTH_MODE_OPTIONS, AI_PROTOCOL_OPTIONS,
  hasSavedProviderCredentials, matchesSavedProviderConnection,
  normalizeAiAuthMode, normalizeAiProtocol,
} from '@/lib/aiSettingsModel';
import type {
  AiAuthMode, AiBatchAddModelItem, AiDiscoverConnectionSnapshot,
  AiDiscoverModelsRequest, AiDiscoverModelsResponse, AiProtocol, AiProviderSummary,
} from '@/types/aiModels';

const RENDER_LIMIT = 300;
const INPUT_CLS =
  'h-8 rounded-md border border-border bg-surface px-2.5 text-xs text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60';

export interface DiscoverDraftContext {
  provider: string;
  protocol: string;
  baseUrl: string;
  authMode: string;
  authHeaderName: string;
  wireApi: string;
}

interface DiscoverConnectionDraft {
  provider: string;
  protocol: AiProtocol;
  baseUrl: string;
  authMode: AiAuthMode;
  authHeaderName: string;
}

const props = defineProps<{
  savedProvider: AiProviderSummary | null;
  batchTargetProviderId: string | null;
  batchTargetProviderName: string;
  draft: DiscoverDraftContext;
  existingModelIds: readonly string[];
  discovering: boolean;
  batchAdding: boolean;
  result: AiDiscoverModelsResponse | null;
  resultSource?: AiDiscoverConnectionSnapshot | null;
  canDiscover: boolean;
  canBatchAdd: boolean;
  batchAddBlockReason?: string;
}>();

const emit = defineEmits<{
  discover: [request: AiDiscoverModelsRequest];
  'batch-add': [payload: { providerId: string; wireApi: string; models: AiBatchAddModelItem[] }];
  'use-model': [modelId: string, connection?: { provider: string; protocol: AiProtocol; baseUrl: string; authMode: AiAuthMode; authHeaderName: string; apiKey?: string }];
  close: [];
}>();

function toConnDraft(src: DiscoverDraftContext): DiscoverConnectionDraft {
  const protocol = normalizeAiProtocol(src.protocol, src.provider);
  return {
    provider: src.provider,
    protocol,
    baseUrl: src.baseUrl,
    authMode: normalizeAiAuthMode(src.authMode, protocol),
    authHeaderName: src.authHeaderName,
  };
}

const conn = ref<DiscoverConnectionDraft>(toConnDraft(props.draft));
const tempApiKey = ref('');
const searchKeyword = ref('');
const selectedIds = ref<string[]>([]);
const autoFallbackNotice = ref('');

const hasSavedCreds = computed(() => hasSavedProviderCredentials(props.savedProvider));
const isSavedConnMatched = computed(() => matchesSavedProviderConnection(conn.value, props.savedProvider));
const canReuseSavedCredentials = computed(() => hasSavedCreds.value && isSavedConnMatched.value);
const credentialProviderId = computed(() => (canReuseSavedCredentials.value ? (props.savedProvider?.id ?? null) : null));
const useSavedCredentials = ref<boolean>(canReuseSavedCredentials.value);

const credentialNotice = computed(() => {
  if (autoFallbackNotice.value) return autoFallbackNotice.value;
  if (hasSavedCreds.value && !isSavedConnMatched.value) {
    return '当前发现连接与已保存服务商不一致，复用已保存凭据已禁用，请改用临时 API Key 或先保存连接。';
  }
  return '';
});

watch(
  [() => props.savedProvider?.id ?? null, () => props.draft] as const,
  () => {
    conn.value = toConnDraft(props.draft);
    autoFallbackNotice.value = '';
    useSavedCredentials.value = hasSavedProviderCredentials(props.savedProvider) && matchesSavedProviderConnection(conn.value, props.savedProvider);
    selectedIds.value = [];
  }
);

watch(canReuseSavedCredentials, (allowed) => {
  if (!allowed) {
    if (useSavedCredentials.value) {
      useSavedCredentials.value = false;
      autoFallbackNotice.value = '发现连接已偏离已保存服务商配置，已自动切回临时 API Key 模式。';
    }
  } else {
    autoFallbackNotice.value = '';
  }
});

watch(() => props.result, () => { selectedIds.value = []; });

const existingSet = computed(
  () => new Set(props.existingModelIds.map((id) => id.trim().toLowerCase()).filter(Boolean))
);

watch(existingSet, (existing) => {
  if (selectedIds.value.length === 0) return;
  selectedIds.value = selectedIds.value.filter((id) => !existing.has(id.toLowerCase()));
});

const filteredModels = computed(() => {
  const list = props.result?.ok ? props.result.models : [];
  const kw = searchKeyword.value.trim().toLowerCase();
  if (!kw) return list;
  return list.filter(
    (item) => item.id.toLowerCase().includes(kw) || String(item.displayName ?? '').toLowerCase().includes(kw)
  );
});

const visibleModels = computed(() => filteredModels.value.slice(0, RENDER_LIMIT));
const selectedSet = computed(() => new Set(selectedIds.value));
const isResultFromBatchTarget = computed(() => Boolean(
  props.result?.ok
  && props.resultSource
  && props.batchTargetProviderId
  && props.savedProvider?.id === props.batchTargetProviderId
  && matchesSavedProviderConnection(props.resultSource, props.savedProvider)
));
const effectiveBatchAddBlockReason = computed(() => {
  if (props.batchAddBlockReason) return props.batchAddBlockReason;
  if (!props.batchTargetProviderId) return '请先保存当前模型以绑定服务商后再批量添加。';
  if (props.result?.ok && !isResultFromBatchTarget.value) {
    return '当前发现结果并非来自目标服务商的已保存连接，禁止批量添加；请针对目标服务商重新获取模型。';
  }
  return '';
});
const batchAddAllowed = computed(
  () => Boolean(props.batchTargetProviderId) && props.canBatchAdd && !props.batchAddBlockReason && isResultFromBatchTarget.value
);
const batchAddReady = computed(
  () => batchAddAllowed.value && selectedIds.value.length > 0 && !props.batchAdding
);

watch(isResultFromBatchTarget, (matched) => {
  if (!matched) selectedIds.value = [];
});

function handleDiscoverAuthModeChange(): void {
  if (conn.value.authMode === 'none') {
    conn.value.authHeaderName = '';
  } else if (conn.value.authMode === 'bearer') {
    conn.value.authHeaderName = 'Authorization';
  } else if (conn.value.authHeaderName.trim().toLowerCase() === 'authorization') {
    conn.value.authHeaderName = '';
  }
}

function handleDiscover(): void {
  const authHeaderName = conn.value.authHeaderName.trim();
  const headerField = conn.value.authMode !== 'none' && authHeaderName ? { authHeaderName } : {};
  if (useSavedCredentials.value && credentialProviderId.value) {
    emit('discover', {
      useSavedCredentials: true,
      providerId: credentialProviderId.value,
      provider: conn.value.provider,
      protocol: conn.value.protocol,
      baseUrl: conn.value.baseUrl,
      authMode: conn.value.authMode,
      ...headerField,
    });
    return;
  }
  emit('discover', {
    useSavedCredentials: false,
    provider: conn.value.provider,
    protocol: conn.value.protocol,
    baseUrl: conn.value.baseUrl,
    authMode: conn.value.authMode,
    ...headerField,
    apiKey: tempApiKey.value.trim(),
  });
}

function toggleSelect(id: string): void {
  if (!batchAddAllowed.value || existingSet.value.has(id.toLowerCase())) return;
  selectedIds.value = selectedSet.value.has(id)
    ? selectedIds.value.filter((item) => item !== id)
    : [...selectedIds.value, id];
}

function selectAllVisible(): void {
  if (!batchAddAllowed.value) return;
  const next = new Set(selectedIds.value);
  for (const item of visibleModels.value) {
    if (!existingSet.value.has(item.id.toLowerCase())) next.add(item.id);
  }
  selectedIds.value = Array.from(next);
}

function clearSelection(): void {
  selectedIds.value = [];
}

function handleBatchAdd(): void {
  if (!batchAddAllowed.value || !props.batchTargetProviderId || selectedIds.value.length === 0) return;
  const byId = new Map((props.result?.models ?? []).map((item) => [item.id, item]));
  const models: AiBatchAddModelItem[] = selectedIds.value.map((id) => ({
    model: id,
    displayName: byId.get(id)?.displayName ?? null,
  }));
  emit('batch-add', {
    providerId: props.batchTargetProviderId,
    wireApi: props.draft.wireApi || 'chat_completions',
    models,
  });
}

function handleUseModel(modelId: string): void {
  const source = props.resultSource;
  const baseUrl = (source?.baseUrl ?? conn.value.baseUrl).trim();
  const protocol = normalizeAiProtocol(source?.protocol ?? conn.value.protocol, source?.provider ?? conn.value.provider);
  const authMode = normalizeAiAuthMode(source?.authMode ?? conn.value.authMode, protocol);
  const authHeaderName = (source?.authHeaderName ?? conn.value.authHeaderName).trim();
  const apiKey = !useSavedCredentials.value && tempApiKey.value.trim() ? tempApiKey.value.trim() : undefined;
  emit('use-model', modelId, {
    provider: source?.provider ?? conn.value.provider,
    protocol,
    baseUrl,
    authMode,
    authHeaderName,
    apiKey,
  });
}
</script>

<template>
  <section class="rounded-lg border border-action/35 bg-surface p-4 cv-shadow-card" data-testid="ai-discover-panel">
    <div class="flex flex-wrap items-center justify-between gap-2 border-b border-border pb-3">
      <div class="flex items-center gap-2 min-w-0">
        <Sparkles class="size-4 shrink-0 text-action" />
        <h3 class="text-xs font-semibold text-fg">上游模型发现与批量添加</h3>
        <span class="truncate rounded border border-border bg-toolbar px-1.5 py-0.5 text-[11px] text-fg-muted">
          批量目标：{{ batchTargetProviderName || conn.provider || '未绑定服务商' }}
        </span>
      </div>
      <button
        type="button"
        aria-label="关闭上游发现面板"
        class="grid size-7 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg cursor-pointer"
        data-testid="btn-discover-close"
        @click="emit('close')"
      >
        <X class="size-4" />
      </button>
    </div>

    <!-- 发现目标连接参数（独立于批量添加目标，偏离已保存配置自动切回临时 Key） -->
    <div class="mt-3 grid grid-cols-1 gap-2.5 sm:grid-cols-2 lg:grid-cols-4">
      <label class="grid gap-1">
        <span class="text-[11px] font-medium text-fg-muted">发现协议</span>
        <select v-model="conn.protocol" :disabled="discovering" data-testid="discover-protocol-select" :class="INPUT_CLS">
          <option v-for="opt in AI_PROTOCOL_OPTIONS" :key="opt.value" :value="opt.value">{{ opt.label }}</option>
        </select>
      </label>
      <label class="grid gap-1 sm:col-span-2">
        <span class="text-[11px] font-medium text-fg-muted">发现地址 (Base URL)</span>
        <input v-model="conn.baseUrl" type="text" :disabled="discovering" placeholder="例如 https://api.deepseek.com" data-testid="discover-baseurl-input" :class="[INPUT_CLS, 'font-mono']" />
      </label>
      <label class="grid gap-1">
        <span class="text-[11px] font-medium text-fg-muted">鉴权方式</span>
        <select v-model="conn.authMode" :disabled="discovering" data-testid="discover-authmode-select" :class="INPUT_CLS" @change="handleDiscoverAuthModeChange">
          <option v-for="opt in AI_AUTH_MODE_OPTIONS" :key="opt.value" :value="opt.value">{{ opt.label }}</option>
        </select>
      </label>
      <label v-if="conn.authMode === 'header_key'" class="grid gap-1 sm:col-span-2 lg:col-span-4">
        <span class="text-[11px] font-medium text-fg-muted">鉴权请求头 (Auth Header Name)</span>
        <input v-model="conn.authHeaderName" type="text" :disabled="discovering" :placeholder="conn.protocol === 'azure_openai' ? '留空默认 api-key' : '留空默认 x-api-key'" data-testid="discover-auth-header-input" :class="[INPUT_CLS, 'font-mono']" />
      </label>
    </div>

    <div class="mt-3 flex flex-wrap items-end gap-3">
      <label class="inline-flex h-8 items-center gap-2 rounded-md border border-border bg-toolbar/70 px-2.5 text-xs text-fg" :class="canReuseSavedCredentials && !discovering ? 'cursor-pointer' : 'opacity-60'">
        <input
          v-model="useSavedCredentials"
          type="checkbox"
          :disabled="!canReuseSavedCredentials || discovering"
          data-testid="discover-use-saved-credentials"
        />
        <span>复用已保存凭据</span>
      </label>

      <div v-if="!useSavedCredentials" class="min-w-[200px] flex-1">
        <label for="ai-discover-temp-key" class="mb-1 block text-[11px] font-medium text-fg-muted">
          临时 API Key（仅本次发现使用，留空即空 Key，不复用已保存凭据）
        </label>
        <input
          id="ai-discover-temp-key"
          v-model="tempApiKey"
          type="password"
          :disabled="discovering"
          placeholder="留空则不带密钥尝试"
          data-testid="discover-temp-key-input"
          :class="[INPUT_CLS, 'w-full font-mono']"
        />
      </div>

      <UiButton variant="primary" size="sm" :disabled="!canDiscover || discovering" data-testid="btn-discover-fetch" @click="handleDiscover">
        <Loader2 v-if="discovering" class="size-3.5 animate-spin" />
        <RefreshCw v-else class="size-3.5" />
        <span>{{ discovering ? '拉取中...' : '拉取上游模型' }}</span>
      </UiButton>
    </div>

    <div
      v-if="credentialNotice"
      class="mt-2.5 flex items-start gap-1.5 rounded-md border border-warn/35 bg-warn-soft px-3 py-2 text-[11px] text-warn-soft-fg"
      role="status"
      data-testid="discover-credential-notice"
    >
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
      <span>{{ credentialNotice }}</span>
    </div>

    <div
      v-if="result && !result.ok"
      class="mt-3 rounded-md border border-ng/30 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg"
      role="alert"
      data-testid="discover-error-alert"
    >
      获取模型失败（{{ result.errorCode || 'failed' }}）：{{ result.message || '请检查地址、协议或密钥' }}
    </div>

    <template v-else-if="result?.ok">
      <div class="mt-3 flex flex-wrap items-center justify-between gap-2">
        <div class="text-[11px] text-fg-muted" data-testid="discover-summary">
          共发现 <strong class="font-mono text-fg">{{ result.models.length }}</strong> 个模型 ·
          <span class="font-mono">{{ result.latencyMs }} ms</span>
          <span v-if="result.resolvedUrl" class="ml-2 font-mono text-fg-subtle">{{ result.resolvedUrl }}</span>
        </div>
        <div class="relative w-56">
          <Search class="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
          <input v-model="searchKeyword" type="search" placeholder="搜索模型 ID 或名称" data-testid="discover-search-input" :class="[INPUT_CLS, 'w-full pl-8']" />
        </div>
      </div>

      <div class="mt-2.5 max-h-60 divide-y divide-border/70 overflow-y-auto rounded-md border border-border" data-testid="discover-model-list">
        <div v-if="visibleModels.length === 0" class="px-3 py-6 text-center text-xs text-fg-subtle">没有匹配的上游模型。</div>
        <div
          v-for="item in visibleModels"
          :key="item.id"
          class="flex items-center justify-between gap-2 px-3 py-2 text-xs hover:bg-toolbar/50"
          :data-testid="`discover-row-${item.id}`"
        >
          <label class="flex min-w-0 flex-1 items-center gap-2 cursor-pointer">
            <input type="checkbox" :checked="selectedSet.has(item.id)" :disabled="existingSet.has(item.id.toLowerCase()) || !batchAddAllowed" :data-testid="`discover-check-${item.id}`" @change="toggleSelect(item.id)" />
            <span class="truncate font-mono text-fg" :title="item.id">{{ item.id }}</span>
            <span v-if="item.supportsVision" class="rounded border border-info/30 bg-info-soft px-1.5 py-0.5 text-[10px] text-info-soft-fg">视觉</span>
            <span v-if="item.supportsReasoning" class="rounded border border-action/30 bg-action-soft px-1.5 py-0.5 text-[10px] text-action-soft-fg">推理</span>
            <span v-if="item.contextLength" class="rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-[10px] text-fg-muted">{{ item.contextLength }} ctx</span>
            <span v-if="existingSet.has(item.id.toLowerCase())" class="inline-flex items-center gap-0.5 rounded border border-ok/30 bg-ok-soft px-1.5 py-0.5 text-[10px] text-ok-soft-fg">
              <Check class="size-2.5" />已添加
            </span>
          </label>
          <UiButton variant="ghost" size="xs" :data-testid="`btn-discover-use-${item.id}`" @click="handleUseModel(item.id)">填入当前模型</UiButton>
        </div>
        <div v-if="filteredModels.length > RENDER_LIMIT" class="px-3 py-2 text-center text-[11px] text-fg-subtle">
          仅展示前 {{ RENDER_LIMIT }} 条，请通过搜索缩小范围。
        </div>
      </div>

      <div class="mt-3 flex flex-wrap items-center justify-between gap-2">
        <div class="flex flex-wrap items-center gap-2">
          <UiButton variant="ghost" size="xs" :disabled="!batchAddAllowed" data-testid="btn-discover-select-all" @click="selectAllVisible">全选当前列表</UiButton>
          <UiButton variant="ghost" size="xs" :disabled="selectedIds.length === 0" data-testid="btn-discover-clear" @click="clearSelection">清空勾选</UiButton>
          <span class="text-[11px]" :class="effectiveBatchAddBlockReason ? 'font-medium text-warn-soft-fg' : 'text-fg-subtle'" data-testid="discover-batch-block-hint">
            {{ effectiveBatchAddBlockReason || '批量添加将写入目标服务商并共享其已保存连接与密钥。' }}
          </span>
        </div>
        <UiButton variant="primary" size="sm" :disabled="!batchAddReady" data-testid="btn-discover-batch-add" @click="handleBatchAdd">
          <Loader2 v-if="batchAdding" class="size-3.5 animate-spin" /><Plus v-else class="size-3.5" />
          <span>批量添加所选 ({{ selectedIds.length }})</span>
        </UiButton>
      </div>
    </template>
  </section>
</template>
