<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue';
import { DialogContent, DialogDescription, DialogOverlay, DialogPortal, DialogRoot, DialogTitle } from 'reka-ui';
import { AlertCircle, AlertTriangle, Aperture, Camera, CheckCircle2, Crosshair, Loader2, Play, Save, Trash2, X } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import {
  NON_WEBVIEW2_PLANAR_MESSAGE, describePlanarSaveFailure,
  evaluatePlanarAcceptance, isPlanarConflictCodeOrMessage, isPlanarHostAvailable,
  savePlanarCalibration, solvePlanarCalibration,
} from '@/lib/planarCalibrationBridge';
import { createClientUuid } from '@/lib/utils';
import type { CameraBindingConfig, CameraFrameResult } from '@/types/camera';
import {
  DEFAULT_PLANAR_ASSET_ID, MIN_PLANAR_CALIBRATION_POINTS, PLANAR_ACCEPTANCE_THRESHOLDS,
  type PlanarCalibrationPoint, type PlanarSavedEventPayload, type PlanarSolveResult,
} from '@/types/planarCalibration';

type WizardStep = 1 | 2 | 3;

const STEPS: ReadonlyArray<{ num: WizardStep; label: string }> = [
  { num: 1, label: '1. 采集标定点' },
  { num: 2, label: '2. 求解与验收' },
  { num: 3, label: '3. 保存工程资产' },
];
const INPUT_CLS =
  'h-9 w-full rounded-md border border-border bg-surface px-3 text-[13px] font-mono tabular-nums text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-50';

const props = defineProps<{
  open: boolean;
  binding: CameraBindingConfig | null;
  previewFrame: CameraFrameResult | null;
  capturing: boolean;
  canCapture: boolean;
  projectId: string | null;
  projectName: string | null;
  persistenceRevision: number | null;
  canEditProject: boolean;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
  captureFrame: [];
  saved: [payload: PlanarSavedEventPayload];
}>();

const step = ref<WizardStep>(1);
const hostAvailable = ref(isPlanarHostAvailable());
const sessionId = ref(createClientUuid());
const points = ref<PlanarCalibrationPoint[]>([]);
const pixelXInput = ref('');
const pixelYInput = ref('');
const physicalXInput = ref('');
const physicalYInput = ref('');
const pendingMarker = ref<{ xPct: number; yPct: number } | null>(null);
const assetId = ref(DEFAULT_PLANAR_ASSET_ID);
const solving = ref(false);
const solveResult = ref<PlanarSolveResult | null>(null);
const solveError = ref('');
const solvedContext = ref<{ projectId: string; assetId: string; cameraBindingId: string } | null>(null);
const saving = ref(false);
const saveError = ref('');
const saveConflict = ref(false);
let activeRequestController: AbortController | null = null;

const activeFrame = computed(() => {
  if (!props.binding || !props.previewFrame) return null;
  if (props.previewFrame.cameraBindingId && props.previewFrame.cameraBindingId !== props.binding.id) return null;
  return props.previewFrame;
});

const canAddPoint = computed(() =>
  [pixelXInput.value, pixelYInput.value, physicalXInput.value, physicalYInput.value].every((raw) => {
    const t = String(raw).trim();
    return t !== '' && Number.isFinite(Number(t));
  })
);

const acceptance = computed(() => (solveResult.value?.success ? evaluatePlanarAcceptance(solveResult.value) : null));
const trimmedAssetId = computed(() => assetId.value.trim());
const assetIdMismatch = computed(
  () => Boolean(solveResult.value?.canFormalSave && solvedContext.value) && trimmedAssetId.value !== '' && solvedContext.value!.assetId !== trimmedAssetId.value
);
const needsResolveInStep3 = computed(
  () =>
    Boolean(props.projectId && hostAvailable.value && trimmedAssetId.value) &&
    (assetIdMismatch.value || !solveResult.value?.canFormalSave || solvedContext.value?.projectId !== props.projectId)
);

