<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { Maximize2, ZoomIn, ZoomOut, RotateCcw, Loader2, ImageOff, PanelRight, CheckCircle2, XCircle, Activity } from 'lucide-vue-next';
import ImageCanvas from '@/engine/core/canvas/imageCanvas.js';
import type { CanonicalStatistics } from '@/engine/features/inspection/canonicalOutcome.mjs';
import type { InspectionResultRecord } from '@/types/inspection';
import { formatDurationMs } from '@/lib/utils';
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
    processingTimeMs?: number | null;
    defectCount?: number | null;
    stats?: CanonicalStatistics | null;
    recentResults?: InspectionResultRecord[];
    activeResultId?: string | null;
    analysisOpen?: boolean;
    resultKey?: string | null;
  }>(),
  {
    loading: false,
    error: null,
    outcomeLabel: null,
    outcomeTone: null,
    processingTimeMs: null,
    defectCount: null,
    stats: null,
    recentResults: () => [],
    activeResultId: null,
    analysisOpen: false,
    resultKey: null,
  }
);

const emit = defineEmits<{
  'toggle-analysis': [];
  'select-result': [resultId: string];
}>();

const yieldDisplay = computed(() =>
  props.stats && props.stats.validDecisions > 0 ? `${(props.stats.yieldRate * 100).toFixed(1)}%` : '--'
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
    class="relative flex h-full min-h-0 min-w-0 flex-col overflow-hidden bg-[#0a0b0e]"
    data-testid="inspection-canvas-panel"
  >
    <!-- 100% Full-Bleed Darkroom Optical Canvas -->
    <div
      ref="stageRef"
      class="relative flex-1 min-h-[240px] w-full overflow-hidden bg-[#0a0b0e]"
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

      <!-- Top-Left Floating Optical Verdict HUD (Final Cut / Zeiss Darkroom Glass) -->
      <div
        class="pointer-events-auto absolute top-4 left-4 z-20 flex items-center gap-3 rounded-[12px] border border-white/10 bg-[#14161c]/82 px-3.5 py-2 backdrop-blur-xl shadow-2xl"
        data-testid="inspection-verdict-hud"
      >
        <div
          v-if="outcomeLabel"
          class="inline-flex items-center gap-1.5 rounded-[8px] px-2.5 py-1 text-[15px] font-bold tracking-tight"
          :class="[outcomeBadgeClass, verdictPulseActive && 'cv-verdict-pop']"
          data-testid="canvas-outcome-badge"
        >
          <CheckCircle2 v-if="outcomeTone === 'ok'" class="size-4" />
          <XCircle v-else-if="outcomeTone === 'ng' || outcomeTone === 'error'" class="size-4" />
          <Activity v-else class="size-4" />
          <span>{{ outcomeLabel }}</span>
        </div>
        <div v-else class="flex items-center gap-2 text-xs font-medium text-slate-300">
          <span class="size-2 rounded-full bg-brand" />
          <span>光学暗房监看</span>
        </div>

        <template v-if="processingTimeMs !== null || imageSize">
          <span class="h-4 w-px bg-white/12" aria-hidden="true" />
          <div class="flex items-center gap-3 font-mono text-[12px] tabular-nums text-slate-300">
            <span v-if="processingTimeMs !== null" class="font-semibold text-white">
              {{ formatDurationMs(processingTimeMs) }}
            </span>
            <span v-if="defectCount !== null && defectCount > 0" class="text-stage-ng font-semibold">
              {{ defectCount }} 缺陷
            </span>
            <span v-if="imageSize" class="text-slate-400">
              {{ imageSize.width }} × {{ imageSize.height }}
            </span>
          </div>
        </template>
      </div>

      <!-- Top-Right Floating Telemetry Strip (Click to Open Full Darkroom Inspector) -->
      <button
        v-if="stats"
        type="button"
        class="pointer-events-auto absolute top-4 right-4 z-20 flex items-center gap-3.5 rounded-[12px] border border-white/10 bg-[#14161c]/82 px-3.5 py-2 text-left backdrop-blur-xl shadow-2xl transition-colors hover:border-white/20 hover:bg-[#1a1d25]/90 cursor-pointer"
        :class="analysisOpen && 'right-[356px]'"
        data-testid="inspection-telemetry-hud"
        @click="emit('toggle-analysis')"
      >
        <div class="flex items-baseline gap-1.5">
          <span class="text-[11px] text-slate-400">总数</span>
          <span class="font-mono text-[14px] font-semibold tabular-nums text-white">{{ stats.total }}</span>
        </div>
        <span class="h-3.5 w-px bg-white/12" aria-hidden="true" />
        <div class="flex items-baseline gap-1.5">
          <span class="text-[11px] text-slate-400">OK</span>
          <span class="font-mono text-[14px] font-semibold tabular-nums text-stage-ok">{{ stats.ok }}</span>
        </div>
        <div class="flex items-baseline gap-1.5">
          <span class="text-[11px] text-slate-400">NG</span>
          <span class="font-mono text-[14px] font-semibold tabular-nums text-stage-ng">{{ stats.ng }}</span>
        </div>
        <span class="h-3.5 w-px bg-white/12" aria-hidden="true" />
        <div class="flex items-baseline gap-1.5">
          <span class="text-[11px] text-slate-400">良率</span>
          <span class="font-mono text-[14px] font-semibold tabular-nums text-white">{{ yieldDisplay }}</span>
        </div>
        <PanelRight class="ml-0.5 size-3.5 text-slate-400" />
      </button>

      <!-- Loading / Error / Empty Optical Reticle -->
      <div
        v-if="loading"
        class="pointer-events-none absolute inset-0 flex items-center justify-center gap-2 bg-black/50 text-xs text-slate-200"
      >
        <Loader2 class="size-4 animate-spin text-action" />
        <span>正在加载检测图像...</span>
      </div>

      <div
        v-else-if="displayError"
        class="pointer-events-none absolute inset-0 flex flex-col items-center justify-center gap-2 bg-black/70 px-6 text-center text-xs text-stage-ng"
        data-testid="inspection-canvas-error"
      >
        <ImageOff class="size-6" />
        <span>{{ displayError }}</span>
      </div>

      <div
        v-else-if="!imageUrl"
        class="pointer-events-none absolute inset-0 flex flex-col items-center justify-center gap-2.5 px-6 text-center"
        style="background-image: radial-gradient(circle, rgba(255, 255, 255, 0.08) 1px, transparent 1px); background-size: 32px 32px;"
        data-testid="inspection-canvas-empty"
      >
        <span aria-hidden="true" class="relative mb-1 block size-14">
          <span class="absolute top-1/2 left-0 h-px w-full -translate-y-1/2 bg-white/15" />
          <span class="absolute top-0 left-1/2 h-full w-px -translate-x-1/2 bg-white/15" />
          <span class="absolute top-1/2 left-1/2 size-5 -translate-x-1/2 -translate-y-1/2 rounded-full border border-white/25" />
          <span class="absolute top-1/2 left-1/2 size-1.5 -translate-x-1/2 -translate-y-1/2 rounded-full bg-brand" />
        </span>
        <span class="text-[14px] font-medium tracking-tight text-slate-200">光学暗房就绪</span>
        <span class="text-[12px] text-slate-500">点击顶栏「单次运行」「选图」或启动「连续」实时监看</span>
      </div>

      <!-- Bottom Floating Darkroom Control Dock & Recent Results Filmstrip -->
      <div
        class="pointer-events-auto absolute bottom-4 left-1/2 z-20 flex max-w-[calc(100%-32px)] -translate-x-1/2 items-center gap-3 rounded-[12px] border border-white/10 bg-[#14161c]/85 px-3 py-1.5 backdrop-blur-xl shadow-2xl"
      >
        <!-- Pixel Probe -->
        <span
          class="max-w-[240px] truncate font-mono text-[11px] tabular-nums text-slate-400"
          :title="probeText"
          data-testid="inspection-pixel-probe"
        >
          {{ probeText }}
        </span>

        <span class="h-3.5 w-px bg-white/12 shrink-0" aria-hidden="true" />

        <!-- Zoom Controls -->
        <div class="flex items-center gap-0.5 shrink-0">
          <button
            type="button" :disabled="!imageSize" title="缩小" data-testid="btn-canvas-zoom-out"
            class="inline-flex size-6.5 items-center justify-center rounded-[6px] text-slate-300 hover:bg-white/12 hover:text-white disabled:opacity-35 cursor-pointer"
            @click="handleZoomBy(0.8)"
          >
            <ZoomOut class="size-3.5" />
          </button>
          <span class="min-w-[40px] text-center font-mono text-[11px] tabular-nums text-slate-200" data-testid="canvas-zoom-label">
            {{ zoomPercent }}%
          </span>
          <button
            type="button" :disabled="!imageSize" title="放大" data-testid="btn-canvas-zoom-in"
            class="inline-flex size-6.5 items-center justify-center rounded-[6px] text-slate-300 hover:bg-white/12 hover:text-white disabled:opacity-35 cursor-pointer"
            @click="handleZoomBy(1.25)"
          >
            <ZoomIn class="size-3.5" />
          </button>
          <button
            type="button" :disabled="!imageSize" title="适应窗口" data-testid="btn-canvas-fit"
            class="inline-flex h-6.5 items-center gap-1 rounded-[6px] px-2 text-[11px] text-slate-300 hover:bg-white/12 hover:text-white disabled:opacity-35 cursor-pointer"
            @click="handleFitToScreen"
          >
            <Maximize2 class="size-3" /><span>适应</span>
          </button>
          <button
            type="button" :disabled="!imageSize" title="1:1 原始大小" data-testid="btn-canvas-actual"
            class="inline-flex h-6.5 items-center gap-1 rounded-[6px] px-2 text-[11px] text-slate-300 hover:bg-white/12 hover:text-white disabled:opacity-35 cursor-pointer"
            @click="handleActualSize"
          >
            <RotateCcw class="size-3" /><span>1:1</span>
          </button>
        </div>

        <!-- Mini Filmstrip of Recent Frames -->
        <template v-if="recentResults.length > 0">
          <span class="h-3.5 w-px bg-white/12 shrink-0" aria-hidden="true" />
          <div class="flex items-center gap-1 overflow-x-auto [scrollbar-width:none]" data-testid="inspection-filmstrip">
            <button
              v-for="item in recentResults.slice(0, 8)"
              :key="item.id"
              type="button"
              class="inline-flex h-6 shrink-0 items-center gap-1 rounded-[6px] px-2 font-mono text-[10.5px] tabular-nums transition-all cursor-pointer"
              :class="[
                activeResultId === item.id ? 'bg-white/18 text-white ring-1 ring-white/25' : 'bg-white/[0.05] text-slate-400 hover:bg-white/12 hover:text-slate-200',
              ]"
              @click="emit('select-result', item.id)"
            >
              <span
                class="size-1.5 rounded-full"
                :class="item.outcomeTone === 'ok' ? 'bg-stage-ok' : 'bg-stage-ng'"
              />
              <span>{{ formatDurationMs(item.processingTimeMs) }}</span>
            </button>
          </div>
        </template>
      </div>
    </div>
  </section>
</template>
