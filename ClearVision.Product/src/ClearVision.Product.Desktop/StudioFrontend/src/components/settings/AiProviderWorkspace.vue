<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { DialogContent, DialogDescription, DialogOverlay, DialogPortal, DialogRoot, DialogTitle } from 'reka-ui';
import {
  AlertTriangle,
  ChevronDown,
  ChevronRight,
  Eye,
  EyeOff,
  KeyRound,
  Loader2,
  Save,
  Trash2,
} from 'lucide-vue-next';
import AiProviderModelsSection from '@/components/settings/AiProviderModelsSection.vue';
import UiButton from '@/components/ui/UiButton.vue';
import { validateApiKeyInput, validateBaseUrlInput } from '@/lib/aiSettingsModel';
import type {
  AiBatchAddModelItem,
  AiCustomProtocolOption,
  AiDiscoverModelsRequest,
  AiDiscoverModelsResponse,
  AiModelItem,
  AiModelUpdateRequest,
  AiProviderCatalogItem,
  AiProviderSummary,
  AiProviderWriteRequest,
  AiTestConnectionResult,
} from '@/types/aiModels';

const INPUT_CLS =
  'h-9 w-full rounded-md border border-border bg-surface px-3 text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60';

const props = defineProps<{
  provider: AiProviderSummary;
  preset: AiProviderCatalogItem | null;
  customProtocols: readonly AiCustomProtocolOption[];
  models: readonly AiModelItem[];
  activeModelId: string | null;
  canUpdate: boolean;
  canDelete: boolean;
  canTest: boolean;
  mutating: boolean;
  discovering: boolean;
  testingModelId: string | null;
  lastTestResultById: Record<string, AiTestConnectionResult>;
}>();

const emit = defineEmits<{
  'save-provider': [payload: AiProviderWriteRequest];
  'clear-key': [];
  'delete-provider': [];
  'add-models': [items: AiBatchAddModelItem[]];
  'update-model': [payload: { id: string; data: AiModelUpdateRequest }];
  'delete-model': [id: string];
  'set-default': [id: string];
  'test-model': [id: string];
  discover: [request: AiDiscoverModelsRequest, onResult: (res: AiDiscoverModelsResponse) => void];
}>();

const nameDraft = ref('');
const baseUrlDraft = ref('');
const apiFormatDraft = ref('openai_chat');
const apiKeyDraft = ref('');
const showKey = ref(false);
const connectionExpanded = ref(false);
const validationError = ref('');
const deleteDialogOpen = ref(false);
const discoverPanelOpen = ref(false);
const discoverResult = ref<AiDiscoverModelsResponse | null>(null);

const isLegacyAzure = computed(() => props.provider.protocol === 'azure_openai');
const isLocalNoKey = computed(() => {
  if (props.preset) return !props.preset.requiresApiKey;
  if (isLegacyAzure.value) return false;
  return apiFormatDraft.value === 'ollama_native';
});

const isConnectionDirty = computed(() => {
  if (!isLocalNoKey.value && apiKeyDraft.value.trim().length > 0) return true;
  if (nameDraft.value.trim() !== props.provider.name) return true;
  if (baseUrlDraft.value.trim() !== (props.provider.baseUrl ?? '')) return true;
  if (!props.preset && !isLegacyAzure.value && apiFormatDraft.value !== props.provider.apiFormat) return true;
  return false;
});

watch(
  [() => props.provider.id, () => props.provider.updatedAt, () => props.provider.hasApiKey] as const,
  ([nextId], prev) => {
    hydrateFromProvider();
    if (!prev || prev[0] !== nextId) {
      connectionExpanded.value = !props.preset;
      discoverPanelOpen.value = false;
      discoverResult.value = null;
    }
  },
  { immediate: true }
);

watch(apiFormatDraft, (next) => {
  if (next === 'ollama_native') {
    apiKeyDraft.value = '';
    showKey.value = false;
  }
});

function hydrateFromProvider(): void {
  nameDraft.value = props.provider.name;
  baseUrlDraft.value = props.provider.baseUrl ?? '';
  apiFormatDraft.value = props.provider.apiFormat || 'openai_chat';
  apiKeyDraft.value = '';
  showKey.value = false;
  validationError.value = '';
}

function handleSaveProvider(): void {
  validationError.value = '';
  const name = nameDraft.value.trim();
  if (!name) {
    validationError.value = '服务商名称不能为空。';
    return;
  }
  const trimmedKey = isLocalNoKey.value ? '' : apiKeyDraft.value.trim();
  const keyErr = validateApiKeyInput(trimmedKey);
  if (keyErr) {
    validationError.value = keyErr;
    return;
  }
  const trimmedUrl = baseUrlDraft.value.trim();
  const baseUrlChanged = trimmedUrl !== (props.provider.baseUrl ?? '').trim();
  const requireUrl = !props.preset && apiFormatDraft.value !== 'ollama_native' && !isLegacyAzure.value;
  if (baseUrlChanged || requireUrl) {
    const urlErr = validateBaseUrlInput(trimmedUrl, requireUrl);
    if (urlErr) {
      validationError.value = urlErr;
      return;
    }
  }

  const payload: AiProviderWriteRequest = {
    name,
    ...(baseUrlChanged ? { baseUrl: trimmedUrl } : {}),
    ...(isLocalNoKey.value
      ? { apiKeyOperation: 'clear' }
      : trimmedKey
        ? { apiKey: trimmedKey, apiKeyOperation: 'replace' }
        : { apiKeyOperation: 'keep' }),
  };
  if (!props.preset && !isLegacyAzure.value && apiFormatDraft.value !== props.provider.apiFormat) {
    payload.apiFormat = apiFormatDraft.value;
  }
  emit('save-provider', payload);
}

