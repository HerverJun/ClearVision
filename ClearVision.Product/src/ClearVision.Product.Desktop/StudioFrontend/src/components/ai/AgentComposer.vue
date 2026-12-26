<script setup lang="ts">
import { computed, nextTick, onMounted, ref, watch } from 'vue';
import { ArrowUp, ChevronDown, ImagePlus, Loader2, Square } from 'lucide-vue-next';
import AgentAttachmentBar from '@/components/ai/AgentAttachmentBar.vue';
import type { AgentV2QuickPrompt } from '@/lib/agentV2Format';
import type { AgentV2Attachment, AgentV2LightboxImage, AgentV2ModelItem } from '@/types/agentV2';

const props = defineProps<{
  modelValue: string;
  mode: 'hero' | 'docked';
  isForbidden: boolean;
  streaming: boolean;
  attachmentBusy: boolean;
  canSend: boolean;
  models: AgentV2ModelItem[];
  selectedModelId: string;
  modelsLoading: boolean;
  modelsLoaded: boolean;
  supportedModelsCount: number;
  attachments: AgentV2Attachment[];
  activeAttachment: AgentV2Attachment | null;
  quickPrompts: readonly AgentV2QuickPrompt[];
}>();

const emit = defineEmits<{
  'update:modelValue': [value: string];
  'update:selectedModelId': [value: string];
  send: [];
  cancel: [];
  'pick-image': [];
  'file-change': [event: Event];
  paste: [event: ClipboardEvent];
  'select-attachment': [imageId: string];
  'remove-attachment': [imageId: string];
  'preview-attachment': [image: AgentV2LightboxImage];
  'select-prompt': [text: string];
}>();

const textareaRef = ref<HTMLTextAreaElement | null>(null);
const fileInputRef = ref<HTMLInputElement | null>(null);

const placeholderText = computed(() => {
  if (props.isForbidden) return '当前角色无权使用 AI 视觉助手';
  return props.mode === 'hero'
    ? '描述你的检测目标、判定标准或关注缺陷，例如：统计图中零件数量并滤除反光噪点…'
    : '继续描述调整目标，支持拖拽或 Ctrl+V 粘贴样本图…';
});

const selectedModelTitle = computed(() => {
  const current = props.models.find((m) => m.id === props.selectedModelId);
  if (!current) return '选择 AI 模型';
  const suffix = current.supportedByV2 ? (current.isActive ? ' · 默认' : '') : ' · 暂不支持协议';
  return `${current.name || current.model} (${current.model}${suffix})`;
});

const formatModelOptionLabel = (item: AgentV2ModelItem): string => {
  const base = item.name || item.model;
  return item.supportedByV2 ? base : `${base} · 不支持`;
};

function syncTextareaHeight(): void {
  const el = textareaRef.value;
  if (!el) return;
  if (!props.modelValue) {
    el.style.height = '';
    return;
  }
  el.style.height = 'auto';
  if (el.scrollHeight > 0) {
    el.style.height = `${Math.min(el.scrollHeight, 176)}px`;
  }
}

watch(
  () => props.modelValue,
  () => {
    void nextTick(syncTextareaHeight);
  }
);

onMounted(() => {
  syncTextareaHeight();
});

function handleInput(event: Event): void {
  emit('update:modelValue', (event.target as HTMLTextAreaElement).value);
}

function handleModelChange(event: Event): void {
  emit('update:selectedModelId', (event.target as HTMLSelectElement).value);
}

function handleKeydown(event: KeyboardEvent): void {
  if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
    event.preventDefault();
    if (!props.canSend) return;
    emit('send');
  }
}

function focus(): void {
  textareaRef.value?.focus();
}

function openFileInput(): void {
  if (fileInputRef.value) {
    fileInputRef.value.value = '';
    fileInputRef.value.click();
  }
}

defineExpose({ focus, openFileInput });
</script>

