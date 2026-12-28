<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, shallowRef, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { SplitterGroup, SplitterPanel, SplitterResizeHandle } from 'reka-ui';
import { AlertTriangle } from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import { describeApiError, isPersistenceConflictError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import { mergeFlowWithBaseMetadata, safePanelStorage } from '@/lib/utils';
import { useWorkspacePanelFocus } from '@/lib/useWorkspacePanelFocus';
import { useWorkspaceGlobalVariableBindings } from '@/lib/useWorkspaceGlobalVariableBindings';
import { useWorkspaceUnsavedGuard } from '@/lib/useWorkspaceUnsavedGuard';
import type { FlowTemplateDto } from '@/lib/templateFlowConverter';
import { buildNodeRuntimeStatuses } from '@/lib/flowNodeVisuals';
import UiButton from '@/components/ui/UiButton.vue';
import WorkspaceTopbarActions from '@/components/workspace/WorkspaceTopbarActions.vue';
import OperatorSidebar from '@/components/workspace/OperatorSidebar.vue';
import FlowCanvasHost from '@/components/workspace/FlowCanvasHost.vue';
import ParameterPanel from '@/components/workspace/ParameterPanel.vue';
import RoiEditorPanel from '@/components/workspace/RoiEditorPanel.vue';
import NPointCalibrationWorkbench from '@/components/workspace/NPointCalibrationWorkbench.vue';
import ParameterRecommendBar from '@/components/workspace/ParameterRecommendBar.vue';
import NodePreviewPanel from '@/components/workspace/NodePreviewPanel.vue';
import WireSequenceAssistBar from '@/components/workspace/WireSequenceAssistBar.vue';
import WorkspaceDialogs from '@/components/workspace/WorkspaceDialogs.vue';
import GlobalVariableDialog from '@/components/workspace/GlobalVariableDialog.vue';
import FinalDecisionDialog from '@/components/workspace/FinalDecisionDialog.vue';
import TemplateLibraryDialog from '@/components/workspace/TemplateLibraryDialog.vue';
import ExportRuntimePackageDialog from '@/components/projects/ExportRuntimePackageDialog.vue';
import type { DecisionConfigurationDto } from '@/types/decision';
import { normalizeGlobalVariableSchema } from '@/engine/features/global-variables/globalVariableStore.js';
import type { FlowOperatorNode, OperatorMetadata, ProjectFlowData } from '@/types/studio';

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();
const projectsStore = useProjectsStore();
const workspace = useWorkspaceStore();

const canvasHostRef = ref<InstanceType<typeof FlowCanvasHost> | null>(null);
const workbenchContainerRef = ref<HTMLElement | null>(null);
const inspectorPanelRef = ref<InstanceType<typeof SplitterPanel> | null>(null);
const previewPanelRef = ref<InstanceType<typeof SplitterPanel> | null>(null);
let workbenchResizeObserver: ResizeObserver | null = null;
const loadingProject = ref(false);
const loadError = ref('');
const canvasFlow = shallowRef<ProjectFlowData | null>(null);
const exportingDraft = ref(false);
const reloadConfirmOpen = ref(false);
const globalVariablesDialogOpen = ref(false);
const globalVariablesInitialId = ref<string | null>(null);
const finalDecisionDialogOpen = ref(false);
const templateLibraryOpen = ref(false);
const runtimePackageDialogOpen = ref(false);
const dialogFlowSnapshot = shallowRef<ProjectFlowData | null>(null);

let loadSequence = 0;

const projectId = computed(() => String(route.params.id ?? ''));
const activeProjectId = computed(() => workspace.currentProject?.id ?? projectId.value);
const isReadOnly = computed(() => auth.isAuthenticated && !auth.canEditProject);
const canPreview = computed(() => !auth.isAuthenticated || auth.canPreviewDraft);
const globalVariableCount = computed(() =>
  normalizeGlobalVariableSchema(workspace.currentProject?.globalVariables).variables.length
);
const roiSourceImageBase64 = computed(() => workspace.previewResult?.inputImageBase64 || workspace.previewInputImageBase64 || null);
const nodeRuntimeStatuses = computed(() =>
  buildNodeRuntimeStatuses({
    previewResult: workspace.previewResult,
    previewLoading: workspace.previewLoading,
    previewError: workspace.previewError,
    selectedNodeId: workspace.selectedNode?.id ?? null,
    previewTargetNodeId: workspace.previewTargetNodeId,
    persistedStatuses: workspace.nodeExecutionStatuses,
  })
);
const wireAssistFlow = computed<ProjectFlowData | null>(() => {
  if (workspace.selectedNode?.type !== 'DetectionSequenceJudge') return null;
  void workspace.flowRevision;
  void canvasFlow.value;
  return captureDialogFlowSnapshot() ?? canvasFlow.value;
});
const dialogDecisionConfiguration = computed<Record<string, unknown> | null>(() =>
  dialogFlowSnapshot.value && Object.prototype.hasOwnProperty.call(dialogFlowSnapshot.value, 'decisionConfiguration')
    ? (dialogFlowSnapshot.value.decisionConfiguration ?? null)
    : (workspace.currentProject?.flow?.decisionConfiguration ?? null)
);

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
  canvasHostRef.value?.setGlobalVariableSchema(workspace.currentProject?.globalVariables ?? null);
  pushToast('已恢复本机未保存草稿', 'info');
}

