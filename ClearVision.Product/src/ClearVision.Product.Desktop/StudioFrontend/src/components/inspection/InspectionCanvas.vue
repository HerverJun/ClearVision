<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { Maximize2, ZoomIn, ZoomOut, RotateCcw, Loader2, ImageOff } from 'lucide-vue-next';
import ImageCanvas from '@/engine/core/canvas/imageCanvas.js';
import {
  formatPixelProbeStatus,
  mapPointToImagePixel,
  PIXEL_PROBE_DEFAULT_MESSAGE,
  PIXEL_PROBE_LOADING_MESSAGE,
  PIXEL_PROBE_NO_IMAGE_MESSAGE,
  PIXEL_PROBE_OUTSIDE_MESSAGE,
  PIXEL_PROBE_UNREADABLE_MESSAGE,
} from '@/engine/features/flow-editor/imagePixelProbe.mjs';

const props = withDefaults(
  defineProps<{
    imageUrl: string | null;
    loading?: boolean;
    error?: string | null;
    outcomeLabel?: string | null;
    outcomeTone?: string | null;
    resultKey?: string | null;
  }>(),
  {
    loading: false,
    error: null,
    outcomeLabel: null,
    outcomeTone: null,
    resultKey: null,
  }
);

const canvasId = `inspection-image-canvas-${Math.random().toString(36).slice(2, 10)}`;
const stageRef = ref<HTMLDivElement | null>(null);
const probeText = ref(PIXEL_PROBE_NO_IMAGE_MESSAGE);
const imageSize = ref<{ width: number; height: number } | null>(null);
const zoomPercent = ref<number>(100);
const canvasLoadError = ref<string | null>(null);
const verdictPulseActive = ref(false);
const stageNgPulseActive = ref(false);

const PULSE_MIN_INTERVAL_MS = 450;
let lastPulseAt = 0;
let verdictPulseTimer: number | null = null;
let stageNgPulseTimer: number | null = null;

function clearPulseTimers(): void {
  if (verdictPulseTimer !== null) {
    window.clearTimeout(verdictPulseTimer);
    verdictPulseTimer = null;
  }
  if (stageNgPulseTimer !== null) {
    window.clearTimeout(stageNgPulseTimer);
    stageNgPulseTimer = null;
  }
}

let imageCanvas: ImageCanvas | null = null;
let stageResizeObserver: ResizeObserver | null = null;
let sampleCtx: CanvasRenderingContext2D | null = null;
let loadGeneration = 0;

const displayError = computed(() => props.error || canvasLoadError.value);

const outcomeBadgeClass = computed(() => {
  switch (props.outcomeTone) {
    case 'ok':
      return 'bg-ok/25 text-stage-ok border-transparent';
    case 'ng':
    case 'error':
    case 'invalid':
      return 'bg-ng/25 text-stage-ng border-transparent';
    case 'warning':
      return 'bg-warn/25 text-stage-warn border-transparent';
    default:
      return 'bg-white/10 text-slate-300 border-transparent';
  }
});

function clearSampleCache(): void {
  sampleCtx = null;
}

function buildSampleCache(img: HTMLImageElement): void {
  clearSampleCache();
  const width = img.naturalWidth || img.width;
  const height = img.naturalHeight || img.height;
  if (!width || !height || typeof document === 'undefined') return;
  const canvas = document.createElement('canvas');
  canvas.width = width;
  canvas.height = height;
  const ctx = canvas.getContext('2d', { willReadFrequently: true }) || canvas.getContext('2d');
  if (!ctx) return;
  try {
    ctx.drawImage(img, 0, 0, width, height);
    sampleCtx = ctx;
  } catch {
    clearSampleCache();
  }
}

function syncZoomPercent(): void {
  const scale = imageCanvas?.getViewState().scale ?? 1;
  zoomPercent.value = Math.max(1, Math.round(scale * 100));
}

