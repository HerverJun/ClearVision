<script setup lang="ts">
import { computed, ref } from 'vue';
import { Eye, Clock, CheckCircle2, XCircle, Loader2, ImagePlus, X } from 'lucide-vue-next';
import { formatDurationMs } from '@/lib/utils';
import type { NodePreviewResult } from '@/types/studio';

const props = defineProps<{
  loading: boolean;
  result: NodePreviewResult | null;
  error: string | null;
  inputImageName?: string | null;
}>();

const emit = defineEmits<{
  'select-input-image': [payload: { base64: string | null; fileName: string | null }];
}>();

const fileInputRef = ref<HTMLInputElement | null>(null);

function triggerFileSelect(): void {
  fileInputRef.value?.click();
}

function handleFileChange(event: Event): void {
  const input = event.target as HTMLInputElement;
  const file = input.files?.[0];
  if (!file) return;
  const reader = new FileReader();
  reader.onload = () => {
    const raw = typeof reader.result === 'string' ? reader.result : '';
    const commaIdx = raw.indexOf(',');
    const base64 = commaIdx >= 0 ? raw.slice(commaIdx + 1) : raw;
    emit('select-input-image', { base64, fileName: file.name });
  };
  reader.readAsDataURL(file);
  input.value = '';
}

function clearInputImage(): void {
  emit('select-input-image', { base64: null, fileName: null });
}

const imageSrc = computed(() => {
  const b64 = props.result?.outputImageBase64 || props.result?.inputImageBase64;
  if (!b64) return null;
  if (b64.startsWith('data:')) return b64;
  return `data:image/png;base64,${b64}`;
});

const outputEntries = computed(() => {
  const data = props.result?.outputData;
  if (!data || typeof data !== 'object') return [];
  return Object.entries(data)
    .filter(([key]) => !/image|mat|bytes|base64/i.test(key))
    .slice(0, 16)
    .map(([key, value]) => ({
      key,
      value: typeof value === 'object' ? JSON.stringify(value) : String(value ?? ''),
    }));
});
</script>

<template>
  <section class="flex h-full flex-col bg-surface" data-testid="node-preview-panel">
    <div class="flex h-8 shrink-0 items-center justify-between border-b border-border px-3">
      <div class="flex items-center gap-1.5 text-xs font-semibold text-fg min-w-0">
        <Eye class="size-3.5 shrink-0 text-fg-subtle" />
        <span class="shrink-0">节点预览</span>
        <input
          ref="fileInputRef"
          type="file"
          accept="image/*"
          class="hidden"
          data-testid="preview-file-input"
          @change="handleFileChange"
        />
        <button
          type="button"
          class="ml-1 inline-flex h-5 items-center gap-1 rounded border border-border bg-bg px-1.5 text-[10px] font-normal text-fg-muted hover:bg-surface-2 hover:text-fg cursor-pointer"
          data-testid="btn-upload-preview-image"
          @click="triggerFileSelect"
        >
          <ImagePlus class="size-3" />
          <span class="truncate max-w-28">{{ inputImageName || '导入测试图' }}</span>
        </button>
        <button
          v-if="inputImageName"
          type="button"
          title="清除测试图"
          class="inline-flex h-5 w-5 items-center justify-center rounded text-fg-subtle hover:bg-surface-2 hover:text-fg cursor-pointer"
          @click="clearInputImage"
        >
          <X class="size-3" />
        </button>
      </div>
      <div class="flex items-center gap-2 text-[11px]">
        <span v-if="loading" class="inline-flex items-center gap-1 text-action">
          <Loader2 class="size-3 animate-spin" />
          执行中
        </span>
        <template v-else-if="result">
          <span
            class="inline-flex items-center gap-1 font-medium"
            :class="result.success ? 'text-ok' : 'text-ng'"
            data-testid="preview-status-badge"
          >
            <CheckCircle2 v-if="result.success" class="size-3" />
            <XCircle v-else class="size-3" />
            {{ result.success ? '预览成功' : '预览失败' }}
          </span>
          <span class="inline-flex items-center gap-1 font-mono tabular-nums text-fg-subtle">
            <Clock class="size-3" />
            {{ formatDurationMs(result.executionTimeMs) }}
          </span>
        </template>
      </div>
    </div>

    <div class="flex-1 overflow-y-auto p-2.5 space-y-2.5">
      <div
        v-if="error"
        class="rounded border border-ng/40 bg-ng-soft px-2.5 py-2 text-xs text-ng"
        data-testid="preview-error-banner"
      >
        {{ error }}
      </div>

      <div
        v-if="imageSrc"
        class="overflow-hidden rounded border border-border bg-bg flex items-center justify-center max-h-56"
      >
        <img
          :src="imageSrc"
          alt="节点预览图像"
          class="max-h-56 w-auto object-contain"
          data-testid="preview-image"
        />
      </div>

      <div v-else-if="!loading && !result && !error" class="py-8 text-center text-xs text-fg-subtle">
        点击右上角「节点预览」或右键节点运行调试预览
      </div>

      <div v-if="outputEntries.length > 0" class="space-y-1">
        <div class="text-[11px] font-medium text-fg-subtle">输出摘要</div>
        <div class="divide-y divide-border/60 rounded border border-border bg-bg/60">
          <div
            v-for="entry in outputEntries"
            :key="entry.key"
            class="flex items-start justify-between gap-2 px-2 py-1 text-[11px]"
          >
            <span class="font-mono text-fg-muted shrink-0">{{ entry.key }}</span>
            <span class="font-mono tabular-nums text-fg text-right break-all">{{ entry.value }}</span>
          </div>
        </div>
      </div>

      <div v-if="result?.executedOperators && result.executedOperators.length > 0" class="space-y-1">
        <div class="text-[11px] font-medium text-fg-subtle">上游执行链</div>
        <div class="flex flex-wrap gap-1">
          <span
            v-for="op in result.executedOperators"
            :key="op.operatorId"
            class="inline-flex items-center gap-1 rounded border px-1.5 py-0.5 text-[10px] font-mono tabular-nums"
            :class="op.isSuccess ? 'border-ok/30 bg-ok-soft text-ok' : 'border-ng/30 bg-ng-soft text-ng'"
          >
            {{ op.operatorName }} · {{ op.executionTimeMs }}ms
          </span>
        </div>
      </div>
    </div>
  </section>
</template>
