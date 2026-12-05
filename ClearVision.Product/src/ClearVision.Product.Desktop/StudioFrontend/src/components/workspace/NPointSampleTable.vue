<script setup lang="ts">
import { ref } from 'vue';
import { ArrowDown, ArrowUp, ClipboardPaste, Crosshair, Grid3X3, Trash2, X } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import {
  formatNPointNumber,
  isNPointSampleValid,
  readFiniteNumber,
} from '@/lib/npointCalibrationModel';
import type { NPointSample } from '@/types/npointCalibration';

withDefaults(
  defineProps<{
    samples: NPointSample[];
    selectedSampleId?: string | null;
    upstreamCount?: number;
    readOnly?: boolean;
  }>(),
  { selectedSampleId: null, upstreamCount: 0, readOnly: false }
);

const emit = defineEmits<{
  'select-sample': [sampleId: string];
  'update-sample': [payload: { index: number; patch: Partial<NPointSample> }];
  'move-sample': [payload: { index: number; direction: -1 | 1 }];
  'delete-sample': [index: number];
  'apply-template9': [];
  'import-upstream': [];
  'apply-paste': [text: string];
  'clear-samples': [];
}>();

const pasteOpen = ref(false);
const pasteText = ref('');

function handleNumberInput(
  index: number,
  field: 'pixelX' | 'pixelY' | 'worldX' | 'worldY',
  event: Event
): void {
  const value = readFiniteNumber((event.target as HTMLInputElement).value);
  emit('update-sample', { index, patch: { [field]: value } });
}

function handleEnabledToggle(index: number, event: Event): void {
  const enabled = (event.target as HTMLInputElement).checked;
  emit('update-sample', { index, patch: { enabled } });
}

function handleApplyPaste(): void {
  const raw = pasteText.value.trim();
  if (!raw) return;
  emit('apply-paste', raw);
  pasteText.value = '';
  pasteOpen.value = false;
}
</script>

