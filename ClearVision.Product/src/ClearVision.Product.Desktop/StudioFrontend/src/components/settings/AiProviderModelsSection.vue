<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import {
  Check,
  Download,
  Link2,
  Loader2,
  Plus,
  SlidersHorizontal,
  Star,
  Trash2,
  X,
} from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import {
  getAiModelDisplayLabel,
  normalizeReasoning,
  REASONING_EFFORT_OPTIONS,
  REASONING_MODE_OPTIONS,
} from '@/lib/aiSettingsModel';
import type {
  AiBatchAddModelItem,
  AiDiscoveredModelItem,
  AiDiscoverModelsResponse,
  AiModelItem,
  AiModelUpdateRequest,
  AiProviderCatalogItem,
  AiProviderSummary,
  AiReasoningEffort,
  AiReasoningMode,
  AiTestConnectionResult,
  AiWireApi,
} from '@/types/aiModels';

const INPUT_CLS =
  'h-9 w-full rounded-md border border-border bg-surface px-3 text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60';

const props = defineProps<{
  provider: AiProviderSummary;
  preset: AiProviderCatalogItem | null;
  models: readonly AiModelItem[];
  activeModelId: string | null;
  canUpdate: boolean;
  canDelete: boolean;
  canTest: boolean;
  mutating: boolean;
  discovering: boolean;
  discoverOpen: boolean;
  discoverResult: AiDiscoverModelsResponse | null;
  testingModelId: string | null;
  lastTestResultById: Record<string, AiTestConnectionResult>;
}>();

const emit = defineEmits<{
  'trigger-discover': [];
  'close-discover': [];
  'add-models': [items: AiBatchAddModelItem[]];
  'update-model': [payload: { id: string; data: AiModelUpdateRequest }];
  'delete-model': [id: string];
  'set-default': [id: string];
  'test-model': [id: string];
}>();

const manualModelId = ref('');
const discoverSearch = ref('');
const selectedDiscovered = ref<string[]>([]);
const expandedModelId = ref<string | null>(null);
const modelDisplayNameDraft = ref('');
const modelTimeoutDraft = ref(120000);
const modelWireApiDraft = ref<AiWireApi>('chat_completions');
const modelReasoningModeDraft = ref<AiReasoningMode>('auto');
const modelReasoningEffortDraft = ref<AiReasoningEffort>('medium');
const modelExtraBodyDraft = ref('');
const modelExtraBodyInitial = ref('');
const modelExtraBodyError = ref('');

const isOpenAiCompatibleProvider = computed(
  () => String(props.provider.protocol ?? '').toLowerCase() === 'openai_compatible'
);

const existingModelIds = computed(() => new Set(props.models.map((m) => (m.model ?? '').toLowerCase())));
const availableSuggestions = computed(() =>
  (props.preset?.suggestedModels ?? []).filter((id) => !existingModelIds.value.has(id.toLowerCase()))
);
const filteredDiscoveredModels = computed<AiDiscoveredModelItem[]>(() => {
  const list = props.discoverResult?.models ?? [];
  const q = discoverSearch.value.trim().toLowerCase();
  if (!q) return list;
  return list.filter(
    (m) => m.id.toLowerCase().includes(q) || (m.displayName ?? '').toLowerCase().includes(q)
  );
});

watch(
  () => props.provider.id,
  () => {
    manualModelId.value = '';
    discoverSearch.value = '';
    selectedDiscovered.value = [];
    expandedModelId.value = null;
  }
);

watch(
  () => props.discoverResult,
  () => {
    selectedDiscovered.value = [];
  }
);

function toggleDiscovered(id: string): void {
  if (existingModelIds.value.has(id.toLowerCase())) return;
  selectedDiscovered.value = selectedDiscovered.value.includes(id)
    ? selectedDiscovered.value.filter((item) => item !== id)
    : [...selectedDiscovered.value, id];
}

