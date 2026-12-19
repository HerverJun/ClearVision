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

/**
 * 专注模式与侧栏折叠协调器（仅内存态，不持久化，不绑定 Tab 快捷键）。
 * 进入专注模式时记录两侧展开态与百分比宽度并收起已展开面板；
 * 退出时仅恢复进入前处于展开状态的侧栏及其原宽度。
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
  let restoringFocus = false;

  const isFocusMode = computed(() => focusSnapshot.value !== null);
  const canToggleFocusMode = computed(
    () => isFocusMode.value || !inspectorCollapsed.value || !previewCollapsed.value
  );

  // 专注模式期间阻止 SplitterGroup 将 [0, 100, 0] 覆盖进 localStorage
  const panelStorage: PanelStorageAdapter = {
    getItem(name: string): string | null {
      return options.baseStorage.getItem(name);
    },
    setItem(name: string, value: string): void {
      if (focusSnapshot.value !== null) return;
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
    if (!restoringFocus && focusSnapshot.value !== null) {
      focusSnapshot.value = null;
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
    if (!panel) return;
    if (previewCollapsed.value) {
      focusSnapshot.value = null;
      panel.expand();
    } else {
      panel.collapse();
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

    const snap: FocusPanelSnapshot = {
      inspectorCollapsed: inspectorCollapsed.value,
      previewCollapsed: previewCollapsed.value,
      inspectorSize: inspectorCollapsed.value ? 0 : readPanelSize(inspector),
      previewSize: previewCollapsed.value ? 0 : readPanelSize(preview),
    };
    focusSnapshot.value = snap;

    if (!snap.inspectorCollapsed) inspector?.collapse();
    if (!snap.previewCollapsed) preview?.collapse();
    options.onLayoutChanged?.();
  }

  return {
    inspectorCollapsed,
    previewCollapsed,
    isFocusMode,
    canToggleFocusMode,
    panelStorage,
    handleInspectorCollapse,
    handleInspectorExpand,
    handlePreviewCollapse,
    handlePreviewExpand,
    toggleInspectorPanel,
    togglePreviewPanel,
    toggleFocusMode,
  };
}
