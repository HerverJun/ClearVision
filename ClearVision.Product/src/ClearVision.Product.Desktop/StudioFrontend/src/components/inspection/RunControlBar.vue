<script setup lang="ts">
import { computed, ref } from 'vue';
import { m } from 'motion-v';
import { SPRING_MAC_FLUID } from '@/lib/motion';
import {
  Play,
  Square,
  ImagePlus,
  Variable,
  AlertTriangle,
  Radio,
  Loader2,
  Camera,
  Workflow,
  RefreshCw,
  PanelRight,
} from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import UiSelect, { type UiSelectOption } from '@/components/ui/UiSelect.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';
import { pushToast } from '@/lib/toast';
import {
  MAX_SELECTED_INSPECTION_IMAGE_BYTES,
  type FinalDecisionActionPrompt,
  type InspectionEventLogItem,
  type InspectionRunMode,
  type InspectionRuntimeStateDto,
  type InspectionStreamState,
} from '@/types/inspection';
import type { ProjectSummary } from '@/types/studio';

export interface CameraOptionItem {
  id: string;
  label: string;
}

const props = withDefaults(
  defineProps<{
    projects: ProjectSummary[];
    selectedProjectId: string | null;
    loadingProjects?: boolean;
    runMode: InspectionRunMode;
    cameras?: CameraOptionItem[];
    selectedCameraId: string;
    runtimeState: InspectionRuntimeStateDto;
    streamState: InspectionStreamState;
    streamError?: string | null;
    executingSingle: boolean;
    startingRealtime: boolean;
    stoppingRealtime: boolean;
    lastError?: string | null;
    finalDecisionPrompt?: FinalDecisionActionPrompt | null;
    latestStatusEvent?: InspectionEventLogItem | null;
    runtimeVariableCount?: number;
    analysisCollapsed?: boolean;
  }>(),
  {
    loadingProjects: false,
    cameras: () => [],
    streamError: null,
    lastError: null,
    finalDecisionPrompt: null,
    latestStatusEvent: null,
    runtimeVariableCount: 0,
    analysisCollapsed: false,
  }
);

const emit = defineEmits<{
  'select-project': [projectId: string];
  'update:runMode': [mode: InspectionRunMode];
  'update:selectedCameraId': [cameraId: string];
  'run-single': [];
  'run-single-image': [payload: { imageBase64: string; imageSizeBytes: number; fileName: string }];
  'start-realtime': [];
  'stop-realtime': [];
  'refresh-state': [];
  'open-runtime-variables': [];
  'go-configure-decision': [];
  'toggle-analysis': [];
}>();

const fileInputRef = ref<HTMLInputElement | null>(null);

const projectOptions = computed<UiSelectOption[]>(() =>
  props.projects.map((p) => ({ value: p.id, label: p.name }))
);
const cameraSelectOptions = computed<UiSelectOption[]>(() => [
  { value: '', label: '默认相机' },
  ...props.cameras.map((cam) => ({ value: cam.id, label: cam.label })),
]);

const isRealtimeActive = computed(() =>
  ['starting', 'running', 'stopping'].includes(props.runtimeState.status.toLowerCase())
);
const canRunAction = computed(() => Boolean(props.selectedProjectId));
const isBusy = computed(
  () => props.runtimeState.isBusy || props.executingSingle || props.startingRealtime || props.stoppingRealtime
);

const runtimeBadge = computed(() => {
  const s = props.runtimeState.status.toLowerCase();
  if (s === 'running' || s === 'starting') {
    return { label: s === 'starting' ? '启动中' : '连续运行中', cls: 'border-transparent bg-ok-soft text-ok-soft-fg' };
  }
  if (s === 'stopping') {
    return { label: '停止中', cls: 'border-transparent bg-warn-soft text-warn-soft-fg' };
  }
  if (s === 'faulted' || s === 'error') {
    return { label: '运行故障', cls: 'border-transparent bg-ng-soft text-ng-soft-fg' };
  }
  if (s === 'stopped') {
    return { label: '已停止', cls: 'border-transparent bg-toolbar text-fg-muted' };
  }
  return { label: '空闲', cls: 'border-transparent bg-toolbar text-fg-muted' };
});

