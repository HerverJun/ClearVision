import { computed, onUnmounted, ref, type Ref } from 'vue';
import type { CollapsiblePanelHandle, PanelStorageAdapter } from '@/lib/useWorkspacePanelFocus';

export type RightPanelKey = 'inspector' | 'preview';

export interface RightPanelLimits {
  defaultPx: number;
  minPx: number;
  maxPx: number;
}

const STORAGE_KEY = 'cv-studio-workspace-right-panels-v1';
const MIN_CANVAS_WIDTH_PX = 360;
const HANDLE_WIDTH_PX = 10;

export const INSPECTOR_PANEL_LIMITS: RightPanelLimits = { defaultPx: 268, minPx: 240, maxPx: 480 };
export const PREVIEW_PANEL_LIMITS: RightPanelLimits = { defaultPx: 292, minPx: 260, maxPx: 560 };

function clamp(value: number, min: number, max: number): number {
  return Math.min(Math.max(Math.round(value), min), Math.max(min, max));
}

function readPersistedWidths(storage: PanelStorageAdapter): { inspector: number; preview: number } {
  try {
    const raw = storage.getItem(STORAGE_KEY);
    if (!raw) return { inspector: INSPECTOR_PANEL_LIMITS.defaultPx, preview: PREVIEW_PANEL_LIMITS.defaultPx };
    const parsed = JSON.parse(raw) as Partial<Record<RightPanelKey, unknown>>;
    const inspector =
      typeof parsed.inspector === 'number' && Number.isFinite(parsed.inspector)
        ? clamp(parsed.inspector, INSPECTOR_PANEL_LIMITS.minPx, INSPECTOR_PANEL_LIMITS.maxPx)
        : INSPECTOR_PANEL_LIMITS.defaultPx;
    const preview =
      typeof parsed.preview === 'number' && Number.isFinite(parsed.preview)
        ? clamp(parsed.preview, PREVIEW_PANEL_LIMITS.minPx, PREVIEW_PANEL_LIMITS.maxPx)
        : PREVIEW_PANEL_LIMITS.defaultPx;
    return { inspector, preview };
  } catch {
    return { inspector: INSPECTOR_PANEL_LIMITS.defaultPx, preview: PREVIEW_PANEL_LIMITS.defaultPx };
  }
}

/**
 * 工作台右侧双独立可折叠/可拖拽面板（属性面板 + 光学预览面板）宽度与句柄协调器。
 * 左侧主导画布使用 flex-1 自动吸收所有释放空间，避免 3-way 百分比 Splitter 中间面板折叠受相邻面板上限阻断。
 */
