<script setup lang="ts">
import { computed, inject, onMounted, onUnmounted, ref, shallowRef, watch } from 'vue';
import { onBeforeRouteLeave, onBeforeRouteUpdate, useRoute, useRouter } from 'vue-router';
import { SplitterGroup, SplitterPanel, SplitterResizeHandle } from 'reka-ui';
import { Save, Maximize2, RefreshCw, AlertTriangle, Play, Download, Variable, ShieldCheck } from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import { describeApiError, isPersistenceConflictError, isStaleSessionError } from '@/lib/apiClient';
import { STUDIO_TOPBAR_ACTIONS_SELECTOR, STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import { pushToast } from '@/lib/toast';
import { mergeFlowWithBaseMetadata } from '@/lib/utils';
import UiButton from '@/components/ui/UiButton.vue';
import OperatorSidebar from '@/components/workspace/OperatorSidebar.vue';
import FlowCanvasHost from '@/components/workspace/FlowCanvasHost.vue';
import ParameterPanel from '@/components/workspace/ParameterPanel.vue';
import RoiEditorPanel from '@/components/workspace/RoiEditorPanel.vue';
import NodePreviewPanel from '@/components/workspace/NodePreviewPanel.vue';
import WorkspaceDialogs from '@/components/workspace/WorkspaceDialogs.vue';
import GlobalVariableDialog from '@/components/workspace/GlobalVariableDialog.vue';
import FinalDecisionDialog from '@/components/workspace/FinalDecisionDialog.vue';
import type { DecisionConfigurationDto } from '@/types/decision';
import type { ProjectGlobalVariableSchema } from '@/types/globalVariables';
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
const globalVariablesDialogOpen = ref(false);
const finalDecisionDialogOpen = ref(false);
const dialogFlowSnapshot = shallowRef<ProjectFlowData | null>(null);

// Unsaved changes navigation guard state (covers both leave & same-component project switch)
const unsavedGuardOpen = ref(false);
const unsavedGuardAction = ref<'leave' | 'switch'>('leave');
const unsavedGuardSaving = ref(false);
let pendingNavigationResolve: ((allow: boolean) => void) | null = null;
let loadSequence = 0;

const projectId = computed(() => String(route.params.id ?? ''));
const isReadOnly = computed(() => auth.isAuthenticated && !auth.canEditProject);
const canPreview = computed(() => !auth.isAuthenticated || auth.canPreviewDraft);
const roiSourceImageBase64 = computed(
  () => workspace.previewResult?.inputImageBase64 || workspace.previewInputImageBase64 || null
);
const dialogDecisionConfiguration = computed<Record<string, unknown> | null>(() => {
  if (
    dialogFlowSnapshot.value &&
    Object.prototype.hasOwnProperty.call(dialogFlowSnapshot.value, 'decisionConfiguration')
  ) {
    return dialogFlowSnapshot.value.decisionConfiguration ?? null;
  }
  return workspace.currentProject?.flow?.decisionConfiguration ?? null;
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

function captureDialogFlowSnapshot(): ProjectFlowData | null {
  return mergeFlowWithBaseMetadata(
    canvasHostRef.value?.serializeFlow() ?? null,
    workspace.currentProject?.flow ?? null
  );
}

function openGlobalVariablesDialog(): void {
  if (!workspace.currentProject) return;
  dialogFlowSnapshot.value = captureDialogFlowSnapshot();
  globalVariablesDialogOpen.value = true;
}

function openFinalDecisionDialog(): void {
  if (!workspace.currentProject) return;
  dialogFlowSnapshot.value = captureDialogFlowSnapshot();
  finalDecisionDialogOpen.value = true;
}

function handleApplyGlobalVariables(schema: ProjectGlobalVariableSchema): void {
  const plainSchema = schema as unknown as Record<string, unknown>;
  canvasHostRef.value?.setGlobalVariableSchema(plainSchema);
  workspace.setGlobalVariables(plainSchema);
  pushToast('已应用到工程草稿，请保存生效', 'success', 2500);
}

function handleApplyDecisionConfiguration(config: DecisionConfigurationDto | null): void {
  const plainConfig = config ? (config as unknown as Record<string, unknown>) : null;
  canvasHostRef.value?.setDecisionConfiguration(plainConfig);
  workspace.setDecisionConfiguration(plainConfig);
  pushToast('已应用到工程草稿，请保存生效', 'success', 2500);
}

async function loadProject(id: string): Promise<void> {
  if (!id) return;
  const seq = ++loadSequence;
  loadingProject.value = true;
  loadError.value = '';
  globalVariablesDialogOpen.value = false;
  finalDecisionDialogOpen.value = false;
  dialogFlowSnapshot.value = null;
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

onBeforeRouteLeave(() => requestUnsavedDecision('leave'));
onBeforeRouteUpdate((to, from) =>
  String(to.params.id ?? '') === String(from.params.id ?? '') ? true : requestUnsavedDecision('switch')
);

const handleSelectionChange = (node: FlowOperatorNode | null): void => workspace.setSelectedNode(node);
const handleStructureChange = (nextFlowRev: number): void => { if (!isReadOnly.value) workspace.markDirty(nextFlowRev); };
const handleOperatorDropped = (operator: OperatorMetadata): void => {
  if (!isReadOnly.value) pushToast(`已拖入算子：${operator.displayName || operator.type}`, 'info', 2000);
};
const handleSplitterLayout = (): void => { window.requestAnimationFrame(() => canvasHostRef.value?.resizeCanvas()); };

function handleAddOperator(operator: OperatorMetadata): void {
  if (isReadOnly.value) {
    pushToast('当前账号为只读模式，添加算子需要工程师或管理员权限', 'warning');
    return;
  }
  if (canvasHostRef.value?.addOperator(operator)) {
    pushToast(`已添加算子：${operator.displayName || operator.type}`, 'info', 2000);
  }
}

function handleUpdateParameters(payload: { nodeId: string; patch: Record<string, unknown> }): void {
  if (isReadOnly.value) return;
  const definitions = workspace.selectedMetadata?.parameters as Record<string, unknown>[] | undefined;
  if (canvasHostRef.value?.patchNodeParameters(payload.nodeId, payload.patch, definitions)) {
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
      <UiButton variant="ghost" size="xs" :disabled="!workspace.currentProject" title="管理工程全局变量与算子绑定" data-testid="btn-open-global-variables" @click="openGlobalVariablesDialog">
        <Variable class="size-3.5 shrink-0" />
        <span class="hidden xl:inline">全局变量</span>
      </UiButton>
      <UiButton variant="ghost" size="xs" :disabled="!workspace.currentProject" title="配置工程最终 OK/NG 判定来源" data-testid="btn-open-final-decision" @click="openFinalDecisionDialog">
        <ShieldCheck class="size-3.5 shrink-0" />
        <span class="hidden xl:inline">最终判定</span>
      </UiButton>
      <UiButton variant="ghost" size="xs" title="适应画布视口" data-testid="btn-fit-canvas" @click="canvasHostRef?.fitToView()">
        <Maximize2 class="size-3.5 shrink-0" />
        <span class="hidden xl:inline">适应视口</span>
      </UiButton>
      <UiButton
        variant="ghost" size="xs" :disabled="!workspace.currentProject || exportingDraft"
        :title="workspace.dirty ? '导出当前工作台草稿 JSON（包含未保存修改）' : '导出当前工程 JSON'"
        data-testid="btn-export-draft-json" @click="handleExportCurrent"
      >
        <Download class="size-3.5 shrink-0" />
        <span class="hidden xl:inline">{{ workspace.dirty ? '导出草稿' : '导出' }}</span>
      </UiButton>
      <UiButton variant="secondary" size="xs" :disabled="loadingProject" title="从服务端重新加载最新权威工程" data-testid="btn-reload-project" @click="requestReloadProject">
        <RefreshCw class="size-3.5 shrink-0" :class="loadingProject && 'animate-spin'" />
        <span class="hidden lg:inline">重载</span>
      </UiButton>
      <UiButton
        variant="secondary" size="xs" :disabled="!canPreview || !workspace.selectedNode || workspace.previewLoading"
        :title="!canPreview ? '只读浏览模式：节点预览需要工程师或管理员权限' : '预览当前选中节点'"
        data-testid="btn-topbar-preview" @click="handlePreviewNode()"
      >
        <Play class="size-3.5 shrink-0 text-action" />
        <span class="hidden md:inline">预览</span>
      </UiButton>
      <UiButton
        variant="primary" size="xs" :disabled="isReadOnly || workspace.saving || !workspace.currentProject"
        :title="isReadOnly ? '只读模式：保存工程需要工程师或管理员权限' : '保存工程 (Ctrl+S)'"
        data-testid="btn-save-project" @click="handleSave"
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
              :global-variables="workspace.currentProject?.globalVariables ?? null"
              :read-only="isReadOnly"
              @update-parameters="handleUpdateParameters"
            >
              <template #roi-editor="{ node, metadata, readOnly }">
                <RoiEditorPanel
                  class="mb-4"
                  :node="node"
                  :metadata="metadata"
                  :source-image-base64="roiSourceImageBase64"
                  :read-only="readOnly"
                  @update-parameters="handleUpdateParameters"
                />
              </template>
            </ParameterPanel>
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
              :global-variables="workspace.currentProject?.globalVariables ?? null"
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

    <WorkspaceDialogs
      :unsaved-guard-open="unsavedGuardOpen"
      :unsaved-guard-action="unsavedGuardAction"
      :unsaved-guard-saving="unsavedGuardSaving"
      :project-name="workspace.currentProject?.name || ''"
      :reload-confirm-open="reloadConfirmOpen"
      :local-draft-open="Boolean(workspace.pendingLocalDraft && !isReadOnly)"
      :pending-local-draft="workspace.pendingLocalDraft"
      :persistence-revision="workspace.persistenceRevision"
      @unsaved-open-change="handleUnsavedGuardOpenChange"
      @unsaved-stay="resolveUnsavedGuard(false)"
      @unsaved-discard="handleUnsavedDiscardAndContinue"
      @unsaved-save="handleUnsavedSaveAndContinue"
      @update:reload-confirm-open="(v) => (reloadConfirmOpen = v)"
      @reload-confirm="confirmReloadProject"
      @draft-discard="handleDiscardLocalDraft"
      @draft-restore="handleRestoreLocalDraft"
    />

    <GlobalVariableDialog
      v-model:open="globalVariablesDialogOpen"
      :schema="workspace.currentProject?.globalVariables ?? null"
      :flow="dialogFlowSnapshot"
      :read-only="isReadOnly"
      @apply="handleApplyGlobalVariables"
    />

    <FinalDecisionDialog
      v-model:open="finalDecisionDialogOpen"
      :project-id="workspace.currentProject?.id ?? projectId"
      :decision-configuration="dialogDecisionConfiguration"
      :flow="dialogFlowSnapshot"
      :operator-map="workspace.operatorMap"
      :read-only="isReadOnly"
      @apply="handleApplyDecisionConfiguration"
    />
  </div>
</template>
