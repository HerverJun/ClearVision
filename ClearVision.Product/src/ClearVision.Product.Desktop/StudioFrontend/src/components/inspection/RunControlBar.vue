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
  RotateCcw,
  ShieldAlert,
} from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import UiSelect, { type UiSelectOption } from '@/components/ui/UiSelect.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';
import { pushToast } from '@/lib/toast';
import {
  MAX_SELECTED_INSPECTION_IMAGE_BYTES,
  resolveProtectionStopOutputMeta,
  resolveRecoveryActionMeta,
  translateInspectionStatus,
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
    usingUnsavedDraft?: boolean;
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
    usingUnsavedDraft: false,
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
  'recover-restart': [];
  'go-protection-settings': [];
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
  if (s === 'running' || s === 'starting') return { label: translateInspectionStatus(s), cls: 'bg-ok-soft text-ok-soft-fg' };
  if (s === 'stopping') return { label: translateInspectionStatus(s), cls: 'bg-warn-soft text-warn-soft-fg' };
  if (s === 'faulted' || s === 'error') return { label: '故障', cls: 'bg-ng-soft text-ng-soft-fg' };
  if (s === 'stopped') return { label: '已停止', cls: 'bg-toolbar text-fg-muted' };
  return { label: '待机', cls: 'bg-toolbar text-fg-muted' };
});

const streamBadge = computed(() => {
  switch (props.streamState) {
    case 'connected':
      return { label: '实时同步', cls: 'bg-ok-soft text-ok-soft-fg', dot: 'bg-ok' };
    case 'connecting':
      return { label: '连接中', cls: 'bg-action-soft text-action-soft-fg', dot: 'bg-action animate-pulse' };
    case 'reconnecting':
      return { label: '重连中', cls: 'bg-warn-soft text-warn-soft-fg', dot: 'bg-warn animate-pulse' };
    case 'error':
      return { label: '通道异常', cls: 'bg-ng-soft text-ng-soft-fg', dot: 'bg-ng' };
    default:
      return { label: '未连接', cls: 'bg-toolbar text-fg-muted', dot: 'bg-fg-subtle' };
  }
});