function handleDiscardLocalDraft(): void {
  workspace.discardLocalDraft();
  pushToast('已丢弃本机草稿', 'info', 2000);
}

function captureDialogFlowSnapshot(): ProjectFlowData | null {
  return mergeFlowWithBaseMetadata(canvasHostRef.value?.serializeFlow() ?? null, workspace.currentProject?.flow ?? null);
}

function openSnapshotDialog(kind: 'globalVariables' | 'finalDecision', initialVariableId?: string | null): void {
  if (!workspace.currentProject) return;
  dialogFlowSnapshot.value = captureDialogFlowSnapshot();
  if (kind === 'globalVariables') {
    globalVariablesInitialId.value = initialVariableId ?? null;
    globalVariablesDialogOpen.value = true;
  } else {
    finalDecisionDialogOpen.value = true;
  }
}

const {
  handleApplyGlobalVariables, cleanBindingsForTemplateFlow, handleBindGlobalVariable,
  handleUnbindGlobalVariable, handleCreateAndBindGlobalVariable, handleOpenGlobalVariables,
} = useWorkspaceGlobalVariableBindings({
  canvasHostRef, workspace, isReadOnly, resolveParameterDefinitions,
  onOpenGlobalVariablesDialog: (variableId) => openSnapshotDialog('globalVariables', variableId),
});

function handleApplyDecisionConfiguration(config: DecisionConfigurationDto | null): void {
  const plainConfig = config ? (config as unknown as Record<string, unknown>) : null;
  canvasHostRef.value?.setDecisionConfiguration(plainConfig);
  workspace.setDecisionConfiguration(plainConfig);
  pushToast('已应用到工程草稿，请保存生效', 'success', 2500);
}

function handleApplyTemplateFlow(payload: { template: FlowTemplateDto; flow: ProjectFlowData }): void {
  const clonedFlow = structuredClone(payload.flow);
  const nextDecisionConfig = Object.prototype.hasOwnProperty.call(clonedFlow, 'decisionConfiguration')
    ? (clonedFlow.decisionConfiguration ?? null)
    : null;
  clonedFlow.decisionConfiguration = nextDecisionConfig;
  canvasFlow.value = clonedFlow;
  workspace.setDecisionConfiguration(nextDecisionConfig);
  workspace.resetPreviewSession();
  workspace.setSelectedNode(null);
  const removedBindings = cleanBindingsForTemplateFlow(clonedFlow);

  pushToast(
    removedBindings > 0
      ? `已套用模板“${payload.template.name}”，并清理 ${removedBindings} 项失效的全局变量绑定，请保存生效`
      : `已套用模板“${payload.template.name}”，请保存生效`,
    removedBindings > 0 ? 'warning' : 'success',
    removedBindings > 0 ? 4000 : 2500
  );
}