const streamBadge = computed(() => {
  switch (props.streamState) {
    case 'connected':
      return { label: '实时同步', cls: 'text-ok-soft-fg', dot: 'bg-ok' };
    case 'connecting':
      return { label: '连接中', cls: 'text-info-soft-fg', dot: 'bg-info animate-pulse' };
    case 'reconnecting':
      return { label: '重连中', cls: 'text-warn-soft-fg', dot: 'bg-warn animate-pulse' };
    case 'error':
      return { label: '通道异常', cls: 'text-ng-soft-fg', dot: 'bg-ng' };
    default:
      return { label: '未同步', cls: 'text-fg-subtle', dot: 'bg-fg-subtle/60' };
  }
});

const rawEventBanner = computed(() => {
  const evt = props.latestStatusEvent;
  if (!evt) return null;
  const stateLower = (evt.newState ?? '').toLowerCase();
  const isFaultOrStop = evt.eventType === 'faulted' || stateLower === 'faulted' || stateLower === 'stopped';
  if (!isFaultOrStop && !evt.errorMessage) return null;
  const isFault = evt.eventType === 'faulted' || stateLower === 'faulted';
  return {
    isFault,
    timestamp: formatEventTime(evt.timestamp),
    stateText: evt.newState || (evt.eventType === 'faulted' ? 'Faulted' : '--'),
    errorMessage: evt.errorMessage || '',
  };
});

function formatEventTime(iso: string): string {
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleTimeString('zh-CN', { hour12: false });
}

function triggerImagePick(): void {
  if (!canRunAction.value || isBusy.value) return;
  fileInputRef.value?.click();
}

function handleFileChange(event: Event): void {
  const input = event.target as HTMLInputElement;
  const file = input.files?.[0];
  input.value = '';
  if (!file) return;
  if (file.size <= 0 || file.size > MAX_SELECTED_INSPECTION_IMAGE_BYTES) {
    pushToast('请选择不超过 20 MB 的非空图片', 'warning');
    return;
  }
  const reader = new FileReader();
  reader.onload = () => {
    const raw = typeof reader.result === 'string' ? reader.result : '';
    const commaIdx = raw.indexOf(',');
    const imageBase64 = commaIdx >= 0 ? raw.slice(commaIdx + 1) : raw;
    emit('run-single-image', { imageBase64, imageSizeBytes: file.size, fileName: file.name });
  };
  reader.onerror = () => pushToast('读取图像文件失败，请重试', 'error');
  reader.readAsDataURL(file);
}
</script>

