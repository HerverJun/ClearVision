<script setup lang="ts">
import { computed, inject, onMounted, onUnmounted, ref, shallowRef, watch } from 'vue';
import { onBeforeRouteLeave, onBeforeRouteUpdate, useRoute, useRouter } from 'vue-router';
import {
  SplitterGroup, SplitterPanel, SplitterResizeHandle,
  DialogRoot, DialogPortal, DialogOverlay, DialogContent, DialogTitle, DialogDescription,
} from 'reka-ui';
import { Save, Maximize2, RefreshCw, AlertTriangle, Play, Download, Loader2 } from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import { describeApiError, isPersistenceConflictError, isStaleSessionError } from '@/lib/apiClient';
import { STUDIO_TOPBAR_ACTIONS_SELECTOR, STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import OperatorSidebar from '@/components/workspace/OperatorSidebar.vue';
import FlowCanvasHost from '@/components/workspace/FlowCanvasHost.vue';
import ParameterPanel from '@/components/workspace/ParameterPanel.vue';
import NodePreviewPanel from '@/components/workspace/NodePreviewPanel.vue';
import type { FlowOperatorNode, OperatorMetadata, ProjectFlowData } from '@/types/studio';

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();
const projectsStore = useProjectsStore();
const workspace = useWorkspaceStore();
const topbarActionsReady = inject(STUDIO_TOPBAR_READY_KEY, ref(false));

const canvasHostRef = ref<InstanceType<typeof FlowCanvasHost> | null>(null);
const loadingProject = ref(false);
const loadError = ref('');
const canvasFlow = shallowRef<ProjectFlowData | null>(null);
const exportingDraft = ref(false);
const reloadConfirmOpen = ref(false);

// Unsaved changes navigation guard state (covers both leave & same-component project switch)
const unsavedGuardOpen = ref(false);
const unsavedGuardAction = ref<'leave' | 'switch'>('leave');
const unsavedGuardSaving = ref(false);
let pendingNavigationResolve: ((allow: boolean) => void) | null = null;
let loadSequence = 0;

const projectId = computed(() => String(route.params.id ?? ''));
const isReadOnly = computed(() => auth.isAuthenticated && !auth.canEditProject);
const canPreview = computed(() => !auth.isAuthenticated || auth.canPreviewDraft);
const pendingDraftMeta = computed(() => {
  const draft = workspace.pendingLocalDraft;
  if (!draft) return '';
  const d = new Date(draft.timestamp);
  const ts = Number.isNaN(d.getTime()) ? draft.timestamp : d.toLocaleString('zh-CN', { hour12: false });
  const revDiff =
    draft.basePersistenceRevision !== null &&
    workspace.persistenceRevision !== null &&
    draft.basePersistenceRevision !== workspace.persistenceRevision
      ? `，基于 rev #${draft.basePersistenceRevision}，当前服务端 rev #${workspace.persistenceRevision}`
      : '';
  return `${ts}，${draft.nodeCount} 个节点${revDiff}`;
});

function requestReloadProject(): void {
  if (loadingProject.value) return;
  if (workspace.dirty && !isReadOnly.value) {
    reloadConfirmOpen.value = true;
    return;
  }
  void loadProject(projectId.value);
}

function confirmReloadProject(): void {
  reloadConfirmOpen.value = false;
  workspace.discardUnsavedChanges();
  void loadProject(projectId.value);
}

function handleRestoreLocalDraft(): void {
  const restored = workspace.restoreLocalDraft();
  if (!restored) return;
  canvasFlow.value = JSON.parse(JSON.stringify(restored)) as ProjectFlowData;
  pushToast('已恢复本机未保存草稿', 'info');
}

function handleDiscardLocalDraft(): void {
  workspace.discardLocalDraft();
  pushToast('已丢弃本机草稿', 'info', 2000);
}

async function loadProject(id: string): Promise<void> {
  if (!id) return;
  const seq = ++loadSequence;
  loadingProject.value = true;
  loadError.value = '';
  try {
    await workspace.fetchOperatorLibrary();
    const detail = await workspace.openProject(id);
    if (seq !== loadSequence) return;
    if (!detail) return;
    canvasFlow.value = detail.flow ? structuredClone(detail.flow) : { operators: [], connections: [] };
  } catch (err) {
    if (seq !== loadSequence || isStaleSessionError(err)) return;
    loadError.value = describeApiError(err, '加载工程失败');
    // 同组件切向不存在或加载失败的新工程时，清理上一工程画布残留，避免 URL 与画布错位
    if (workspace.currentProject?.id !== id) {
      workspace.clearCurrentProject();
      canvasFlow.value = null;
    }
    pushToast(loadError.value, 'error');
  } finally {
    if (seq === loadSequence) {
      loadingProject.value = false;
    }
  }
}

function requestUnsavedDecision(action: 'leave' | 'switch'): Promise<boolean> {
  if (!workspace.dirty || isReadOnly.value) {
    return Promise.resolve(true);
  }
  if (pendingNavigationResolve) {
    pendingNavigationResolve(false);
    pendingNavigationResolve = null;
  }
  unsavedGuardAction.value = action;
  unsavedGuardSaving.value = false;
  unsavedGuardOpen.value = true;
  return new Promise<boolean>((resolve) => {
    pendingNavigationResolve = resolve;
  });
}

function resolveUnsavedGuard(allow: boolean): void {
  unsavedGuardOpen.value = false;
  unsavedGuardSaving.value = false;
  const resolver = pendingNavigationResolve;
  pendingNavigationResolve = null;
  resolver?.(allow);
}

function handleUnsavedGuardOpenChange(nextOpen: boolean): void {
  if (unsavedGuardSaving.value && !nextOpen) return;
  if (!nextOpen) {
    resolveUnsavedGuard(false);
  }
}

async function handleUnsavedSaveAndContinue(): Promise<void> {
  if (unsavedGuardSaving.value) return;
  unsavedGuardSaving.value = true;
  try {
    const { revision } = await workspace.saveProject();
    pushToast(`工程已保存（rev #${revision ?? '--'}）`, 'success');
    resolveUnsavedGuard(true);
  } catch (err) {
    if (isStaleSessionError(err)) {
      resolveUnsavedGuard(true);
      return;
    }
    pushToast(
      describeApiError(err, '保存工程失败'),
      'error',
      isPersistenceConflictError(err) ? 6000 : 4000
    );
    resolveUnsavedGuard(false);
  } finally {
    unsavedGuardSaving.value = false;
  }
}

function handleUnsavedDiscardAndContinue(): void {
  workspace.discardUnsavedChanges();
  resolveUnsavedGuard(true);
}

onBeforeRouteLeave(async () => {
  return await requestUnsavedDecision('leave');
});

onBeforeRouteUpdate(async (to, from) => {
  if (String(to.params.id ?? '') === String(from.params.id ?? '')) {
    return true;
  }
  return await requestUnsavedDecision('switch');
});

function handleSelectionChange(node: FlowOperatorNode | null): void {
  workspace.setSelectedNode(node);
}

function handleStructureChange(nextFlowRev: number): void {
  if (isReadOnly.value) return;
  workspace.markDirty(nextFlowRev);
}

function handleAddOperator(operator: OperatorMetadata): void {
  if (isReadOnly.value) {
    pushToast('当前账号为只读模式，添加算子需要工程师或管理员权限', 'warning');
    return;
  }
  const added = canvasHostRef.value?.addOperator(operator);
  if (added) {
    pushToast(`已添加算子：${operator.displayName || operator.type}`, 'info', 2000);
  }
}

function handleOperatorDropped(operator: OperatorMetadata): void {
  if (isReadOnly.value) return;
  pushToast(`已拖入算子：${operator.displayName || operator.type}`, 'info', 2000);
}

function handleUpdateParameters(payload: { nodeId: string; patch: Record<string, unknown> }): void {
  if (isReadOnly.value) return;
  const definitions = workspace.selectedMetadata?.parameters as Record<string, unknown>[] | undefined;
  const updated = canvasHostRef.value?.patchNodeParameters(
    payload.nodeId,
    payload.patch,
    definitions
  );
  if (updated) {
    workspace.notifyParameterEdited(payload.nodeId);
  }
}

async function handlePreviewNode(nodeId?: string): Promise<void> {
  if (!canPreview.value) {
    pushToast('当前账号为只读浏览模式，节点预览需要工程师或管理员权限', 'warning');
    return;
  }
  const targetId = nodeId ?? workspace.selectedNode?.id;
  if (!targetId) {
    pushToast('请先选中一个算子节点', 'warning');
    return;
  }
  const res = await workspace.previewNode(targetId);
  if (res?.success) {
    pushToast(`节点预览完成（${res.executionTimeMs ?? 0} ms）`, 'success', 2000);
  } else if (workspace.previewError) {
    pushToast(workspace.previewError, 'error');
  }
}

async function handleExportCurrent(): Promise<void> {
  if (!workspace.currentProject || exportingDraft.value) return;
  exportingDraft.value = true;
  try {
    const { filename, includedUnsavedDraft } = await projectsStore.exportProjectJson({
      projectId: workspace.currentProject.id,
      mode: 'draft',
    });
    pushToast(
      includedUnsavedDraft
        ? `已导出当前草稿（含未保存修改）：${filename}`
        : `已导出当前工程：${filename}`,
      'success'
    );
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '导出工程 JSON 失败'), 'error');
  } finally {
    exportingDraft.value = false;
  }
}

