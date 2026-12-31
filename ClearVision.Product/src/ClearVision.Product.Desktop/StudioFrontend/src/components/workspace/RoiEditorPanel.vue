<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue';
import {
  DialogRoot, DialogPortal, DialogOverlay, DialogContent, DialogTitle, DialogDescription,
} from 'reka-ui';
import {
  Crop, Maximize2, RotateCcw, Undo2, Redo2, Trash2, X, ImageOff, Info, Loader2,
} from 'lucide-vue-next';
import ImageCanvas, { type RoiOverlayChangePhase } from '@/engine/core/canvas/imageCanvas.js';
import type { RoiGeometry, RoiImageBounds } from '@/engine/features/flow-editor/roiGeometry.mjs';
import UiButton from '@/components/ui/UiButton.vue';
import {
  ROI_MISSING_IMAGE_MESSAGE, buildRoiClearPatch, buildRoiCommitPatch, extractNodeRoiGeometry,
  formatRoiMetrics, getRoiInteractionHint, normalizeBase64ImageSrc, resolveNodeRoiState,
} from '@/lib/roiEditorModel';
import type { FlowOperatorNode, OperatorMetadata } from '@/types/studio';

const props = withDefaults(
  defineProps<{
    node: FlowOperatorNode | null;
    metadata?: OperatorMetadata | null;
    sourceImageBase64?: string | null;
    readOnly?: boolean;
  }>(),
  { metadata: null, sourceImageBase64: null, readOnly: false }
);

const emit = defineEmits<{
  'update-parameters': [payload: { nodeId: string; patch: Record<string, unknown> }];
}>();

const canvasId = `roi-modal-canvas-${Math.random().toString(36).slice(2, 10)}`;
const modalOpen = ref(false);
const loadingImage = ref(false);
const imageError = ref('');
const imageBounds = ref<RoiImageBounds | null>(null);
const draftGeometry = ref<RoiGeometry | null>(null);
const zoomPercent = ref<number>(100);

let imageCanvas: ImageCanvas | null = null;
let mountRafId: number | null = null;
let canvasSessionGen = 0;

const roiState = computed(() => resolveNodeRoiState(props.node, props.metadata));
const imageSrc = computed(() => normalizeBase64ImageSrc(props.sourceImageBase64));
const draftMetrics = computed(() => formatRoiMetrics(draftGeometry.value));
const interactionHint = computed(() => getRoiInteractionHint(roiState.value.shape));
const commitPreviewPatch = computed(() =>
  buildRoiCommitPatch(draftGeometry.value, roiState.value.config, 'commit')
);
const nodeDisplayName = computed(() =>
  props.node ? props.node.title || props.node.name || props.node.type : ''
);

function disposeCanvas(): void {
  canvasSessionGen += 1;
  if (mountRafId !== null) {
    cancelAnimationFrame(mountRafId);
    mountRafId = null;
  }
  imageCanvas?.destroy();
  imageCanvas = null;
  loadingImage.value = false;
}

function handleOverlayChanged(geometry: RoiGeometry | null, phase: RoiOverlayChangePhase): void {
  if (phase === 'cancel') {
    const active = imageCanvas?.getPrimaryEditableOverlay() ?? null;
    draftGeometry.value = active ? imageCanvas?.readOverlayGeometry(active) ?? null : null;
    return;
  }
  draftGeometry.value = geometry;
}

function syncCanvasOverlayFromNode(bounds: RoiImageBounds | null): void {
  if (!imageCanvas || !props.node) return;
  const initial = extractNodeRoiGeometry(props.node, roiState.value.config, props.metadata, bounds);
  draftGeometry.value = initial;
  if (initial) imageCanvas.setEditableGeometry(initial);
  else imageCanvas.clearEditableRectangle();
}