function handleDiscover(): void {
  validationError.value = '';
  const trimmedKey = isLocalNoKey.value ? '' : apiKeyDraft.value.trim();
  const keyErr = validateApiKeyInput(trimmedKey);
  if (keyErr) {
    validationError.value = keyErr;
    return;
  }

  const draftBaseUrl = baseUrlDraft.value.trim();
  const baseUrlChanged = draftBaseUrl !== (props.provider.baseUrl ?? '').trim();
  const formatChanged = !props.preset && !isLegacyAzure.value && apiFormatDraft.value !== props.provider.apiFormat;
  const useSavedCredentials = !trimmedKey && !baseUrlChanged && !formatChanged;

  discoverPanelOpen.value = true;
  discoverResult.value = null;

  emit(
    'discover',
    useSavedCredentials
      ? { useSavedCredentials: true, providerId: props.provider.id, baseUrl: draftBaseUrl }
      : {
          useSavedCredentials: false,
          ...(props.preset
            ? { presetId: props.provider.presetId ?? null }
            : { apiFormat: isLegacyAzure.value ? null : apiFormatDraft.value }),
          baseUrl: draftBaseUrl,
          ...(trimmedKey ? { apiKey: trimmedKey } : {}),
        },
    (res) => {
      discoverResult.value = res;
    }
  );
}
</script>