async function applyImageUrl(url: string | null): Promise<void> {
  const gen = ++loadGeneration;
  canvasLoadError.value = null;
  clearSampleCache();

  if (!url) {
    imageCanvas?.clear();
    imageSize.value = null;
    zoomPercent.value = 100;
    probeText.value = PIXEL_PROBE_NO_IMAGE_MESSAGE;
    return;
  }

  if (!imageCanvas) return;
  probeText.value = PIXEL_PROBE_LOADING_MESSAGE;
  try {
    const loaded = await imageCanvas.loadImage(url);
    if (gen !== loadGeneration || !imageCanvas) return;
    if (loaded && loaded.naturalWidth > 0 && loaded.naturalHeight > 0) {
      imageSize.value = { width: loaded.naturalWidth, height: loaded.naturalHeight };
      buildSampleCache(loaded);
      imageCanvas.fitToScreen();
      syncZoomPercent();
      probeText.value = PIXEL_PROBE_DEFAULT_MESSAGE;
    } else {
      imageSize.value = null;
      probeText.value = PIXEL_PROBE_NO_IMAGE_MESSAGE;
    }
  } catch {
    if (gen !== loadGeneration) return;
    imageSize.value = null;
    canvasLoadError.value = '图像解码失败，请重新触发检测';
    probeText.value = PIXEL_PROBE_UNREADABLE_MESSAGE;
  }
}

function handleZoomBy(factor: number): void {
  if (!imageCanvas || !imageSize.value) return;
  const state = imageCanvas.getViewState();
  const nextScale = Math.min(10, Math.max(0.1, state.scale * factor));
  const stage = stageRef.value;
  if (stage) {
    const cx = stage.clientWidth / 2;
    const cy = stage.clientHeight / 2;
    const imgX = (cx - state.offset.x) / state.scale;
    const imgY = (cy - state.offset.y) / state.scale;
    imageCanvas.setViewState({
      scale: nextScale,
      offset: { x: cx - imgX * nextScale, y: cy - imgY * nextScale },
    });
  } else {
    imageCanvas.setViewState({ scale: nextScale, offset: state.offset });
  }
  syncZoomPercent();
}

function handleFitToScreen(): void {
  if (!imageCanvas || !imageSize.value) return;
  imageCanvas.fitToScreen();
  syncZoomPercent();
}

function handleActualSize(): void {
  if (!imageCanvas || !imageSize.value) return;
  imageCanvas.actualSize();
  syncZoomPercent();
}

function handlePointerMove(event: MouseEvent): void {
  if (!imageCanvas || !imageSize.value) {
    probeText.value = props.loading ? PIXEL_PROBE_LOADING_MESSAGE : PIXEL_PROBE_NO_IMAGE_MESSAGE;
    return;
  }
  const rect = imageCanvas.canvas.getBoundingClientRect();
  const viewState = imageCanvas.getViewState();
  syncZoomPercent();

  const mapped = mapPointToImagePixel({
    clientX: event.clientX,
    clientY: event.clientY,
    naturalWidth: imageSize.value.width,
    naturalHeight: imageSize.value.height,
    elementRect: {
      left: rect.left + viewState.offset.x,
      top: rect.top + viewState.offset.y,
      width: imageSize.value.width * viewState.scale,
      height: imageSize.value.height * viewState.scale,
    },
  });

  if (!mapped.inside || mapped.x === undefined || mapped.y === undefined) {
    probeText.value = PIXEL_PROBE_OUTSIDE_MESSAGE;
    return;
  }

  if (!sampleCtx) {
    probeText.value = PIXEL_PROBE_UNREADABLE_MESSAGE;
    return;
  }

  try {
    const pixel = sampleCtx.getImageData(mapped.x, mapped.y, 1, 1);
    probeText.value = formatPixelProbeStatus({
      x: mapped.x,
      y: mapped.y,
      width: imageSize.value.width,
      height: imageSize.value.height,
      rgba: pixel.data,
      scale: viewState.scale,
    });
  } catch {
    probeText.value = PIXEL_PROBE_UNREADABLE_MESSAGE;
  }
}

function handlePointerLeave(): void {
  probeText.value = imageSize.value ? PIXEL_PROBE_DEFAULT_MESSAGE : PIXEL_PROBE_NO_IMAGE_MESSAGE;
}

