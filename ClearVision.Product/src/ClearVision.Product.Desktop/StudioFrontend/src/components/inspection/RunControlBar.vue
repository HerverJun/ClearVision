<script setup lang="ts">
import { computed, inject, onBeforeUnmount, onMounted, ref } from 'vue';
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
import { STUDIO_TOPBAR_ACTIONS_SELECTOR, STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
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
    analysisCollapsed: true,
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

const topbarActionsReady = inject(STUDIO_TOPBAR_READY_KEY, ref(false));
const fileInputRef = ref<HTMLInputElement | null>(null);
const viewportWidth = ref(typeof window === 'undefined' ? 1440 : window.innerWidth);
const syncViewportWidth = () => {
  if (typeof window !== 'undefined') viewportWidth.value = window.innerWidth;
};
onMounted(() => {
  syncViewportWidth();
  window.addEventListener('resize', syncViewportWidth);
});
onBeforeUnmount(() => {
  window.removeEventListener('resize', syncViewportWidth);
});

const teleportLeadingToTopbar = computed(() => topbarActionsReady.value && viewportWidth.value >= 1340);
const teleportTrailingToTopbar = computed(() => topbarActionsReady.value && viewportWidth.value >= 1120);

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
  if (s === 'running' || s === 'starting') return { label: s === 'starting' ? '启动中' : '运行中', cls: 'bg-ok/20 text-stage-ok' };
  if (s === 'stopping') return { label: '停止中', cls: 'bg-warn/20 text-stage-warn' };
  if (s === 'faulted' || s === 'error') return { label: '故障', cls: 'bg-ng/20 text-stage-ng' };
  if (s === 'stopped') return { label: '已停止', cls: 'bg-white/10 text-slate-300' };
  return { label: '待机', cls: 'bg-white/10 text-slate-300' };
});