<template>
  <div
    class="cv-ai-pill-composer mx-auto w-full overflow-hidden rounded-[22px]"
    :class="mode === 'hero' ? 'max-w-[760px]' : 'max-w-[960px]'"
  >
    <div v-if="activeAttachment" class="border-b border-border/55 px-3.5 pt-2.5 pb-2">
      <AgentAttachmentBar
        :attachments="attachments"
        :active-attachment="activeAttachment"
        :disabled="isForbidden || streaming || attachmentBusy"
        @select="emit('select-attachment', $event)"
        @remove="emit('remove-attachment', $event)"
        @preview="emit('preview-attachment', $event)"
      />
    </div>

    <div class="px-4 pt-3 pb-2.5">
      <textarea
        ref="textareaRef"
        :value="modelValue"
        :rows="mode === 'hero' ? 2 : 1"
        :disabled="isForbidden || streaming"
        :placeholder="placeholderText"
        data-testid="ai-prompt-input"
        class="max-h-44 w-full resize-none bg-transparent text-[14px] leading-relaxed text-fg placeholder:text-fg-subtle focus:outline-none disabled:opacity-55"
        :class="mode === 'hero' ? 'min-h-[60px]' : 'min-h-[38px]'"
        @input="handleInput"
        @keydown="handleKeydown"
        @paste="emit('paste', $event)"
      />

      <div class="mt-2 flex flex-wrap items-center justify-between gap-2 border-t border-border/55 pt-2.5">
        <div class="flex min-w-0 flex-1 flex-wrap items-center gap-1.5">
          <button
            type="button"
            :disabled="isForbidden || streaming || attachmentBusy"
            title="选择样本图（支持多选最多 6 张、拖拽或 Ctrl+V 粘贴）"
            aria-label="选择样本图"
            data-testid="btn-pick-sample-image"
            class="inline-flex h-8 shrink-0 cursor-pointer items-center gap-1.5 rounded-xl border border-border/75 bg-toolbar/75 px-2.5 text-xs font-medium text-fg-muted transition-colors hover:border-border-strong hover:bg-surface-2 hover:text-fg focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/30 disabled:cursor-not-allowed disabled:opacity-45"
            @click="emit('pick-image')"
          >
            <Loader2 v-if="attachmentBusy" class="size-3.5 animate-spin" />
            <ImagePlus v-else class="size-3.5" />
            <span>{{ mode === 'hero' ? '添加样本图' : '样本图' }}</span>
          </button>
          <input
            ref="fileInputRef"
            type="file"
            multiple
            accept="image/png,image/jpeg,image/bmp,image/webp,image/*"
            class="hidden"
            data-testid="ai-sample-file-input"
            @change="emit('file-change', $event)"
          />

          <span v-if="mode === 'hero'" class="hidden pl-1 text-[11px] text-fg-subtle sm:inline">
            支持多图拖拽或 <kbd class="rounded border border-border/80 bg-toolbar/80 px-1 py-0.25 font-mono text-[10px]">Ctrl+V</kbd> 贴图
          </span>

          <template v-else>
            <button
              v-for="prompt in quickPrompts"
              :key="prompt.label"
              type="button"
              :disabled="isForbidden || streaming"
              class="cursor-pointer rounded-full border border-border/75 bg-toolbar/65 px-2.5 py-1 text-xs text-fg-muted transition-colors hover:border-border-strong hover:text-fg disabled:cursor-not-allowed disabled:opacity-45"
              @click="emit('select-prompt', prompt.text)"
            >
              {{ prompt.label }}
            </button>
          </template>
        </div>

        <div class="flex shrink-0 items-center gap-2">
          <div
            class="relative inline-flex h-8 max-w-[164px] items-center rounded-xl border border-border/65 bg-toolbar/60 px-2.5 text-xs text-fg-muted transition-colors hover:border-border-strong hover:text-fg focus-within:border-border-strong focus-within:text-fg sm:max-w-[196px]"
            :title="selectedModelTitle"
          >
            <select
              :value="selectedModelId"
              :disabled="streaming || modelsLoading || supportedModelsCount === 0"
              aria-label="选择 AI 模型"
              data-testid="ai-model-select"
              class="w-full max-w-full cursor-pointer appearance-none truncate bg-transparent pr-6 text-xs font-medium text-inherit focus:outline-none disabled:cursor-not-allowed disabled:opacity-50"
              @change="handleModelChange"
            >
              <option v-if="modelsLoading && !modelsLoaded" value="">加载中...</option>
              <option v-else-if="supportedModelsCount === 0" value="">无可用模型</option>
              <option v-else-if="!selectedModelId" value="" disabled>选择模型...</option>
              <option
                v-for="item in models"
                :key="item.id"
                :value="item.id"
                :disabled="!item.supportedByV2"
              >
                {{ formatModelOptionLabel(item) }}
              </option>
            </select>
            <ChevronDown class="pointer-events-none absolute right-2 size-3.5 opacity-70" />
          </div>

          <button
            v-if="streaming"
            type="button"
            title="停止生成"
            aria-label="停止生成"
            data-testid="btn-cancel-stream"
            class="grid size-8 shrink-0 cursor-pointer place-items-center rounded-xl bg-ng-soft text-ng-soft-fg transition-colors hover:bg-ng/20 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ng/30"
            @click="emit('cancel')"
          >
            <Square class="size-3.5 fill-current" />
          </button>
          <button
            v-else
            type="button"
            :disabled="!canSend"
            title="发送（Enter）"
            aria-label="发送"
            data-testid="btn-send-message"
            class="grid size-8 shrink-0 cursor-pointer place-items-center rounded-xl transition-[background-color,color,transform,opacity] duration-150 ease-out active:scale-[0.96] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/35 disabled:cursor-not-allowed"
            :class="canSend ? 'bg-action text-action-fg hover:bg-action-hover' : 'bg-surface-2 text-fg-subtle opacity-80'"
            @click="emit('send')"
          >
            <ArrowUp class="size-4" :stroke-width="2.2" />
          </button>
        </div>
      </div>
    </div>
  </div>
</template>