function handleAddDiscovered(): void {
  if (selectedDiscovered.value.length === 0) return;
  const map = new Map((props.discoverResult?.models ?? []).map((m) => [m.id, m]));
  const items: AiBatchAddModelItem[] = selectedDiscovered.value.map((id) => ({
    model: id,
    name: id,
    displayName: map.get(id)?.displayName ?? undefined,
  }));
  emit('add-models', items);
  selectedDiscovered.value = [];
  emit('close-discover');
}

function handleAddManualModel(): void {
  const id = manualModelId.value.trim();
  if (!id) return;
  emit('add-models', [{ model: id, name: id }]);
  manualModelId.value = '';
}

function toggleExpandModel(model: AiModelItem): void {
  if (expandedModelId.value === model.id) {
    expandedModelId.value = null;
    modelExtraBodyError.value = '';
    return;
  }
  expandedModelId.value = model.id;
  modelDisplayNameDraft.value = model.displayName ?? model.name ?? model.model;
  modelTimeoutDraft.value = Number(model.timeoutMs) || 120000;
  const effectiveWire = String(model.wireApi ?? props.provider.defaultWireApi ?? 'chat_completions').toLowerCase();
  modelWireApiDraft.value = effectiveWire === 'responses' ? 'responses' : 'chat_completions';
  const r = normalizeReasoning(model.reasoning);
  modelReasoningModeDraft.value = r.mode;
  modelReasoningEffortDraft.value = r.effort;
  const ownExtraBody = model.modelExtraBody;
  const serializedExtra = ownExtraBody && Object.keys(ownExtraBody).length > 0
    ? JSON.stringify(ownExtraBody, null, 2)
    : '';
  modelExtraBodyDraft.value = serializedExtra;
  modelExtraBodyInitial.value = serializedExtra;
  modelExtraBodyError.value = '';
}

function handleSaveModelOptions(model: AiModelItem): void {
  const timeout = Math.min(600000, Math.max(1000, Math.round(Number(modelTimeoutDraft.value) || 120000)));
  const extraBodyChanged = modelExtraBodyDraft.value !== modelExtraBodyInitial.value;
  let parsedExtraBody: Record<string, unknown> | undefined;
  if (extraBodyChanged) {
    const rawExtra = modelExtraBodyDraft.value.trim();
    if (!rawExtra) {
      parsedExtraBody = {};
    } else {
      try {
        const parsed = JSON.parse(rawExtra) as unknown;
        if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
          modelExtraBodyError.value = '附加请求体必须是 JSON 对象（如 {"top_p": 0.9}）。';
          return;
        }
        parsedExtraBody = parsed as Record<string, unknown>;
      } catch {
        modelExtraBodyError.value = '附加请求体 JSON 语法无效，请检查括号与引号。';
        return;
      }
    }
  }
  modelExtraBodyError.value = '';
  const data: AiModelUpdateRequest = {
    displayName: modelDisplayNameDraft.value.trim() || model.model,
    timeoutMs: timeout,
    reasoning: { mode: modelReasoningModeDraft.value, effort: modelReasoningEffortDraft.value },
  };
  if (extraBodyChanged) {
    data.extraBody = parsedExtraBody;
  }
  if (isOpenAiCompatibleProvider.value) {
    data.wireApi = modelWireApiDraft.value;
  }
  emit('update-model', { id: model.id, data });
  expandedModelId.value = null;
}
</script>

