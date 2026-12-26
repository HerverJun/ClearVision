import { computed, ref, type Ref } from 'vue';

export interface CollapsiblePanelHandle {
  collapse: () => void;
  expand: () => void;
  getSize: () => number;
  resize: (size: number) => void;
}

export interface PanelStorageAdapter {
  getItem: (name: string) => string | null;
  setItem: (name: string, value: string) => void;
}

interface FocusPanelSnapshot {
  inspectorCollapsed: boolean;
  previewCollapsed: boolean;
  inspectorSize: number;
  previewSize: number;
}

export const WORKSPACE_AUTO_COLLAPSE_WIDTH_PX = 1180;
export const WORKSPACE_AUTO_RESTORE_WIDTH_PX = 1220;

/**
 * 专注模式、窄窗自适应与侧栏折叠协调器（仅内存态，不持久化，不绑定 Tab 快捷键）。
 * - 进入专注模式时记录两侧展开态与百分比宽度并收起已展开面板；退出时恢复。
 * - 容器宽 < 1180px 且两侧同时展开时自动临时折叠右侧预览面板，保护画布可读空间，且不覆写 localStorage；
 *   拉回 >= 1220px 时自动恢复。
 */
export function useWorkspacePanelFocus(options: {
  inspectorPanelRef: Ref<CollapsiblePanelHandle | null>;
  previewPanelRef: Ref<CollapsiblePanelHandle | null>;
  baseStorage: PanelStorageAdapter;
  onLayoutChanged?: () => void;
}) {
  const inspectorCollapsed = ref(false);
  const previewCollapsed = ref(false);
  const focusSnapshot = ref<FocusPanelSnapshot | null>(null);
  const autoCollapsedPreviewSize = ref<number | null>(null);
  const narrowManualOverride = ref(false);
  let restoringFocus = false;
  let applyingResponsiveCollapse = false;

  const isFocusMode = computed(() => focusSnapshot.value !== null);
  const isAutoPreviewCollapsed = computed(() => autoCollapsedPreviewSize.value !== null);
  const canToggleFocusMode = computed(
    () => isFocusMode.value || !inspectorCollapsed.value || !previewCollapsed.value
  );

  // 专注模式或窄窗自动折叠期间阻止 SplitterGroup 将临时状态覆盖进 localStorage
  const panelStorage: PanelStorageAdapter = {
    getItem(name: string): string | null {
      return options.baseStorage.getItem(name);
    },
    setItem(name: string, value: string): void {
      if (focusSnapshot.value !== null || autoCollapsedPreviewSize.value !== null || applyingResponsiveCollapse) return;
      options.baseStorage.setItem(name, value);
    },
  };

  function readPanelSize(panel: CollapsiblePanelHandle | null): number {
    if (!panel) return 0;
    const size = panel.getSize();
    return Number.isFinite(size) && size > 0 ? size : 0;
  }

  function handleInspectorCollapse(): void {
    inspectorCollapsed.value = true;
  }

  function handleInspectorExpand(): void {
    inspectorCollapsed.value = false;
    if (!restoringFocus && focusSnapshot.value !== null) {
      focusSnapshot.value = null;
    }
  }

  function handlePreviewCollapse(): void {
    previewCollapsed.value = true;
  }

  function handlePreviewExpand(): void {
    previewCollapsed.value = false;
    if (!restoringFocus && !applyingResponsiveCollapse) {
      if (focusSnapshot.value !== null) {
        focusSnapshot.value = null;
      }
      if (autoCollapsedPreviewSize.value !== null) {
        autoCollapsedPreviewSize.value = null;
        narrowManualOverride.value = true;
      }
    }
  }

  function syncContainerWidth(width: number): void {
    if (!Number.isFinite(width) || width <= 0) return;

    if (width >= WORKSPACE_AUTO_RESTORE_WIDTH_PX) {
      narrowManualOverride.value = false;
      if (focusSnapshot.value !== null || autoCollapsedPreviewSize.value === null) return;
      const restoreSize = autoCollapsedPreviewSize.value;
      autoCollapsedPreviewSize.value = null;
      const preview = options.previewPanelRef.value;
      if (preview && previewCollapsed.value) {
        applyingResponsiveCollapse = true;
        try {
          preview.expand();
          if (restoreSize > 0) preview.resize(restoreSize);
        } finally {
          applyingResponsiveCollapse = false;
        }
        options.onLayoutChanged?.();
      }
      return;
    }

    if (
      width < WORKSPACE_AUTO_COLLAPSE_WIDTH_PX &&
      focusSnapshot.value === null &&
      !narrowManualOverride.value &&
      autoCollapsedPreviewSize.value === null &&
      !inspectorCollapsed.value &&
      !previewCollapsed.value
    ) {
      const preview = options.previewPanelRef.value;
      if (!preview) return;
      autoCollapsedPreviewSize.value = readPanelSize(preview) || 23;
      applyingResponsiveCollapse = true;
      try {
        preview.collapse();
      } finally {
        applyingResponsiveCollapse = false;
      }
      options.onLayoutChanged?.();
    }
  }

  function toggleInspectorPanel(): void {
    const panel = options.inspectorPanelRef.value;
    if (!panel) return;
    if (inspectorCollapsed.value) {
      focusSnapshot.value = null;
      panel.expand();
    } else {
      panel.collapse();
    }
  }

  function togglePreviewPanel(): void {
    const panel = options.previewPanelRef.value;
    if (panel) {
      if (previewCollapsed.value) {
        focusSnapshot.value = null;
        if (autoCollapsedPreviewSize.value !== null) {
          autoCollapsedPreviewSize.value = null;
          narrowManualOverride.value = true;
        }
        panel.expand();
      } else {
        autoCollapsedPreviewSize.value = null;
        panel.collapse();
      }
    }
  }

  function toggleFocusMode(): void {
    const inspector = options.inspectorPanelRef.value;
    const preview = options.previewPanelRef.value;

    if (focusSnapshot.value !== null) {
      const snap = focusSnapshot.value;
      restoringFocus = true;
      focusSnapshot.value = null;
      try {
        if (!snap.inspectorCollapsed && inspector) {
          inspector.expand();
          if (snap.inspectorSize > 0) inspector.resize(snap.inspectorSize);
        }
        if (!snap.previewCollapsed && preview) {
          preview.expand();
          if (snap.previewSize > 0) preview.resize(snap.previewSize);
        }
      } finally {
        restoringFocus = false;
      }
      options.onLayoutChanged?.();
      return;
    }

    if (inspectorCollapsed.value && previewCollapsed.value) return;

    const previewWasAutoCollapsed = autoCollapsedPreviewSize.value !== null;
    const snap: FocusPanelSnapshot = {
      inspectorCollapsed: inspectorCollapsed.value,
      previewCollapsed: previewWasAutoCollapsed ? false : previewCollapsed.value,
      inspectorSize: inspectorCollapsed.value ? 0 : readPanelSize(inspector),
      previewSize: previewWasAutoCollapsed
        ? (autoCollapsedPreviewSize.value ?? 23)
        : previewCollapsed.value
          ? 0
          : readPanelSize(preview),
    };
    autoCollapsedPreviewSize.value = null;
    focusSnapshot.value = snap;

    if (!snap.inspectorCollapsed) inspector?.collapse();
    if (!snap.previewCollapsed) preview?.collapse();
    options.onLayoutChanged?.();
  }

  return {
    inspectorCollapsed,
    previewCollapsed,
    isFocusMode,
    isAutoPreviewCollapsed,
    canToggleFocusMode,
    panelStorage,
    handleInspectorCollapse,
    handleInspectorExpand,
    handlePreviewCollapse,
    handlePreviewExpand,
    toggleInspectorPanel,
    togglePreviewPanel,
    toggleFocusMode,
    syncContainerWidth,
  };
}