async function handleSave(): Promise<void> {
  if (isReadOnly.value) {
    pushToast('当前账号为只读模式，保存工程需要工程师或管理员权限', 'warning');
    return;
  }
  try {
    const { revision } = await workspace.saveProject();
    pushToast(
      workspace.dirty
        ? `工程已保存（rev #${revision ?? '--'}），期间产生的新修改待再次保存`
        : `工程已保存（rev #${revision ?? '--'}）`,
      workspace.dirty ? 'warning' : 'success'
    );
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(
      describeApiError(err, '保存工程失败'),
      'error',
      isPersistenceConflictError(err) ? 6000 : 4000
    );
  }
}

function handleKeyDown(event: KeyboardEvent): void {
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 's') {
    event.preventDefault();
    void handleSave();
  }
}

function handleSplitterLayout(): void {
  window.requestAnimationFrame(() => {
    canvasHostRef.value?.resizeCanvas();
  });
}

onMounted(() => {
  workspace.setFlowSnapshotProvider(() => canvasHostRef.value?.serializeFlow() ?? null);
  window.addEventListener('keydown', handleKeyDown);
  void loadProject(projectId.value);
});

watch(projectId, (nextId, prevId) => {
  if (nextId && nextId !== prevId) {
    void loadProject(nextId);
  }
});