async function provideRuntimePackageFlow(): Promise<ProjectFlowData | undefined> {
  if (workspace.dirty) await workspace.saveProject();
  return captureDialogFlowSnapshot() ?? undefined;
}

function notifySaveError(err: unknown): void {
  pushToast(describeApiError(err, '保存工程失败'), 'error', isPersistenceConflictError(err) ? 6000 : 4000);
}

async function loadProject(id: string): Promise<void> {
  if (!id) return;
  const seq = ++loadSequence;
  loadingProject.value = true;
  loadError.value = '';
  globalVariablesDialogOpen.value = false;
  finalDecisionDialogOpen.value = false;
  templateLibraryOpen.value = false;
  runtimePackageDialogOpen.value = false;
  dialogFlowSnapshot.value = null;
  try {
    await workspace.fetchOperatorLibrary();
    const detail = await workspace.openProject(id);
    if (seq !== loadSequence || !detail) return;
    canvasFlow.value = detail.flow ? structuredClone(detail.flow) : { operators: [], connections: [] };
    if (route.query.dialog === 'finalDecision') {
      await nextTick();
      if (seq !== loadSequence || !workspace.currentProject) return;
      openSnapshotDialog('finalDecision');
      void router.replace({ name: 'workspace', params: { id } });
    }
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
    if (seq === loadSequence) loadingProject.value = false;
  }
}

const {
  unsavedGuardOpen, unsavedGuardAction, unsavedGuardSaving, resolveUnsavedGuard,
  handleUnsavedGuardOpenChange, handleUnsavedSaveAndContinue, handleUnsavedDiscardAndContinue,
} = useWorkspaceUnsavedGuard({
  dirty: () => workspace.dirty, isReadOnly,
  saveProject: () => workspace.saveProject(),
  discardUnsavedChanges: () => workspace.discardUnsavedChanges(),
  onSaveError: notifySaveError,
});

const handleSelectionChange = (node: FlowOperatorNode | null): void => workspace.setSelectedNode(node);
const handleStructureChange = (nextFlowRev: number): void => { if (!isReadOnly.value) workspace.markDirty(nextFlowRev); };
const handleOperatorDropped = (operator: OperatorMetadata): void => {
  if (!isReadOnly.value) pushToast(`已拖入算子：${operator.displayName || operator.type}`, 'info', 2000);
};

const {
  inspectorCollapsed, previewCollapsed, isFocusMode, canToggleFocusMode,
  panelStorage: workspacePanelStorage, handleInspectorCollapse, handleInspectorExpand,
  handlePreviewCollapse, handlePreviewExpand, toggleInspectorPanel, togglePreviewPanel,
  toggleFocusMode, syncContainerWidth,
} = useWorkspacePanelFocus({ inspectorPanelRef, previewPanelRef, baseStorage: safePanelStorage });

function handleAddOperator(operator: OperatorMetadata): void {
  if (isReadOnly.value) {
    pushToast('当前账号为只读模式，添加算子需要工程师或管理员权限', 'warning');
    return;
  }
  if (canvasHostRef.value?.addOperator(operator)) {
    pushToast(`已添加算子：${operator.displayName || operator.type}`, 'info', 2000);
  }
}

function resolveParameterDefinitions(nodeId: string): Record<string, unknown>[] | undefined {
  if (nodeId === workspace.selectedNode?.id) {
    return workspace.selectedMetadata?.parameters as Record<string, unknown>[] | undefined;
  }
  const operators = canvasHostRef.value?.serializeFlow()?.operators ?? [];
  const target = operators.find((op) => String(op.id ?? '') === nodeId);
  const targetType = typeof target?.type === 'string' ? target.type : '';
  return targetType ? (workspace.operatorMap.get(targetType)?.parameters as Record<string, unknown>[] | undefined) : undefined;
}

