<script setup lang="ts">
import { computed, ref } from 'vue';
import { ChevronDown, ChevronRight, FolderOpen, Info, Loader2, Play, Square, Trash2, Upload } from 'lucide-vue-next';
import UiBadge from '@/components/ui/UiBadge.vue';
import UiButton from '@/components/ui/UiButton.vue';
import {
  UNSUPERVISED_SCENARIOS,
  type ScannedSampleImage,
  type UnsupervisedJobStatus,
  type UnsupervisedScenarioId,
  type UnsupervisedTrainRequest,
} from '@/types/unsupervised';

const props = defineProps<{
  canEdit: boolean;
  isTraining: boolean;
  activeJob: UnsupervisedJobStatus | null;
  busyImporting: boolean;
  isDesktopHost: boolean;
}>();

const emit = defineEmits<{
  'pick-folder': [target: 'ok' | 'valNg'];
  'scan-folder-path': [payload: { target: 'ok' | 'valNg'; folderPath: string; recursive: boolean }];
  'upload-files': [payload: { target: 'ok' | 'valNg'; files: File[] }];
  'start-train': [request: UnsupervisedTrainRequest];
  'cancel-train': [];
}>();

const scenario = ref<UnsupervisedScenarioId>('variation_model');
const modelName = ref('');
const description = ref('');
const okSamples = ref<ScannedSampleImage[]>([]);
const valNgSamples = ref<ScannedSampleImage[]>([]);
const manualFolderPath = ref('');
const recursiveScan = ref(false);
const showAdvanced = ref(false);

// 场景高级参数
const estimationMode = ref<'median_mad' | 'mean_std'>('median_mad');
const edgeToleranceDilateRadius = ref(1);
const useColor = ref(false);
const enablePhaseAlignment = ref(true);
const absThreshold = ref(15.0);
const varThreshold = ref(3.0);

const featureExtractorId = ref<'lab_gradient_stats' | 'onnx_feature_map' | 'onnx_embedding'>('lab_gradient_stats');
const embeddingModelPath = ref('');
const embeddingManifestPath = ref('');
const patchSize = ref(32);
const patchStride = ref(16);
const coresetRatio = ref(0.2);

const colorPatchSize = ref(16);
const colorPatchStride = ref(8);

const okFileInputRef = ref<HTMLInputElement | null>(null);
const ngFileInputRef = ref<HTMLInputElement | null>(null);

const selectedMeta = computed(
  () => UNSUPERVISED_SCENARIOS.find((s) => s.id === scenario.value) ?? UNSUPERVISED_SCENARIOS[0]!
);

const canSubmit = computed(
  () =>
    props.canEdit &&
    !props.isTraining &&
    !props.busyImporting &&
    okSamples.value.length >= selectedMeta.value.minOkSamples
);

function appendSamples(target: 'ok' | 'valNg', incoming: ScannedSampleImage[]): number {
  const list = target === 'ok' ? okSamples.value : valNgSamples.value;
  const existing = new Set(list.map((s) => s.filePath.toLowerCase()));
  let added = 0;
  for (const item of incoming) {
    const key = item.filePath.toLowerCase();
    if (!existing.has(key)) {
      existing.add(key);
      list.push(item);
      added++;
    }
  }
  return added;
}

function handleFileInput(target: 'ok' | 'valNg', event: Event): void {
  const input = event.target as HTMLInputElement | null;
  const files = Array.from(input?.files ?? []);
  if (input) input.value = '';
  if (files.length > 0) emit('upload-files', { target, files });
}

function handleManualScan(): void {
  const trimmed = manualFolderPath.value.trim();
  if (!trimmed) return;
  emit('scan-folder-path', { target: 'ok', folderPath: trimmed, recursive: recursiveScan.value });
}