const formalSaveBlockReason = computed(() => {
  if (!props.projectId) return '当前未打开工程，仅支持求解预览。';
  if (!props.canEditProject) return '当前账号缺少编辑工程权限，仅支持求解预览。';
  if (solveError.value) return '重新求解失败，请查看上方错误原因并点击“重新求解”后保存。';
  if (!solveResult.value?.canFormalSave || !solveResult.value.solveArtifact?.artifactId) {
    return '缺少有效的服务端解算凭据，请先在当前工程上下文中完成达标求解。';
  }
  if (solvedContext.value?.projectId !== props.projectId) return '工程上下文已变化，请重新执行求解。';
  if (props.persistenceRevision === null) return '缺少工程持久化修订号，无法正式保存。';
  if (!trimmedAssetId.value) return '请输入工程标定资产 ID。';
  if (assetIdMismatch.value) return '资产 ID 与本次解算凭据不一致，请按当前资产 ID 重新求解后再保存。';
  return '';
});

const canFormalSaveNow = computed(
  () => hostAvailable.value && !saving.value && !solving.value && formalSaveBlockReason.value === ''
);

function abortInFlight(): void {
  activeRequestController?.abort();
  activeRequestController = null;
}

function invalidateSolve(): void {
  solveResult.value = null;
  solvedContext.value = null;
  solveError.value = '';
  saveError.value = '';
  saveConflict.value = false;
}

function resetWizard(): void {
  abortInFlight();
  hostAvailable.value = isPlanarHostAvailable();
  step.value = 1;
  sessionId.value = createClientUuid();
  points.value = [];
  pixelXInput.value = '';
  pixelYInput.value = '';
  physicalXInput.value = '';
  physicalYInput.value = '';
  pendingMarker.value = null;
  assetId.value = DEFAULT_PLANAR_ASSET_ID;
  solving.value = false;
  saving.value = false;
  invalidateSolve();
}

watch(() => props.open, (isOpen) => (isOpen ? resetWizard() : abortInFlight()), { immediate: true });
onBeforeUnmount(() => abortInFlight());

function handleOpenChange(nextOpen: boolean): void {
  if ((solving.value || saving.value) && !nextOpen) return;
  emit('update:open', nextOpen);
}

function handleImageClick(event: MouseEvent): void {
  const img = event.currentTarget as HTMLImageElement | null;
  const rect = img?.getBoundingClientRect();
  if (!img || !rect || rect.width <= 0 || rect.height <= 0) return;
  const naturalW = img.naturalWidth || activeFrame.value?.width || rect.width;
  const naturalH = img.naturalHeight || activeFrame.value?.height || rect.height;
  const nx = Math.min(1, Math.max(0, (event.clientX - rect.left) / rect.width));
  const ny = Math.min(1, Math.max(0, (event.clientY - rect.top) / rect.height));
  pixelXInput.value = (nx * naturalW).toFixed(1);
  pixelYInput.value = (ny * naturalH).toFixed(1);
  pendingMarker.value = { xPct: nx * 100, yPct: ny * 100 };
}

function addPoint(): void {
  points.value = [
    ...points.value,
    { pixelX: Number(pixelXInput.value), pixelY: Number(pixelYInput.value), physicalX: Number(physicalXInput.value), physicalY: Number(physicalYInput.value) },
  ];
  pixelXInput.value = '';
  pixelYInput.value = '';
  physicalXInput.value = '';
  physicalYInput.value = '';
  pendingMarker.value = null;
  invalidateSolve();
}

function removePoint(index: number): void {
  points.value = points.value.filter((_, idx) => idx !== index);
  invalidateSolve();
}

function clearPoints(): void {
  points.value = [];
  pendingMarker.value = null;
  invalidateSolve();
}

async function runSolve(): Promise<void> {
  abortInFlight();
  const controller = new AbortController();
  activeRequestController = controller;
  solving.value = true;
  solveError.value = '';
  saveError.value = '';
  saveConflict.value = false;
  const context = {
    projectId: props.projectId ?? '',
    assetId: trimmedAssetId.value || DEFAULT_PLANAR_ASSET_ID,
    cameraBindingId: props.binding?.id ?? '',
  };
  try {
    const result = await solvePlanarCalibration(
      { points: points.value, sessionId: sessionId.value, ...context },
      { signal: controller.signal }
    );
    if (controller.signal.aborted) return;
    if (!result.success) {
      solveResult.value = null;
      solvedContext.value = null;
      solveError.value = result.message || '标定求解失败，请检查点位是否共线或坐标异常。';
      return;
    }
    solveResult.value = result;
    solvedContext.value = context;
  } catch (err) {
    if (controller.signal.aborted) return;
    solveResult.value = null;
    solvedContext.value = null;
    solveError.value = err instanceof Error ? err.message : '标定求解请求失败。';
  } finally {
    if (activeRequestController === controller) activeRequestController = null;
    solving.value = false;
  }
}

