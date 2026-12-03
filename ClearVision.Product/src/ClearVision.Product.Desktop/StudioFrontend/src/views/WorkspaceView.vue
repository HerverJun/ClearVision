<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, shallowRef, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { SplitterGroup, SplitterPanel, SplitterResizeHandle } from 'reka-ui';
import { ArrowLeft, Save, Maximize2, RefreshCw, AlertTriangle, Play } from 'lucide-vue-next';
import { useWorkspaceStore } from '@/stores/workspace';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import OperatorSidebar from '@/components/workspace/OperatorSidebar.vue';
import FlowCanvasHost from '@/components/workspace/FlowCanvasHost.vue';
import ParameterPanel from '@/components/workspace/ParameterPanel.vue';
import NodePreviewPanel from '@/components/workspace/NodePreviewPanel.vue';
import type { FlowOperatorNode, OperatorMetadata, ProjectFlowData } from '@/types/studio';

const route = useRoute();
const router = useRouter();
const workspace = useWorkspaceStore();

const canvasHostRef = ref<InstanceType<typeof FlowCanvasHost> | null>(null);
const loadingProject = ref(false);
const loadError = ref('');
const canvasFlow = shallowRef<ProjectFlowData | null>(null);

const projectId = computed(() => String(route.params.id ?? ''));
const selectedMetadata = computed(() =>
  workspace.selectedNode ? workspace.operatorMap.get(workspace.selectedNode.type) : undefined
);

async function loadProject(id: string): Promise<void> {
  if (!id) return;
  loadingProject.value = true;
  loadError.value = '';
  try {
    await workspace.fetchOperatorLibrary();
    const detail = await workspace.openProject(id);
    canvasFlow.value = detail.flow ? structuredClone(detail.flow) : { operators: [], connections: [] };
  } catch (err) {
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
  workspace.markDirty(nextFlowRev);
}

function handleAddOperator(operator: OperatorMetadata): void {
  const added = canvasHostRef.value?.addOperator(operator);
  if (added) {
    pushToast(`已添加算子：${operator.displayName || operator.type}`, 'info', 2000);
  }
}

function handleUpdateParameter(payload: { nodeId: string; name: string; value: unknown }): void {
  const definitions = selectedMetadata.value?.parameters as Record<string, unknown>[] | undefined;
  canvasHostRef.value?.patchNodeParameters(
    payload.nodeId,
    { [payload.name]: payload.value },
    definitions
  );
}

async function handlePreviewNode(nodeId?: string): Promise<void> {
  const targetId = nodeId ?? workspace.selectedNode?.id;
  if (!targetId) {
    pushToast('请先选中一个算子节点', 'warning');
    return;
  }
  const res = await workspace.previewNode(targetId);
  if (res?.success) {
    pushToast(`节点预览完成（${res.executionTimeMs ?? 0} ms）`, 'success', 2200);
  } else if (workspace.previewError) {
    pushToast(workspace.previewError, 'error');
  }
}

async function handleSave(): Promise<void> {
  const outcome = await workspace.saveProject();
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
  workspace.cancelPreview();
  workspace.setFlowSnapshotProvider(null);
});
</script>