onMounted(async () => {
  await nextTick();
  const el = document.getElementById(canvasId);
  if (!el) return;
  imageCanvas = new ImageCanvas(canvasId, {
    interactionMode: 'legacy',
    stageTone: 'darkroom',
    showLegacyInfoOverlay: false,
    onViewStateChange: () => syncZoomPercent(),
  });
  if (typeof ResizeObserver !== 'undefined' && stageRef.value) {
    stageResizeObserver = new ResizeObserver(() => {
      imageCanvas?.resize();
      syncZoomPercent();
    });
    stageResizeObserver.observe(stageRef.value);
  }
  if (props.imageUrl) {
    void applyImageUrl(props.imageUrl);
  }
});

watch(
  () => props.imageUrl,
  (nextUrl) => {
    void applyImageUrl(nextUrl);
  }
);

watch(
  () => props.resultKey,
  (nextKey, prevKey) => {
    if (!nextKey) {
      clearPulseTimers();
      verdictPulseActive.value = false;
      stageNgPulseActive.value = false;
      return;
    }
    if (nextKey === prevKey) return;
    const now = Date.now();
    if (now - lastPulseAt < PULSE_MIN_INTERVAL_MS) return;
    lastPulseAt = now;
    clearPulseTimers();

    verdictPulseActive.value = true;
    verdictPulseTimer = window.setTimeout(() => {
      verdictPulseActive.value = false;
      verdictPulseTimer = null;
    }, 240);

    if (props.outcomeTone === 'ng' || props.outcomeTone === 'error' || props.outcomeTone === 'invalid') {
      stageNgPulseActive.value = true;
      stageNgPulseTimer = window.setTimeout(() => {
        stageNgPulseActive.value = false;
        stageNgPulseTimer = null;
      }, 380);
    } else {
      stageNgPulseActive.value = false;
    }
  }
);

onBeforeUnmount(() => {
  clearPulseTimers();
  loadGeneration += 1;
  stageResizeObserver?.disconnect();
  stageResizeObserver = null;
  imageCanvas?.destroy();
  imageCanvas = null;
  clearSampleCache();
});
</script>

