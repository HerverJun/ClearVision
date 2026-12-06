<script setup lang="ts">
import { computed, ref } from 'vue';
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
} from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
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
  }>(),
  {
    loadingProjects: false,
    cameras: () => [],
    streamError: null,
    lastError: null,
    finalDecisionPrompt: null,
    latestStatusEvent: null,
    runtimeVariableCount: 0,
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
}>();

const fileInputRef = ref<HTMLInputElement | null>(null);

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
    return { label: s === 'starting' ? '启动中' : '连续运行中', cls: 'border-ok/35 bg-ok-soft text-ok-soft-fg' };
  }
  if (s === 'stopping') {
    return { label: '停止中', cls: 'border-warn/35 bg-warn-soft text-warn-soft-fg' };
  }
  if (s === 'faulted' || s === 'error') {
    return { label: '运行故障', cls: 'border-ng/35 bg-ng-soft text-ng-soft-fg' };
  }
  if (s === 'stopped') {
    return { label: '已停止', cls: 'border-border bg-surface-2 text-fg-muted' };
  }
  return { label: '空闲', cls: 'border-border bg-surface-2 text-fg-muted' };
});

const streamBadge = computed(() => {
  switch (props.streamState) {
    case 'connected':
      return { label: 'SSE 已连接', cls: 'text-ok-soft-fg' };
    case 'connecting':
      return { label: 'SSE 连接中', cls: 'text-info-soft-fg' };
    case 'reconnecting':
      return { label: 'SSE 重连中', cls: 'text-warn-soft-fg' };
    case 'error':
      return { label: 'SSE 异常', cls: 'text-ng-soft-fg' };
    default:
      return { label: 'SSE 未连接', cls: 'text-fg-subtle' };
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
  <header class="shrink-0 border-b border-border bg-surface" data-testid="inspection-run-control-bar">
    <div class="flex flex-wrap items-center justify-between gap-2 px-3.5 py-2">
      <!-- Left: Project & Run Mode Controls -->
      <div class="flex flex-wrap items-center gap-2 min-w-0">
        <div class="flex items-center gap-1.5">
          <label for="inspection-project-select" class="text-[11px] font-medium text-fg-muted shrink-0">工程</label>
          <select
            id="inspection-project-select"
            :value="selectedProjectId ?? ''"
            :disabled="loadingProjects || isRealtimeActive"
            data-testid="inspection-project-select"
            class="h-8 min-w-[160px] max-w-52 rounded-md border border-border bg-toolbar px-2 py-0 text-xs leading-normal text-fg focus:border-action focus:outline-none disabled:opacity-50"
            @change="emit('select-project', ($event.target as HTMLSelectElement).value)"
          >
            <option value="" disabled>请选择工程...</option>
            <option v-for="proj in projects" :key="proj.id" :value="proj.id">{{ proj.name }}</option>
          </select>
        </div>

        <span class="h-4 w-px bg-border" aria-hidden="true" />

        <!-- Run Mode Switch -->
        <div class="inline-flex h-8 items-center rounded-md border border-border bg-toolbar p-0.5" role="group" aria-label="连续运行模式">
          <button
            type="button"
            :disabled="isRealtimeActive"
            data-testid="btn-mode-camera"
            class="inline-flex h-full items-center gap-1 rounded px-2 text-[11px] font-medium transition-colors cursor-pointer disabled:opacity-50"
            :class="runMode === 'camera' ? 'bg-surface text-fg shadow-xs' : 'text-fg-muted hover:text-fg'"
            @click="emit('update:runMode', 'camera')"
          >
            <Camera class="size-3" /><span>相机驱动</span>
          </button>
          <button
            type="button"
            :disabled="isRealtimeActive"
            data-testid="btn-mode-flow"
            class="inline-flex h-full items-center gap-1 rounded px-2 text-[11px] font-medium transition-colors cursor-pointer disabled:opacity-50"
            :class="runMode === 'flow' ? 'bg-surface text-fg shadow-xs' : 'text-fg-muted hover:text-fg'"
            @click="emit('update:runMode', 'flow')"
          >
            <Workflow class="size-3" /><span>流程驱动</span>
          </button>
        </div>

        <select
          v-if="runMode === 'camera' && cameras.length > 0"
          :value="selectedCameraId"
          :disabled="isRealtimeActive"
          aria-label="选择相机"
          data-testid="inspection-camera-select"
          class="h-8 max-w-44 rounded-md border border-border bg-toolbar px-2 text-xs text-fg focus:border-action focus:outline-none disabled:opacity-50"
          @change="emit('update:selectedCameraId', ($event.target as HTMLSelectElement).value)"
        >
          <option value="">默认相机</option>
          <option v-for="cam in cameras" :key="cam.id" :value="cam.id">{{ cam.label }}</option>
        </select>

        <span class="h-4 w-px bg-border" aria-hidden="true" />

        <!-- Execution Buttons -->
        <UiButton
          variant="primary"
          size="sm"
          :disabled="!canRunAction || isBusy"
          data-testid="btn-run-single"
          @click="emit('run-single')"
        >
          <Loader2 v-if="executingSingle" class="size-3.5 animate-spin" />
          <Play v-else class="size-3.5" />
          <span>单次运行</span>
        </UiButton>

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
          size="sm"
          :disabled="!canRunAction || isBusy"
          title="选择不超过 20 MB 的图片执行单次检测"
          data-testid="btn-run-single-image"
          @click="triggerImagePick"
        >
          <ImagePlus class="size-3.5" />
          <span>选图运行</span>
        </UiButton>

        <UiButton
          v-if="!isRealtimeActive"
          variant="secondary"
          size="sm"
          :disabled="!canRunAction || isBusy"
          data-testid="btn-start-realtime"
          @click="emit('start-realtime')"
        >
          <Loader2 v-if="startingRealtime" class="size-3.5 animate-spin" />
          <Radio v-else class="size-3.5 text-ok" />
          <span>开始连续</span>
        </UiButton>
        <UiButton
          v-else
          variant="danger"
          size="sm"
          :disabled="!canRunAction || stoppingRealtime"
          data-testid="btn-stop-realtime"
          @click="emit('stop-realtime')"
        >
          <Loader2 v-if="stoppingRealtime" class="size-3.5 animate-spin" />
          <Square v-else class="size-3" />
          <span>停止运行</span>
        </UiButton>
      </div>

      <!-- Right: Status & Runtime Variables -->
      <div class="flex items-center gap-2 shrink-0">
        <span
          class="inline-flex items-center gap-1.5 rounded-full border px-2.5 py-0.5 text-[11px] font-medium"
          :class="runtimeBadge.cls"
          data-testid="inspection-runtime-badge"
        >
          <span class="size-1.5 rounded-full bg-current" />
          {{ runtimeBadge.label }}
        </span>

        <span
          class="hidden md:inline-flex items-center gap-1 font-mono text-[11px]"
          :class="streamBadge.cls"
          :title="streamError || streamBadge.label"
          data-testid="inspection-stream-badge"
        >
          {{ streamBadge.label }}
        </span>

        <UiButton
          variant="ghost"
          size="xs"
          :disabled="!canRunAction"
          title="刷新运行状态"
          data-testid="btn-refresh-runtime-state"
          @click="emit('refresh-state')"
        >
          <RefreshCw class="size-3.5" />
        </UiButton>

        <UiButton
          variant="secondary"
          size="sm"
          :disabled="!canRunAction"
          data-testid="btn-open-runtime-variables"
          @click="emit('open-runtime-variables')"
        >
          <Variable class="size-3.5" />
          <span>运行态变量</span>
          <span
            v-if="runtimeVariableCount > 0"
            class="rounded bg-surface-2 px-1 font-mono text-[10px] text-fg-muted"
          >
            {{ runtimeVariableCount }}
          </span>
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
        <span class="font-mono text-[11px] tabular-nums shrink-0">[{{ rawEventBanner.timestamp }}]</span>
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
