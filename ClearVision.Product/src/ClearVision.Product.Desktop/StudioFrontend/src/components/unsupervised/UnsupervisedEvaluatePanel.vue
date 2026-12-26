<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { Check, FolderOpen, Loader2, Play, Save, Sparkles, Upload, Workflow } from 'lucide-vue-next';
import UiBadge from '@/components/ui/UiBadge.vue';
import UiButton from '@/components/ui/UiButton.vue';
import {
  getScenarioMeta,
  type ScannedSampleImage,
  type UnsupervisedEvaluateResponse,
  type UnsupervisedModelRecord,
  type UnsupervisedSampleEvaluationItem,
} from '@/types/unsupervised';

const props = defineProps<{
  model: UnsupervisedModelRecord;
  evaluation: UnsupervisedEvaluateResponse | null;
  evaluating: boolean;
  applying: boolean;
  canEdit: boolean;
  isDesktopHost: boolean;
  currentProjectName: string | null;
}>();

const emit = defineEmits<{
  'pick-eval-folder': [target: 'evalOk' | 'evalNg'];
  'upload-eval-files': [payload: { target: 'evalOk' | 'evalNg'; files: File[] }];
  evaluate: [payload: { okImagePaths: string[]; ngImagePaths: string[]; threshold: number }];
  'save-threshold': [threshold: number];
  'apply-to-canvas': [mode: 'update_or_append' | 'append_new'];
}>();

const evalOkSamples = ref<ScannedSampleImage[]>([]);
const evalNgSamples = ref<ScannedSampleImage[]>([]);
const thresholdDraft = ref(props.model.activeThreshold);
const previewSample = ref<UnsupervisedSampleEvaluationItem | null>(null);
const previewMode = ref<'overlay' | 'heatmap'>('overlay');

const okInputRef = ref<HTMLInputElement | null>(null);
const ngInputRef = ref<HTMLInputElement | null>(null);

watch(
  () => props.model.id,
  () => {
    thresholdDraft.value = props.model.activeThreshold;
    previewSample.value = null;
  }
);

watch(
  () => props.model.activeThreshold,
  (val) => {
    thresholdDraft.value = val;
  }
);

const scenarioMeta = computed(() => getScenarioMeta(props.model.scenario));
const activeEval = computed(() =>
  props.evaluation && props.evaluation.modelId === props.model.id ? props.evaluation : null
);
const thresholdDirty = computed(() => Math.abs(thresholdDraft.value - props.model.activeThreshold) > 0.0005);

function appendEvalSamples(target: 'evalOk' | 'evalNg', incoming: ScannedSampleImage[]): number {
  const list = target === 'evalOk' ? evalOkSamples.value : evalNgSamples.value;
  const seen = new Set(list.map((s) => s.filePath.toLowerCase()));
  let added = 0;
  for (const item of incoming) {
    const key = item.filePath.toLowerCase();
    if (!seen.has(key)) {
      seen.add(key);
      list.push(item);
      added++;
    }
  }
  return added;
}

function handleFileInput(target: 'evalOk' | 'evalNg', event: Event): void {
  const input = event.target as HTMLInputElement | null;
  const files = Array.from(input?.files ?? []);
  if (input) input.value = '';
  if (files.length > 0) emit('upload-eval-files', { target, files });
}

function handleRunEvaluate(): void {
  if (evalOkSamples.value.length === 0 && evalNgSamples.value.length === 0) return;
  emit('evaluate', {
    okImagePaths: evalOkSamples.value.map((s) => s.filePath),
    ngImagePaths: evalNgSamples.value.map((s) => s.filePath),
    threshold: thresholdDraft.value,
  });
}

function adoptRecommendedThreshold(): void {
  const rec = activeEval.value?.recommendation.recommendedThreshold ?? props.model.recommendedThreshold;
  thresholdDraft.value = Number(rec.toFixed(4));
}

defineExpose({ appendEvalSamples });
</script>