<template>
  <div class="flex h-full flex-col overflow-hidden bg-bg">
    <!-- Compact Workspace Command Bar -->
    <div class="flex h-9 shrink-0 items-center justify-between border-b border-border bg-surface px-3">
      <div class="flex items-center gap-2 min-w-0">
        <UiButton variant="ghost" size="xs" data-testid="btn-back-projects" @click="router.push({ name: 'projects' })">
          <ArrowLeft class="size-3.5" />
          工程列表
        </UiButton>
        <span class="text-border-strong">/</span>
        <span class="truncate text-xs font-semibold text-fg" data-testid="workspace-project-name">
          {{ workspace.currentProject?.name || '加载中...' }}
        </span>
        <span
          v-if="workspace.persistenceRevision !== null"
          class="rounded border border-border bg-bg px-1.5 py-0.5 font-mono text-[10px] tabular-nums text-fg-muted"
          data-testid="workspace-revision-badge"
        >
          rev #{{ workspace.persistenceRevision }}
        </span>
        <span v-if="workspace.dirty" class="rounded bg-warn-soft px-1.5 py-0.5 text-[10px] font-medium text-warn">
          未保存
        </span>
      </div>

      <div class="flex items-center gap-1.5">
        <UiButton variant="ghost" size="xs" title="适应画布" @click="canvasHostRef?.fitToView()">
          <Maximize2 class="size-3.5" />
          适应视口
        </UiButton>
        <UiButton
          variant="secondary"
          size="xs"
          :disabled="loadingProject"
          title="从服务端重新加载最新权威工程"
          data-testid="btn-reload-project"
          @click="loadProject(projectId)"
        >
          <RefreshCw class="size-3" :class="loadingProject && 'animate-spin'" />
          重新加载
        </UiButton>
        <UiButton
          variant="secondary"
          size="xs"
          :disabled="!workspace.selectedNode || workspace.previewLoading"
          @click="handlePreviewNode()"
        >
          <Play class="size-3" />
          预览选中节点
        </UiButton>
        <UiButton
          variant="primary"
          size="xs"
          :disabled="workspace.saving || !workspace.currentProject"
          data-testid="btn-save-project"
          @click="handleSave"
        >
          <Save class="size-3" />
          <span>{{ workspace.saving ? '保存中...' : '保存 (Ctrl+S)' }}</span>
        </UiButton>
      </div>
    </div>

    <!-- Conflict / Error Banner -->
    <div
      v-if="workspace.conflictMessage || loadError"
      class="flex shrink-0 items-center justify-between gap-3 border-b border-ng/40 bg-ng-soft px-3 py-1.5 text-xs text-ng"
      data-testid="workspace-conflict-banner"
    >
      <div class="flex items-center gap-2 min-w-0">
        <AlertTriangle class="size-4 shrink-0" />
        <span class="truncate">{{ workspace.conflictMessage || loadError }}</span>
      </div>
      <UiButton variant="danger" size="xs" @click="loadProject(projectId)">
        刷新权威版本
      </UiButton>
    </div>

    <!-- Three-Pane Resizable Studio Workbench via Reka UI Splitter -->
    <div class="flex-1 min-h-0 overflow-hidden">
      <SplitterGroup direction="horizontal" class="h-full w-full" @layout="handleSplitterLayout">
        <SplitterPanel :default-size="18" :min-size="13" :max-size="30" class="min-w-0">
          <OperatorSidebar
            :operators="workspace.operators"
            :loading="workspace.loadingOperators"
            @add-operator="handleAddOperator"
          />
        </SplitterPanel>

        <SplitterResizeHandle class="w-1 bg-border hover:bg-action/70 transition-colors cursor-col-resize" />

        <SplitterPanel :default-size="52" :min-size="30" class="min-w-0">
          <FlowCanvasHost
            ref="canvasHostRef"
            :flow="canvasFlow"
            :operator-map="workspace.operatorMap"
            @selection-change="handleSelectionChange"
            @structure-change="handleStructureChange"
            @run-node="(id) => handlePreviewNode(id)"
          />
        </SplitterPanel>

        <SplitterResizeHandle class="w-1 bg-border hover:bg-action/70 transition-colors cursor-col-resize" />

        <SplitterPanel :default-size="30" :min-size="20" :max-size="45" class="min-w-0">
          <SplitterGroup direction="vertical" class="h-full w-full">
            <SplitterPanel :default-size="56" :min-size="25" class="min-h-0">
              <ParameterPanel
                :node="workspace.selectedNode"
                :metadata="selectedMetadata"
                :preview-loading="workspace.previewLoading"
                @update-parameter="handleUpdateParameter"
                @preview-node="(id) => handlePreviewNode(id)"
              />
            </SplitterPanel>

            <SplitterResizeHandle class="h-1 bg-border hover:bg-action/70 transition-colors cursor-row-resize" />

            <SplitterPanel :default-size="44" :min-size="20" class="min-h-0">
              <NodePreviewPanel
                :loading="workspace.previewLoading"
                :result="workspace.previewResult"
                :error="workspace.previewError"
                :input-image-name="workspace.previewInputImageName"
                @select-input-image="(payload) => workspace.setPreviewInputImage(payload.base64, payload.fileName)"
              />
            </SplitterPanel>
          </SplitterGroup>
        </SplitterPanel>
      </SplitterGroup>
    </div>
  </div>
</template>