function handleUpdateParameters(payload: { nodeId: string; patch: Record<string, unknown> }): boolean {
  const definitions = resolveParameterDefinitions(payload.nodeId);
  const updated = Boolean(canvasHostRef.value?.patchNodeParameters(payload.nodeId, payload.patch, definitions));
  if (updated) workspace.notifyParameterEdited(payload.nodeId);
  return updated;
}

function handleWireUpstreamPatch(payload: { operatorId: string; parameters: Record<string, unknown>; summary: string }): void {
  const updated = handleUpdateParameters({ nodeId: payload.operatorId, patch: payload.parameters });
  if (updated && canPreview.value && workspace.selectedNode?.id) {
    void handlePreviewNode(workspace.selectedNode.id);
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
  if (workspace.selectedNode?.id !== targetId) {
    canvasHostRef.value?.selectNode(targetId);
  }
  if (previewCollapsed.value) {
    togglePreviewPanel();
  }
  const res = await workspace.previewNode(targetId);
  if (!res?.success && workspace.previewError) pushToast(workspace.previewError, 'error');
}

function handleSelectChainOperator(operatorId: string): void {
  if (!operatorId || workspace.selectedNode?.id === operatorId) return;
  canvasHostRef.value?.selectNode(operatorId);
}

async function handleExportCurrent(): Promise<void> {
  if (!workspace.currentProject || exportingDraft.value) return;
  exportingDraft.value = true;
  try {
    const { filename, includedUnsavedDraft } = await projectsStore.exportProjectJson({
      projectId: workspace.currentProject.id,
      mode: 'draft',
    });
    pushToast(includedUnsavedDraft ? `已导出当前草稿（含未保存修改）：${filename}` : `已导出当前工程：${filename}`, 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    pushToast(describeApiError(err, '导出工程 JSON 失败'), 'error');
  } finally {
    exportingDraft.value = false;
  }
}

async function handleSave(): Promise<void> {
  if (workspace.saving) return;
  if (isReadOnly.value) {
    pushToast('当前账号为只读模式，保存工程需要工程师或管理员权限', 'warning');
    return;
  }
  const activeEl = document.activeElement;
  if (activeEl instanceof HTMLElement && activeEl.closest('[data-testid="property-inspector-panel"]')) {
    activeEl.blur();
    await nextTick();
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
    notifySaveError(err);
  }
}

function handleKeyDown(event: KeyboardEvent): void {
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 's') {
    event.preventDefault();
    if (!event.repeat) void handleSave();
  }
}

function handleCommandAddOperator(event: Event): void {
  const operator = (event as CustomEvent<OperatorMetadata>).detail;
  if (operator) handleAddOperator(operator);
}
const handleCommandFitCanvas = (): void => { canvasHostRef.value?.fitToView(); };
const handleCommandSave = (): void => { void handleSave(); };

onMounted(() => {
  workspace.setFlowSnapshotProvider(() => canvasHostRef.value?.serializeFlow() ?? null);
  window.addEventListener('keydown', handleKeyDown);
  window.addEventListener('cv:workspace-add-operator', handleCommandAddOperator);
  window.addEventListener('cv:workspace-fit-canvas', handleCommandFitCanvas);
  window.addEventListener('cv:workspace-save', handleCommandSave);
  if (typeof ResizeObserver !== 'undefined' && workbenchContainerRef.value) {
    workbenchResizeObserver = new ResizeObserver((entries) => {
      const width = entries[0]?.contentRect.width ?? workbenchContainerRef.value?.clientWidth ?? 0;
      syncContainerWidth(width);
    });
    workbenchResizeObserver.observe(workbenchContainerRef.value);
    syncContainerWidth(workbenchContainerRef.value.clientWidth);
  }
  // Xcode / FCP Pro Split View default: keep canvas dominant (~76%) with single right Inspector
  // when no user layout preference has been saved yet.
  if (!safePanelStorage.getItem('cv-studio-workspace-v2')) {
    void nextTick(() => {
      if (previewPanelRef.value && !previewCollapsed.value) {
        previewPanelRef.value.collapse();
      }
    });
  }
  void loadProject(projectId.value);
});

watch(projectId, (nextId, prevId) => {
  if (nextId && nextId !== prevId) void loadProject(nextId);
});

watch(() => workspace.flowIdentitySyncVersion, () => {
  if (workspace.currentProject?.flow) {
    canvasFlow.value = JSON.parse(JSON.stringify(workspace.currentProject.flow)) as ProjectFlowData;
  }
});

onUnmounted(() => {
  workbenchResizeObserver?.disconnect();
  workbenchResizeObserver = null;
  window.removeEventListener('keydown', handleKeyDown);
  window.removeEventListener('cv:workspace-add-operator', handleCommandAddOperator);
  window.removeEventListener('cv:workspace-fit-canvas', handleCommandFitCanvas);
  window.removeEventListener('cv:workspace-save', handleCommandSave);
  workspace.invalidatePendingPreview();
  workspace.setFlowSnapshotProvider(null);
});
</script>

<template>
  <div class="flex h-full flex-col overflow-hidden bg-bg">
    <!-- Teleport Workspace Actions Directly into Single 56px AppShell Topbar -->
    <WorkspaceTopbarActions
      :has-project="Boolean(workspace.currentProject)" :has-selected-node="Boolean(workspace.selectedNode)"
      :dirty="workspace.dirty" :saving="workspace.saving" :loading-project="loadingProject"
      :exporting-draft="exportingDraft" :preview-loading="workspace.previewLoading"
      :can-preview="canPreview" :is-read-only="isReadOnly" :is-admin="auth.isAdmin"
      :inspector-collapsed="inspectorCollapsed" :preview-collapsed="previewCollapsed"
      :focus-mode="isFocusMode" :can-toggle-focus-mode="canToggleFocusMode"
      :global-variable-count="globalVariableCount"
      @open-template-library="templateLibraryOpen = true"
      @open-global-variables="openSnapshotDialog('globalVariables')"
      @open-final-decision="openSnapshotDialog('finalDecision')"
      @fit-canvas="canvasHostRef?.fitToView()" @export-json="handleExportCurrent"
      @open-runtime-package-export="runtimePackageDialogOpen = true"
      @go-inspection="activeProjectId && router.push({ name: 'inspection', query: { projectId: activeProjectId } })"
      @toggle-inspector="toggleInspectorPanel" @toggle-preview="togglePreviewPanel"
      @toggle-focus-mode="toggleFocusMode"
      @reload="requestReloadProject" @preview="handlePreviewNode()" @save="handleSave"
    />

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
        <UiButton v-if="loadError && !workspace.currentProject" variant="secondary" size="xs" data-testid="btn-back-to-projects" @click="router.push({ name: 'projects' })">
          返回工程列表
        </UiButton>
        <UiButton variant="danger" size="xs" data-testid="btn-refresh-authoritative" @click="requestReloadProject">
          刷新权威版本
        </UiButton>
      </div>
    </div>

    <!-- Xcode / FCP Pro 3-Pane Split View: Compact Operator Rail | Dominant Canvas | Right Pro Inspector -->
    <div ref="workbenchContainerRef" class="flex flex-1 min-h-0 gap-2.5 px-2.5 pt-0.5 pb-2.5 overflow-hidden">
      <!-- Left: Compact Floating Operator Icon Rail + Flyout Library -->
      <OperatorSidebar :operators="workspace.operators" :loading="workspace.loadingOperators" :read-only="isReadOnly" @add-operator="handleAddOperator" />

      <!-- Center + Right Split Group: Dominant Engineering Canvas | Right Inspector (Properties + Preview) -->
      <div class="flex-1 min-w-0 h-full overflow-hidden">
        <SplitterGroup
          auto-save-id="cv-studio-workspace-v2"
          :storage="workspacePanelStorage"
          direction="horizontal"
          class="h-full w-full"
        >
          <!-- Dominant Engineering Canvas (min 400px, ~76% default with single inspector) -->
          <SplitterPanel :default-size="56" :min-size="36" class="min-w-[360px] h-full">
            <FlowCanvasHost
              ref="canvasHostRef" :flow="canvasFlow" :operator-map="workspace.operatorMap"
              :global-variables="workspace.currentProject?.globalVariables ?? null"
              :node-runtime-statuses="nodeRuntimeStatuses" :read-only="isReadOnly"
              @selection-change="handleSelectionChange" @structure-change="handleStructureChange"
              @run-node="(id) => handlePreviewNode(id)" @operator-dropped="handleOperatorDropped"
            />
          </SplitterPanel>

          <SplitterResizeHandle
            class="cv-splitter-handle group focus:outline-none transition-[width] duration-150"
            :class="inspectorCollapsed ? 'w-0 pointer-events-none opacity-0' : 'w-2.5'"
          >
            <span class="h-10 w-0.5 rounded-full bg-transparent group-hover:bg-action/70 group-active:bg-action transition-colors" />
          </SplitterResizeHandle>

          <!-- Right Inspector 1: Collapsible Full-Height Property Inspector -->
          <SplitterPanel
            ref="inspectorPanelRef"
            :default-size="22"
            :min-size="18"
            :max-size="36"
            :collapsed-size="0"
            collapsible
            class="h-full"
            :class="!inspectorCollapsed && 'min-w-[260px]'"
            @collapse="handleInspectorCollapse"
            @expand="handleInspectorExpand"
          >
            <ParameterPanel
              :project-id="projectId" :node="workspace.selectedNode" :metadata="workspace.selectedMetadata"
              :global-variables="workspace.currentProject?.globalVariables ?? null" :read-only="isReadOnly"
              @update-parameters="handleUpdateParameters"
              @bind-global-variable="handleBindGlobalVariable"
              @unbind-global-variable="handleUnbindGlobalVariable"
              @create-bind-global-variable="handleCreateAndBindGlobalVariable"
              @open-global-variables="handleOpenGlobalVariables"
            >
              <template #roi-editor="{ node, metadata, readOnly }">
                <NPointCalibrationWorkbench
                  v-if="node.type === 'NPointCalibration'"
                  class="mb-4" :project-id="activeProjectId" :node="node" :metadata="metadata"
                  :source-image-base64="roiSourceImageBase64" :preview-result="workspace.previewResult"
                  :read-only="readOnly"
                />
                <RoiEditorPanel
                  v-else
                  class="mb-4" :node="node" :metadata="metadata"
                  :source-image-base64="roiSourceImageBase64" :read-only="readOnly"
                  @update-parameters="handleUpdateParameters"
                />
              </template>
              <template #parameter-actions="{ node, metadata, readOnly }">
                <ParameterRecommendBar
                  :node="node" :metadata="metadata" :image-base64="roiSourceImageBase64"
                  :read-only="readOnly" @update-parameters="handleUpdateParameters"
                />
              </template>
            </ParameterPanel>
          </SplitterPanel>

          <SplitterResizeHandle
            class="cv-splitter-handle group focus:outline-none transition-[width] duration-150"
            :class="previewCollapsed ? 'w-0 pointer-events-none opacity-0' : 'w-2.5'"
          >
            <span class="h-10 w-0.5 rounded-full bg-transparent group-hover:bg-action/70 group-active:bg-action transition-colors" />
          </SplitterResizeHandle>

          <!-- Right Inspector 2: Collapsible Full-Height Optical Preview Workbench -->
          <SplitterPanel
            ref="previewPanelRef"
            :default-size="22"
            :min-size="18"
            :max-size="42"
            :collapsed-size="0"
            collapsible
            class="h-full"
            :class="!previewCollapsed && 'min-w-[280px]'"
            @collapse="handlePreviewCollapse"
            @expand="handlePreviewExpand"
          >
            <NodePreviewPanel
              :node="workspace.selectedNode" :can-preview="canPreview" :loading="workspace.previewLoading"
              :pending-debounce="workspace.previewPendingDebounce" :stale="workspace.previewStale"
              :auto-preview-enabled="workspace.autoPreviewEnabled" :cost-policy="workspace.selectedPreviewPolicy"
              :result="workspace.previewResult" :error="workspace.previewError"
              :preview-warning="workspace.previewWarning" :image-source-kind="workspace.previewImageSourceKind"
              :last-updated-at="workspace.previewLastUpdatedAt" :input-image-name="workspace.previewInputImageName" :input-image-base64="workspace.previewInputImageBase64"
              @select-input-image="(payload) => workspace.setPreviewInputImage(payload.base64, payload.fileName)"
              @toggle-auto-preview="(enabled) => workspace.setAutoPreviewEnabled(enabled)"
              @manual-preview="handlePreviewNode()" @cancel-preview="workspace.cancelPreview()"
              @select-operator="handleSelectChainOperator"
            >
              <template #assist-bar="{ node }">
                <WireSequenceAssistBar
                  :node="node" :project-id="activeProjectId" :expected-project-revision="workspace.persistenceRevision"
                  :flow="wireAssistFlow" :image-base64="roiSourceImageBase64" :read-only="isReadOnly"
                  @apply-upstream-patch="handleWireUpstreamPatch"
                />
              </template>
            </NodePreviewPanel>
          </SplitterPanel>
        </SplitterGroup>
      </div>
    </div>

    <WorkspaceDialogs
      :unsaved-guard-open="unsavedGuardOpen" :unsaved-guard-action="unsavedGuardAction"
      :unsaved-guard-saving="unsavedGuardSaving" :project-name="workspace.currentProject?.name || ''"
      :reload-confirm-open="reloadConfirmOpen" :local-draft-open="Boolean(workspace.pendingLocalDraft && !isReadOnly)"
      :pending-local-draft="workspace.pendingLocalDraft" :persistence-revision="workspace.persistenceRevision"
      @unsaved-open-change="handleUnsavedGuardOpenChange" @unsaved-stay="resolveUnsavedGuard(false)"
      @unsaved-discard="handleUnsavedDiscardAndContinue" @unsaved-save="handleUnsavedSaveAndContinue"
      @update:reload-confirm-open="(v) => (reloadConfirmOpen = v)" @reload-confirm="confirmReloadProject"
      @draft-discard="handleDiscardLocalDraft" @draft-restore="handleRestoreLocalDraft"
    />

    <GlobalVariableDialog
      v-model:open="globalVariablesDialogOpen" :schema="workspace.currentProject?.globalVariables ?? null"
      :flow="dialogFlowSnapshot" :initial-variable-id="globalVariablesInitialId" :read-only="isReadOnly"
      @apply="handleApplyGlobalVariables"
    />

    <FinalDecisionDialog
      v-model:open="finalDecisionDialogOpen" :project-id="activeProjectId"
      :decision-configuration="dialogDecisionConfiguration" :flow="dialogFlowSnapshot"
      :operator-map="workspace.operatorMap" :read-only="isReadOnly" @apply="handleApplyDecisionConfiguration"
    />

    <TemplateLibraryDialog
      v-model:open="templateLibraryOpen" mode="workspace"
      :current-flow-provider="captureDialogFlowSnapshot" :operator-metadata="workspace.operatorMap"
      @apply-flow="handleApplyTemplateFlow"
    />

    <ExportRuntimePackageDialog
      v-model:open="runtimePackageDialogOpen" :project-id="activeProjectId"
      :project-name="workspace.currentProject?.name ?? ''" :flow-provider="provideRuntimePackageFlow"
    />
  </div>
</template>