function handleSubmit(): void {
  if (!canSubmit.value) return;
  const req: UnsupervisedTrainRequest = {
    name: modelName.value.trim(),
    description: description.value.trim(),
    scenario: scenario.value,
    okImagePaths: okSamples.value.map((s) => s.filePath),
    validationNgImagePaths: valNgSamples.value.map((s) => s.filePath),
    estimationMode: estimationMode.value,
    edgeToleranceDilateRadius: edgeToleranceDilateRadius.value,
    useColor: useColor.value,
    enablePhaseAlignment: enablePhaseAlignment.value,
    absThreshold: absThreshold.value,
    varThreshold: varThreshold.value,
    featureExtractorId: featureExtractorId.value,
    embeddingModelPath: embeddingModelPath.value.trim() || undefined,
    embeddingManifestPath: embeddingManifestPath.value.trim() || undefined,
    patchSize: patchSize.value,
    patchStride: patchStride.value,
    coresetRatio: coresetRatio.value,
    colorPatchSize: colorPatchSize.value,
    colorPatchStride: colorPatchStride.value,
  };
  emit('start-train', req);
}

defineExpose({ appendSamples });
</script>

<template>
  <div class="mx-auto max-w-4xl space-y-5 px-7 py-5" data-testid="unsupervised-train-wizard">
    <div>
      <h1 class="text-[22px] font-semibold tracking-[-0.025em] leading-tight text-fg">新建无监督视觉模型</h1>
      <p class="mt-1 text-[12.5px] text-fg-muted">
        无需标注框与外部深度学习训练环境，仅导入合格品（OK）样本图即可快速建库并部署到画布与 Station 工位端。
      </p>
    </div>

    <!-- Step 1: Hairline Segmented Scenario Selector (Zero Card-itis) -->
    <section class="space-y-2">
      <div class="px-0.5 text-[11.5px] font-semibold tracking-[0.015em] text-fg-subtle">1. 选择无监督检测场景</div>
      <div class="grid divide-y divide-[var(--cv-hairline)] overflow-hidden rounded-[10px] border border-[var(--cv-hairline)] bg-[var(--cv-surface-subtle)] md:grid-cols-3 md:divide-x md:divide-y-0">
        <button
          v-for="item in UNSUPERVISED_SCENARIOS"
          :key="item.id"
          type="button"
          :data-testid="`scenario-card-${item.id}`"
          class="flex flex-col justify-between p-3.5 text-left transition-colors cursor-pointer"
          :class="
            scenario === item.id
              ? 'bg-action-soft/55 shadow-[inset_0_-2px_0_var(--cv-action)]'
              : 'hover:bg-toolbar/55'
          "
          @click="scenario = item.id"
        >
          <div>
            <div class="flex items-center justify-between gap-2">
              <span class="text-[13px] font-semibold text-fg">{{ item.title }}</span>
            </div>
            <p class="mt-1 text-[12px] text-fg-muted leading-relaxed">{{ item.subtitle }}</p>
          </div>
          <div class="mt-3 flex items-center justify-between text-[11px] text-fg-subtle">
            <span class="font-mono">{{ item.operatorType }}</span>
            <UiBadge tone="neutral" pill>{{ item.typicalLatency }}</UiBadge>
          </div>
        </button>
      </div>
      <p class="flex items-start gap-2 px-0.5 py-0.5 text-xs text-fg-muted leading-relaxed">
        <Info class="mt-0.5 size-3.5 shrink-0 text-action" />
        <span>{{ selectedMeta.suitableFor }}</span>
      </p>
    </section>

    <!-- Step 2: Meta + Samples -->
    <section class="grid gap-4 md:grid-cols-2">
      <div class="space-y-1.5">
        <label class="text-xs font-medium text-fg">模型名称（留空自动生成）</label>
        <input
          v-model="modelName"
          type="text"
          placeholder="例如：外壳丝印黄金模板_工位1"
          data-testid="input-model-name"
          class="h-8.5 w-full rounded-[8px] border border-[var(--cv-hairline-strong)] bg-surface px-3 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/18"
        />
      </div>
      <div class="space-y-1.5">
        <label class="text-xs font-medium text-fg">备注说明（可选）</label>
        <input
          v-model="description"
          type="text"
          placeholder="记录光源条件、物料型号或工艺工位"
          class="h-8.5 w-full rounded-[8px] border border-[var(--cv-hairline-strong)] bg-surface px-3 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/18"
        />
      </div>
    </section>

    <section class="space-y-3 rounded-[10px] border border-[var(--cv-hairline)] bg-[var(--cv-surface-subtle)] p-4">
      <div class="flex flex-wrap items-center justify-between gap-2">
        <div>
          <h3 class="text-xs font-semibold text-fg">
            2. 导入合格品（OK）训练样本
            <UiBadge tone="ok" pill class="ml-1.5">{{ okSamples.length }} 张</UiBadge>
          </h3>
          <p class="mt-0.5 text-[11px] text-fg-subtle">
            至少需要 {{ selectedMeta.minOkSamples }} 张正常图（推荐 15~50 张）；仅索引本地路径，不复制原图。
          </p>
        </div>
        <div class="flex flex-wrap items-center gap-2">
          <UiButton
            v-if="isDesktopHost"
            variant="secondary"
            size="xs"
            :disabled="busyImporting || isTraining"
            data-testid="btn-pick-ok-folder"
            @click="emit('pick-folder', 'ok')"
          >
            <FolderOpen class="size-3.5" />
            <span>选择文件夹</span>
          </UiButton>
          <UiButton
            variant="secondary"
            size="xs"
            :disabled="busyImporting || isTraining"
            data-testid="btn-upload-ok-files"
            @click="okFileInputRef?.click()"
          >
            <Upload class="size-3.5" />
            <span>选择图片文件</span>
          </UiButton>
          <UiButton
            v-if="okSamples.length > 0"
            variant="ghost"
            size="xs"
            :disabled="isTraining"
            @click="okSamples = []"
          >
            <Trash2 class="size-3.5" />
            <span>清空</span>
          </UiButton>
          <input
            ref="okFileInputRef"
            type="file"
            multiple
            accept="image/png,image/jpeg,image/bmp,image/webp,image/tiff"
            class="hidden"
            @change="handleFileInput('ok', $event)"
          />
        </div>
      </div>

      <div class="flex items-center gap-2">
        <input
          v-model="manualFolderPath"
          type="text"
          placeholder="或直接粘贴本机 OK 图像文件夹路径，例如 D:\Samples\OK"
          data-testid="input-ok-folder-path"
          class="h-8 flex-1 rounded-md border border-border bg-bg px-2.5 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none"
          @keydown.enter="handleManualScan"
        />
        <label class="inline-flex items-center gap-1.5 text-[11px] text-fg-muted select-none cursor-pointer">
          <input v-model="recursiveScan" type="checkbox" class="rounded border-border" />
          <span>含子目录</span>
        </label>
        <UiButton
          variant="secondary"
          size="xs"
          :disabled="!manualFolderPath.trim() || busyImporting || isTraining"
          data-testid="btn-scan-ok-folder"
          @click="handleManualScan"
        >
          扫描导入
        </UiButton>
      </div>

      <div v-if="okSamples.length > 0" class="max-h-32 overflow-y-auto rounded-xl bg-toolbar/45 p-2.5">
        <div class="flex flex-wrap gap-1.5">
          <span
            v-for="sample in okSamples.slice(0, 40)"
            :key="sample.filePath"
            class="inline-flex items-center gap-1 rounded-full bg-surface px-2.5 py-0.5 text-[11px] text-fg-muted"
            :title="sample.filePath"
          >
            {{ sample.fileName }}
          </span>
          <span v-if="okSamples.length > 40" class="px-2 py-0.5 text-[11px] text-fg-subtle">
            ... 其余 {{ okSamples.length - 40 }} 张
          </span>
        </div>
      </div>

      <div class="flex flex-wrap items-center justify-between gap-2 border-t border-[var(--cv-hairline)] pt-3">
        <div class="text-[11px] text-fg-muted">
          可选：附加缺陷（NG）样本用于建库后自动校准阈值
          <UiBadge v-if="valNgSamples.length > 0" tone="warn" pill class="ml-1">{{ valNgSamples.length }} 张 NG</UiBadge>
        </div>
        <div class="flex items-center gap-1.5">
          <UiButton
            v-if="isDesktopHost"
            variant="ghost"
            size="xs"
            :disabled="busyImporting || isTraining"
            @click="emit('pick-folder', 'valNg')"
          >
            <FolderOpen class="size-3.5" />
            <span>NG 文件夹</span>
          </UiButton>
          <UiButton
            variant="ghost"
            size="xs"
            :disabled="busyImporting || isTraining"
            @click="ngFileInputRef?.click()"
          >
            <Upload class="size-3.5" />
            <span>添加 NG 图</span>
          </UiButton>
          <UiButton v-if="valNgSamples.length > 0" variant="ghost" size="xs" @click="valNgSamples = []">清空</UiButton>
          <input
            ref="ngFileInputRef"
            type="file"
            multiple
            accept="image/png,image/jpeg,image/bmp,image/webp,image/tiff"
            class="hidden"
            @change="handleFileInput('valNg', $event)"
          />
        </div>
      </div>
    </section>

    <!-- Step 3: Advanced Parameters -->
    <section class="rounded-[10px] border border-[var(--cv-hairline)] bg-[var(--cv-surface-subtle)]">
      <button
        type="button"
        class="flex w-full items-center justify-between px-4 py-2.5 text-xs font-medium text-fg-muted hover:text-fg cursor-pointer"
        @click="showAdvanced = !showAdvanced"
      >
        <span>3. 高级建库参数（默认配置已针对工业场景优化）</span>
        <ChevronDown v-if="showAdvanced" class="size-4" />
        <ChevronRight v-else class="size-4" />
      </button>

      <div v-if="showAdvanced" class="border-t border-border/70 p-4 text-xs">
        <div v-if="scenario === 'variation_model'" class="grid gap-3 sm:grid-cols-3">
          <label class="space-y-1">
            <span class="text-fg-muted">统计估计方法</span>
            <select v-model="estimationMode" class="cv-native-select appearance-none h-8 w-full rounded-md border border-border bg-bg pl-2.5 pr-8 text-fg cursor-pointer">
              <option value="median_mad">稳健中位数 + MAD（抗脏样本）</option>
              <option value="mean_std">经典均值 + 标准差</option>
            </select>
          </label>
          <label class="space-y-1">
            <span class="text-fg-muted">边缘容差膨胀半径 (px)</span>
            <input v-model.number="edgeToleranceDilateRadius" type="number" min="0" max="8" class="h-8 w-full rounded-md border border-border bg-bg px-2 text-fg" />
          </label>
          <label class="space-y-1">
            <span class="text-fg-muted">绝对灰度保底容差</span>
            <input v-model.number="absThreshold" type="number" min="1" max="255" step="1" class="h-8 w-full rounded-md border border-border bg-bg px-2 text-fg" />
          </label>
          <label class="space-y-1">
            <span class="text-fg-muted">标准差倍率</span>
            <input v-model.number="varThreshold" type="number" min="0.5" max="20" step="0.5" class="h-8 w-full rounded-md border border-border bg-bg px-2 text-fg" />
          </label>
          <label class="flex items-center gap-2 pt-5 cursor-pointer">
            <input v-model="enablePhaseAlignment" type="checkbox" />
            <span class="text-fg">启用相位相关平移微配准</span>
          </label>
          <label class="flex items-center gap-2 pt-5 cursor-pointer">
            <input v-model="useColor" type="checkbox" />
            <span class="text-fg">使用 3 通道彩色建模</span>
          </label>
        </div>

        <div v-else-if="scenario === 'patchcore'" class="grid gap-3 sm:grid-cols-3">
          <label class="space-y-1 sm:col-span-3">
            <span class="text-fg-muted">特征提取器</span>
            <select v-model="featureExtractorId" class="cv-native-select appearance-none h-8 w-full rounded-md border border-border bg-bg pl-2.5 pr-8 text-fg cursor-pointer">
              <option value="lab_gradient_stats">lab_gradient_stats（免模型开箱即用，纯 CPU）</option>
              <option value="onnx_feature_map">onnx_feature_map（整图一次前向多尺度 CNN 特征图，推荐有 ONNX Backbone 时使用）</option>
              <option value="onnx_embedding">onnx_embedding（滑窗逐块 ONNX 向量嵌入）</option>
            </select>
          </label>
          <template v-if="featureExtractorId !== 'lab_gradient_stats'">
            <label class="space-y-1 sm:col-span-3">
              <span class="text-fg-muted">共享冻结 Backbone ONNX 路径</span>
              <input v-model="embeddingModelPath" type="text" placeholder="例如 D:\Models\resnet18_features.onnx" class="h-8 w-full rounded-md border border-border bg-bg px-2 text-fg" />
            </label>
            <label class="space-y-1 sm:col-span-3">
              <span class="text-fg-muted">预处理指纹清单 JSON 路径</span>
              <input v-model="embeddingManifestPath" type="text" placeholder="例如 D:\Models\resnet18_features.manifest.json" class="h-8 w-full rounded-md border border-border bg-bg px-2 text-fg" />
            </label>
          </template>
          <label class="space-y-1">
            <span class="text-fg-muted">滑窗大小 PatchSize</span>
            <input v-model.number="patchSize" type="number" min="4" max="256" class="h-8 w-full rounded-md border border-border bg-bg px-2 text-fg" />
          </label>
          <label class="space-y-1">
            <span class="text-fg-muted">滑窗步长 PatchStride</span>
            <input v-model.number="patchStride" type="number" min="1" max="256" class="h-8 w-full rounded-md border border-border bg-bg px-2 text-fg" />
          </label>
          <label class="space-y-1">
            <span class="text-fg-muted">Coreset 采样比例</span>
            <input v-model.number="coresetRatio" type="number" min="0.01" max="1" step="0.05" class="h-8 w-full rounded-md border border-border bg-bg px-2 text-fg" />
          </label>
        </div>

        <div v-else class="grid gap-3 sm:grid-cols-2">
          <label class="space-y-1">
            <span class="text-fg-muted">Lab 色块窗口大小 (px)</span>
            <input v-model.number="colorPatchSize" type="number" min="4" max="128" class="h-8 w-full rounded-md border border-border bg-bg px-2 text-fg" />
          </label>
          <label class="space-y-1">
            <span class="text-fg-muted">Lab 色块滑动步长 (px)</span>
            <input v-model.number="colorPatchStride" type="number" min="2" max="128" class="h-8 w-full rounded-md border border-border bg-bg px-2 text-fg" />
          </label>
        </div>
      </div>
    </section>

    <!-- Active Job Progress -->
    <div
      v-if="activeJob && (isTraining || activeJob.status === 'failed')"
      class="rounded-xl border p-4"
      :class="activeJob.status === 'failed' ? 'border-ng/40 bg-ng-soft/40' : 'border-action/40 bg-action-soft/30'"
    >
      <div class="flex items-center justify-between gap-2 text-xs">
        <div class="flex items-center gap-2 font-medium text-fg">
          <Loader2 v-if="isTraining" class="size-4 animate-spin text-action" />
          <span>{{ activeJob.stageMessage }}</span>
        </div>
        <span class="font-mono text-fg-muted">{{ activeJob.progressPercent }}%</span>
      </div>
      <div class="mt-2 h-1.5 w-full overflow-hidden rounded-full bg-border/70">
        <div
          class="h-full rounded-full transition-all duration-200"
          :class="activeJob.status === 'failed' ? 'bg-ng' : 'bg-action'"
          :style="{ width: `${activeJob.progressPercent}%` }"
        />
      </div>
    </div>

    <!-- Submit Bar -->
    <div class="flex items-center justify-end gap-2">
      <UiButton v-if="isTraining" variant="danger" size="sm" class="rounded-full px-4" @click="emit('cancel-train')">
        <Square class="size-3.5" />
        <span>取消建库</span>
      </UiButton>
      <UiButton
        v-else
        variant="primary"
        size="sm"
        class="rounded-full px-5"
        :disabled="!canSubmit"
        data-testid="btn-start-unsupervised-train"
        @click="handleSubmit"
      >
        <Play class="size-3.5" />
        <span>开始本地建库并入库</span>
      </UiButton>
    </div>
  </div>
</template>