export function useResizableRightPanels(options: {
  containerRef: Ref<HTMLElement | null>;
  getStorage: () => PanelStorageAdapter;
  isInspectorCollapsed: () => boolean;
  isPreviewCollapsed: () => boolean;
  onInspectorCollapse: () => void;
  onInspectorExpand: () => void;
  onPreviewCollapse: () => void;
  onPreviewExpand: () => void;
}) {
  const initial = readPersistedWidths(options.getStorage());
  const inspectorWidthPx = ref(initial.inspector);
  const previewWidthPx = ref(initial.preview);
  const dockWidthPx = ref(0);
  const resizingPanel = ref<RightPanelKey | null>(null);

  const effectiveWidths = computed(() => {
    const showInspector = !options.isInspectorCollapsed();
    const showPreview = !options.isPreviewCollapsed();
    const rawInspector = inspectorWidthPx.value;
    const rawPreview = previewWidthPx.value;
    const groupWidth = dockWidthPx.value;
    if (groupWidth <= 0 || (!showInspector && !showPreview)) {
      return { inspector: rawInspector, preview: rawPreview };
    }
    const handlesWidth = (showInspector ? HANDLE_WIDTH_PX : 0) + (showPreview ? HANDLE_WIDTH_PX : 0);
    const budget = Math.max(0, groupWidth - MIN_CANVAS_WIDTH_PX - handlesWidth);
    if (showInspector && !showPreview) {
      return { inspector: Math.min(rawInspector, budget), preview: rawPreview };
    }
    if (!showInspector && showPreview) {
      return { inspector: rawInspector, preview: Math.min(rawPreview, budget) };
    }
    const total = rawInspector + rawPreview;
    if (total <= budget) return { inspector: rawInspector, preview: rawPreview };

    const minSum = INSPECTOR_PANEL_LIMITS.minPx + PREVIEW_PANEL_LIMITS.minPx;
    if (budget <= minSum) {
      const inspector = Math.floor((budget * INSPECTOR_PANEL_LIMITS.minPx) / minSum);
      return { inspector, preview: Math.max(0, budget - inspector) };
    }
    const excessBudget = budget - minSum;
    const rawExcess = total - minSum;
    const inspectorExcess = Math.round((excessBudget * (rawInspector - INSPECTOR_PANEL_LIMITS.minPx)) / rawExcess);
    const inspector = INSPECTOR_PANEL_LIMITS.minPx + inspectorExcess;
    return { inspector, preview: budget - inspector };
  });

  const effectiveInspectorWidthPx = computed(() => effectiveWidths.value.inspector);
  const effectivePreviewWidthPx = computed(() => effectiveWidths.value.preview);

  function syncDockWidth(width: number): void {
    if (Number.isFinite(width) && width > 0) {
      dockWidthPx.value = Math.round(width);
    }
  }

  let dragState: { panel: RightPanelKey; startX: number; startWidth: number } | null = null;

  function persist(): void {
    options.getStorage().setItem(
      STORAGE_KEY,
      JSON.stringify({ inspector: inspectorWidthPx.value, preview: previewWidthPx.value })
    );
  }

  function maxWidthFor(panel: RightPanelKey): number {
    const limits = panel === 'inspector' ? INSPECTOR_PANEL_LIMITS : PREVIEW_PANEL_LIMITS;
    const groupWidth = options.containerRef.value?.clientWidth ?? 0;
    if (groupWidth <= 0) return limits.maxPx;

    const otherOpenWidth =
      panel === 'inspector'
        ? options.isPreviewCollapsed()
          ? 0
          : effectivePreviewWidthPx.value + HANDLE_WIDTH_PX
        : options.isInspectorCollapsed()
          ? 0
          : effectiveInspectorWidthPx.value + HANDLE_WIDTH_PX;

    const available = groupWidth - MIN_CANVAS_WIDTH_PX - otherOpenWidth - HANDLE_WIDTH_PX;
    return Math.min(limits.maxPx, Math.max(limits.minPx, available));
  }

  function handlePointerMove(event: PointerEvent): void {
    if (!dragState) return;
    const limits = dragState.panel === 'inspector' ? INSPECTOR_PANEL_LIMITS : PREVIEW_PANEL_LIMITS;
    const deltaX = dragState.startX - event.clientX;
    const nextWidth = clamp(dragState.startWidth + deltaX, limits.minPx, maxWidthFor(dragState.panel));
    if (dragState.panel === 'inspector') {
      inspectorWidthPx.value = nextWidth;
    } else {
      previewWidthPx.value = nextWidth;
    }
  }

  function stopResize(): void {
    if (!dragState) return;
    dragState = null;
    resizingPanel.value = null;
    window.removeEventListener('pointermove', handlePointerMove);
    window.removeEventListener('pointerup', stopResize);
    window.removeEventListener('pointercancel', stopResize);
    persist();
  }

  function startResize(panel: RightPanelKey, event: PointerEvent): void {
    if (event.button !== 0) return;
    event.preventDefault();
    stopResize();
    dragState = {
      panel,
      startX: event.clientX,
      startWidth: panel === 'inspector' ? effectiveInspectorWidthPx.value : effectivePreviewWidthPx.value,
    };
    resizingPanel.value = panel;
    window.addEventListener('pointermove', handlePointerMove);
    window.addEventListener('pointerup', stopResize);
    window.addEventListener('pointercancel', stopResize);
  }

  function resetWidth(panel: RightPanelKey): void {
    if (panel === 'inspector') {
      inspectorWidthPx.value = INSPECTOR_PANEL_LIMITS.defaultPx;
    } else {
      previewWidthPx.value = PREVIEW_PANEL_LIMITS.defaultPx;
    }
    persist();
  }

  const inspectorHandle: CollapsiblePanelHandle = {
    collapse: () => options.onInspectorCollapse(),
    expand: () => options.onInspectorExpand(),
    getSize: () => inspectorWidthPx.value,
    resize: (size: number) => {
      inspectorWidthPx.value = clamp(size, INSPECTOR_PANEL_LIMITS.minPx, INSPECTOR_PANEL_LIMITS.maxPx);
      persist();
    },
  };

  const previewHandle: CollapsiblePanelHandle = {
    collapse: () => options.onPreviewCollapse(),
    expand: () => options.onPreviewExpand(),
    getSize: () => previewWidthPx.value,
    resize: (size: number) => {
      previewWidthPx.value = clamp(size, PREVIEW_PANEL_LIMITS.minPx, PREVIEW_PANEL_LIMITS.maxPx);
      persist();
    },
  };

  onUnmounted(stopResize);

  return {
    inspectorWidthPx,
    previewWidthPx,
    effectiveInspectorWidthPx,
    effectivePreviewWidthPx,
    resizingPanel,
    inspectorHandle,
    previewHandle,
    syncDockWidth,
    startResize,
    resetWidth,
  };
}
