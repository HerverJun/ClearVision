<script setup lang="ts">
import { computed, ref } from 'vue';
import {
  AlertTriangle,
  Check,
  ChevronDown,
  ChevronRight,
  Cloud,
  Cpu,
  Eye,
  EyeOff,
  KeyRound,
  Loader2,
  Plus,
  Server,
} from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import { validateApiKeyInput, validateBaseUrlInput } from '@/lib/aiSettingsModel';
import type {
  AiBatchAddModelItem,
  AiCustomProtocolOption,
  AiProviderCatalogItem,
  AiProviderWriteRequest,
} from '@/types/aiModels';

const INPUT_CLS =
  'h-9 w-full rounded-md border border-border bg-surface px-3 text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60';

const props = defineProps<{
  presets: readonly AiProviderCatalogItem[];
  customProtocols: readonly AiCustomProtocolOption[];
  saving: boolean;
  canCreate: boolean;
  canCancel?: boolean;
}>();

const emit = defineEmits<{
  submit: [payload: { provider: AiProviderWriteRequest; initialModels: AiBatchAddModelItem[] }];
  cancel: [];
}>();

type PickerSelection = { kind: 'preset'; preset: AiProviderCatalogItem } | { kind: 'custom' } | null;

const selection = ref<PickerSelection>(null);
const apiKey = ref('');
const showKey = ref(false);
const customName = ref('');
const customBaseUrl = ref('');
const customApiFormat = ref('openai_chat');
const showAdvanced = ref(false);
const selectedModels = ref<string[]>([]);
const validationError = ref('');

const cloudPresets = computed(() => props.presets.filter((p) => p.category !== 'local'));
const localPresets = computed(() => props.presets.filter((p) => p.category === 'local'));

const activeCustomProtocol = computed(
  () => props.customProtocols.find((p) => p.id === customApiFormat.value) ?? props.customProtocols[0] ?? null
);

const requiresApiKey = computed(() => {
  if (!selection.value) return false;
  if (selection.value.kind === 'preset') return selection.value.preset.requiresApiKey;
  return activeCustomProtocol.value?.requiresApiKey ?? true;
});

function pickPreset(preset: AiProviderCatalogItem): void {
  selection.value = { kind: 'preset', preset };
  apiKey.value = '';
  showKey.value = false;
  customName.value = preset.name;
  customBaseUrl.value = preset.defaultBaseUrl;
  showAdvanced.value = false;
  selectedModels.value = preset.suggestedModels.slice(0, 1);
  validationError.value = '';
}

function pickCustom(): void {
  selection.value = { kind: 'custom' };
  apiKey.value = '';
  showKey.value = false;
  customName.value = '';
  customBaseUrl.value = '';
  customApiFormat.value = props.customProtocols[0]?.id ?? 'openai_chat';
  showAdvanced.value = true;
  selectedModels.value = [];
  validationError.value = '';
}

function toggleSuggestedModel(modelId: string): void {
  selectedModels.value = selectedModels.value.includes(modelId)
    ? selectedModels.value.filter((item) => item !== modelId)
    : [...selectedModels.value, modelId];
}

function handleSubmit(): void {
  if (!selection.value) return;
  validationError.value = '';

  const effectiveKey = requiresApiKey.value ? apiKey.value.trim() : '';
  const keyErr = validateApiKeyInput(effectiveKey);
  if (keyErr) {
    validationError.value = keyErr;
    return;
  }

  if (selection.value.kind === 'preset') {
    const preset = selection.value.preset;
    const urlErr = validateBaseUrlInput(customBaseUrl.value, false);
    if (urlErr) {
      validationError.value = urlErr;
      return;
    }

    const name = customName.value.trim() || preset.name;
    const baseUrl = customBaseUrl.value.trim() || preset.defaultBaseUrl;
    emit('submit', {
      provider: {
        presetId: preset.id,
        name,
        baseUrl,
        apiKey: apiKey.value.trim(),
        apiKeyOperation: apiKey.value.trim() ? 'replace' : 'keep',
      },
      initialModels: selectedModels.value.map((model) => ({ model, name: model })),
    });
    return;
  }

  const name = customName.value.trim();
  if (!name) {
    validationError.value = '请填写服务商名称。';
    return;
  }

  const isOllama = customApiFormat.value === 'ollama_native';
  const urlErr = validateBaseUrlInput(customBaseUrl.value, !isOllama);
  if (urlErr) {
    validationError.value = urlErr;
    return;
  }

  emit('submit', {
    provider: {
      name,
      apiFormat: customApiFormat.value,
      baseUrl: customBaseUrl.value.trim(),
      apiKey: requiresApiKey.value ? apiKey.value.trim() : '',
      apiKeyOperation: requiresApiKey.value && apiKey.value.trim() ? 'replace' : 'keep',
    },
    initialModels: [],
  });
}
</script>