const streamBadge = computed(() => {
  switch (props.streamState) {
    case 'connected':
      return { label: '实时同步', cls: 'bg-ok/18 text-stage-ok', dot: 'bg-stage-ok' };
    case 'connecting':
      return { label: '连接中', cls: 'bg-action/20 text-[#66b3ff]', dot: 'bg-[#66b3ff] animate-pulse' };
    case 'reconnecting':
      return { label: '重连中', cls: 'bg-warn/20 text-stage-warn', dot: 'bg-stage-warn animate-pulse' };
    case 'error':
      return { label: '通道异常', cls: 'bg-ng/20 text-stage-ng', dot: 'bg-stage-ng' };
    default:
      return { label: '未连接', cls: 'bg-white/10 text-slate-400', dot: 'bg-slate-400' };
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
  <!-- Leading Document Controls (Project + Source Mode; gracefully drops to wrapping sub-bar below 1340px) -->
  <Teleport to="#studio-topbar-leading" :disabled="!teleportLeadingToTopbar">
    <div
      class="flex items-center gap-1.5 min-w-0"
      :class="!teleportLeadingToTopbar && 'flex-wrap border-b border-white/[0.08] bg-[#131418] px-3 py-1.5 text-slate-200'"
      data-testid="inspection-run-control-bar"
    >
      <div class="w-40 xl:w-48">
        <UiSelect
          :model-value="selectedProjectId ?? ''"
          :options="projectOptions"
          size="sm"
          placeholder="选择检测工程..."
          aria-label="选择检测工程"
          test-id="inspection-project-select"
          trigger-class="h-7 rounded-[7px] border-white/10 bg-white/[0.07] pl-2.5 pr-2 text-[12px] text-slate-100 hover:bg-white/[0.12]"
          :disabled="loadingProjects || isRealtimeActive"
          @update:model-value="(v) => emit('select-project', v)"
        />
      </div>

      <div class="inline-flex h-7 items-center rounded-[7px] border border-white/10 bg-white/[0.06] p-0.5" role="group" aria-label="连续运行模式">
        <button
          type="button"
          :disabled="isRealtimeActive"
          data-testid="btn-mode-camera"
          class="relative inline-flex h-full items-center gap-1 rounded-[5px] px-2 text-[11.5px] font-medium transition-colors cursor-pointer disabled:opacity-50"
          :class="runMode === 'camera' ? 'text-white' : 'text-slate-400 hover:text-slate-200'"
          @click="emit('update:runMode', 'camera')"
        >
          <m.span
            v-if="runMode === 'camera'"
            layout-id="inspection-run-mode-pill"
            :transition="SPRING_MAC_FLUID"
            aria-hidden="true"
            class="pointer-events-none absolute inset-0 rounded-[5px] bg-white/16"
          />
          <Camera class="relative z-10 size-3" />
          <span class="relative z-10">相机</span>
        </button>
        <button
          type="button"
          :disabled="isRealtimeActive"
          data-testid="btn-mode-flow"
          class="relative inline-flex h-full items-center gap-1 rounded-[5px] px-2 text-[11.5px] font-medium transition-colors cursor-pointer disabled:opacity-50"
          :class="runMode === 'flow' ? 'text-white' : 'text-slate-400 hover:text-slate-200'"
          @click="emit('update:runMode', 'flow')"
        >
          <m.span
            v-if="runMode === 'flow'"
            layout-id="inspection-run-mode-pill"
            :transition="SPRING_MAC_FLUID"
            aria-hidden="true"
            class="pointer-events-none absolute inset-0 rounded-[5px] bg-white/16"
          />
          <Workflow class="relative z-10 size-3" />
          <span class="relative z-10">流程</span>
        </button>
      </div>

      <div v-if="runMode === 'camera' && cameras.length > 0" class="w-28 xl:w-36 shrink-0">
        <UiSelect
          :model-value="selectedCameraId"
          :options="cameraSelectOptions"
          size="sm"
          aria-label="选择相机"
          test-id="inspection-camera-select"
          trigger-class="h-7 rounded-[7px] border-white/10 bg-white/[0.07] pl-2.5 pr-2 text-[12px] text-slate-100 hover:bg-white/[0.12]"
          :disabled="isRealtimeActive"
          @update:model-value="(v) => emit('update:selectedCameraId', v)"
        />
      </div>
    </div>
  </Teleport>

  <!-- Trailing Execution Controls (drops to wrapping sub-bar below 1120px to prevent overlap) -->
  <Teleport :to="STUDIO_TOPBAR_ACTIONS_SELECTOR" :disabled="!teleportTrailingToTopbar">
    <div
      class="flex items-center gap-1.5 shrink-0"
      :class="!teleportTrailingToTopbar && 'flex-wrap justify-end border-b border-white/[0.08] bg-[#131418] px-3 py-1.5 text-slate-200'"
    >
      <span
        class="inline-flex h-6 items-center gap-1.5 rounded-full px-2 text-[11px] font-medium"
        :class="runtimeBadge.cls"
        data-testid="inspection-runtime-badge"
      >
        <span class="size-1.5 rounded-full bg-current" />
        {{ runtimeBadge.label }}
      </span>

      <UiTooltip content="刷新运行状态">
        <button
          type="button"
          class="inline-flex size-7 items-center justify-center rounded-[7px] text-slate-400 hover:bg-white/10 hover:text-white disabled:opacity-40 cursor-pointer"
          :disabled="!canRunAction"
          aria-label="刷新运行状态"
          data-testid="btn-refresh-runtime-state"
          @click="emit('refresh-state')"
        >
          <RefreshCw class="size-3.5" />
        </button>
      </UiTooltip>

      <UiTooltip content="查看或调整运行态全局变量">
        <button
          type="button"
          class="inline-flex h-7 items-center gap-1 rounded-[7px] px-2 text-[11.5px] text-slate-300 hover:bg-white/10 hover:text-white disabled:opacity-40 cursor-pointer"
          :disabled="!canRunAction"
          aria-label="运行态变量"
          data-testid="btn-open-runtime-variables"
          @click="emit('open-runtime-variables')"
        >
          <Variable class="size-3.5" />
          <span v-if="runtimeVariableCount > 0" class="font-mono text-[10.5px] text-[#66b3ff] tabular-nums">
            {{ runtimeVariableCount }}
          </span>
        </button>
      </UiTooltip>

      <UiTooltip :content="analysisCollapsed ? '展开检测详情检视器' : '收起检测详情检视器'">
        <button
          type="button"
          :aria-pressed="!analysisCollapsed"
          aria-label="切换分析结果面板"
          data-testid="btn-toggle-analysis-panel"
          class="inline-flex size-7 items-center justify-center rounded-[7px] transition-colors cursor-pointer"
          :class="!analysisCollapsed ? 'bg-action/25 text-[#66b3ff]' : 'text-slate-400 hover:bg-white/10 hover:text-white'"
          @click="emit('toggle-analysis')"
        >
          <PanelRight class="size-3.5" />
        </button>
      </UiTooltip>

      <span
        class="inline-flex h-6 items-center gap-1 rounded-full px-2 text-[10.5px] font-medium shrink-0"
        :class="streamBadge.cls"
        :title="streamError || '实时状态同步通道'"
        data-testid="inspection-stream-badge"
      >
        <span class="size-1.5 rounded-full" :class="streamBadge.dot" aria-hidden="true" />
        {{ streamBadge.label }}
      </span>

      <span class="h-3.5 w-px bg-white/12 shrink-0" aria-hidden="true" />

      <input
        ref="fileInputRef"
        type="file"
        accept="image/*"
        class="hidden"
        data-testid="inspection-image-file-input"
        @change="handleFileChange"
      />
      <button
        type="button"
        class="inline-flex h-7 items-center gap-1 rounded-[7px] border border-white/12 bg-white/[0.07] px-2.5 text-[12px] font-medium text-slate-100 hover:bg-white/[0.13] disabled:opacity-40 cursor-pointer"
        :disabled="!canRunAction || isBusy"
        title="选择不超过 20 MB 的图片执行单次检测"
        data-testid="btn-run-single-image"
        @click="triggerImagePick"
      >
        <ImagePlus class="size-3.5" />
        <span>选图</span>
      </button>

      <button
        v-if="!isRealtimeActive"
        type="button"
        class="inline-flex h-7 items-center gap-1 rounded-[7px] border border-white/12 bg-white/[0.07] px-2.5 text-[12px] font-medium text-slate-100 hover:bg-white/[0.13] disabled:opacity-40 cursor-pointer"
        :disabled="!canRunAction || isBusy"
        data-testid="btn-start-realtime"
        @click="emit('start-realtime')"
      >
        <Loader2 v-if="startingRealtime" class="size-3.5 animate-spin" />
        <Radio v-else class="size-3.5 text-stage-ok" />
        <span>连续</span>
      </button>
      <button
        v-else
        type="button"
        class="inline-flex h-7 items-center gap-1 rounded-[7px] bg-ng px-2.5 text-[12px] font-medium text-white hover:brightness-110 disabled:opacity-40 cursor-pointer"
        :disabled="!canRunAction || stoppingRealtime"
        data-testid="btn-stop-realtime"
        @click="emit('stop-realtime')"
      >
        <Loader2 v-if="stoppingRealtime" class="size-3.5 animate-spin" />
        <Square v-else class="size-3" />
        <span>停止</span>
      </button>

      <UiButton
        variant="primary"
        size="xs"
        class="h-7 rounded-[7px] px-3 text-[12px] font-medium"
        :disabled="!canRunAction || isBusy"
        data-testid="btn-run-single"
        @click="emit('run-single')"
      >
        <Loader2 v-if="executingSingle" class="size-3.5 animate-spin" />
        <Play v-else class="size-3.5" />
        <span>单次运行</span>
      </UiButton>
    </div>
  </Teleport>

  <!-- Inline Darkroom Alert Strips (only visible on alert/error) -->
  <div
    v-if="finalDecisionPrompt?.required"
    class="flex shrink-0 flex-wrap items-center justify-between gap-2 border-b border-warn/30 bg-warn/15 px-4 py-1.5 text-xs text-stage-warn"
    role="alert"
    data-testid="banner-configure-final-decision"
  >
    <div class="flex items-center gap-2 min-w-0">
      <AlertTriangle class="size-3.5 shrink-0" />
      <span class="truncate">{{ finalDecisionPrompt.message }}</span>
    </div>
    <UiButton variant="secondary" size="xs" data-testid="btn-go-configure-decision" @click="emit('go-configure-decision')">
      去配置最终判定
    </UiButton>
  </div>

  <div
    v-else-if="rawEventBanner"
    class="flex shrink-0 items-center justify-between gap-2 border-b px-4 py-1.5 text-xs"
    :class="rawEventBanner.isFault ? 'border-ng/30 bg-ng/15 text-stage-ng' : 'border-white/10 bg-[#17191f] text-slate-300'"
    data-testid="banner-runtime-raw-event"
  >
    <div class="flex items-center gap-2 min-w-0">
      <AlertTriangle v-if="rawEventBanner.isFault" class="size-3.5 shrink-0 text-stage-ng" />
      <span class="font-mono text-xs tabular-nums shrink-0">[{{ rawEventBanner.timestamp }}]</span>
      <span class="font-semibold shrink-0">{{ rawEventBanner.stateText }}</span>
      <span v-if="rawEventBanner.errorMessage" class="truncate">{{ rawEventBanner.errorMessage }}</span>
    </div>
  </div>

  <div
    v-else-if="lastError"
    class="flex shrink-0 items-center gap-2 border-b border-ng/30 bg-ng/15 px-4 py-1.5 text-xs text-stage-ng"
    role="alert"
    data-testid="banner-inspection-error"
  >
    <AlertTriangle class="size-3.5 shrink-0" />
    <span class="truncate">{{ lastError }}</span>
  </div>
</template>
