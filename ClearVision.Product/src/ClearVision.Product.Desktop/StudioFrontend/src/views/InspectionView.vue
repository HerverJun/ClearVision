<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { SplitterGroup, SplitterPanel, SplitterResizeHandle } from 'reka-ui';
import AnalysisCardsList from '@/components/inspection/AnalysisCardsList.vue';
import InspectionCanvas from '@/components/inspection/InspectionCanvas.vue';
import RunControlBar, { type CameraOptionItem } from '@/components/inspection/RunControlBar.vue';
import RuntimeVariablesDrawer from '@/components/inspection/RuntimeVariablesDrawer.vue';
import { apiClient, describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import { readPersistenceRevision, safePanelStorage } from '@/lib/utils';
import { useAuthStore } from '@/stores/auth';
import { useCameraStore } from '@/stores/camera';
import { useInspectionStore } from '@/stores/inspection';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import type { InspectionRunMode } from '@/types/inspection';
import type { ProjectDetail, ProjectFlowData } from '@/types/studio';

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();
const projectsStore = useProjectsStore();
const workspaceStore = useWorkspaceStore();
const cameraStore = useCameraStore();
const inspectionStore = useInspectionStore();

const selectedProjectId = ref<string | null>(null);
const loadedProjectDetail = ref<ProjectDetail | null>(null);
const runMode = ref<InspectionRunMode>('camera');
const selectedCameraId = ref<string>('');
const variablesDrawerOpen = ref(false);
const analysisPanelRef = ref<InstanceType<typeof SplitterPanel> | null>(null);
const analysisCollapsed = ref(false);

function toggleAnalysisPanel(): void {
  const panel = analysisPanelRef.value;
  if (!panel) return;
  if (analysisCollapsed.value) panel.expand();
  else panel.collapse();
}

const canEditRuntimeVariables = computed(() => auth.hasCapability(Capabilities.PROJECT_EDIT));

const cameraOptions = computed<CameraOptionItem[]>(() =>
  cameraStore.bindings.map((cam) => ({
    id: cam.id,
    label: cam.displayName || cam.id,
  }))
);

const activeProjectDetail = computed<ProjectDetail | null>(() => {
  if (!selectedProjectId.value) return null;
  if (workspaceStore.currentProject?.id === selectedProjectId.value) {
    return workspaceStore.currentProject;
  }
  if (loadedProjectDetail.value?.id === selectedProjectId.value) {
    return loadedProjectDetail.value;
  }
  return null;
});

function resolveActiveFlowContext(): { flowData: ProjectFlowData | null; expectedProjectRevision: number | null } {
  const pid = selectedProjectId.value;
  if (!pid) return { flowData: null, expectedProjectRevision: null };
  // 仅当工作台存在当前工程的未保存草稿变更时才传 flowData；已保存正式工程走后端 PersistedProject 权威路径。
  if (workspaceStore.currentProject?.id === pid && workspaceStore.dirty) {
    const draft = workspaceStore.getDraftExportSnapshot();
    if (draft && draft.project.id === pid) {
      return {
        flowData: draft.flow,
        expectedProjectRevision:
          workspaceStore.persistenceRevision ??
          readPersistenceRevision(draft.project as unknown as Record<string, unknown>),
      };
    }
  }
  return { flowData: null, expectedProjectRevision: null };
}

function readRouteProjectId(): string | null {
  const paramId = route.params.id;
  if (typeof paramId === 'string' && paramId.trim()) return paramId.trim();
  const queryId = route.query.projectId;
  if (typeof queryId === 'string' && queryId.trim()) return queryId.trim();
  return null;
}

let viewDisposed = false;

async function activateProject(nextProjectId: string | null): Promise<void> {
  if (viewDisposed) return;
  const normalized = nextProjectId && nextProjectId.trim() ? nextProjectId.trim() : null;
  selectedProjectId.value = normalized;
  inspectionStore.switchProject(normalized);
  if (!normalized) {
    loadedProjectDetail.value = null;
    return;
  }

  if (workspaceStore.currentProject?.id !== normalized) {
    try {
      const detail = await apiClient.get<ProjectDetail>(`/projects/${encodeURIComponent(normalized)}`);
      if (!viewDisposed && selectedProjectId.value === normalized) {
        loadedProjectDetail.value = detail;
        projectsStore.upsertProjectSummary(detail);
      }
    } catch (error) {
      if (!viewDisposed && !isStaleSessionError(error)) {
        pushToast(describeApiError(error, '加载工程详情失败'), 'error');
      }
    }
  } else {
    loadedProjectDetail.value = workspaceStore.currentProject;
  }

  if (viewDisposed || selectedProjectId.value !== normalized) return;

  try {
    await inspectionStore.loadState(normalized);
  } catch (error) {
    if (!viewDisposed && !isStaleSessionError(error)) {
      pushToast(describeApiError(error, '加载实时检测状态失败'), 'error');
    }
  }

  if (viewDisposed || selectedProjectId.value !== normalized) return;
  inspectionStore.connectEvents(normalized);
  if (inspectionStore.latestResult?.id && !inspectionStore.resultImageUrl) {
    inspectionStore.selectRecentResult(inspectionStore.latestResult.id);
  }
  void inspectionStore.loadRuntimeVariables(normalized).catch(() => {});
}

async function handleRunSingle(): Promise<void> {
  const pid = selectedProjectId.value;
  if (!pid) return;
  const { flowData, expectedProjectRevision } = resolveActiveFlowContext();
  try {
    await inspectionStore.executeSingle({
      projectId: pid,
      cameraId: runMode.value === 'camera' ? selectedCameraId.value || null : null,
      flowData,
      expectedProjectRevision,
    });
    void inspectionStore.loadRuntimeVariables(pid).catch(() => {});
  } catch (error) {
    if (!isStaleSessionError(error) && !inspectionStore.configureFinalDecisionPrompt?.required) {
      pushToast(describeApiError(error, '单次检测失败'), 'error');
    }
  }
}

async function handleRunSingleImage(payload: {
  imageBase64: string;
  imageSizeBytes: number;
  fileName: string;
}): Promise<void> {
  const pid = selectedProjectId.value;
  if (!pid) return;
  const { flowData, expectedProjectRevision } = resolveActiveFlowContext();
  try {
    await inspectionStore.executeSingle({
      projectId: pid,
      imageBase64: payload.imageBase64,
      imageSizeBytes: payload.imageSizeBytes,
      flowData,
      expectedProjectRevision,
    });
    void inspectionStore.loadRuntimeVariables(pid).catch(() => {});
  } catch (error) {
    if (!isStaleSessionError(error) && !inspectionStore.configureFinalDecisionPrompt?.required) {
      pushToast(describeApiError(error, `选图检测失败（${payload.fileName}）`), 'error');
    }
  }
}

async function handleStartRealtime(): Promise<void> {
  const pid = selectedProjectId.value;
  if (!pid) return;
  const { flowData, expectedProjectRevision } = resolveActiveFlowContext();
  try {
    await inspectionStore.startRealtime({
      projectId: pid,
      runMode: runMode.value,
      cameraId: runMode.value === 'camera' ? selectedCameraId.value || null : null,
      flowData,
      expectedProjectRevision,
    });
    pushToast('连续检测已启动', 'success');
  } catch (error) {
    if (!isStaleSessionError(error) && !inspectionStore.configureFinalDecisionPrompt?.required) {
      pushToast(describeApiError(error, '启动连续检测失败'), 'error');
    }
  }
}

async function handleStopRealtime(): Promise<void> {
  const pid = selectedProjectId.value;
  if (!pid) return;
  try {
    await inspectionStore.stopRealtime(pid);
    void inspectionStore.loadRuntimeVariables(pid).catch(() => {});
    pushToast('连续检测已停止', 'info');
  } catch (error) {
    if (!isStaleSessionError(error)) {
      pushToast(describeApiError(error, '停止连续检测失败'), 'error');
    }
  }
}

async function handleRefreshState(): Promise<void> {
  const pid = selectedProjectId.value;
  if (!pid) return;
  try {
    await inspectionStore.loadState(pid);
  } catch (error) {
    if (!isStaleSessionError(error)) {
      pushToast(describeApiError(error, '刷新运行状态失败'), 'error');
    }
  }
}

function handleGoConfigureDecision(): void {
  if (!selectedProjectId.value) return;
  void router.push({
    name: 'workspace',
    params: { id: selectedProjectId.value },
    query: { dialog: 'finalDecision' },
  });
}

async function refreshRuntimeVariables(): Promise<void> {
  if (!selectedProjectId.value) return;
  await inspectionStore.loadRuntimeVariables(selectedProjectId.value);
}

async function updateRuntimeVariable(varId: string, value: unknown, version: number): Promise<void> {
  if (!selectedProjectId.value) return;
  await inspectionStore.updateRuntimeVariable(selectedProjectId.value, varId, value, version);
}

async function resetRuntimeVariable(varId: string, version: number): Promise<void> {
  if (!selectedProjectId.value) return;
  await inspectionStore.resetRuntimeVariables(selectedProjectId.value, varId, version);
}

async function resetAllRuntimeVariables(): Promise<void> {
  if (!selectedProjectId.value) return;
  await inspectionStore.resetRuntimeVariables(selectedProjectId.value);
}

watch(
  () => [route.params.id, route.query.projectId],
  () => {
    const routePid = readRouteProjectId();
    if (routePid && routePid !== selectedProjectId.value) {
      void activateProject(routePid);
    }
  }
);

onMounted(async () => {
  inspectionStore.clearErrors();
  if (projectsStore.projects.length === 0) {
    void projectsStore.fetchProjects().catch(() => {});
  }
  if (cameraStore.bindings.length === 0) {
    void cameraStore
      .loadBindings()
      .then(() => {
        if (!selectedCameraId.value && cameraStore.activeCameraId) {
          selectedCameraId.value = cameraStore.activeCameraId;
        }
      })
      .catch(() => {});
  } else if (!selectedCameraId.value && cameraStore.activeCameraId) {
    selectedCameraId.value = cameraStore.activeCameraId;
  }

  const initialPid = readRouteProjectId() ?? workspaceStore.currentProject?.id ?? null;
  if (initialPid) {
    await activateProject(initialPid);
  }
});

onBeforeUnmount(() => {
  viewDisposed = true;
  inspectionStore.stopStream();
  inspectionStore.clearResultImage();
  inspectionStore.clearErrors();
});
</script>

<template>
  <div class="flex h-full min-h-0 flex-col overflow-hidden bg-bg" data-testid="inspection-view">
    <RunControlBar
      :projects="projectsStore.projects"
      :selected-project-id="selectedProjectId"
      :loading-projects="projectsStore.loadingProjects"
      v-model:run-mode="runMode"
      :cameras="cameraOptions"
      v-model:selected-camera-id="selectedCameraId"
      :runtime-state="inspectionStore.runtimeState"
      :stream-state="inspectionStore.streamState"
      :stream-error="inspectionStore.streamError"
      :executing-single="inspectionStore.executingSingle"
      :starting-realtime="inspectionStore.startingRealtime"
      :stopping-realtime="inspectionStore.stoppingRealtime"
      :last-error="inspectionStore.lastError"
      :final-decision-prompt="inspectionStore.configureFinalDecisionPrompt"
      :latest-status-event="inspectionStore.latestStatusEvent"
      :runtime-variable-count="inspectionStore.runtimeVariables.length"
      :analysis-collapsed="analysisCollapsed"
      @select-project="activateProject"
      @run-single="handleRunSingle"
      @run-single-image="handleRunSingleImage"
      @start-realtime="handleStartRealtime"
      @stop-realtime="handleStopRealtime"
      @refresh-state="handleRefreshState"
      @open-runtime-variables="variablesDrawerOpen = true"
      @go-configure-decision="handleGoConfigureDecision"
      @toggle-analysis="toggleAnalysisPanel"
    />

    <div class="flex-1 min-h-0 overflow-hidden p-2.5">
      <SplitterGroup auto-save-id="cv-studio-inspection-v1" :storage="safePanelStorage" direction="horizontal" class="h-full w-full">
        <SplitterPanel :default-size="75" :min-size="50" class="min-w-[360px] h-full min-h-0">
          <InspectionCanvas
            :image-url="inspectionStore.resultImageUrl"
            :loading="inspectionStore.resultImageLoading"
            :error="inspectionStore.resultImageError"
            :outcome-label="inspectionStore.latestResult?.outcomeLabel ?? null"
            :outcome-tone="inspectionStore.latestResult?.outcomeTone ?? null"
            :result-key="inspectionStore.latestResult ? `${inspectionStore.latestResult.id}:${inspectionStore.latestResult.timestamp}` : null"
          />
        </SplitterPanel>

        <SplitterResizeHandle
          class="cv-splitter-handle group focus:outline-none transition-[width] duration-150"
          :class="analysisCollapsed ? 'w-0 pointer-events-none opacity-0' : 'w-2.5'"
        >
          <span class="h-10 w-0.5 rounded-full bg-transparent group-hover:bg-action/70 group-active:bg-action transition-colors" />
        </SplitterResizeHandle>

        <SplitterPanel
          ref="analysisPanelRef"
          :default-size="25"
          :min-size="18"
          :max-size="42"
          :collapsed-size="0"
          collapsible
          class="h-full min-h-0"
          :class="!analysisCollapsed && 'min-w-[320px]'"
          @collapse="analysisCollapsed = true"
          @expand="analysisCollapsed = false"
        >
          <AnalysisCardsList
            :result="inspectionStore.latestResult"
            :recent-results="inspectionStore.recentResults"
            :event-logs="inspectionStore.eventLogs"
            :stats="inspectionStore.sessionStats"
            @select-result="inspectionStore.selectRecentResult"
          />
        </SplitterPanel>
      </SplitterGroup>
    </div>

    <RuntimeVariablesDrawer
      v-model:open="variablesDrawerOpen"
      :variables="inspectionStore.runtimeVariables"
      :project-schema="activeProjectDetail?.globalVariables ?? null"
      :loading="inspectionStore.loadingRuntimeVariables"
      :mutating="inspectionStore.mutatingRuntimeVariables"
      :can-edit="canEditRuntimeVariables"
      :is-project-running="inspectionStore.isRealtimeRunning"
      :on-refresh="refreshRuntimeVariables"
      :on-update-value="updateRuntimeVariable"
      :on-reset-variable="resetRuntimeVariable"
      :on-reset-all="resetAllRuntimeVariables"
    />
  </div>
</template>