<template>
  <section class="flex flex-col gap-4 rounded-lg border border-border bg-surface p-5 cv-shadow-card" data-testid="ai-provider-catalog-picker">
    <div class="flex items-center justify-between gap-2 border-b border-[var(--cv-hairline)] pb-3.5">
      <div>
        <h3 class="text-[14px] font-semibold text-fg">添加模型服务商</h3>
        <p class="mt-0.5 text-xs text-fg-muted">选择常用服务商粘贴 API Key 即可使用，或添加自定义兼容接口。</p>
      </div>
      <UiButton v-if="canCancel !== false" variant="ghost" size="xs" @click="emit('cancel')">取消</UiButton>
    </div>

    <div class="space-y-4">
      <div v-if="cloudPresets.length > 0" class="space-y-2">
        <div class="flex items-center gap-1.5 text-xs font-medium text-fg-muted">
          <Cloud class="size-3.5 text-action" /><span>常用云端服务商</span>
        </div>
        <div class="grid grid-cols-2 gap-2.5 sm:grid-cols-3 lg:grid-cols-4">
          <button
            v-for="preset in cloudPresets"
            :key="preset.id"
            type="button"
            class="cv-mac-tactile flex flex-col items-start gap-1 rounded-xl border border-transparent px-3.5 py-2.5 text-left transition-all cursor-pointer"
            :class="selection?.kind === 'preset' && selection.preset.id === preset.id
              ? 'ring-2 ring-action/75 bg-action-soft/35 text-fg'
              : 'bg-toolbar/55 hover:bg-surface-2 text-fg'"
            :data-testid="`ai-preset-card-${preset.id}`"
            @click="pickPreset(preset)"
          >
            <span class="text-[13px] font-semibold leading-tight">{{ preset.name }}</span>
            <span class="text-[11px] text-fg-subtle">
              {{ preset.supportsAgentV2 ? '支持 AI 助手' : '暂不支持 AI 助手' }}
            </span>
          </button>
        </div>
      </div>

      <div class="space-y-2">
        <div class="flex items-center gap-1.5 text-xs font-medium text-fg-muted">
          <Cpu class="size-3.5 text-action" /><span>本地与自定义服务</span>
        </div>
        <div class="grid grid-cols-2 gap-2.5 sm:grid-cols-3 lg:grid-cols-4">
          <button
            v-for="preset in localPresets"
            :key="preset.id"
            type="button"
            class="cv-mac-tactile flex flex-col items-start gap-1 rounded-xl border border-transparent px-3.5 py-2.5 text-left transition-all cursor-pointer"
            :class="selection?.kind === 'preset' && selection.preset.id === preset.id
              ? 'ring-2 ring-action/75 bg-action-soft/35 text-fg'
              : 'bg-toolbar/55 hover:bg-surface-2 text-fg'"
            :data-testid="`ai-preset-card-${preset.id}`"
            @click="pickPreset(preset)"
          >
            <span class="text-[13px] font-semibold leading-tight">{{ preset.name }}</span>
            <span class="text-[11px] text-fg-subtle">免密钥 · 本地运行</span>
          </button>

          <button
            type="button"
            class="cv-mac-tactile flex flex-col items-start gap-1 rounded-xl border border-transparent px-3.5 py-2.5 text-left transition-all cursor-pointer"
            :class="selection?.kind === 'custom'
              ? 'ring-2 ring-action/75 bg-action-soft/35 text-fg'
              : 'bg-toolbar/55 hover:bg-surface-2 text-fg'"
            data-testid="ai-preset-card-custom"
            @click="pickCustom"
          >
            <span class="inline-flex items-center gap-1 text-[13px] font-semibold leading-tight">
              <Server class="size-3.5 text-action" />自定义 API
            </span>
            <span class="text-[11px] text-fg-subtle">中转站 / 私有网关</span>
          </button>
        </div>
      </div>
    </div>

    <!-- 选中后的极简表单 -->
    <form
      v-if="selection"
      class="flex flex-col gap-3.5 rounded-xl bg-toolbar/45 p-4"
      data-testid="ai-provider-create-form"
      @submit.prevent="handleSubmit"
    >
      <div v-if="validationError" class="flex items-start gap-2 rounded-xl border border-transparent bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg" role="alert" data-testid="ai-create-validation-error">
        <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" /><span>{{ validationError }}</span>
      </div>

      <!-- 自定义 API 必填项 -->
      <div v-if="selection.kind === 'custom'" class="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <label class="grid gap-1">
          <span class="text-xs font-medium text-fg-muted">服务商名称</span>
          <input v-model="customName" type="text" placeholder="例如 公司内部网关" :disabled="!canCreate || saving" data-testid="ai-create-name" :class="INPUT_CLS" />
        </label>
        <label class="grid gap-1">
          <span class="text-xs font-medium text-fg-muted">接口协议</span>
          <select v-model="customApiFormat" :disabled="!canCreate || saving" data-testid="ai-create-api-format" class="cv-native-select appearance-none pr-8" :class="INPUT_CLS">
            <option v-for="opt in customProtocols" :key="opt.id" :value="opt.id">{{ opt.label }}</option>
          </select>
        </label>
        <label class="grid gap-1 sm:col-span-2">
          <span class="text-xs font-medium text-fg-muted">API 地址 (Base URL)</span>
          <input
            v-model="customBaseUrl"
            type="text"
            :placeholder="customApiFormat === 'ollama_native' ? '留空默认 http://127.0.0.1:11434' : '例如 https://api.example.com/v1'"
            :disabled="!canCreate || saving"
            data-testid="ai-create-baseurl"
            :class="[INPUT_CLS, 'font-mono']"
          />
        </label>
      </div>

      <!-- 单个 write-only API Key 输入 -->
      <div v-if="requiresApiKey" class="grid gap-1.5">
        <label for="ai-create-apikey" class="flex items-center gap-1.5 text-xs font-medium text-fg-muted">
          <KeyRound class="size-3.5 text-action" /><span>API Key</span>
        </label>
        <div class="relative">
          <input
            id="ai-create-apikey"
            v-model="apiKey"
            :type="showKey ? 'text' : 'password'"
            placeholder="粘贴 API Key（可留空稍后填写）"
            autocomplete="off"
            :disabled="!canCreate || saving"
            data-testid="ai-create-apikey"
            :class="[INPUT_CLS, 'pr-10 font-mono']"
          />
          <button
            type="button"
            tabindex="-1"
            :aria-label="showKey ? '隐藏密钥' : '显示密钥'"
            class="absolute top-1/2 right-1.5 grid size-7 -translate-y-1/2 place-items-center rounded-lg text-fg-subtle transition-colors hover:bg-surface-2 hover:text-fg cursor-pointer"
            @click="showKey = !showKey"
          >
            <EyeOff v-if="showKey" class="size-3.5" /><Eye v-else class="size-3.5" />
          </button>
        </div>
      </div>
      <p v-else class="text-xs text-fg-muted">当前服务类型无需 API Key，点击下方按钮即可完成添加。</p>

      <!-- 目录推荐模型一键附带 -->
      <div v-if="selection.kind === 'preset' && selection.preset.suggestedModels.length > 0" class="space-y-2">
        <span class="text-xs font-medium text-fg-muted">同时添加常用模型（可选）</span>
        <div class="flex flex-wrap gap-1.5">
          <button
            v-for="modelId in selection.preset.suggestedModels"
            :key="modelId"
            type="button"
            class="inline-flex items-center gap-1 rounded-full border border-transparent px-2.5 py-1 text-xs font-mono transition-colors cursor-pointer"
            :class="selectedModels.includes(modelId)
              ? 'bg-action-soft text-action-soft-fg font-medium'
              : 'bg-surface text-fg-muted hover:text-fg'"
            :data-testid="`ai-suggested-model-${modelId}`"
            @click="toggleSuggestedModel(modelId)"
          >
            <Check v-if="selectedModels.includes(modelId)" class="size-3" />
            <span>{{ modelId }}</span>
          </button>
        </div>
      </div>

      <!-- 预设折叠自定义选项 -->
      <div v-if="selection.kind === 'preset'" class="space-y-2">
        <button
          type="button"
          class="inline-flex items-center gap-1 text-xs text-fg-muted hover:text-fg cursor-pointer"
          data-testid="btn-toggle-preset-advanced"
          @click="showAdvanced = !showAdvanced"
        >
          <ChevronDown v-if="showAdvanced" class="size-3.5" /><ChevronRight v-else class="size-3.5" />
          <span>自定义名称或代理地址</span>
        </button>
        <div v-if="showAdvanced" class="grid grid-cols-1 gap-2.5 sm:grid-cols-2">
          <label class="grid gap-1">
            <span class="text-xs text-fg-muted">显示名称</span>
            <input v-model="customName" type="text" :disabled="!canCreate || saving" data-testid="ai-create-name" :class="INPUT_CLS" />
          </label>
          <label class="grid gap-1">
            <span class="text-xs text-fg-muted">API 地址</span>
            <input v-model="customBaseUrl" type="text" :disabled="!canCreate || saving" data-testid="ai-create-baseurl" :class="[INPUT_CLS, 'font-mono']" />
          </label>
        </div>
      </div>

      <div class="flex justify-end gap-2 pt-1">
        <UiButton type="submit" variant="primary" size="sm" :disabled="!canCreate || saving" data-testid="btn-confirm-create-provider">
          <Loader2 v-if="saving" class="size-3.5 animate-spin" /><Plus v-else class="size-3.5" />
          <span>{{ saving ? '添加中...' : '添加服务商' }}</span>
        </UiButton>
      </div>
    </form>
  </section>
</template>