<template>
  <div class="mx-auto max-w-5xl space-y-5 px-6 pt-2 pb-6" data-testid="unsupervised-evaluate-panel">
    <!-- Header & Canvas Deploy Bar -->
    <header class="flex flex-wrap items-start justify-between gap-4 rounded-xl border border-border bg-surface p-5">
      <div class="min-w-0 flex-1 space-y-1.5">
        <div class="flex flex-wrap items-center gap-2.5">
          <h1 class="truncate text-[22px] font-semibold tracking-[-0.025em] leading-tight text-fg">{{ model.name }}</h1>
          <UiBadge tone="action" pill>{{ scenarioMeta.title }}</UiBadge>
        </div>
        <p v-if="model.description" class="text-xs text-fg-muted">{{ model.description }}</p>
        <div class="flex flex-wrap items-center gap-x-2.5 gap-y-1.5 pt-0.5 text-[11px] text-fg-subtle font-mono tabular-nums">
          <UiBadge tone="neutral" pill mono>{{ model.operatorType }}</UiBadge>
          <span>训练样本：{{ model.trainingSampleCount }} 张 OK</span>
          <span class="text-fg-subtle/50" aria-hidden="true">·</span>
          <span>SHA256：{{ model.artifactSha256.slice(0, 12) }}</span>
        </div>
        <div
          v-if="model.artifactPath || model.artifactFileName"
          class="truncate font-mono text-[11px] text-fg-subtle/80"
          :title="model.artifactPath || model.artifactFileName"
        >
          {{ model.artifactPath || model.artifactFileName }}
        </div>
      </div>

      <div class="flex shrink-0 flex-wrap items-center gap-2">
        <UiButton
          variant="primary"
          size="sm"
          class="rounded-full px-4"
          :disabled="!canEdit || applying"
          data-testid="btn-apply-unsupervised-to-canvas"
          @click="emit('apply-to-canvas', 'update_or_append')"
        >
          <Loader2 v-if="applying" class="size-3.5 animate-spin" />
          <Workflow v-else class="size-3.5" />
          <span>{{ currentProjectName ? `一键应用到「${currentProjectName}」` : '一键创建工程并上画布' }}</span>
        </UiButton>
      </div>
    </header>

    <!-- Threshold Calibration Bar -->
    <section class="rounded-xl border border-border bg-surface p-5 space-y-3.5">
      <div class="flex flex-wrap items-center justify-between gap-2">
        <div class="text-xs font-semibold text-fg">判定阈值校准</div>
        <div class="flex items-center gap-2">
          <UiButton
            variant="ghost"
            size="xs"
            class="rounded-full px-3"
            :disabled="!canEdit"
            @click="adoptRecommendedThreshold"
          >
            <Sparkles class="size-3.5" />
            <span>采纳推荐值 ({{ (activeEval?.recommendation.recommendedThreshold ?? model.recommendedThreshold).toFixed(3) }})</span>
          </UiButton>
          <UiButton
            variant="secondary"
            size="xs"
            class="rounded-full px-3"
            :disabled="!canEdit || !thresholdDirty"
            data-testid="btn-save-threshold"
            @click="emit('save-threshold', thresholdDraft)"
          >
            <Save class="size-3.5" />
            <span>保存阈值</span>
          </UiButton>
        </div>
      </div>

      <div class="flex items-center gap-4">
        <input
          v-model.number="thresholdDraft"
          type="range"
          min="0.01"
          max="0.99"
          step="0.01"
          class="cv-mac-range flex-1 accent-action"
          :style="{
            background: `linear-gradient(to right, var(--cv-action) ${Math.min(100, Math.max(0, ((thresholdDraft - 0.01) / 0.98) * 100))}%, var(--cv-surface-2) ${Math.min(100, Math.max(0, ((thresholdDraft - 0.01) / 0.98) * 100))}%)`,
          }"
        />
        <input
          v-model.number="thresholdDraft"
          type="number"
          min="0.01"
          max="1"
          step="0.01"
          class="h-8.5 w-24 rounded-[10px] border border-border bg-bg px-2.5 text-right font-mono text-xs font-semibold tabular-nums text-fg focus:border-action focus:outline-none"
        />
      </div>

      <div v-if="model.validationSummary" class="flex flex-wrap items-center gap-2 text-xs text-fg-muted tabular-nums">
        <span class="text-[11px] font-medium text-fg-subtle">最近验证</span>
        <span class="inline-flex items-center gap-1.5 rounded-full bg-toolbar/75 px-2.5 py-1">
          <span>OK {{ model.validationSummary.okCount }} 张</span>
          <span class="text-fg-subtle/50" aria-hidden="true">·</span>
          <span>通过率 <strong class="font-mono text-ok-soft-fg">{{ Math.round(model.validationSummary.okPassRate * 100) }}%</strong></span>
          <span class="text-fg-subtle/50" aria-hidden="true">·</span>
          <span>最高分 <strong class="font-mono text-fg">{{ model.validationSummary.okMaxScore.toFixed(3) }}</strong></span>
        </span>
        <span
          v-if="model.validationSummary.ngCount > 0"
          class="inline-flex items-center gap-1.5 rounded-full bg-toolbar/75 px-2.5 py-1"
        >
          <span>NG {{ model.validationSummary.ngCount }} 张</span>
          <span class="text-fg-subtle/50" aria-hidden="true">·</span>
          <span>检出率 <strong class="font-mono text-action-soft-fg">{{ Math.round((model.validationSummary.ngDetectionRate ?? 0) * 100) }}%</strong></span>
          <span class="text-fg-subtle/50" aria-hidden="true">·</span>
          <span>最低分 <strong class="font-mono text-fg">{{ (model.validationSummary.ngMinScore ?? 0).toFixed(3) }}</strong></span>
        </span>
      </div>
    </section>

    <!-- Batch Evaluation Runner -->
    <section class="rounded-xl border border-border bg-surface p-5 space-y-3.5">
      <div class="flex flex-wrap items-center justify-between gap-2">
        <div>
          <h3 class="text-xs font-semibold text-fg">验证集抽测与可视化复核</h3>
          <p class="mt-0.5 text-[11px] text-fg-subtle">
            调用与画布完全同源的推理算子内核，实时评估 OK/NG 得分并查看缺陷热力图。
          </p>
        </div>
        <UiButton
          variant="primary"
          size="xs"
          class="rounded-full px-3.5"
          :disabled="!canEdit || evaluating || (evalOkSamples.length === 0 && evalNgSamples.length === 0)"
          data-testid="btn-run-unsupervised-eval"
          @click="handleRunEvaluate"
        >
          <Loader2 v-if="evaluating" class="size-3.5 animate-spin" />
          <Play v-else class="size-3.5" />
          <span>执行抽测</span>
        </UiButton>
      </div>

      <div class="grid gap-3 md:grid-cols-2">
        <div class="rounded-2xl bg-toolbar/55 p-4 space-y-2.5">
          <div class="flex items-center justify-between gap-2">
            <span class="inline-flex items-center gap-1.5 text-xs font-medium text-fg">
              <span>OK 验证图</span>
              <UiBadge tone="ok" pill>{{ evalOkSamples.length }}</UiBadge>
            </span>
            <div class="flex items-center gap-1">
              <UiButton v-if="isDesktopHost" variant="ghost" size="xs" class="rounded-full" @click="emit('pick-eval-folder', 'evalOk')">
                <FolderOpen class="size-3" /><span>文件夹</span>
              </UiButton>
              <UiButton variant="ghost" size="xs" class="rounded-full" @click="okInputRef?.click()">
                <Upload class="size-3" /><span>选图</span>
              </UiButton>
              <UiButton v-if="evalOkSamples.length > 0" variant="ghost" size="xs" class="rounded-full" @click="evalOkSamples = []">清空</UiButton>
            </div>
            <input ref="okInputRef" type="file" multiple accept="image/*" class="hidden" @change="handleFileInput('evalOk', $event)" />
          </div>
          <p class="truncate text-[11px] text-fg-subtle">
            {{ evalOkSamples.length > 0 ? evalOkSamples.slice(0, 4).map((s) => s.fileName).join('、') : '未添加 OK 验证样本' }}
          </p>
        </div>

        <div class="rounded-2xl bg-toolbar/55 p-4 space-y-2.5">
          <div class="flex items-center justify-between gap-2">
            <span class="inline-flex items-center gap-1.5 text-xs font-medium text-fg">
              <span>NG 验证图</span>
              <UiBadge tone="warn" pill>{{ evalNgSamples.length }}</UiBadge>
            </span>
            <div class="flex items-center gap-1">
              <UiButton v-if="isDesktopHost" variant="ghost" size="xs" class="rounded-full" @click="emit('pick-eval-folder', 'evalNg')">
                <FolderOpen class="size-3" /><span>文件夹</span>
              </UiButton>
              <UiButton variant="ghost" size="xs" class="rounded-full" @click="ngInputRef?.click()">
                <Upload class="size-3" /><span>选图</span>
              </UiButton>
              <UiButton v-if="evalNgSamples.length > 0" variant="ghost" size="xs" class="rounded-full" @click="evalNgSamples = []">清空</UiButton>
            </div>
            <input ref="ngInputRef" type="file" multiple accept="image/*" class="hidden" @change="handleFileInput('evalNg', $event)" />
          </div>
          <p class="truncate text-[11px] text-fg-subtle">
            {{ evalNgSamples.length > 0 ? evalNgSamples.slice(0, 4).map((s) => s.fileName).join('、') : '未添加 NG 验证样本' }}
          </p>
        </div>
      </div>

      <!-- Evaluation Grid -->
      <div v-if="activeEval && activeEval.samples.length > 0" class="space-y-3 pt-2">
        <div class="grid gap-2.5 sm:grid-cols-2 lg:grid-cols-4">
          <button
            v-for="sample in activeEval.samples"
            :key="`${sample.expectedLabel}:${sample.filePath}`"
            type="button"
            class="overflow-hidden rounded-xl text-left transition-all cursor-pointer"
            :class="
              previewSample?.filePath === sample.filePath
                ? 'bg-action-soft/30 ring-[1.5px] ring-action/65'
                : 'bg-toolbar/45 hover:bg-toolbar/80'
            "
            @click="previewSample = sample"
          >
            <div class="aspect-video w-full bg-toolbar/70 overflow-hidden grid place-items-center">
              <img
                v-if="sample.previewImageBase64"
                :src="`data:image/jpeg;base64,${sample.previewImageBase64}`"
                :alt="sample.fileName"
                class="h-full w-full object-contain"
              />
              <span v-else class="text-[11px] text-fg-subtle">{{ sample.error || '无缩略图' }}</span>
            </div>
            <div class="p-2.5 space-y-1">
              <div class="flex items-center justify-between gap-1">
                <span class="truncate text-[11px] font-medium text-fg" :title="sample.fileName">{{ sample.fileName }}</span>
                <UiBadge :tone="sample.predictedAnomaly ? 'ng' : 'ok'" pill>
                  {{ sample.predictedAnomaly ? 'NG' : 'OK' }}
                </UiBadge>
              </div>
              <div class="flex items-center justify-between text-[11px] text-fg-subtle font-mono tabular-nums">
                <span>期望 {{ sample.expectedLabel }}</span>
                <span>分 {{ sample.score.toFixed(3) }}</span>
              </div>
            </div>
          </button>
        </div>

        <!-- Enlarged Comparison Preview -->
        <div v-if="previewSample && (previewSample.previewImageBase64 || previewSample.heatmapImageBase64)" class="rounded-2xl bg-toolbar/55 p-4 space-y-2.5">
          <div class="flex items-center justify-between gap-2">
            <div class="flex items-center gap-2 text-xs">
              <Check class="size-3.5 text-action" />
              <span class="font-medium text-fg">{{ previewSample.fileName }}</span>
              <span class="font-mono text-fg-muted tabular-nums">Score: {{ previewSample.score.toFixed(4) }}</span>
            </div>
            <div class="flex items-center gap-1">
              <UiButton :variant="previewMode === 'overlay' ? 'primary' : 'ghost'" size="xs" class="rounded-full" @click="previewMode = 'overlay'">叠加结果图</UiButton>
              <UiButton :variant="previewMode === 'heatmap' ? 'primary' : 'ghost'" size="xs" class="rounded-full" @click="previewMode = 'heatmap'">异常热力图</UiButton>
            </div>
          </div>
          <div class="max-h-80 overflow-hidden rounded-xl bg-black/80 grid place-items-center">
            <img
              :src="`data:image/jpeg;base64,${previewMode === 'heatmap' && previewSample.heatmapImageBase64 ? previewSample.heatmapImageBase64 : previewSample.previewImageBase64}`"
              :alt="previewSample.fileName"
              class="max-h-80 object-contain"
            />
          </div>
        </div>
      </div>
    </section>
  </div>
</template>