<template>
  <div class="space-y-3.5 border-t border-[var(--cv-hairline)] pt-4">
    <div class="flex flex-wrap items-center justify-between gap-2">
      <h4 class="text-[13px] font-semibold text-fg">模型列表（{{ models.length }}）</h4>
      <UiButton
        v-if="provider.supportsModelDiscovery"
        variant="secondary"
        size="xs"
        :disabled="!canUpdate || discovering || mutating"
        data-testid="btn-fetch-upstream-models"
        @click="emit('trigger-discover')"
      >
        <Loader2 v-if="discovering" class="size-3.5 animate-spin" /><Download v-else class="size-3.5" />
        <span>{{ discovering ? '获取中...' : '从端点获取' }}</span>
      </UiButton>
    </div>

    <!-- 内联发现候选区 -->
    <div v-if="discoverOpen" class="space-y-2.5 rounded-xl bg-action-soft/35 p-3.5" data-testid="ai-inline-discover-box">
      <div class="flex items-center justify-between gap-2">
        <span class="text-xs font-semibold text-fg">从端点获取候选模型</span>
        <button type="button" class="grid size-6 place-items-center rounded-full text-fg-muted hover:bg-surface/70 hover:text-fg cursor-pointer" @click="emit('close-discover')">
          <X class="size-3.5" />
        </button>
      </div>
      <div v-if="discovering" class="flex items-center gap-2 py-2 text-xs text-fg-muted">
        <Loader2 class="size-3.5 animate-spin" /><span>正在查询上游模型列表...</span>
      </div>
      <template v-else-if="discoverResult">
        <div
          v-if="!discoverResult.ok"
          class="rounded-lg bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg"
          data-testid="ai-discover-error"
        >
          获取失败（{{ discoverResult.errorCode || 'error' }}）：{{ discoverResult.message || '请检查地址与密钥，或在下方手动填写模型 ID。' }}
        </div>
        <template v-else>
          <div class="flex items-center gap-2">
            <input v-model="discoverSearch" type="text" placeholder="筛选模型 ID..." data-testid="ai-discover-search" :class="[INPUT_CLS, 'h-8.5 text-xs']" />
            <UiButton
              variant="primary"
              size="sm"
              class="shrink-0"
              :disabled="selectedDiscovered.length === 0 || mutating"
              data-testid="btn-add-discovered-models"
              @click="handleAddDiscovered"
            >
              <Plus class="size-3.5" /><span>添加 ({{ selectedDiscovered.length }})</span>
            </UiButton>
          </div>
          <div class="max-h-48 divide-y divide-[var(--cv-hairline)] overflow-y-auto rounded-xl bg-surface/90">
            <label
              v-for="item in filteredDiscoveredModels"
              :key="item.id"
              class="flex items-center justify-between gap-2 px-3 py-2 text-xs"
              :class="existingModelIds.has(item.id.toLowerCase()) ? 'opacity-50' : 'hover:bg-toolbar/50 cursor-pointer'"
            >
              <span class="flex items-center gap-2 min-w-0">
                <input
                  type="checkbox"
                  class="accent-action cursor-pointer"
                  :checked="existingModelIds.has(item.id.toLowerCase()) || selectedDiscovered.includes(item.id)"
                  :disabled="existingModelIds.has(item.id.toLowerCase())"
                  :data-testid="`ai-discover-check-${item.id}`"
                  @change="toggleDiscovered(item.id)"
                />
                <span class="truncate font-mono text-fg">{{ item.id }}</span>
              </span>
              <span v-if="existingModelIds.has(item.id.toLowerCase())" class="shrink-0 text-[11px] text-fg-subtle">已添加</span>
            </label>
            <p v-if="filteredDiscoveredModels.length === 0" class="px-3 py-4 text-center text-xs text-fg-subtle">未匹配到模型</p>
          </div>
        </template>
      </template>
    </div>

    <!-- 手动添加 + 推荐芯片 -->
    <div class="space-y-2.5">
      <div class="flex items-center gap-2">
        <input
          v-model="manualModelId"
          type="text"
          placeholder="手动输入模型 ID（如 deepseek-chat / gpt-4o）"
          :disabled="!canUpdate || mutating"
          data-testid="ai-manual-model-input"
          :class="[INPUT_CLS, 'font-mono']"
          @keydown.enter.prevent="handleAddManualModel"
        />
        <UiButton variant="secondary" size="sm" class="h-9 shrink-0" :disabled="!canUpdate || mutating || !manualModelId.trim()" data-testid="btn-add-manual-model" @click="handleAddManualModel">
          <Plus class="size-3.5" /><span>添加</span>
        </UiButton>
      </div>
      <div v-if="availableSuggestions.length > 0" class="flex flex-wrap items-center gap-1.5 text-xs">
        <span class="text-fg-subtle">推荐：</span>
        <button
          v-for="id in availableSuggestions"
          :key="id"
          type="button"
          class="inline-flex items-center gap-1 rounded-full border border-transparent bg-toolbar/75 px-2.5 py-0.5 font-mono text-[11px] text-fg-muted transition-colors hover:bg-action-soft hover:text-action-soft-fg cursor-pointer"
          :disabled="!canUpdate || mutating"
          @click="emit('add-models', [{ model: id, name: id }])"
        >
          <Plus class="size-3" /><span>{{ id }}</span>
        </button>
      </div>
    </div>

    <!-- 已添加模型列表 -->
    <div v-if="models.length === 0" class="rounded-xl bg-toolbar/40 px-4 py-8 text-center text-xs text-fg-subtle">
      该服务商尚未添加模型，请点击「从端点获取」或在上方输入模型 ID 添加。
    </div>
    <div v-else class="divide-y divide-[var(--cv-hairline)] rounded-xl bg-toolbar/35">
      <div v-for="m in models" :key="m.id" class="px-3.5 py-3" :data-testid="`ai-model-row-${m.id}`">
        <div class="flex flex-wrap items-center justify-between gap-2">
          <div class="flex min-w-0 items-center gap-2.5">
            <input
              type="checkbox"
              class="cv-mac-switch cv-mac-switch-sm shrink-0 accent-action cursor-pointer"
              :checked="m.isEnabled !== false"
              :disabled="!canUpdate || mutating"
              :aria-label="`启用 ${m.model}`"
              :data-testid="`ai-model-enable-${m.id}`"
              @change="emit('update-model', { id: m.id, data: { isEnabled: ($event.target as HTMLInputElement).checked } })"
            />
            <div class="min-w-0">
              <div class="flex flex-wrap items-center gap-1.5">
                <span class="truncate font-mono text-[13px] font-medium text-fg">{{ m.model }}</span>
                <span v-if="getAiModelDisplayLabel(m) !== m.model" class="truncate text-xs text-fg-muted">({{ getAiModelDisplayLabel(m) }})</span>
                <span v-if="m.id === activeModelId" class="rounded-full border border-transparent bg-action-soft px-2.5 py-0.5 text-[11px] font-medium text-action-soft-fg">默认</span>
                <span v-if="m.lastTestStatus === 'ok'" class="inline-flex items-center gap-0.5 rounded-full border border-transparent bg-ok-soft px-2 py-0.5 font-mono text-[11px] text-ok-soft-fg">
                  <Check class="size-3" />{{ m.lastTestLatencyMs ?? 0 }}ms
                </span>
                <span v-else-if="m.lastTestStatus === 'failed'" class="rounded-full border border-transparent bg-ng-soft px-2 py-0.5 text-[11px] text-ng-soft-fg">连通失败</span>
              </div>
              <div
                v-if="lastTestResultById[m.id]"
                class="mt-0.5 text-[11px] break-words"
                :class="lastTestResultById[m.id].connectionOk ? 'text-ok-soft-fg' : 'text-ng-soft-fg'"
                :data-testid="`ai-model-test-result-${m.id}`"
              >
                {{ lastTestResultById[m.id].sanitizedMessage || lastTestResultById[m.id].message }}
              </div>
            </div>
          </div>

          <div class="flex items-center gap-1">
            <UiButton v-if="m.id !== activeModelId" variant="ghost" size="xs" :disabled="!canUpdate || mutating" :data-testid="`btn-set-default-${m.id}`" @click="emit('set-default', m.id)">
              <Star class="size-3.5" /><span>设为默认</span>
            </UiButton>
            <UiButton variant="ghost" size="xs" :disabled="!canTest || testingModelId === m.id" :data-testid="`btn-test-model-${m.id}`" @click="emit('test-model', m.id)">
              <Loader2 v-if="testingModelId === m.id" class="size-3.5 animate-spin" /><Link2 v-else class="size-3.5" />
              <span>测试</span>
            </UiButton>
            <UiButton variant="ghost" size="xs" :disabled="!canUpdate || mutating" :data-testid="`btn-expand-model-${m.id}`" @click="toggleExpandModel(m)">
              <SlidersHorizontal class="size-3.5" />
            </UiButton>
            <UiButton variant="ghost" size="xs" class="text-fg-muted hover:bg-ng-soft hover:text-ng" :disabled="!canDelete || mutating" :data-testid="`btn-delete-model-${m.id}`" @click="emit('delete-model', m.id)">
              <Trash2 class="size-3.5" />
            </UiButton>
          </div>
        </div>

        <div v-if="expandedModelId === m.id" class="mt-3 grid grid-cols-1 gap-3 rounded-xl bg-toolbar/55 p-3.5 sm:grid-cols-2" :data-testid="`ai-model-options-${m.id}`">
          <label class="grid gap-1">
            <span class="text-xs text-fg-muted">显示名称</span>
            <input v-model="modelDisplayNameDraft" type="text" data-testid="ai-model-opt-display-name" :class="INPUT_CLS" />
          </label>
          <label class="grid gap-1">
            <span class="text-xs text-fg-muted">请求超时 (ms)</span>
            <input v-model.number="modelTimeoutDraft" type="number" min="1000" max="600000" data-testid="ai-model-opt-timeout" :class="[INPUT_CLS, 'font-mono']" />
          </label>
          <label class="grid gap-1">
            <span class="text-xs text-fg-muted">思考 / 推理模式</span>
            <select v-model="modelReasoningModeDraft" data-testid="ai-model-opt-reasoning-mode" class="cv-native-select appearance-none pr-8" :class="INPUT_CLS">
              <option v-for="opt in REASONING_MODE_OPTIONS" :key="opt.value" :value="opt.value">{{ opt.label }}</option>
            </select>
          </label>
          <label class="grid gap-1">
            <span class="text-xs text-fg-muted">思考强度</span>
            <select v-model="modelReasoningEffortDraft" :disabled="modelReasoningModeDraft === 'off'" data-testid="ai-model-opt-reasoning-effort" class="cv-native-select appearance-none pr-8" :class="INPUT_CLS">
              <option v-for="opt in REASONING_EFFORT_OPTIONS" :key="opt.value" :value="opt.value">{{ opt.label }}</option>
            </select>
          </label>
          <label v-if="isOpenAiCompatibleProvider" class="grid gap-1 sm:col-span-2">
            <span class="text-xs text-fg-muted">接口协议 (WireApi)</span>
            <select v-model="modelWireApiDraft" data-testid="ai-model-opt-wire-api" class="cv-native-select appearance-none pr-8" :class="INPUT_CLS">
              <option value="chat_completions">Chat Completions (/v1/chat/completions)</option>
              <option value="responses">Responses API (/v1/responses)</option>
            </select>
          </label>
          <label class="grid gap-1 sm:col-span-2">
            <span class="text-xs text-fg-muted">附加请求体 (ExtraBody JSON，留空清空)</span>
            <textarea
              v-model="modelExtraBodyDraft"
              rows="2"
              placeholder='例如：{"top_p": 0.9, "thinking": {"type": "enabled"}}'
              data-testid="ai-model-opt-extra-body"
              class="min-h-[60px] w-full resize-y rounded-[10px] border border-border bg-surface px-3 py-2 font-mono text-xs text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            />
            <span v-if="modelExtraBodyError" class="text-[11px] text-ng-soft-fg" data-testid="ai-model-opt-extra-body-error">{{ modelExtraBodyError }}</span>
          </label>
          <div class="flex justify-end gap-2 sm:col-span-2">
            <UiButton variant="ghost" size="xs" @click="expandedModelId = null">取消</UiButton>
            <UiButton variant="primary" size="xs" :disabled="mutating" data-testid="btn-save-model-options" @click="handleSaveModelOptions(m)">保存</UiButton>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>
