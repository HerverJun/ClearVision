<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import {
  DialogRoot,
  DialogPortal,
  DialogOverlay,
  DialogContent,
  DialogTitle,
  DialogDescription,
} from 'reka-ui';
import { GitCompareArrows, History, AlertTriangle, Loader2, X, CheckCircle2, Info } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import UiSelect, { type UiSelectOption } from '@/components/ui/UiSelect.vue';
import type {
  PreviousSuccessResult,
  ResultComparisonResult,
  ResultFieldDiff,
  ResultListRow,
} from '@/types/results';

const props = defineProps<{
  open: boolean;
  target: ResultListRow | null;
  candidates: ResultListRow[];
  previousSuccess: PreviousSuccessResult | null;
  comparison: ResultComparisonResult | null;
  loadingPreviousSuccess: boolean;
  loadingComparison: boolean;
  errorMessage: string;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
  findPreviousSuccess: [target: ResultListRow];
  compare: [payload: { leftId: string; rightId: string }];
}>();

const manualBaselineId = ref('');

const selectableCandidates = computed(() =>
  props.candidates.filter((c) => c.source === 'project' && c.id !== props.target?.id)
);

const candidateOptions = computed<UiSelectOption[]>(() =>
  selectableCandidates.value.map((c) => ({
    value: c.id,
    label: c.id.slice(0, 8),
    description: formatTime(c.timestamp),
    badge: c.outcomeLabel,
  }))
);

watch(
  () => [props.open, props.target?.id] as const,
  ([isOpen]) => {
    if (isOpen) {
      manualBaselineId.value = selectableCandidates.value[0]?.id ?? '';
    }
  }
);

function formatTime(iso?: string | null): string {
  if (!iso) return '--';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleString('zh-CN', { hour12: false });
}

function diffSeverityCls(diff: ResultFieldDiff): string {
  const s = (diff.severity || '').toLowerCase();
  if (s === 'high' || s === 'error' || s === 'critical') return 'bg-ng-soft text-ng-soft-fg border-ng/30';
  if (s === 'medium' || s === 'warning' || s === 'warn') return 'bg-warn-soft text-warn-soft-fg border-warn/30';
  return 'bg-info-soft text-info-soft-fg border-info/30';
}

const processingDelta = computed(() => {
  if (!props.comparison) return null;
  return props.comparison.rightSummary.processingTimeMs - props.comparison.leftSummary.processingTimeMs;
});

function handleManualCompare(): void {
  if (!props.target || !manualBaselineId.value) return;
  emit('compare', { leftId: manualBaselineId.value, rightId: props.target.id });
}
</script>