<template>
  <section class="flex flex-col gap-4 rounded-lg border border-border bg-surface p-4 cv-shadow-card" data-testid="ai-provider-workspace">
    <header class="flex flex-wrap items-center justify-between gap-2 border-b border-border pb-3">
      <div class="min-w-0">
        <div class="flex flex-wrap items-center gap-2">
          <h3 class="text-sm font-semibold text-fg" data-testid="ai-workspace-provider-name">{{ provider.name }}</h3>
          <span
            class="rounded-full border px-2 py-0.5 text-[11px]"
            :class="provider.supportsAgentV2 ? 'border-ok/30 bg-ok-soft text-ok-soft-fg' : 'border-border bg-toolbar text-fg-muted'"
            :title="provider.supportsAgentV2 ? '可用于 AI 视觉助手' : '当前协议仅支持连通测试，AI 助手需要 OpenAI 兼容协议'"
          >
            {{ provider.supportsAgentV2 ? '支持 AI 助手' : '暂不支持 AI 助手' }}
          </span>
          <span v-if="isLegacyAzure" class="rounded border border-warn/30 bg-warn-soft px-1.5 py-0.5 text-[11px] text-warn-soft-fg">
            Azure OpenAI（兼容模式）
          </span>
        </div>
        <p class="mt-0.5 truncate font-mono text-xs text-fg-subtle">{{ provider.baseUrl || '默认地址' }}</p>
      </div>
      <UiButton variant="ghost" size="xs" :disabled="!canDelete || mutating" data-testid="btn-delete-provider" @click="deleteDialogOpen = true">
        <Trash2 class="size-3.5 text-ng" /><span class="text-ng">删除服务商</span>
      </UiButton>
    </header>

    <div v-if="validationError" class="flex items-start gap-2 rounded-md border border-ng/30 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg" role="alert" data-testid="ai-provider-validation-error">
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" /><span>{{ validationError }}</span>
    </div>

    <form class="flex flex-col gap-3 rounded-md border border-border bg-toolbar/35 p-3.5" @submit.prevent="handleSaveProvider">
      <div v-if="!isLocalNoKey" class="grid gap-1.5">
        <div class="flex flex-wrap items-center justify-between gap-2">
          <label for="ai-ws-apikey" class="flex items-center gap-1.5 text-xs font-medium text-fg">
            <KeyRound class="size-3.5 text-action" /><span>API Key</span>
            <span
              class="rounded-full px-2 py-0.5 text-[11px]"
              :class="provider.hasApiKey ? 'bg-ok-soft text-ok-soft-fg' : 'bg-warn-soft text-warn-soft-fg'"
              data-testid="ai-provider-key-status"
            >
              {{ provider.hasApiKey ? '已配置' : '未配置' }}
            </span>
          </label>
          <button
            v-if="provider.hasApiKey"
            type="button"
            class="text-xs text-fg-muted hover:text-ng cursor-pointer disabled:opacity-45"
            :disabled="!canUpdate || mutating"
            data-testid="btn-clear-provider-key"
            @click="emit('clear-key')"
          >
            清空密钥
          </button>
        </div>
        <div class="flex items-center gap-2">
          <input
            id="ai-ws-apikey"
            v-model="apiKeyDraft"
            :type="showKey ? 'text' : 'password'"
            autocomplete="off"
            :placeholder="provider.hasApiKey ? '已配置密钥，输入新值以替换，留空保持不变' : '粘贴 API Key'"
            :disabled="!canUpdate || mutating"
            data-testid="ai-workspace-apikey"
            :class="[INPUT_CLS, 'font-mono']"
          />
          <UiButton variant="secondary" size="sm" :aria-label="showKey ? '隐藏密钥' : '显示密钥'" @click="showKey = !showKey">
            <EyeOff v-if="showKey" class="size-3.5" /><Eye v-else class="size-3.5" />
          </UiButton>
        </div>
      </div>

      <div class="space-y-2.5">
        <button
          type="button"
          class="inline-flex items-center gap-1 text-xs font-medium text-fg-muted hover:text-fg cursor-pointer"
          data-testid="btn-toggle-connection-settings"
          @click="connectionExpanded = !connectionExpanded"
        >
          <ChevronDown v-if="connectionExpanded" class="size-3.5" /><ChevronRight v-else class="size-3.5" />
          <span>连接设置</span>
        </button>

        <div v-if="connectionExpanded" class="grid grid-cols-1 gap-2.5 sm:grid-cols-2">
          <label class="grid gap-1">
            <span class="text-xs text-fg-muted">服务商名称</span>
            <input v-model="nameDraft" type="text" :disabled="!canUpdate || mutating" data-testid="ai-workspace-name" :class="INPUT_CLS" />
          </label>
          <label v-if="!preset && !isLegacyAzure" class="grid gap-1">
            <span class="text-xs text-fg-muted">接口协议</span>
            <select v-model="apiFormatDraft" :disabled="!canUpdate || mutating" data-testid="ai-workspace-api-format" class="cv-native-select" :class="INPUT_CLS">
              <option v-for="opt in customProtocols" :key="opt.id" :value="opt.id">{{ opt.label }}</option>
            </select>
          </label>
          <label class="grid gap-1 sm:col-span-2">
            <span class="text-xs text-fg-muted">API 地址 (Base URL)</span>
            <input
              v-model="baseUrlDraft"
              type="text"
              :placeholder="preset?.defaultBaseUrl || 'https://api.example.com/v1'"
              :disabled="!canUpdate || mutating"
              data-testid="ai-workspace-baseurl"
              :class="[INPUT_CLS, 'font-mono']"
            />
          </label>
        </div>
      </div>

      <div v-if="isConnectionDirty" class="flex justify-end pt-1">
        <UiButton type="submit" variant="primary" size="sm" :disabled="!canUpdate || mutating" data-testid="btn-save-provider">
          <Loader2 v-if="mutating" class="size-3.5 animate-spin" /><Save v-else class="size-3.5" />
          <span>保存连接</span>
        </UiButton>
      </div>
    </form>

    <AiProviderModelsSection
      :provider="provider"
      :preset="preset"
      :models="models"
      :active-model-id="activeModelId"
      :can-update="canUpdate"
      :can-delete="canDelete"
      :can-test="canTest"
      :mutating="mutating"
      :discovering="discovering"
      :discover-open="discoverPanelOpen"
      :discover-result="discoverResult"
      :testing-model-id="testingModelId"
      :last-test-result-by-id="lastTestResultById"
      @trigger-discover="handleDiscover"
      @close-discover="discoverPanelOpen = false"
      @add-models="emit('add-models', $event)"
      @update-model="emit('update-model', $event)"
      @delete-model="emit('delete-model', $event)"
      @set-default="emit('set-default', $event)"
      @test-model="emit('test-model', $event)"
    />

    <DialogRoot v-model:open="deleteDialogOpen">
      <DialogPortal>
        <DialogOverlay class="fixed inset-0 z-50 bg-black/45" />
        <DialogContent class="fixed left-1/2 top-1/2 z-50 w-full max-w-sm -translate-x-1/2 -translate-y-1/2 rounded-lg border border-border bg-surface p-4 shadow-xl" data-testid="ai-delete-provider-dialog">
          <DialogTitle class="text-sm font-semibold text-fg">删除服务商「{{ provider.name }}」？</DialogTitle>
          <DialogDescription class="mt-2 text-xs text-fg-muted">
            将同时删除该服务商下的 {{ models.length }} 个模型配置及其已保存的 API Key，操作不可撤销。
          </DialogDescription>
          <div class="mt-4 flex justify-end gap-2">
            <UiButton variant="secondary" size="sm" @click="deleteDialogOpen = false">取消</UiButton>
            <UiButton variant="danger" size="sm" data-testid="btn-confirm-delete-provider" @click="deleteDialogOpen = false; emit('delete-provider')">
              确认删除
            </UiButton>
          </div>
        </DialogContent>
      </DialogPortal>
    </DialogRoot>
  </section>
</template>
