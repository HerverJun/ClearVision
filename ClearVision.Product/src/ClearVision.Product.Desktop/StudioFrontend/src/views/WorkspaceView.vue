<script setup lang="ts">
import { computed, inject, onMounted, onUnmounted, ref, shallowRef, watch } from 'vue';
import { useRoute } from 'vue-router';
import { SplitterGroup, SplitterPanel, SplitterResizeHandle } from 'reka-ui';
import { Save, Maximize2, RefreshCw, AlertTriangle, Play } from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useWorkspaceStore } from '@/stores/workspace';
import { isStaleSessionError } from '@/lib/apiClient';
import {
  STUDIO_TOPBAR_ACTIONS_SELECTOR,
  STUDIO_TOPBAR_READY_KEY,
} from '@/lib/topbarSlot';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import OperatorSidebar from '@/components/workspace/OperatorSidebar.vue';
import FlowCanvasHost from '@/components/workspace/FlowCanvasHost.vue';
import ParameterPanel from '@/components/workspace/ParameterPanel.vue';
import NodePreviewPanel from '@/components/workspace/NodePreviewPanel.vue';
import type { FlowOperatorNode, OperatorMetadata, ProjectFlowData } from '@/types/studio';

const route = useRoute();
const auth = useAuthStore();
const workspace = useWorkspaceStore();
const topbarActionsReady = inject(STUDIO_TOPBAR_READY_KEY, ref(false));

const canvasHostRef = ref<InstanceType<typeof FlowCanvasHost> | null>(null);
const loadingProject = ref(false);
const loadError = ref('');
const canvasFlow = shallowRef<ProjectFlowData | null>(null);

const projectId = computed(() => String(route.params.id ?? ''));
const isReadOnly = computed(() => auth.isAuthenticated && !auth.canEditProject);
const canPreview = computed(() => !auth.isAuthenticated || auth.canPreviewDraft);

async function loadProject(id: string): Promise<void> {
  if (!id) return;
  loadingProject.value = true;
  loadError.value = '';
  try {
    await workspace.fetchOperatorLibrary();
    const detail = await workspace.openProject(id);
    if (!detail) return;
    canvasFlow.value = detail.flow ? structuredClone(detail.flow) : { operators: [], connections: [] };
  } catch (err) {
    if (isStaleSessionError(err)) return;
    loadError.value = err instanceof Error ? err.message : '加载工程失败';
    pushToast(loadError.value, 'error');
  } finally {
    loadingProject.value = false;
  }
}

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

async function handleSave(): Promise<void> {
  if (isReadOnly.value) {
    pushToast('当前账号为只读模式，保存工程需要工程师或管理员权限', 'warning');
    return;
  }
  const outcome = await workspace.saveProject();
  if (outcome.staleSession) return;
  if (outcome.saved) {
    pushToast(`工程已保存（rev #${outcome.revision ?? '--'}）`, 'success');
  } else if (outcome.conflict) {
    pushToast(outcome.errorMessage || '工程版本冲突，保存已拒绝', 'error', 6000);
  } else if (outcome.errorMessage) {
    pushToast(outcome.errorMessage, 'error');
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
        variant="secondary"
        size="xs"
        :disabled="loadingProject"
        title="从服务端重新加载最新权威工程"
        data-testid="btn-reload-project"
        @click="loadProject(projectId)"
      >
        <RefreshCw class="size-3 shrink-0" :class="loadingProject && 'animate-spin'" />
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
        <Play class="size-3 shrink-0 text-action" />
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
      <UiButton variant="danger" size="xs" @click="loadProject(projectId)">
        刷新权威版本
      </UiButton>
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
  </div>
</template>
