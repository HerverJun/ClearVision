<script setup lang="ts">
import { nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { ImageOff, Loader2, Maximize2, RotateCcw } from 'lucide-vue-next';
import ImageCanvas, { type ImageCanvasOverlayItem, type RoiOverlayChangePhase } from '@/engine/core/canvas/imageCanvas.js';
import {
  hitTestPointSequencePoint, type PointSequencePoint, type RoiGeometry, type RoiImageBounds,
} from '@/engine/features/flow-editor/roiGeometry.mjs';
import {
  applyPointSequenceCommit, buildMappedPointSequence, clampImageCoordinate,
} from '@/lib/npointCalibrationModel';
import type { NPointSample } from '@/types/npointCalibration';

const RESULT_OVERLAY_GROUP = 'calibration-draft-result';

const props = withDefaults(
  defineProps<{
    imageSrc: string | null;
    samples: NPointSample[];
    selectedSampleId?: string | null;
    active?: boolean;
    readOnly?: boolean;
  }>(),
  { selectedSampleId: null, active: true, readOnly: false }
);

const emit = defineEmits<{
  'pick-point': [point: { pixelX: number; pixelY: number }];
  'sync-samples': [payload: { samples: NPointSample[]; selectedSampleId?: string | null }];
  'select-sample': [sampleId: string | null];
  'bounds-change': [bounds: RoiImageBounds | null];
}>();

const canvasId = `npoint-stage-canvas-${Math.random().toString(36).slice(2, 10)}`;
const loadingImage = ref(false);
const imageError = ref('');
const imageBounds = ref<RoiImageBounds | null>(null);
const zoomPercent = ref(100);

let imageCanvas: ImageCanvas | null = null;
let mountRafId: number | null = null;
let clickHandler: ((event: MouseEvent) => void) | null = null;
let canvasSessionGen = 0;
let suppressNextClick = false;
let suppressClickTimer: number | null = null;
let mappedIndices: number[] = [];
let syncedPoints: PointSequencePoint[] = [];

function clearSuppressClickTimer(): void {
  if (suppressClickTimer !== null) {
    window.clearTimeout(suppressClickTimer);
    suppressClickTimer = null;
  }
}

function disposeCanvas(): void {
  canvasSessionGen += 1;
  clearSuppressClickTimer();
  suppressNextClick = false;
  if (mountRafId !== null) { cancelAnimationFrame(mountRafId); mountRafId = null; }
  if (clickHandler && imageCanvas?.canvas) imageCanvas.canvas.removeEventListener('click', clickHandler);
  clickHandler = null;
  imageCanvas?.clearOverlayGroup(RESULT_OVERLAY_GROUP);
  imageCanvas?.destroy();
  imageCanvas = null;
  loadingImage.value = false;
}

function buildResultOverlays(): ImageCanvasOverlayItem[] {
  const overlays: ImageCanvasOverlayItem[] = [];
  props.samples.forEach((sample, index) => {
    const rx = sample.reprojectionX;
    const ry = sample.reprojectionY;
    if (rx === null || rx === undefined || ry === null || ry === undefined || !Number.isFinite(rx) || !Number.isFinite(ry)) return;
    const isOutlier = sample.inlier === false;
    overlays.push({
      id: `calibration-reprojection:${sample.sampleId}`, type: 'point', x: rx, y: ry, width: 1, height: 1, radius: 3,
      color: isOutlier ? '#ef4444' : '#2563eb',
      fillColor: isOutlier ? 'rgba(239,68,68,0.72)' : 'rgba(37,99,235,0.72)',
      fill: true, selectable: false, zOrder: 300 + index,
    });
    if (sample.pixelX !== null && sample.pixelY !== null && Number.isFinite(sample.pixelX) && Number.isFinite(sample.pixelY)) {
      overlays.push({
        id: `calibration-error-vector:${sample.sampleId}`, type: 'polyline', x: 0, y: 0, width: 1, height: 1,
        points: [{ x: sample.pixelX, y: sample.pixelY }, { x: rx, y: ry }],
        color: isOutlier ? '#dc2626' : '#0ea5e9', lineWidth: 1, selectable: false, zOrder: 260 + index,
      });
    }
  });
  return overlays;
}

function syncOverlays(): void {
  if (!imageCanvas) return;
  const mapped = buildMappedPointSequence(props.samples);
  mappedIndices = mapped.mappedIndices;
  syncedPoints = mapped.geometry.points.map((pt) => ({ ...pt }));
  imageCanvas.setEditableGeometry(mapped.geometry, { resetDraft: false, color: '#16a34a', fill: false });
  const primary = imageCanvas.getPrimaryEditableOverlay();
  if (primary) {
    const selectedRow = props.samples.findIndex((s) => s.sampleId === props.selectedSampleId);
    primary.selectedPointIndex = selectedRow >= 0 ? mappedIndices.indexOf(selectedRow) : -1;
  }
  const overlays = buildResultOverlays();
  if (overlays.length > 0) imageCanvas.setOverlayGroup(RESULT_OVERLAY_GROUP, overlays);
  else imageCanvas.clearOverlayGroup(RESULT_OVERLAY_GROUP);
}

function readSelectedMappedIndex(): number | null {
  const raw = Number(imageCanvas?.getPrimaryEditableOverlay()?.selectedPointIndex);
  return Number.isInteger(raw) && raw >= 0 ? raw : null;
}

function handleOverlayChanged(geometry: RoiGeometry | null, phase: RoiOverlayChangePhase): void {
  if (phase !== 'commit' || !geometry || geometry.kind !== 'pointSequence') return;
  const selectedMapped = readSelectedMappedIndex();
  const committed = applyPointSequenceCommit(props.samples, mappedIndices, syncedPoints, geometry.points, selectedMapped);
  if (!committed.changed) {
    if (selectedMapped !== null) {
      const rowIdx = mappedIndices[selectedMapped];
      if (rowIdx !== undefined && props.samples[rowIdx]) emit('select-sample', props.samples[rowIdx].sampleId);
    }
    return;
  }
  suppressNextClick = true;
  clearSuppressClickTimer();
  suppressClickTimer = window.setTimeout(() => {
    suppressClickTimer = null;
    suppressNextClick = false;
  }, 0);
  if (props.readOnly) { syncOverlays(); return; }
  emit('sync-samples', { samples: committed.samples, selectedSampleId: committed.selectedSampleId });
}

function handleCanvasClick(event: MouseEvent): void {
  if (suppressNextClick) { suppressNextClick = false; return; }
  if (!imageCanvas?.image || event.defaultPrevented) return;
  const point = imageCanvas.getImagePointFromEvent(event);
  const hit = hitTestPointSequencePoint(
    point, { kind: 'pointSequence', points: syncedPoints },
    { scale: imageCanvas.scale, offset: imageCanvas.offset }, imageCanvas.handleSize
  );
  if (hit) {
    const mappedIdx = Number(hit.split(':')[1]);
    const rowIdx = Number.isInteger(mappedIdx) ? mappedIndices[mappedIdx] : undefined;
    if (rowIdx !== undefined && props.samples[rowIdx]) emit('select-sample', props.samples[rowIdx].sampleId);
    return;
  }
  if (!props.readOnly) emit('pick-point', clampImageCoordinate(point.x, point.y, imageBounds.value));
}

async function mountCanvasSession(): Promise<void> {
  disposeCanvas();
  imageError.value = '';
  imageBounds.value = null;
  emit('bounds-change', null);
  if (!props.active || !props.imageSrc) return;

  const src = props.imageSrc;
  const sessionGen = ++canvasSessionGen;
  await nextTick();
  if (sessionGen !== canvasSessionGen || !props.active) return;

  await new Promise<void>((resolve) => {
    mountRafId = requestAnimationFrame(() => { mountRafId = null; resolve(); });
  });
  if (sessionGen !== canvasSessionGen || !props.active || !document.getElementById(canvasId)) return;

  imageCanvas = new ImageCanvas(canvasId, {
    interactionMode: 'roi-rect',
    stageTone: 'theme',
    showLegacyInfoOverlay: false,
    onOverlayChanged: handleOverlayChanged,
    onViewStateChange: (state) => {
      zoomPercent.value = Math.max(1, Math.round((state.scale || 1) * 100));
    },
  });
  clickHandler = handleCanvasClick;
  imageCanvas.canvas?.addEventListener('click', clickHandler);

  loadingImage.value = true;
  try {
    await imageCanvas.loadImage(src);
    if (sessionGen !== canvasSessionGen || !imageCanvas) return;
    imageBounds.value = imageCanvas.getImageBounds();
    emit('bounds-change', imageBounds.value);
    imageCanvas.resize();
    syncOverlays();
    imageCanvas.fitToWindow();
  } catch {
    if (sessionGen === canvasSessionGen) imageError.value = '标定底图加载失败，请重新点击预览或更换图像';
  } finally {
    if (sessionGen === canvasSessionGen) loadingImage.value = false;
  }
}

watch(() => [props.active, props.imageSrc] as const, () => { void mountCanvasSession(); });
watch(() => [props.samples, props.selectedSampleId] as const, () => syncOverlays(), { deep: true });
onMounted(() => { if (props.active && props.imageSrc) void mountCanvasSession(); });
onBeforeUnmount(() => disposeCanvas());
</script>

<template>
  <div class="flex h-full min-h-0 flex-col overflow-hidden rounded-xl border border-[var(--cv-hairline)] bg-stage-bg">
    <div class="flex h-10 shrink-0 items-center justify-between gap-2 border-b border-[var(--cv-hairline)] bg-stage-chrome px-3 text-xs text-fg">
      <div class="flex items-center gap-2 min-w-0">
        <span class="font-medium tracking-tight text-fg">标定图像画布</span>
        <span v-if="imageBounds" class="rounded bg-toolbar px-1.5 py-0.5 font-mono text-[11px] tabular-nums text-fg-muted">
          {{ imageBounds.width }} × {{ imageBounds.height }}
        </span>
      </div>
      <div class="flex shrink-0 items-center gap-1">
        <span v-if="imageBounds" class="mr-1 rounded bg-toolbar px-1.5 py-0.5 font-mono text-[11px] tabular-nums text-fg-muted" data-testid="npoint-zoom-label">
          {{ zoomPercent }}%
        </span>
        <button
          type="button"
          :disabled="!imageSrc"
          data-testid="btn-npoint-fit"
          class="inline-flex h-6.5 items-center gap-1 rounded-md border border-[var(--cv-hairline-strong)] bg-surface px-2 text-xs text-fg-muted hover:bg-surface-2 hover:text-fg disabled:opacity-35 transition-colors cursor-pointer"
          @click="imageCanvas?.fitToWindow()"
        >
          <Maximize2 class="size-3" /><span>适应</span>
        </button>
        <button
          type="button"
          :disabled="!imageSrc"
          data-testid="btn-npoint-actual"
          class="inline-flex h-6.5 items-center rounded-md border border-[var(--cv-hairline-strong)] bg-surface px-2 text-xs text-fg-muted hover:bg-surface-2 hover:text-fg disabled:opacity-35 transition-colors cursor-pointer"
          @click="imageCanvas?.actualSize()"
        >
          1:1
        </button>
        <button
          type="button"
          :disabled="!imageSrc"
          data-testid="btn-npoint-reset-view"
          class="inline-flex h-6.5 items-center gap-1 rounded-md border border-[var(--cv-hairline-strong)] bg-surface px-2 text-xs text-fg-muted hover:bg-surface-2 hover:text-fg disabled:opacity-35 transition-colors cursor-pointer"
          @click="imageCanvas?.resetView()"
        >
          <RotateCcw class="size-3" /><span>重置</span>
        </button>
      </div>
    </div>

    <div class="relative flex-1 min-h-[260px] w-full overflow-hidden bg-stage-bg" data-testid="npoint-canvas-stage">
      <canvas v-if="imageSrc" :id="canvasId" class="block h-full w-full" data-testid="npoint-stage-canvas" />
      <div v-if="!imageSrc" class="flex h-full w-full flex-col items-center justify-center gap-2 px-6 text-center text-fg-muted" data-testid="npoint-canvas-empty">
        <ImageOff class="size-7 text-fg-subtle" />
        <p class="text-xs font-medium">请先运行节点预览或导入测试图像作为标定底图</p>
      </div>
      <div v-else-if="loadingImage" class="absolute inset-0 flex items-center justify-center gap-2 bg-stage-bg/80 text-xs text-fg-muted">
        <Loader2 class="size-4 animate-spin text-action" /><span>正在加载底图...</span>
      </div>
      <div v-else-if="imageError" class="absolute inset-0 flex flex-col items-center justify-center gap-2 bg-stage-bg/90 px-6 text-center text-xs text-ng-soft-fg">
        <ImageOff class="size-6 text-ng" /><span>{{ imageError }}</span>
      </div>
    </div>

    <div class="shrink-0 border-t border-[var(--cv-hairline)] bg-stage-chrome px-3 py-1.5 text-[11px] text-fg-subtle">
      左键采集像素点 · 拖拽绿点微调 · 蓝/红向量表示重投影误差 · 右键平移 · 滚轮缩放
    </div>
  </div>
</template>