async function mountCanvasSession(): Promise<void> {
  disposeCanvas();
  imageError.value = '';
  imageBounds.value = null;

  const src = imageSrc.value;
  if (!modalOpen.value || !props.node || !roiState.value.editable || !src) return;

  const sessionGen = ++canvasSessionGen;
  await nextTick();
  if (sessionGen !== canvasSessionGen || !modalOpen.value) return;

  await new Promise<void>((resolve) => {
    mountRafId = requestAnimationFrame(() => {
      mountRafId = null;
      resolve();
    });
  });
  if (sessionGen !== canvasSessionGen || !modalOpen.value) return;
  if (!document.getElementById(canvasId)) return;

  imageCanvas = new ImageCanvas(canvasId, {
    interactionMode: 'roi-rect',
    stageTone: 'darkroom',
    showLegacyInfoOverlay: false,
    onOverlayChanged: handleOverlayChanged,
    onViewStateChange: (state) => {
      zoomPercent.value = Math.max(1, Math.round((state.scale || 1) * 100));
    },
  });

  loadingImage.value = true;
  try {
    await imageCanvas.loadImage(src);
    if (sessionGen !== canvasSessionGen || !imageCanvas) return;
    imageBounds.value = imageCanvas.getImageBounds();
    imageCanvas.resize();
    syncCanvasOverlayFromNode(imageBounds.value);
    imageCanvas.fitToWindow();
  } catch {
    if (sessionGen === canvasSessionGen) {
      imageError.value = '底图加载失败，请重新点击预览或更换测试图像';
    }
  } finally {
    if (sessionGen === canvasSessionGen) loadingImage.value = false;
  }
}

function handleOpenModal(): void {
  if (props.readOnly || !props.node || !roiState.value.editable) return;
  draftGeometry.value = roiState.value.geometry;
  modalOpen.value = true;
}

function handleClearRoi(): void {
  if (props.readOnly || !props.node) return;
  const patch = buildRoiClearPatch(roiState.value.config);
  if (patch) emit('update-parameters', { nodeId: props.node.id, patch });
}

function handleFitWindow(): void { imageCanvas?.fitToWindow(); }
function handleActualSize(): void { imageCanvas?.actualSize(); }

function handleUndo(): void {
  const prev = imageCanvas?.undoGeometryDraft() ?? null;
  if (prev) imageCanvas?.applyRoiDraftHistory(prev);
}

function handleRedo(): void {
  const next = imageCanvas?.redoGeometryDraft() ?? null;
  if (next) imageCanvas?.applyRoiDraftHistory(next);
}

function handleConfirm(): void {
  if (props.readOnly || !props.node || !roiState.value.editable) return;
  const activeOverlay = imageCanvas?.getPrimaryEditableOverlay() ?? null;
  const latestGeometry = activeOverlay
    ? imageCanvas?.readOverlayGeometry(activeOverlay) ?? draftGeometry.value
    : draftGeometry.value;
  const patch = buildRoiCommitPatch(latestGeometry, roiState.value.config, 'commit');
  if (!patch) return;
  emit('update-parameters', { nodeId: props.node.id, patch });
  modalOpen.value = false;
}

watch(modalOpen, (isOpen) => {
  if (isOpen) {
    void mountCanvasSession();
  } else {
    disposeCanvas();
    imageError.value = '';
    imageBounds.value = null;
  }
});

watch(imageSrc, () => {
  if (modalOpen.value) void mountCanvasSession();
});

watch(
  () => [props.node?.id ?? '', roiState.value.editable, props.readOnly] as const,
  ([nextNodeId, editable, readOnly], [prevNodeId]) => {
    if (modalOpen.value && (nextNodeId !== prevNodeId || !editable || readOnly)) {
      modalOpen.value = false;
    }
  }
);

onBeforeUnmount(() => disposeCanvas());
</script>