<template>
  <header class="cv-mac-glass-pill mx-2.5 mt-0.5 shrink-0 overflow-hidden rounded-[16px]" data-testid="inspection-run-control-bar">
    <div class="flex flex-wrap items-center justify-between gap-2.5 px-3.5 py-2">
      <!-- Leading: Project & Run Mode Context (compact single-row at 1280px+) -->
      <div class="flex flex-wrap items-center gap-2 min-w-0">
        <div class="w-40 lg:w-44">
          <UiSelect
            :model-value="selectedProjectId ?? ''"
            :options="projectOptions"
            size="sm"
            placeholder="选择检测工程..."
            aria-label="选择检测工程"
            test-id="inspection-project-select"
            trigger-class="h-8 rounded-full border-transparent bg-toolbar pl-3 pr-2.5 text-[12.5px] hover:bg-surface-2"
            :disabled="loadingProjects || isRealtimeActive"
            @update:model-value="(v) => emit('select-project', v)"
          />
        </div>

        <span class="h-3.5 w-px bg-[var(--cv-hairline)] shrink-0" aria-hidden="true" />

        <!-- Run Mode Switch (Apple Capsule Segmented Control with Spring Pill) -->
        <div class="cv-mac-segment-track inline-flex h-8 items-center rounded-full bg-toolbar p-0.5" role="group" aria-label="连续运行模式">
          <button
            type="button"
            :disabled="isRealtimeActive"
            data-testid="btn-mode-camera"
            class="relative inline-flex h-full items-center gap-1 rounded-full px-2.5 text-xs font-medium transition-colors cursor-pointer disabled:opacity-50"
            :class="runMode === 'camera' ? 'text-fg' : 'text-fg-muted hover:text-fg'"
            @click="emit('update:runMode', 'camera')"
          >
            <m.span
              v-if="runMode === 'camera'"
              layout-id="inspection-run-mode-pill"
              :transition="SPRING_MAC_FLUID"
              aria-hidden="true"
              class="cv-mac-segment-thumb pointer-events-none absolute inset-0 rounded-full bg-surface cv-shadow-card"
            />
            <Camera class="relative z-10 size-3.5" />
            <span class="relative z-10">相机</span>
          </button>
          <button
            type="button"
            :disabled="isRealtimeActive"
            data-testid="btn-mode-flow"
            class="relative inline-flex h-full items-center gap-1 rounded-full px-2.5 text-xs font-medium transition-colors cursor-pointer disabled:opacity-50"
            :class="runMode === 'flow' ? 'text-fg' : 'text-fg-muted hover:text-fg'"
            @click="emit('update:runMode', 'flow')"
          >
            <m.span
              v-if="runMode === 'flow'"
              layout-id="inspection-run-mode-pill"
              :transition="SPRING_MAC_FLUID"
              aria-hidden="true"
              class="cv-mac-segment-thumb pointer-events-none absolute inset-0 rounded-full bg-surface cv-shadow-card"
            />
            <Workflow class="relative z-10 size-3.5" />
            <span class="relative z-10">流程</span>
          </button>
        </div>

        <div v-if="runMode === 'camera' && cameras.length > 0" class="w-36 lg:w-40">
          <UiSelect
            :model-value="selectedCameraId"
            :options="cameraSelectOptions"
            size="sm"
            aria-label="选择相机"
            test-id="inspection-camera-select"
            trigger-class="h-8 rounded-full border-transparent bg-toolbar pl-3 pr-2.5 text-[12.5px] hover:bg-surface-2"
            :disabled="isRealtimeActive"
            @update:model-value="(v) => emit('update:selectedCameraId', v)"
          />
        </div>
      </div>

      <!-- Trailing: Status & Utilities | Primary Execution Group -->
      <div class="flex flex-wrap items-center gap-1.5 shrink-0">
        <span
          class="inline-flex h-7 items-center gap-1.5 rounded-full border px-2.5 text-xs font-medium"
          :class="runtimeBadge.cls"
          data-testid="inspection-runtime-badge"
        >
          <span class="size-1.5 rounded-full bg-current" />
          {{ runtimeBadge.label }}
        </span>

        <span
          class="hidden 2xl:inline-flex items-center gap-1.5 text-xs font-medium"
          :class="streamBadge.cls"
          :title="streamError || streamBadge.label"
          data-testid="inspection-stream-badge"
        >
          <span class="size-1.5 rounded-full" :class="streamBadge.dot" />
          {{ streamBadge.label }}
        </span>

        <UiTooltip content="刷新运行状态">
          <UiButton
            variant="ghost"
            size="xs"
            class="size-8 rounded-full p-0"
            :disabled="!canRunAction"
            aria-label="刷新运行状态"
            data-testid="btn-refresh-runtime-state"
            @click="emit('refresh-state')"
          >
            <RefreshCw class="size-3.5" />
          </UiButton>
        </UiTooltip>

        <UiTooltip content="查看或调整运行态全局变量">
          <UiButton
            variant="secondary"
            size="xs"
            class="h-8 rounded-full px-2.5"
            :disabled="!canRunAction"
            aria-label="运行态变量"
            data-testid="btn-open-runtime-variables"
            @click="emit('open-runtime-variables')"
          >
            <Variable class="size-3.5" />
            <span class="hidden 2xl:inline">运行态变量</span>
            <span
              v-if="runtimeVariableCount > 0"
              class="rounded-full bg-surface-2 px-1.5 font-mono text-[11px] text-fg-muted tabular-nums"
            >
              {{ runtimeVariableCount }}
            </span>
          </UiButton>
        </UiTooltip>

        <UiTooltip :content="analysisCollapsed ? '展开分析结果面板' : '折叠分析结果面板（全屏看图）'">
          <button
            type="button"
            :aria-pressed="!analysisCollapsed"
            aria-label="切换分析结果面板"
            data-testid="btn-toggle-analysis-panel"
            class="inline-flex size-8 items-center justify-center rounded-full border border-transparent transition-colors cursor-pointer"
            :class="
              !analysisCollapsed
                ? 'bg-action-soft text-action-soft-fg'
                : 'bg-toolbar text-fg-muted hover:bg-surface-2 hover:text-fg'
            "
            @click="emit('toggle-analysis')"
          >
            <PanelRight class="size-3.5" />
          </button>
        </UiTooltip>

        <span class="mx-0.5 h-3.5 w-px bg-[var(--cv-hairline)] shrink-0" aria-hidden="true" />

        <!-- Primary Execution Group (Trailing Edge, Single Prominent Action) -->
        <input
          ref="fileInputRef"
          type="file"
          accept="image/*"
          class="hidden"
          data-testid="inspection-image-file-input"
          @change="handleFileChange"
        />
        <UiButton
          variant="secondary"
          size="xs"
          class="h-8 rounded-full px-3 text-[12.5px]"
          :disabled="!canRunAction || isBusy"
          title="选择不超过 20 MB 的图片执行单次检测"
          data-testid="btn-run-single-image"
          @click="triggerImagePick"
        >
          <ImagePlus class="size-3.5" />
          <span>选图</span>
        </UiButton>

        <UiButton
          v-if="!isRealtimeActive"
          variant="secondary"
          size="xs"
          class="h-8 rounded-full px-3 text-[12.5px]"
          :disabled="!canRunAction || isBusy"
          data-testid="btn-start-realtime"
          @click="emit('start-realtime')"
        >
          <Loader2 v-if="startingRealtime" class="size-3.5 animate-spin" />
          <Radio v-else class="size-3.5 text-ok" />
          <span>连续</span>
        </UiButton>
        <UiButton
          v-else
          variant="danger"
          size="xs"
          class="h-8 rounded-full px-3 text-[12.5px]"
          :disabled="!canRunAction || stoppingRealtime"
          data-testid="btn-stop-realtime"
          @click="emit('stop-realtime')"
        >
          <Loader2 v-if="stoppingRealtime" class="size-3.5 animate-spin" />
          <Square v-else class="size-3" />
          <span>停止</span>
        </UiButton>

        <UiButton
          variant="primary"
          size="xs"
          class="h-8 rounded-full px-3.5 text-[12.5px] font-medium"
          :disabled="!canRunAction || isBusy"
          data-testid="btn-run-single"
          @click="emit('run-single')"
        >
          <Loader2 v-if="executingSingle" class="size-3.5 animate-spin" />
          <Play v-else class="size-3.5" />
          <span>单次运行</span>
        </UiButton>
      </div>
    </div>

    <!-- ConfigureFinalDecision Prompt Banner -->
    <div
      v-if="finalDecisionPrompt?.required"
      class="flex flex-wrap items-center justify-between gap-2 border-t border-warn/30 bg-warn-soft px-3.5 py-1.5 text-xs text-warn-soft-fg"
      role="alert"
      data-testid="banner-configure-final-decision"
    >
      <div class="flex items-center gap-2 min-w-0">
        <AlertTriangle class="size-4 shrink-0 text-warn" />
        <span class="truncate">{{ finalDecisionPrompt.message }}</span>
      </div>
      <UiButton variant="secondary" size="xs" data-testid="btn-go-configure-decision" @click="emit('go-configure-decision')">
        去配置最终判定
      </UiButton>
    </div>

    <!-- Raw State / Fault Banner (Verbatim Backend SSE Payload Only) -->
    <div
      v-else-if="rawEventBanner"
      class="flex items-center justify-between gap-2 border-t px-3.5 py-1.5 text-xs"
      :class="rawEventBanner.isFault ? 'border-ng/30 bg-ng-soft text-ng-soft-fg' : 'border-border bg-toolbar text-fg-muted'"
      data-testid="banner-runtime-raw-event"
    >
      <div class="flex items-center gap-2 min-w-0">
        <AlertTriangle v-if="rawEventBanner.isFault" class="size-3.5 shrink-0 text-ng" />
        <span class="font-mono text-xs tabular-nums shrink-0">[{{ rawEventBanner.timestamp }}]</span>
        <span class="font-semibold shrink-0">{{ rawEventBanner.stateText }}</span>
        <span v-if="rawEventBanner.errorMessage" class="truncate">{{ rawEventBanner.errorMessage }}</span>
      </div>
    </div>

    <!-- General Execution Error Banner -->
    <div
      v-else-if="lastError"
      class="flex items-center gap-2 border-t border-ng/30 bg-ng-soft px-3.5 py-1.5 text-xs text-ng-soft-fg"
      role="alert"
      data-testid="banner-inspection-error"
    >
      <AlertTriangle class="size-3.5 shrink-0 text-ng" />
      <span class="truncate">{{ lastError }}</span>
    </div>
  </header>
</template>