<template>
  <DialogRoot :open="open" @update:open="emit('update:open', $event)">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-modal-nested)]" />
      <DialogContent
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal-popover)] flex max-h-[88vh] w-[min(860px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 flex-col rounded-xl border focus:outline-none overflow-hidden"
        data-testid="result-compare-dialog"
      >
        <!-- Header -->
        <div class="flex shrink-0 items-start justify-between gap-3 border-b border-border bg-toolbar/60 px-5 py-3.5">
          <div class="flex items-center gap-2.5">
            <div class="grid size-8 place-items-center rounded-md border border-info/30 bg-info-soft text-info">
              <GitCompareArrows class="size-4" />
            </div>
            <div>
              <DialogTitle class="text-sm font-semibold text-fg">检测结果基线对比</DialogTitle>
              <DialogDescription class="text-xs text-fg-subtle">
                对比当前记录与上一条成功基线或手选记录的参数、缺陷与结构化输出差异
              </DialogDescription>
            </div>
          </div>
          <button
            type="button"
            aria-label="关闭"
            class="grid size-7 place-items-center rounded-md text-fg-subtle hover:bg-surface-hover hover:text-fg transition-colors cursor-pointer"
            @click="emit('update:open', false)"
          >
            <X class="size-4" />
          </button>
        </div>

        <!-- Controls -->
        <div v-if="target" class="shrink-0 flex flex-wrap items-center justify-between gap-2.5 border-b border-border bg-surface px-5 py-3">
          <div class="flex flex-wrap items-center gap-2">
            <UiButton
              variant="primary"
              size="sm"
              :disabled="loadingPreviousSuccess || loadingComparison"
              data-testid="btn-compare-previous-success"
              @click="emit('findPreviousSuccess', target)"
            >
              <Loader2 v-if="loadingPreviousSuccess" class="size-3.5 animate-spin" />
              <History v-else class="size-3.5" />
              <span>查找并对比上一条成功基线</span>
            </UiButton>
          </div>

          <div class="flex flex-wrap items-center gap-1.5">
            <div class="w-[260px] max-w-full">
              <UiSelect
                v-model="manualBaselineId"
                :options="candidateOptions"
                size="sm"
                :placeholder="selectableCandidates.length === 0 ? '当前页无其他候选记录' : '选择基线记录...'"
                :disabled="selectableCandidates.length === 0 || loadingComparison"
                aria-label="手选基线记录"
                test-id="compare-manual-select"
                trigger-class="bg-surface"
              />
            </div>
            <UiButton
              variant="secondary"
              size="sm"
              :disabled="!manualBaselineId || loadingComparison"
              data-testid="btn-compare-manual"
              @click="handleManualCompare"
            >
              与手选记录对比
            </UiButton>
          </div>
        </div>

        <!-- Body -->
        <div class="flex-1 min-h-0 overflow-y-auto px-5 py-4 grid gap-3.5 content-start">
          <div
            v-if="errorMessage"
            class="flex items-start gap-2 rounded-md border border-ng/35 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg"
            role="alert"
          >
            <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
            <span>{{ errorMessage }}</span>
          </div>

          <!-- 上一条成功基线检索说明 -->
          <div
            v-if="previousSuccess"
            class="flex items-start gap-2 rounded-md border px-3 py-2 text-xs"
            :class="
              previousSuccess.found
                ? 'border-ok/35 bg-ok-soft text-ok-soft-fg'
                : 'border-warn/35 bg-warn-soft text-warn-soft-fg'
            "
            data-testid="previous-success-banner"
          >
            <CheckCircle2 v-if="previousSuccess.found" class="mt-0.5 size-3.5 shrink-0" />
            <Info v-else class="mt-0.5 size-3.5 shrink-0" />
            <div>
              <div>
                {{ previousSuccess.message || (previousSuccess.found ? '已找到最近一次成功基线' : '未找到可用成功基线') }}
                <span v-if="previousSuccess.isFlowVersionFallback" class="ml-1 font-semibold">（跨流程版本回退匹配）</span>
              </div>
              <ul v-if="previousSuccess.warnings?.length" class="mt-1 list-disc pl-4 text-xs">
                <li v-for="(w, idx) in previousSuccess.warnings" :key="idx">{{ w }}</li>
              </ul>
            </div>
          </div>

          <div
            v-if="loadingComparison || loadingPreviousSuccess"
            class="grid h-36 place-items-center text-xs text-fg-subtle"
          >
            <span class="inline-flex items-center gap-1.5">
              <Loader2 class="size-4 animate-spin" />
              正在计算基线差异...
            </span>
          </div>

          <template v-else-if="comparison">
            <!-- 左右摘要卡片 -->
            <div class="grid grid-cols-1 gap-3 md:grid-cols-2">
              <div class="rounded-lg border border-border bg-toolbar/50 p-3 text-xs">
                <div class="mb-1.5 flex items-center justify-between">
                  <span class="font-semibold text-fg">基线记录（Left）</span>
                  <span class="font-mono text-xs text-fg-subtle">{{ comparison.leftSummary.resultId.slice(0, 12) }}</span>
                </div>
                <div class="grid grid-cols-2 gap-1.5 text-xs text-fg-muted tabular-nums">
                  <span>状态：{{ comparison.leftSummary.status }}</span>
                  <span>耗时：{{ comparison.leftSummary.processingTimeMs }} ms</span>
                  <span>缺陷数：{{ comparison.leftSummary.defectCount }}</span>
                  <span>时间：{{ formatTime(comparison.leftSummary.timestamp) }}</span>
                </div>
              </div>

              <div class="rounded-lg border border-action/40 bg-action-soft/30 p-3 text-xs">
                <div class="mb-1.5 flex items-center justify-between">
                  <span class="font-semibold text-fg">当前记录（Right）</span>
                  <span class="font-mono text-xs text-fg-subtle">{{ comparison.rightSummary.resultId.slice(0, 12) }}</span>
                </div>
                <div class="grid grid-cols-2 gap-1.5 text-xs text-fg-muted tabular-nums">
                  <span>状态：{{ comparison.rightSummary.status }}</span>
                  <span>
                    耗时：{{ comparison.rightSummary.processingTimeMs }} ms
                    <strong v-if="processingDelta !== null" :class="processingDelta > 0 ? 'text-ng-soft-fg' : 'text-ok-soft-fg'">
                      ({{ processingDelta >= 0 ? `+${processingDelta}` : processingDelta }}ms)
                    </strong>
                  </span>
                  <span>缺陷数：{{ comparison.rightSummary.defectCount }}</span>
                  <span>时间：{{ formatTime(comparison.rightSummary.timestamp) }}</span>
                </div>
              </div>
            </div>

            <!-- 兼容性与提醒 -->
            <div class="flex flex-wrap items-center gap-2 text-xs">
              <span
                class="rounded border px-2 py-0.5"
                :class="comparison.compatibility.flowVersionCompatible ? 'border-ok/35 bg-ok-soft text-ok-soft-fg' : 'border-warn/35 bg-warn-soft text-warn-soft-fg'"
              >
                流程版本{{ comparison.compatibility.flowVersionCompatible ? '一致' : '不一致' }}
              </span>
              <span
                class="rounded border px-2 py-0.5"
                :class="comparison.compatibility.calibrationBundleCompatible ? 'border-ok/35 bg-ok-soft text-ok-soft-fg' : 'border-warn/35 bg-warn-soft text-warn-soft-fg'"
              >
                标定包{{ comparison.compatibility.calibrationBundleCompatible ? '一致' : '不一致' }}
              </span>
              <span v-if="comparison.compatibility.onlySafePreviewComparison" class="rounded border border-border bg-toolbar px-2 py-0.5 text-fg-muted">
                基于安全预览字段对比
              </span>
            </div>

            <div
              v-if="comparison.warnings?.length"
              class="rounded-md border border-warn/35 bg-warn-soft px-3 py-2 text-xs text-warn-soft-fg"
            >
              <ul class="list-disc pl-4 space-y-0.5">
                <li v-for="(w, i) in comparison.warnings" :key="i">{{ w }}</li>
              </ul>
            </div>

            <!-- 字段与输出差异表 -->
            <div class="rounded-lg border border-border overflow-hidden">
              <div class="border-b border-border bg-toolbar/60 px-3 py-2 text-xs font-semibold text-fg">
                参数 / 缺陷 / 输出差异（{{ comparison.fieldDiffs.length }} 项）
              </div>
              <div v-if="comparison.fieldDiffs.length === 0" class="px-3 py-4 text-center text-xs text-fg-subtle">
                两侧关键输出字段未发现显著差异
              </div>
              <div v-else class="overflow-x-auto">
                <table class="w-full border-collapse text-left text-xs">
                  <thead class="border-b border-border bg-toolbar/30 text-fg-subtle">
                    <tr>
                      <th class="px-3 py-1.5">字段</th>
                      <th class="px-3 py-1.5">基线值</th>
                      <th class="px-3 py-1.5">当前值</th>
                      <th class="px-3 py-1.5">级别</th>
                    </tr>
                  </thead>
                  <tbody class="divide-y divide-border/60">
                    <tr v-for="diff in comparison.fieldDiffs" :key="`${diff.path}-${diff.diffType}`">
                      <td class="px-3 py-1.5 font-medium text-fg">
                        <div>{{ diff.label || diff.path }}</div>
                        <div class="font-mono text-xs text-fg-subtle break-all">{{ diff.path }}</div>
                      </td>
                      <td class="px-3 py-1.5 font-mono text-fg-muted break-all">{{ diff.leftValuePreview ?? '--' }}</td>
                      <td class="px-3 py-1.5 font-mono text-fg break-all">{{ diff.rightValuePreview ?? '--' }}</td>
                      <td class="px-3 py-1.5 whitespace-nowrap">
                        <span class="rounded border px-1.5 py-0.5 text-xs" :class="diffSeverityCls(diff)">
                          {{ diff.diffType }}
                        </span>
                      </td>
                    </tr>
                  </tbody>
                </table>
              </div>
            </div>

            <!-- 追溯差异表 -->
            <div v-if="comparison.traceabilityDiff?.length" class="rounded-lg border border-border overflow-hidden">
              <div class="border-b border-border bg-toolbar/60 px-3 py-2 text-xs font-semibold text-fg">
                追溯上下文差异（{{ comparison.traceabilityDiff.length }} 项）
              </div>
              <div class="overflow-x-auto">
                <table class="w-full border-collapse text-left text-xs">
                  <tbody class="divide-y divide-border/60">
                    <tr v-for="diff in comparison.traceabilityDiff" :key="diff.path">
                      <td class="px-3 py-1.5 font-medium text-fg w-40 break-all">{{ diff.label || diff.path }}</td>
                      <td class="px-3 py-1.5 font-mono text-fg-muted break-all">{{ diff.leftValuePreview ?? '--' }}</td>
                      <td class="px-3 py-1.5 font-mono text-fg break-all">{{ diff.rightValuePreview ?? '--' }}</td>
                    </tr>
                  </tbody>
                </table>
              </div>
            </div>
          </template>

          <div v-else class="grid h-36 place-items-center text-xs text-fg-subtle">
            点击上方“查找并对比上一条成功基线”，或选择任意候选记录开始对比。
          </div>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