async function runFormalSave(): Promise<void> {
  const artifactId = solveResult.value?.solveArtifact?.artifactId;
  const projectId = props.projectId;
  const expectedPersistenceRevision = props.persistenceRevision;
  if (!artifactId || !projectId || expectedPersistenceRevision === null) return;
  abortInFlight();
  const controller = new AbortController();
  activeRequestController = controller;
  saving.value = true;
  saveError.value = '';
  saveConflict.value = false;
  try {
    const res = await savePlanarCalibration(
      {
        solveArtifactId: artifactId, projectId, expectedPersistenceRevision,
        assetId: trimmedAssetId.value, sessionId: sessionId.value,
        cameraBindingId: solvedContext.value?.cameraBindingId ?? props.binding?.id ?? '',
      },
      { signal: controller.signal }
    );
    if (controller.signal.aborted) return;
    if (!res.success) {
      saveConflict.value = isPlanarConflictCodeOrMessage(res.code, res.message);
      saveError.value = describePlanarSaveFailure(res.code, res.message);
      return;
    }
    emit('saved', {
      projectId: res.projectId || projectId,
      persistenceRevision: res.persistenceRevision ?? expectedPersistenceRevision,
      asset: res.asset ?? null,
    });
    emit('update:open', false);
  } catch (err) {
    if (controller.signal.aborted) return;
    saveError.value = err instanceof Error ? err.message : '保存工程标定资产失败。';
  } finally {
    if (activeRequestController === controller) activeRequestController = null;
    saving.value = false;
  }
}
</script>