<template>
  <section
    class="flex h-full min-h-0 min-w-0 flex-col overflow-hidden rounded-lg border border-border bg-stage-bg"
    data-testid="inspection-canvas-panel"
  >
    <!-- Top Canvas Toolbar -->
    <div class="flex h-10 shrink-0 items-center justify-between gap-2 border-b border-white/[0.07] bg-stage-chrome px-4 text-xs text-slate-200">
      <div class="flex items-center gap-2 min-w-0">
        <span class="font-medium tracking-tight text-slate-100">检测图像</span>
        <span
          v-if="outcomeLabel"
          class="inline-flex items-center rounded-full border px-2.5 py-0.5 text-[11px] font-semibold"
          :class="[outcomeBadgeClass, verdictPulseActive && 'cv-verdict-pop']"
          data-testid="canvas-outcome-badge"
        >
          {{ outcomeLabel }}
        </span>
        <span v-if="imageSize" class="rounded-full bg-white/[0.07] px-2 py-0.5 font-mono text-[11px] tabular-nums text-slate-300">
          {{ imageSize.width }} × {{ imageSize.height }}
        </span>
      </div>

      <div class="flex items-center gap-2 shrink-0">
        <span class="rounded-full bg-white/[0.07] px-2 py-0.5 font-mono text-[11px] tabular-nums text-slate-300" data-testid="canvas-zoom-label">
          {{ zoomPercent }}%
        </span>
        <div class="inline-flex items-center gap-0.5 rounded-full border border-white/[0.08] bg-white/[0.07] p-0.5">
          <button
            type="button"
            :disabled="!imageSize"
            title="缩小"
            data-testid="btn-canvas-zoom-out"
            class="inline-flex size-6.5 items-center justify-center rounded-full text-slate-300 hover:bg-white/12 hover:text-white disabled:opacity-35 transition-colors cursor-pointer"
            @click="handleZoomBy(0.8)"
          >
            <ZoomOut class="size-3.5" />
          </button>
          <button
            type="button"
            :disabled="!imageSize"
            title="放大"
            data-testid="btn-canvas-zoom-in"
            class="inline-flex size-6.5 items-center justify-center rounded-full text-slate-300 hover:bg-white/12 hover:text-white disabled:opacity-35 transition-colors cursor-pointer"
            @click="handleZoomBy(1.25)"
          >
            <ZoomIn class="size-3.5" />
          </button>
          <button
            type="button"
            :disabled="!imageSize"
            title="适应窗口"
            data-testid="btn-canvas-fit"
            class="inline-flex h-6.5 items-center gap-1 rounded-full px-2.5 text-xs text-slate-300 hover:bg-white/12 hover:text-white disabled:opacity-35 transition-colors cursor-pointer"
            @click="handleFitToScreen"
          >
            <Maximize2 class="size-3" /><span>适应</span>
          </button>
          <button
            type="button"
            :disabled="!imageSize"
            title="1:1 原始大小"
            data-testid="btn-canvas-actual"
            class="inline-flex h-6.5 items-center gap-1 rounded-full px-2.5 text-xs text-slate-300 hover:bg-white/12 hover:text-white disabled:opacity-35 transition-colors cursor-pointer"
            @click="handleActualSize"
          >
            <RotateCcw class="size-3" /><span>1:1</span>
          </button>
        </div>
      </div>
    </div>

    <!-- ImageCanvas Stage -->
    <div
      ref="stageRef"
      class="relative flex-1 min-h-[240px] w-full overflow-hidden bg-stage-bg"
      data-testid="inspection-canvas-stage"
      @mousemove="handlePointerMove"
      @mouseleave="handlePointerLeave"
      @wheel="syncZoomPercent"
    >
      <canvas :id="canvasId" class="block h-full w-full" data-testid="inspection-image-canvas" />

      <div
        v-if="stageNgPulseActive"
        class="cv-stage-ng-pulse pointer-events-none absolute inset-0 z-10"
        data-testid="canvas-ng-pulse"
      />

      <div
        v-if="loading"
        class="pointer-events-none absolute inset-0 flex items-center justify-center gap-2 bg-stage-canvas/70 text-xs text-slate-200"
      >
        <Loader2 class="size-4 animate-spin text-action" />
        <span>正在加载检测图像...</span>
      </div>

      <div
        v-else-if="displayError"
        class="pointer-events-none absolute inset-0 flex flex-col items-center justify-center gap-2 bg-stage-canvas/85 px-6 text-center text-xs text-stage-ng"
        data-testid="inspection-canvas-error"
      >
        <ImageOff class="size-6" />
        <span>{{ displayError }}</span>
      </div>

      <div
        v-else-if="!imageUrl"
        class="pointer-events-none absolute inset-0 flex flex-col items-center justify-center gap-2 px-6 text-center text-xs text-slate-400"
        style="background-image: radial-gradient(circle, rgba(145, 189, 213, 0.14) 1px, transparent 1px); background-size: 28px 28px;"
        data-testid="inspection-canvas-empty"
      >
        <span aria-hidden="true" class="relative mb-1 block size-10">
          <span class="absolute top-1/2 left-0 h-px w-full -translate-y-1/2 bg-slate-500/35" />
          <span class="absolute top-0 left-1/2 h-full w-px -translate-x-1/2 bg-slate-500/35" />
          <span class="absolute top-1/2 left-1/2 size-3 -translate-x-1/2 -translate-y-1/2 rounded-full border border-info/45" />
        </span>
        <span class="text-slate-300/90">暂无检测图像</span>
        <span class="text-[11px] text-slate-500">请先选择工程，点击「单次运行」「选图运行」或启动「连续运行」</span>
      </div>
    </div>

    <!-- Bottom Pixel Probe Bar -->
    <div
      class="flex min-h-[30px] shrink-0 items-center justify-between gap-2 border-t border-white/[0.07] bg-stage-chrome px-4 py-1 font-mono text-[11px] tabular-nums text-slate-300"
      data-testid="inspection-pixel-probe"
    >
      <span class="truncate" :title="probeText">{{ probeText }}</span>
      <span class="hidden sm:inline shrink-0 text-xs text-slate-500">滚轮缩放 · 拖拽平移 · 双击复原</span>
    </div>
  </section>
</template>