onUnmounted(() => {
  if (pendingNavigationResolve) {
    pendingNavigationResolve(false);
    pendingNavigationResolve = null;
  }
  window.removeEventListener('keydown', handleKeyDown);
  workspace.invalidatePendingPreview();
  workspace.setFlowSnapshotProvider(null);
});
</script>

<template>
  <div class="flex h-full flex-col overflow-hidden bg-bg">
    <!-- Teleport Workspace Actions Directly into Single 52px AppShell Topbar -->
    <Teleport v-if="topbarActionsReady" :to="STUDIO_TOPBAR_ACTIONS_SELECTOR">
      <UiButton
        variant="ghost"
        size="xs"
        title="适应画布视口"
        data-testid="btn-fit-canvas"
        @click="canvasHostRef?.fitToView()"
      >
        <Maximize2 class="size-3.5 shrink-0" />
        <span class="hidden xl:inline">适应视口</span>
      </UiButton>

      <UiButton
        variant="ghost"
        size="xs"
        :disabled="!workspace.currentProject || exportingDraft"
        :title="
          workspace.dirty
            ? '导出当前工作台草稿 JSON（包含未保存修改）'
            : '导出当前工程 JSON'
        "
        data-testid="btn-export-draft-json"
        @click="handleExportCurrent"
      >
        <Download class="size-3.5 shrink-0" />
        <span class="hidden xl:inline">{{ workspace.dirty ? '导出草稿' : '导出' }}</span>
      </UiButton>

      <UiButton
        variant="secondary"
        size="xs"
        :disabled="loadingProject"
        title="从服务端重新加载最新权威工程"
        data-testid="btn-reload-project"
        @click="requestReloadProject"
      >
        <RefreshCw class="size-3.5 shrink-0" :class="loadingProject && 'animate-spin'" />
        <span class="hidden lg:inline">重载</span>
      </UiButton>

      <UiButton
        variant="secondary"
        size="xs"
        :disabled="!canPreview || !workspace.selectedNode || workspace.previewLoading"
        :title="!canPreview ? '只读浏览模式：节点预览需要工程师或管理员权限' : '预览当前选中节点'"
        data-testid="btn-topbar-preview"
        @click="handlePreviewNode()"
      >
        <Play class="size-3.5 shrink-0 text-action" />
        <span class="hidden md:inline">预览</span>
      </UiButton>

      <UiButton
        variant="primary"
        size="xs"
        :disabled="isReadOnly || workspace.saving || !workspace.currentProject"
        :title="isReadOnly ? '只读模式：保存工程需要工程师或管理员权限' : '保存工程 (Ctrl+S)'"
        data-testid="btn-save-project"
        @click="handleSave"
      >
        <Save class="size-3.5 shrink-0" />
        <span>{{ workspace.saving ? '保存中...' : '保存' }}</span>
      </UiButton>
    </Teleport>

    <!-- Conflict / Error Banner -->
    <div
      v-if="workspace.conflictMessage || loadError"
      class="mx-2 mt-2 flex shrink-0 items-center justify-between gap-3 rounded-lg border border-ng/35 bg-ng-soft px-3.5 py-2 text-xs text-ng-soft-fg"
      data-testid="workspace-conflict-banner"
    >
      <div class="flex items-center gap-2 min-w-0">
        <AlertTriangle class="size-4 shrink-0 text-ng" />
        <span class="truncate font-medium">{{ workspace.conflictMessage || loadError }}</span>
      </div>
      <div class="flex shrink-0 items-center gap-1.5">
        <UiButton
          v-if="loadError && !workspace.currentProject"
          variant="secondary"
          size="xs"
          data-testid="btn-back-to-projects"
          @click="router.push({ name: 'projects' })"
        >
          返回工程列表
        </UiButton>
        <UiButton variant="danger" size="xs" data-testid="btn-refresh-authoritative" @click="requestReloadProject">
          刷新权威版本
        </UiButton>
      </div>
    </div>

    <!-- Four-Island Floating Workbench (8px breathing gap, zero edge-to-edge iron bars) -->
    <div class="flex flex-1 min-h-0 gap-2 p-2 overflow-hidden">
      <!-- Island 1: Fixed 68px Operator Icon Rail + Floating Flyout -->
      <OperatorSidebar
        :operators="workspace.operators"
        :loading="workspace.loadingOperators"
        :read-only="isReadOnly"
        @add-operator="handleAddOperator"
      />

      <!-- Islands 2, 3, 4: Full-Height Inspector | Dominant Engineering Canvas | Full-Height Preview Workbench -->
      <div class="flex-1 min-w-0 h-full overflow-hidden">
        <SplitterGroup direction="horizontal" class="h-full w-full" @layout="handleSplitterLayout">
          <!-- Island 2: Full-Height Property Inspector (min 232px) -->
          <SplitterPanel :default-size="21" :min-size="16" :max-size="30" class="min-w-[232px] h-full">
            <ParameterPanel
              :project-id="projectId"
              :node="workspace.selectedNode"
              :metadata="workspace.selectedMetadata"
              :read-only="isReadOnly"
              @update-parameters="handleUpdateParameters"
            />
          </SplitterPanel>

          <SplitterResizeHandle
            class="group relative w-2 shrink-0 cursor-col-resize flex items-center justify-center focus:outline-none"
          >
            <span class="h-10 w-0.5 rounded-full bg-transparent group-hover:bg-action/65 group-active:bg-action transition-colors" />
          </SplitterResizeHandle>

          <!-- Island 3: Dominant Cool-Gray Engineering Canvas (min 360px) -->
          <SplitterPanel :default-size="51" :min-size="32" class="min-w-[360px] h-full">
            <FlowCanvasHost
              ref="canvasHostRef"
              :flow="canvasFlow"
              :operator-map="workspace.operatorMap"
              :read-only="isReadOnly"
              @selection-change="handleSelectionChange"
              @structure-change="handleStructureChange"
              @run-node="(id) => handlePreviewNode(id)"
              @operator-dropped="handleOperatorDropped"
            />
          </SplitterPanel>

          <SplitterResizeHandle
            class="group relative w-2 shrink-0 cursor-col-resize flex items-center justify-center focus:outline-none"
          >
            <span class="h-10 w-0.5 rounded-full bg-transparent group-hover:bg-action/65 group-active:bg-action transition-colors" />
          </SplitterResizeHandle>

          <!-- Island 4: Full-Height Preview Workbench (min 260px) -->
          <SplitterPanel :default-size="28" :min-size="20" :max-size="40" class="min-w-[260px] h-full">
            <NodePreviewPanel
              :node="workspace.selectedNode"
              :can-preview="canPreview"
              :loading="workspace.previewLoading"
              :pending-debounce="workspace.previewPendingDebounce"
              :stale="workspace.previewStale"
              :auto-preview-enabled="workspace.autoPreviewEnabled"
              :cost-policy="workspace.selectedPreviewPolicy"
              :result="workspace.previewResult"
              :error="workspace.previewError"
              :preview-warning="workspace.previewWarning"
              :image-source-kind="workspace.previewImageSourceKind"
              :last-updated-at="workspace.previewLastUpdatedAt"
              :input-image-name="workspace.previewInputImageName"
              @select-input-image="(payload) => workspace.setPreviewInputImage(payload.base64, payload.fileName)"
              @toggle-auto-preview="(enabled) => workspace.setAutoPreviewEnabled(enabled)"
              @manual-preview="handlePreviewNode()"
              @cancel-preview="workspace.cancelPreview()"
            />
          </SplitterPanel>
        </SplitterGroup>
      </div>
    </div>

    <!-- Unsaved Changes Navigation Guard Dialog (onBeforeRouteLeave + onBeforeRouteUpdate) -->
    <DialogRoot :open="unsavedGuardOpen" @update:open="handleUnsavedGuardOpenChange">
      <DialogPortal>
        <DialogOverlay class="fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
        <DialogContent
          class="fixed top-1/2 left-1/2 z-[160] w-[min(430px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[10px] border border-border bg-surface p-5 cv-shadow-float focus:outline-none"
          data-testid="workspace-unsaved-guard-dialog"
        >
          <DialogTitle class="text-sm font-semibold text-fg">
            {{ unsavedGuardAction === 'switch' ? '切换工程前有未保存修改' : '离开工作台前有未保存修改' }}
          </DialogTitle>
          <DialogDescription class="mt-2 text-xs leading-relaxed text-fg-muted">
            当前工程“{{ workspace.currentProject?.name || '未命名工程' }}”存在尚未保存的流程或参数修改。您可以先保存后再继续，或放弃未保存修改。
          </DialogDescription>
          <div class="mt-5 flex flex-wrap items-center justify-end gap-2">
            <UiButton
              variant="secondary"
              size="sm"
              :disabled="unsavedGuardSaving"
              data-testid="unsaved-guard-stay-btn"
              @click="resolveUnsavedGuard(false)"
            >
              留在当前工程
            </UiButton>
            <UiButton
              variant="danger"
              size="sm"
              :disabled="unsavedGuardSaving"
              data-testid="unsaved-guard-discard-btn"
              @click="handleUnsavedDiscardAndContinue"
            >
              放弃修改并继续
            </UiButton>
            <UiButton
              variant="primary"
              size="sm"
              :disabled="unsavedGuardSaving"
              data-testid="unsaved-guard-save-btn"
              @click="handleUnsavedSaveAndContinue"
            >
              <Loader2 v-if="unsavedGuardSaving" class="size-3.5 animate-spin" />
              <span>{{ unsavedGuardSaving ? '保存中...' : '保存并继续' }}</span>
            </UiButton>
          </div>
        </DialogContent>
      </DialogPortal>
    </DialogRoot>
    <!-- Dirty Reload Confirmation Dialog -->
    <DialogRoot v-model:open="reloadConfirmOpen">
      <DialogPortal>
        <DialogOverlay class="fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
        <DialogContent
          class="fixed top-1/2 left-1/2 z-[160] w-[min(420px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[10px] border border-border bg-surface p-5 cv-shadow-float focus:outline-none"
          data-testid="workspace-reload-confirm-dialog"
        >
          <DialogTitle class="text-sm font-semibold text-fg">重新加载将丢弃未保存修改</DialogTitle>
          <DialogDescription class="mt-2 text-xs leading-relaxed text-fg-muted">
            当前工程存在尚未保存的修改。继续重载将丢弃当前画布修改及本机草稿，并拉取服务端最新权威版本。
          </DialogDescription>
          <div class="mt-5 flex items-center justify-end gap-2">
            <UiButton variant="secondary" size="sm" data-testid="reload-confirm-cancel-btn" @click="reloadConfirmOpen = false">
              取消
            </UiButton>
            <UiButton variant="danger" size="sm" data-testid="reload-confirm-proceed-btn" @click="confirmReloadProject">
              丢弃并重载
            </UiButton>
          </div>
        </DialogContent>
      </DialogPortal>
    </DialogRoot>
    <!-- Local Draft Recovery Modal Dialog -->
    <DialogRoot :open="Boolean(workspace.pendingLocalDraft && !isReadOnly)">
      <DialogPortal>
        <DialogOverlay class="fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
        <DialogContent
          class="fixed top-1/2 left-1/2 z-[160] w-[min(430px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[10px] border border-border bg-surface p-5 cv-shadow-float focus:outline-none"
          data-testid="workspace-local-draft-dialog"
          @escape-key-down.prevent
          @pointer-down-outside.prevent
          @interact-outside.prevent
        >
          <DialogTitle class="flex items-center gap-2 text-sm font-semibold text-fg">
            <AlertTriangle class="size-4 shrink-0 text-warn" />
            <span>检测到本机未保存草稿</span>
          </DialogTitle>
          <DialogDescription class="mt-2 text-xs leading-relaxed text-fg-muted">
            发现本机未保存草稿（{{ pendingDraftMeta }}）。请先选择恢复本机草稿或丢弃草稿，再继续操作画布。
          </DialogDescription>
          <div class="mt-5 flex items-center justify-end gap-2">
            <UiButton variant="secondary" size="sm" data-testid="btn-discard-local-draft" @click="handleDiscardLocalDraft">
              丢弃草稿
            </UiButton>
            <UiButton variant="primary" size="sm" data-testid="btn-restore-local-draft" @click="handleRestoreLocalDraft">
              恢复本机草稿
            </UiButton>
          </div>
        </DialogContent>
      </DialogPortal>
    </DialogRoot>
  </div>
</template>