<template>
  <DialogRoot :open="open" @update:open="handleOpenChange">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
      <DialogContent
        class="cv-dialog-anim fixed top-1/2 left-1/2 z-[160] flex max-h-[90vh] w-[min(920px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 flex-col overflow-hidden rounded-[10px] border border-border bg-surface cv-shadow-float focus:outline-none"
        data-testid="planar-calibration-dialog"
      >
        <div class="flex shrink-0 items-start justify-between gap-3 border-b border-border px-5 py-3.5">
          <div class="flex items-center gap-2.5">
            <div class="grid size-8 place-items-center rounded-md border border-action/25 bg-action-soft text-action"><Crosshair class="size-4" /></div>
            <div>
              <DialogTitle class="text-sm font-semibold text-fg">平面比例偏移标定向导</DialogTitle>
              <DialogDescription class="text-xs text-fg-subtle">
                当前相机：{{ binding?.displayName || '未选择相机' }} · 最小二乘求解像素到物理毫米比例偏移
              </DialogDescription>
            </div>
          </div>
          <button
            type="button" aria-label="关闭" :disabled="solving || saving"
            class="grid size-7 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg cursor-pointer disabled:opacity-40"
            @click="handleOpenChange(false)"
          ><X class="size-4" /></button>
        </div>

        <div class="flex min-h-0 flex-1 flex-col gap-3 overflow-y-auto px-5 py-4">
          <div
            v-if="!hostAvailable" role="status" data-testid="planar-host-unavailable-banner"
            class="flex items-start gap-2 rounded-md border border-warn/35 bg-warn-soft px-3 py-2 text-xs text-warn-soft-fg"
          >
            <AlertTriangle class="mt-0.5 size-4 shrink-0" />
            <span>{{ NON_WEBVIEW2_PLANAR_MESSAGE }}</span>
          </div>

          <div class="grid grid-cols-3 gap-2 text-xs">
            <div
              v-for="item in STEPS" :key="item.num" class="rounded-md border px-3 py-1.5 text-center font-medium"
              :class="step === item.num ? 'border-action bg-action-soft text-action' : step > item.num ? 'border-ok/35 bg-ok-soft/60 text-ok-soft-fg' : 'border-border bg-toolbar text-fg-muted'"
            >{{ item.label }}</div>
          </div>

          <div v-if="step >= 2 && solveError" role="alert" data-testid="planar-solve-error" class="flex items-start gap-2 rounded-md border border-ng/30 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg">
            <AlertCircle class="mt-0.5 size-3.5 shrink-0" /><span>{{ solveError }}</span>
          </div>

          <!-- Step 1: 采集标定点 -->
          <div v-if="step === 1" class="grid grid-cols-1 gap-4 lg:grid-cols-12" data-testid="planar-step-1">
            <div class="flex flex-col gap-2 lg:col-span-7">
              <div class="flex items-center justify-between text-xs text-fg-muted">
                <span>点击图像采集像素坐标（可微调右侧输入）</span>
                <UiButton variant="secondary" size="xs" :disabled="!binding || !canCapture || capturing" data-testid="planar-btn-capture" @click="emit('captureFrame')">
                  <Aperture class="size-3" :class="capturing && 'animate-spin'" />
                  <span>{{ capturing ? '取图中...' : '软触发取图' }}</span>
                </UiButton>
              </div>
              <div class="relative flex min-h-[260px] items-center justify-center overflow-hidden rounded-md border border-border bg-stage-canvas p-2">
                <div v-if="activeFrame" class="relative inline-block max-w-full">
                  <img :src="activeFrame.imageUrl" alt="标定预览帧" class="block max-h-[300px] max-w-full cursor-crosshair select-none" data-testid="planar-preview-image" @click="handleImageClick" />
                  <span v-if="pendingMarker" class="pointer-events-none absolute size-3 -translate-x-1/2 -translate-y-1/2 rounded-full border-2 border-action bg-action/30" :style="{ left: `${pendingMarker.xPct}%`, top: `${pendingMarker.yPct}%` }" />
                </div>
                <div v-else class="flex flex-col items-center gap-1.5 text-center text-xs text-fg-subtle">
                  <Camera class="size-6 opacity-50" />
                  <span>暂无预览帧，请点击右上角“软触发取图”或在相机页先预览取图</span>
                </div>
              </div>
            </div>

            <div class="flex flex-col gap-3 lg:col-span-5">
              <div class="rounded-md border border-border bg-toolbar/50 p-3">
                <div class="mb-2 text-xs font-medium text-fg">当前点位录入（至少 {{ MIN_PLANAR_CALIBRATION_POINTS }} 点，已采 {{ points.length }} 点）</div>
                <div class="grid grid-cols-2 gap-2">
                  <input v-model="pixelXInput" type="number" step="0.1" placeholder="像素 X" :class="INPUT_CLS" data-testid="planar-input-px" />
                  <input v-model="pixelYInput" type="number" step="0.1" placeholder="像素 Y" :class="INPUT_CLS" data-testid="planar-input-py" />
                  <input v-model="physicalXInput" type="number" step="0.001" placeholder="物理 X (mm)" :class="INPUT_CLS" data-testid="planar-input-hx" />
                  <input v-model="physicalYInput" type="number" step="0.001" placeholder="物理 Y (mm)" :class="INPUT_CLS" data-testid="planar-input-hy" />
                </div>
                <div class="mt-2.5 flex items-center gap-2">
                  <UiButton variant="primary" size="xs" :disabled="!canAddPoint" data-testid="planar-btn-add-point" @click="addPoint">添加标定点</UiButton>
                  <UiButton variant="ghost" size="xs" :disabled="points.length === 0" data-testid="planar-btn-clear-points" @click="clearPoints">清空全部</UiButton>
                </div>
              </div>

              <div class="max-h-[190px] overflow-y-auto rounded-md border border-border">
                <table class="w-full border-collapse text-left text-[13px]">
                  <thead>
                    <tr class="border-b border-border bg-toolbar text-fg-muted">
                      <th class="px-2 py-1.5">#</th><th class="px-2 py-1.5">像素 (X, Y)</th><th class="px-2 py-1.5">物理 (mm)</th><th class="w-8 px-2 py-1.5 text-right">删</th>
                    </tr>
                  </thead>
                  <tbody class="divide-y divide-border/70 font-mono tabular-nums">
                    <tr v-if="points.length === 0"><td colspan="4" class="px-2 py-4 text-center font-sans text-fg-subtle">尚未添加标定点</td></tr>
                    <tr v-for="(pt, idx) in points" :key="idx" :data-testid="`planar-point-row-${idx}`">
                      <td class="px-2 py-1.5 text-fg-muted">{{ idx + 1 }}</td>
                      <td class="px-2 py-1.5 text-fg">({{ pt.pixelX }}, {{ pt.pixelY }})</td>
                      <td class="px-2 py-1.5 text-fg">({{ pt.physicalX }}, {{ pt.physicalY }})</td>
                      <td class="px-2 py-1.5 text-right">
                        <button type="button" class="inline-flex size-5 items-center justify-center rounded text-fg-muted hover:bg-ng-soft hover:text-ng cursor-pointer" :data-testid="`planar-btn-del-${idx}`" @click="removePoint(idx)"><Trash2 class="size-3" /></button>
                      </td>
                    </tr>
                  </tbody>
                </table>
              </div>
            </div>
          </div>

          <!-- Step 2: 求解与验收 -->
          <div v-else-if="step === 2" class="flex flex-col gap-3" data-testid="planar-step-2">
            <div class="flex flex-wrap items-center justify-between gap-2 rounded-md border border-border bg-toolbar/50 px-3.5 py-2.5 text-xs">
              <span class="text-fg-muted">
                已采集 <strong class="font-mono text-fg">{{ points.length }}</strong> 点；验收门槛：点数 ≥ {{ PLANAR_ACCEPTANCE_THRESHOLDS.minPoints }}，RMSE ≤ {{ PLANAR_ACCEPTANCE_THRESHOLDS.maxRmseMm }} mm，单轴均差 ≤ {{ PLANAR_ACCEPTANCE_THRESHOLDS.maxAxisMeanErrorMm }} mm
              </span>
              <UiButton variant="primary" size="sm" :disabled="!hostAvailable || solving || points.length < MIN_PLANAR_CALIBRATION_POINTS" data-testid="planar-btn-solve" @click="runSolve">
                <Loader2 v-if="solving" class="size-3.5 animate-spin" /><Play v-else class="size-3.5" />
                <span>{{ solving ? '求解中...' : solveResult ? '重新求解' : '执行最小二乘求解' }}</span>
              </UiButton>
            </div>

            <div v-if="solveResult?.success" class="flex flex-col gap-3 rounded-md border border-border bg-toolbar/30 p-3.5" data-testid="planar-solve-result">
              <div class="flex flex-wrap items-center justify-between gap-2">
                <span class="text-xs font-semibold text-fg">求解结果与达标验收</span>
                <span class="inline-flex items-center gap-1 rounded border px-2 py-0.5 text-xs font-medium" :class="solveResult.accepted ? 'border-ok/35 bg-ok-soft text-ok-soft-fg' : 'border-ng/35 bg-ng-soft text-ng-soft-fg'" data-testid="planar-acceptance-badge">
                  <CheckCircle2 v-if="solveResult.accepted" class="size-3" /><AlertTriangle v-else class="size-3" />
                  <span>{{ solveResult.accepted ? '达标通过' : '未达验收门槛' }}</span>
                </span>
              </div>
              <div class="grid grid-cols-2 gap-2.5 sm:grid-cols-4 font-mono text-xs tabular-nums">
                <div class="rounded border border-border bg-surface p-2.5"><div class="font-sans text-xs text-fg-subtle">Origin X / Y (mm)</div><div class="mt-1 font-semibold text-fg" data-testid="planar-metric-origin">{{ solveResult.originX.toFixed(3) }} / {{ solveResult.originY.toFixed(3) }}</div></div>
                <div class="rounded border border-border bg-surface p-2.5"><div class="font-sans text-xs text-fg-subtle">Scale X / Y (mm/px)</div><div class="mt-1 font-semibold text-fg" data-testid="planar-metric-scale">{{ solveResult.scaleX.toFixed(6) }} / {{ solveResult.scaleY.toFixed(6) }}</div></div>
                <div class="rounded border border-border bg-surface p-2.5"><div class="font-sans text-xs text-fg-subtle">RMSE (≤ 0.15 mm)</div><div class="mt-1 font-semibold" :class="acceptance?.rmseOk ? 'text-ok-soft-fg' : 'text-ng'" data-testid="planar-metric-rmse">{{ solveResult.rmse.toFixed(4) }} mm</div></div>
                <div class="rounded border border-border bg-surface p-2.5"><div class="font-sans text-xs text-fg-subtle">MeanErr X / Y · 点数</div><div class="mt-1 font-semibold" :class="acceptance?.meanErrorXOk && acceptance?.meanErrorYOk && acceptance?.pointCountOk ? 'text-ok-soft-fg' : 'text-ng'" data-testid="planar-metric-mean-count">{{ solveResult.meanErrorX.toFixed(4) }} / {{ solveResult.meanErrorY.toFixed(4) }} · {{ solveResult.pointCount }}点</div></div>
              </div>
              <div class="text-xs text-fg-muted" data-testid="planar-solve-hint">
                <span v-if="!solveResult.accepted">未达标原因：{{ acceptance?.reasons.join('；') || solveResult.message }}</span>
                <span v-else-if="solveResult.canFormalSave">已生成服务端解算凭据，可进入下一步正式保存工程标定资产。</span>
                <span v-else>当前未打开工程，仅支持求解预览，无法生成工程保存凭据。</span>
              </div>
            </div>
          </div>

          <!-- Step 3: 保存工程资产 -->
          <div v-else class="flex flex-col gap-3" data-testid="planar-step-3">
            <div class="grid gap-1.5">
              <label for="planar-asset-id-input" class="text-xs font-medium text-fg-muted">工程标定资产 ID</label>
              <div class="flex items-center gap-2">
                <input id="planar-asset-id-input" v-model="assetId" type="text" autocomplete="off" :disabled="!projectId || saving" :class="INPUT_CLS" data-testid="planar-input-asset-id" />
                <UiButton v-if="needsResolveInStep3" variant="secondary" size="sm" :disabled="solving" data-testid="planar-btn-resolve-for-asset" @click="runSolve">
                  <Loader2 v-if="solving" class="size-3.5 animate-spin" />
                  <span>{{ solving ? '求解中...' : assetIdMismatch ? '按新 ID 重新求解' : '重新求解' }}</span>
                </UiButton>
              </div>
            </div>
            <div class="rounded-md border px-3 py-2 text-xs" :class="formalSaveBlockReason ? 'border-warn/30 bg-warn-soft text-warn-soft-fg' : 'border-ok/30 bg-ok-soft/60 text-ok-soft-fg'" data-testid="planar-save-context-hint">
              {{ formalSaveBlockReason || `将正式保存至工程「${projectName || projectId}」（修订号 #${persistenceRevision}），仅写入工程标定资产，不修改算子参数、不导出磁盘文件。` }}
            </div>
            <div v-if="saveError" role="alert" data-testid="planar-save-error" class="flex items-start gap-2 rounded-md border px-3 py-2 text-xs" :class="saveConflict ? 'border-warn/40 bg-warn-soft text-warn-soft-fg' : 'border-ng/30 bg-ng-soft text-ng-soft-fg'">
              <AlertTriangle v-if="saveConflict" class="mt-0.5 size-3.5 shrink-0" /><AlertCircle v-else class="mt-0.5 size-3.5 shrink-0" />
              <span>{{ saveError }}</span>
            </div>
          </div>
        </div>

        <div class="flex shrink-0 items-center justify-between gap-2 border-t border-border bg-toolbar/40 px-5 py-3">
          <UiButton variant="secondary" size="sm" :disabled="step === 1 || solving || saving" data-testid="planar-btn-prev" @click="step = (step - 1) as WizardStep">上一步</UiButton>
          <div class="flex items-center gap-2">
            <UiButton variant="ghost" size="sm" :disabled="solving || saving" @click="handleOpenChange(false)">关闭</UiButton>
            <UiButton v-if="step < 3" variant="primary" size="sm" :disabled="step === 1 ? points.length < MIN_PLANAR_CALIBRATION_POINTS : !solveResult?.accepted" data-testid="planar-btn-next" @click="step = (step + 1) as WizardStep">下一步</UiButton>
            <UiButton v-else variant="primary" size="sm" :disabled="!canFormalSaveNow" data-testid="planar-btn-save" @click="runFormalSave">
              <Loader2 v-if="saving" class="size-3.5 animate-spin" /><Save v-else class="size-3.5" />
              <span>{{ saving ? '保存中...' : '正式保存工程资产' }}</span>
            </UiButton>
          </div>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