<template>
  <div class="flex min-h-0 flex-col rounded-lg border border-border bg-surface" data-testid="npoint-sample-table-panel">
    <div class="flex flex-wrap items-center justify-between gap-1.5 border-b border-border bg-toolbar/70 px-2.5 py-1.5">
      <span class="text-xs font-semibold text-fg">样本点对（{{ samples.length }}）</span>
      <div class="flex flex-wrap items-center gap-1">
        <UiButton variant="secondary" size="xs" :disabled="readOnly" data-testid="btn-npoint-template9" @click="emit('apply-template9')">
          <Grid3X3 class="size-3" /><span>9 点模板</span>
        </UiButton>
        <UiButton variant="secondary" size="xs" :disabled="readOnly" data-testid="btn-npoint-upstream" @click="emit('import-upstream')">
          <Crosshair class="size-3" />
          <span>从上游提点<template v-if="upstreamCount > 0"> ({{ upstreamCount }})</template></span>
        </UiButton>
        <UiButton variant="secondary" size="xs" :disabled="readOnly" data-testid="btn-npoint-toggle-paste" @click="pasteOpen = !pasteOpen">
          <ClipboardPaste class="size-3" /><span>CSV/JSON 粘贴导入</span>
        </UiButton>
        <UiButton
          variant="ghost"
          size="xs"
          :disabled="readOnly || samples.length === 0"
          data-testid="btn-npoint-clear"
          @click="emit('clear-samples')"
        >
          <Trash2 class="size-3" /><span>清空</span>
        </UiButton>
      </div>
    </div>

    <div v-if="pasteOpen" class="space-y-1.5 border-b border-border bg-toolbar/40 p-2.5" data-testid="npoint-paste-box">
      <textarea
        v-model="pasteText"
        rows="3"
        class="w-full rounded border border-border bg-surface px-2 py-1.5 font-mono text-[11px] text-fg focus:border-action focus:outline-none"
        placeholder="每行 CSV: pixelX,pixelY,worldX,worldY 或粘贴 JSON 点对数组"
        data-testid="npoint-paste-input"
      />
      <div class="flex items-center justify-end gap-1.5">
        <UiButton variant="ghost" size="xs" @click="pasteOpen = false">取消</UiButton>
        <UiButton variant="primary" size="xs" :disabled="readOnly || !pasteText.trim()" data-testid="btn-npoint-apply-paste" @click="handleApplyPaste">
          导入点对
        </UiButton>
      </div>
    </div>

    <div class="max-h-[260px] overflow-auto">
      <table class="w-full border-collapse text-left text-[11px]" data-testid="npoint-sample-table">
        <thead class="sticky top-0 z-10 bg-toolbar text-[10.5px] font-semibold text-fg-muted">
          <tr class="border-b border-border">
            <th class="px-1.5 py-1.5">#</th>
            <th class="px-1 py-1.5 text-center">启用</th>
            <th class="px-1 py-1.5">像素 X</th>
            <th class="px-1 py-1.5">像素 Y</th>
            <th class="px-1 py-1.5">世界 X</th>
            <th class="px-1 py-1.5">世界 Y</th>
            <th class="px-1 py-1.5 text-center">内点</th>
            <th class="px-1 py-1.5 text-right">误差</th>
            <th class="px-1 py-1.5 text-right">操作</th>
          </tr>
        </thead>
        <tbody>
          <tr v-if="samples.length === 0">
            <td colspan="9" class="px-3 py-6 text-center text-xs text-fg-subtle">
              暂无样本点：请在左侧画布点击采点、使用 9 点模板或粘贴 CSV/JSON 导入
            </td>
          </tr>
          <tr
            v-for="(sample, index) in samples"
            :key="sample.sampleId"
            class="border-b border-border/70 transition-colors"
            :class="[
              sample.sampleId === selectedSampleId ? 'bg-action-soft/50' : 'hover:bg-toolbar/40',
              !isNPointSampleValid(sample) && 'bg-warn-soft/35',
            ]"
            :data-sample-id="sample.sampleId"
            @click="emit('select-sample', sample.sampleId)"
          >
            <td class="px-1.5 py-1 font-mono tabular-nums text-fg-muted">{{ index + 1 }}</td>
            <td class="px-1 py-1 text-center" @click.stop>
              <input
                type="checkbox"
                :checked="sample.enabled"
                :disabled="readOnly"
                class="size-3.5 accent-action cursor-pointer"
                :data-testid="`npoint-row-enabled-${index}`"
                @change="handleEnabledToggle(index, $event)"
              />
            </td>
            <td v-for="field in (['pixelX', 'pixelY', 'worldX', 'worldY'] as const)" :key="field" class="px-1 py-1" @click.stop>
              <input
                type="number"
                step="any"
                :value="sample[field] ?? ''"
                :disabled="readOnly"
                class="w-[64px] rounded border border-border bg-surface px-1 py-0.5 font-mono text-[11px] tabular-nums text-fg focus:border-action focus:outline-none disabled:opacity-60"
                :data-testid="`npoint-row-${field}-${index}`"
                @change="handleNumberInput(index, field, $event)"
              />
            </td>
            <td class="px-1 py-1 text-center" :data-testid="`npoint-row-inlier-${index}`">
              <span
                v-if="sample.inlier === true"
                class="rounded bg-ok-soft px-1 py-0.25 text-[10px] font-medium text-ok-soft-fg"
              >内点</span>
              <span
                v-else-if="sample.inlier === false"
                class="rounded bg-ng-soft px-1 py-0.25 text-[10px] font-medium text-ng-soft-fg"
              >外点</span>
              <span v-else class="text-fg-subtle">-</span>
            </td>
            <td class="px-1 py-1 text-right font-mono tabular-nums text-fg" :data-testid="`npoint-row-error-${index}`">
              {{ formatNPointNumber(sample.error, 3) }}
            </td>
            <td class="px-1 py-1" @click.stop>
              <div class="flex items-center justify-end gap-0.5">
                <button
                  type="button"
                  title="上移"
                  :disabled="readOnly || index === 0"
                  class="rounded p-0.5 text-fg-muted hover:bg-surface-2 hover:text-fg disabled:opacity-35 cursor-pointer"
                  :data-testid="`npoint-row-up-${index}`"
                  @click="emit('move-sample', { index, direction: -1 })"
                >
                  <ArrowUp class="size-3" />
                </button>
                <button
                  type="button"
                  title="下移"
                  :disabled="readOnly || index === samples.length - 1"
                  class="rounded p-0.5 text-fg-muted hover:bg-surface-2 hover:text-fg disabled:opacity-35 cursor-pointer"
                  :data-testid="`npoint-row-down-${index}`"
                  @click="emit('move-sample', { index, direction: 1 })"
                >
                  <ArrowDown class="size-3" />
                </button>
                <button
                  type="button"
                  title="删除"
                  :disabled="readOnly"
                  class="rounded p-0.5 text-fg-muted hover:bg-ng-soft hover:text-ng disabled:opacity-35 cursor-pointer"
                  :data-testid="`npoint-row-delete-${index}`"
                  @click="emit('delete-sample', index)"
                >
                  <X class="size-3" />
                </button>
              </div>
            </td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>