const stopReasonBanner = computed(() => {
  if (isRealtimeActive.value) return null;
  const st = props.runtimeState;
  const evt = props.latestStatusEvent;
  const statusLower = st.status.toLowerCase();
  const isStopOrFault = statusLower === 'faulted' || statusLower === 'stopped' || statusLower === 'error';
  const stopMsg = st.stopReasonMessage || evt?.stopReasonMessage || st.errorMessage || evt?.errorMessage || '';
  const stopCode = st.stopReasonCode || evt?.stopReasonCode || null;
  const recovery = resolveRecoveryActionMeta(st.recoveryAction || evt?.recoveryAction, stopCode);
  const outputMeta = resolveProtectionStopOutputMeta(
    st.protectionStopOutputStatus ?? evt?.protectionStopOutputStatus,
    st.protectionStopOutputMessage ?? evt?.protectionStopOutputMessage
  );
  const escalateDanger = outputMeta?.tone === 'danger';

  if (st.stopReasonMessage || evt?.stopReasonMessage || outputMeta) {
    return {
      isFault: escalateDanger || statusLower === 'faulted' || statusLower === 'error',
      stateText: translateInspectionStatus(st.status),
      message: stopMsg,
      recovery,
      outputMeta,
      timestamp: evt ? formatEventTime(evt.timestamp) : null,
    };
  }
  if (evt) {
    const evtLower = (evt.newState ?? '').toLowerCase();
    const isEvtStop = evt.eventType === 'faulted' || evtLower === 'faulted' || evtLower === 'stopped';
    if (isEvtStop || evt.errorMessage) {
      return {
        isFault: escalateDanger || evt.eventType === 'faulted' || evtLower === 'faulted',
        stateText: translateInspectionStatus(evt.newState || (evt.eventType === 'faulted' ? 'Faulted' : '')),
        message: evt.errorMessage || '',
        recovery: isEvtStop ? recovery : null,
        outputMeta,
        timestamp: formatEventTime(evt.timestamp),
      };
    }
  }
  if (isStopOrFault && stopMsg) {
    return {
      isFault: escalateDanger || statusLower === 'faulted' || statusLower === 'error',
      stateText: translateInspectionStatus(st.status),
      message: stopMsg,
      recovery,
      outputMeta,
      timestamp: null,
    };
  }
  return null;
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
  <!-- Stable Single-Row Inspection Control Strip (No Teleport Breakpoint Jumps) -->
  <div
    class="flex shrink-0 flex-wrap items-center justify-between gap-2 border-b border-[var(--cv-hairline)] bg-bg px-3 py-1.5 text-fg"
    data-testid="inspection-run-control-bar"
  >
    <div class="flex flex-wrap items-center gap-1.5 min-w-0">
      <div class="w-40 xl:w-48">
        <UiSelect
          :model-value="selectedProjectId ?? ''"
          :options="projectOptions"
          size="sm"
          placeholder="选择检测工程..."
          aria-label="选择检测工程"
          test-id="inspection-project-select"
          trigger-class="h-7 rounded-[7px] border-[var(--cv-hairline)] bg-toolbar pl-2.5 pr-2 text-[12px] text-fg hover:bg-surface-2 focus:border-action focus:bg-surface"
          :disabled="loadingProjects || isRealtimeActive"
          @update:model-value="(v) => emit('select-project', v)"
        />
      </div>

      <div class="cv-mac-segment-track inline-flex h-7 items-center rounded-[7px] p-0.5" role="group" aria-label="连续运行模式">
        <button
          type="button"
          :disabled="isRealtimeActive"
          data-testid="btn-mode-camera"
          class="relative inline-flex h-full items-center gap-1 rounded-[5px] px-2 text-[11.5px] font-medium transition-colors cursor-pointer disabled:opacity-50"
          :class="runMode === 'camera' ? 'text-fg' : 'text-fg-muted hover:text-fg'"
          @click="emit('update:runMode', 'camera')"
        >
          <m.span
            v-if="runMode === 'camera'"
            layout-id="inspection-run-mode-pill"
            :transition="SPRING_MAC_FLUID"
            aria-hidden="true"
            class="cv-mac-segment-thumb pointer-events-none absolute inset-0 rounded-[5px]"
          />
          <Camera class="relative z-10 size-3" />
          <span class="relative z-10">相机</span>
        </button>
        <button
          type="button"
          :disabled="isRealtimeActive"
          data-testid="btn-mode-flow"
          class="relative inline-flex h-full items-center gap-1 rounded-[5px] px-2 text-[11.5px] font-medium transition-colors cursor-pointer disabled:opacity-50"
          :class="runMode === 'flow' ? 'text-fg' : 'text-fg-muted hover:text-fg'"
          @click="emit('update:runMode', 'flow')"
        >
          <m.span
            v-if="runMode === 'flow'"
            layout-id="inspection-run-mode-pill"
            :transition="SPRING_MAC_FLUID"
            aria-hidden="true"
            class="cv-mac-segment-thumb pointer-events-none absolute inset-0 rounded-[5px]"
          />
          <Workflow class="relative z-10 size-3" />
          <span class="relative z-10">流程</span>
        </button>
      </div>

      <div v-if="runMode === 'camera' && cameras.length > 0" class="w-32 xl:w-40 shrink-0">
        <UiSelect
          :model-value="selectedCameraId"
          :options="cameraSelectOptions"
          size="sm"
          aria-label="选择相机"
          test-id="inspection-camera-select"
          trigger-class="h-7 rounded-[7px] border-[var(--cv-hairline)] bg-toolbar pl-2.5 pr-2 text-[12px] text-fg hover:bg-surface-2 focus:border-action focus:bg-surface"
          :disabled="isRealtimeActive"
          @update:model-value="(v) => emit('update:selectedCameraId', v)"
        />
      </div>

      <span
        v-if="usingUnsavedDraft"
        class="inline-flex h-6 items-center gap-1 rounded-full bg-warn-soft px-2 text-[11px] font-medium text-warn-soft-fg"
        data-testid="inspection-unsaved-draft-badge"
      >
        当前使用未保存草稿试跑
      </span>
    </div>

    <div class="flex flex-wrap items-center gap-1.5 shrink-0">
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
          class="cv-mac-toolbar-btn size-7 disabled:opacity-40 cursor-pointer"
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
          class="cv-mac-toolbar-btn h-7 gap-1 px-2 text-[11.5px] disabled:opacity-40 cursor-pointer"
          :disabled="!canRunAction"
          aria-label="运行态变量"
          data-testid="btn-open-runtime-variables"
          @click="emit('open-runtime-variables')"
        >
          <Variable class="size-3.5" />
          <span v-if="runtimeVariableCount > 0" class="font-mono text-[10.5px] text-action-soft-fg tabular-nums">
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
          class="cv-mac-toolbar-btn size-7 cursor-pointer"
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

      <span class="h-3.5 w-px bg-[var(--cv-hairline)] shrink-0" aria-hidden="true" />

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
        class="h-7 rounded-[7px] px-2.5 text-[12px] font-medium"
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
        class="h-7 rounded-[7px] px-2.5 text-[12px] font-medium"
        :disabled="!canRunAction || isBusy"
        data-testid="btn-start-realtime"
        @click="emit('start-realtime')"
      >
        <Loader2 v-if="startingRealtime" class="size-3.5 animate-spin" />
        <Radio v-else class="size-3.5 text-ok" />
        <span>连续</span>
      </UiButton>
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
  </div>

  <!-- Inline Alert Strips -->
  <div
    v-if="finalDecisionPrompt?.required"
    class="flex shrink-0 flex-wrap items-center justify-between gap-2 border-b border-warn/25 bg-warn-soft px-4 py-1.5 text-xs text-warn-soft-fg"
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
    v-else-if="stopReasonBanner"
    class="flex shrink-0 flex-wrap items-center justify-between gap-2 border-b px-4 py-1.5 text-xs"
    :class="stopReasonBanner.isFault ? 'border-ng/25 bg-ng-soft text-ng-soft-fg' : 'border-warn/25 bg-warn-soft text-warn-soft-fg'"
    data-testid="banner-runtime-raw-event"
  >
    <div class="flex flex-wrap items-center gap-2 min-w-0">
      <AlertTriangle class="size-3.5 shrink-0" :class="stopReasonBanner.isFault ? 'text-ng' : 'text-warn'" />
      <span v-if="stopReasonBanner.timestamp" class="font-mono text-xs tabular-nums shrink-0">[{{ stopReasonBanner.timestamp }}]</span>
      <span class="font-semibold shrink-0">{{ stopReasonBanner.stateText }}</span>
      <span v-if="stopReasonBanner.message" class="truncate">{{ stopReasonBanner.message }}</span>
      <span
        v-if="stopReasonBanner.outputMeta"
        class="inline-flex shrink-0 items-center rounded-full px-2 py-0.5 text-[11px] font-semibold"
        :class="
          stopReasonBanner.outputMeta.tone === 'danger'
            ? 'bg-ng text-white'
            : stopReasonBanner.outputMeta.tone === 'warn'
              ? 'bg-warn/20 text-warn-soft-fg'
              : 'bg-toolbar text-fg-muted'
        "
        :title="stopReasonBanner.outputMeta.detail"
        data-testid="protection-stop-output-badge"
      >
        {{ stopReasonBanner.outputMeta.label }}
      </span>
      <span
        v-if="stopReasonBanner.outputMeta && stopReasonBanner.outputMeta.tone === 'danger'"
        class="text-[11px] font-medium"
        data-testid="protection-stop-output-message"
      >
        {{ stopReasonBanner.outputMeta.detail }}
      </span>
      <span v-if="(runtimeState.consecutiveNgCount ?? 0) > 0" class="shrink-0 font-mono text-[11px] opacity-85">
        连续 NG {{ runtimeState.consecutiveNgCount }} 次
      </span>
    </div>
    <div v-if="stopReasonBanner.recovery" class="flex shrink-0 items-center gap-1.5">
      <UiButton
        v-if="stopReasonBanner.recovery.kind === 'settings'"
        variant="secondary"
        size="xs"
        data-testid="btn-recovery-protection-settings"
        @click="emit('go-protection-settings')"
      >
        <ShieldAlert class="size-3" />
        <span>{{ stopReasonBanner.recovery.label }}</span>
      </UiButton>
      <UiButton
        variant="primary"
        size="xs"
        :disabled="!canRunAction || isBusy"
        data-testid="btn-recovery-restart"
        @click="emit('recover-restart')"
      >
        <RotateCcw class="size-3" />
        <span>复位并重启</span>
      </UiButton>
    </div>
  </div>

  <div
    v-else-if="lastError"
    class="flex shrink-0 items-center gap-2 border-b border-ng/25 bg-ng-soft px-4 py-1.5 text-xs text-ng-soft-fg"
    role="alert"
    data-testid="banner-inspection-error"
  >
    <AlertTriangle class="size-3.5 shrink-0" />
    <span class="truncate">{{ lastError }}</span>
  </div>
</template>