<template>
  <section
    v-if="roiState.supported"
    class="border-b border-[var(--cv-hairline)] pb-3 space-y-1.5"
    data-testid="roi-editor-card"
  >
    <div class="flex items-center justify-between gap-2">
      <div class="flex items-center gap-1.5 min-w-0">
        <Crop class="size-3.5 shrink-0 text-action" />
        <span class="text-[12.5px] font-semibold text-fg truncate">ROI 区域</span>
        <span
          class="shrink-0 rounded-full bg-toolbar px-1.5 py-0 text-[10.5px] font-medium text-fg-muted"
          data-testid="roi-shape-badge"
        >
          {{ roiState.shapeLabel }}
        </span>
      </div>

      <div v-if="roiState.editable" class="flex shrink-0 items-center gap-1">
        <UiButton variant="secondary" size="xs" class="h-6.5 rounded-[6px] px-2 text-[11.5px]" :disabled="readOnly" data-testid="btn-open-roi-modal" @click="handleOpenModal">
          <Crop class="size-3" />
          <span>绘制</span>
        </UiButton>
        <UiButton
          v-if="roiState.canClear"
          variant="ghost"
          size="xs"
          class="size-6.5 rounded-[6px] p-0 text-fg-subtle hover:text-ng"
          :disabled="readOnly || !roiState.geometry"
          title="清除 ROI"
          aria-label="清除 ROI"
          data-testid="btn-clear-roi"
          @click="handleClearRoi"
        >
          <Trash2 class="size-3" />
        </UiButton>
      </div>
    </div>

    <template v-if="roiState.editable">
      <div class="font-mono text-[11.5px] tabular-nums text-fg-muted" data-testid="roi-summary">
        {{ roiState.summary }}
      </div>
      <div
        v-if="!imageSrc"
        class="flex items-center gap-1 text-[11px] text-fg-subtle"
        data-testid="roi-no-image-hint"
      >
        <ImageOff class="size-3 shrink-0 text-warn" />
        <span class="truncate">{{ ROI_MISSING_IMAGE_MESSAGE }}</span>
      </div>
    </template>

    <div
      v-else
      class="flex items-start gap-1.5 text-[11.5px] leading-snug text-fg-subtle"
      data-testid="roi-readonly-notice"
    >
      <Info class="mt-0.5 size-3.5 shrink-0 text-info" />
      <span>{{ roiState.readonlyMessage }}</span>
    </div>

    <DialogRoot v-model:open="modalOpen" :unmount-on-hide="false">
      <DialogPortal>
        <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
        <DialogContent
          class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] flex h-[min(720px,calc(100vh-32px))] w-[min(920px,calc(100vw-32px))] -translate-x-1/2 -translate-y-1/2 flex-col overflow-hidden rounded-xl border focus:outline-none"
          data-testid="roi-editor-modal"
        >
          <div class="flex shrink-0 items-center justify-between gap-3 border-b border-border px-4 py-2.5">
            <div class="min-w-0">
              <div class="flex items-center gap-2">
                <DialogTitle class="truncate text-sm font-semibold text-fg">ROI 交互编辑 · {{ nodeDisplayName }}</DialogTitle>
                <span class="rounded border border-action/30 bg-action-soft px-1.5 py-0.25 text-xs font-medium text-action-soft-fg">
                  {{ roiState.shapeLabel }}
                </span>
              </div>
              <DialogDescription class="mt-0.5 truncate text-xs text-fg-subtle">{{ roiState.subtitle }}</DialogDescription>
            </div>

            <div class="flex shrink-0 items-center gap-1.5">
              <span
                v-if="imageBounds"
                class="mr-1 rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-[11px] tabular-nums text-fg-muted"
                data-testid="roi-zoom-label"
              >
                {{ zoomPercent }}%
              </span>
              <UiButton variant="secondary" size="xs" :disabled="!imageSrc" @click="handleFitWindow">
                <Maximize2 class="size-3.5" /><span>适应窗口</span>
              </UiButton>
              <UiButton variant="secondary" size="xs" :disabled="!imageSrc" @click="handleActualSize">1:1</UiButton>
              <UiButton variant="ghost" size="xs" :disabled="!imageSrc" title="撤销 (Ctrl+Z)" @click="handleUndo">
                <Undo2 class="size-3.5" />
              </UiButton>
              <UiButton variant="ghost" size="xs" :disabled="!imageSrc" title="重做 (Ctrl+Y)" @click="handleRedo">
                <Redo2 class="size-3.5" />
              </UiButton>
              <UiButton variant="secondary" size="xs" :disabled="!imageSrc" @click="syncCanvasOverlayFromNode(imageBounds)">
                <RotateCcw class="size-3.5" /><span>重置</span>
              </UiButton>
              <button
                type="button"
                aria-label="关闭"
                class="ml-1 grid size-7 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg transition-colors cursor-pointer"
                @click="modalOpen = false"
              >
                <X class="size-4" />
              </button>
            </div>
          </div>

          <div class="relative flex-1 min-h-0 w-full overflow-hidden bg-stage-bg" data-testid="roi-modal-stage">
            <canvas v-if="modalOpen && imageSrc" :id="canvasId" class="block h-full w-full" data-testid="roi-editor-canvas" />

            <div
              v-if="!imageSrc"
              class="flex h-full w-full flex-col items-center justify-center gap-2 px-6 text-center text-slate-300"
              data-testid="roi-modal-empty-state"
            >
              <ImageOff class="size-7 text-slate-400" />
              <p class="text-xs font-medium">{{ ROI_MISSING_IMAGE_MESSAGE }}</p>
            </div>

            <div v-else-if="loadingImage" class="absolute inset-0 flex items-center justify-center gap-2 bg-stage-bg/80 text-xs text-slate-200">
              <Loader2 class="size-4 animate-spin text-action" />
              <span>正在加载底图...</span>
            </div>

            <div v-else-if="imageError" class="absolute inset-0 flex flex-col items-center justify-center gap-2 bg-stage-bg/90 px-6 text-center text-xs text-ng-soft-fg">
              <ImageOff class="size-6 text-ng" />
              <span>{{ imageError }}</span>
            </div>
          </div>

          <div class="shrink-0 space-y-2 border-t border-border bg-toolbar/70 px-4 py-2.5">
            <div class="flex flex-wrap items-center justify-between gap-2">
              <div class="flex flex-wrap items-center gap-1.5" data-testid="roi-modal-metrics">
                <span v-if="imageBounds" class="rounded border border-border bg-surface px-1.5 py-0.5 font-mono text-xs tabular-nums text-fg-muted">
                  图像 {{ imageBounds.width }}×{{ imageBounds.height }}
                </span>
                <span
                  v-for="item in draftMetrics"
                  :key="item.label"
                  class="inline-flex items-center gap-1 rounded border border-border bg-surface px-1.5 py-0.5 text-xs"
                >
                  <span class="text-fg-subtle">{{ item.label }}</span>
                  <strong class="font-mono font-medium tabular-nums text-fg">{{ item.value }}</strong>
                </span>
                <span v-if="draftMetrics.length === 0 && imageSrc" class="text-xs text-fg-muted">
                  在图像上按住左键拖拽框选 ROI 区域
                </span>
              </div>

              <div class="flex items-center gap-2">
                <UiButton variant="secondary" size="sm" data-testid="btn-roi-modal-cancel" @click="modalOpen = false">取消</UiButton>
                <UiButton
                  variant="primary"
                  size="sm"
                  :disabled="readOnly || !imageSrc || Boolean(imageError) || !commitPreviewPatch"
                  data-testid="btn-roi-modal-confirm"
                  @click="handleConfirm"
                >
                  确认应用
                </UiButton>
              </div>
            </div>

            <p class="text-xs text-fg-subtle">{{ interactionHint }}</p>
          </div>
        </DialogContent>
      </DialogPortal>
    </DialogRoot>
  </section>
</template>
