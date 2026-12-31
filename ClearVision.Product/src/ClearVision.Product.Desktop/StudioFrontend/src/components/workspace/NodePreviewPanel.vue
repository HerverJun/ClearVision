<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { getActivePinia } from 'pinia';
import {
  Play,
  Square,
  ImagePlus,
  Camera,
  X,
  Loader2,
} from 'lucide-vue-next';
import {
  ImagePixelProbe,
  PIXEL_PROBE_DEFAULT_MESSAGE,
  PIXEL_PROBE_NO_IMAGE_MESSAGE,
  PIXEL_PROBE_OUTSIDE_MESSAGE,
} from '@/engine/features/flow-editor/imagePixelProbe.mjs';
import { apiClient, describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import type { OperatorPreviewCostPolicy } from '@/lib/previewCostPolicy';
import { resolvePreviewCameraSource } from '@/lib/useWorkspacePreview';
import { formatDurationMs } from '@/lib/utils';
import { useAuthStore } from '@/stores/auth';
import { useWorkspaceStore, type PreviewImageSourceKind } from '@/stores/workspace';
import type { FlowOperatorNode, NodePreviewResult, ProjectFlowData } from '@/types/studio';

const props = withDefaults(
  defineProps<{
    node: FlowOperatorNode | null;
    loading: boolean;
    pendingDebounce: boolean;
    stale: boolean;
    autoPreviewEnabled: boolean;
    costPolicy: OperatorPreviewCostPolicy;
    result: NodePreviewResult | null;
    error: string | null;
    previewWarning: string | null;
    imageSourceKind: PreviewImageSourceKind;
    lastUpdatedAt: string | null;
    inputImageName?: string | null;
    inputImageBase64?: string | null;
    canPreview?: boolean;
    flow?: ProjectFlowData | null;
  }>(),
  {
    canPreview: true,
  }
);

const emit = defineEmits<{
  'select-input-image': [payload: { base64: string | null; fileName: string | null }];
  'toggle-auto-preview': [enabled: boolean];
  'manual-preview': [];
  'cancel-preview': [];
  'select-operator': [operatorId: string];
}>();

const fileInputRef = ref<HTMLInputElement | null>(null);
const previewImgRef = ref<HTMLImageElement | null>(null);
const imageMode = ref<'fit' | 'actual'>('fit');
const probeText = ref(PIXEL_PROBE_DEFAULT_MESSAGE);
const capturingFrame = ref(false);
const captureError = ref<string | null>(null);

const pixelProbe = new ImagePixelProbe();
const getWorkspace = () => {
  const pinia = getActivePinia();
  return pinia ? useWorkspaceStore(pinia) : null;
};
const getAuth = () => {
  const pinia = getActivePinia();
  return pinia ? useAuthStore(pinia) : null;
};

const upstreamCameraSource = computed(() => {
  if (!props.node?.id) return null;
  let liveFlow = props.flow ?? null;
  if (!liveFlow) {
    const workspace = getWorkspace();
    if (workspace) {
      void workspace.flowRevision;
      liveFlow = workspace.getDraftExportSnapshot()?.flow ?? workspace.currentProject?.flow ?? null;
    }
  }
  return resolvePreviewCameraSource(liveFlow, props.node.id);
});

const canCaptureCamera = computed(() => {
  if (!props.canPreview || !upstreamCameraSource.value?.cameraBindingId) return false;
  const auth = getAuth();
  return !auth?.isAuthenticated || auth.hasCapability(Capabilities.CAMERA_CAPTURE);
});

async function blobToBase64(blob: Blob): Promise<string> {
  const bytes = new Uint8Array(await blob.arrayBuffer());
  let binary = '';
  for (let i = 0; i < bytes.length; i += 0x8000) {
    binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  }
  return btoa(binary);
}

async function captureCameraFrameForPreview(): Promise<void> {
  const cameraBindingId = upstreamCameraSource.value?.cameraBindingId;
  if (!cameraBindingId || !canCaptureCamera.value || capturingFrame.value) return;
  capturingFrame.value = true;
  captureError.value = null;
  try {
    const { blob } = await apiClient.postBlob('/cameras/soft-trigger-capture', { cameraBindingId });
    emit('select-input-image', { base64: await blobToBase64(blob), fileName: `相机抓拍 (${cameraBindingId})` });
  } catch (err) {
    if (!isStaleSessionError(err)) captureError.value = describeApiError(err, '相机抓拍失败');
  } finally {
    capturingFrame.value = false;
  }
}

watch(() => [props.node?.id, props.inputImageBase64], () => { captureError.value = null; });

function triggerFileSelect(): void {
  if (!props.canPreview) return;
  fileInputRef.value?.click();
}

function handleFileChange(event: Event): void {
  const input = event.target as HTMLInputElement;
  const file = input.files?.[0];
  if (!file) return;
  const reader = new FileReader();
  reader.onload = () => {
    const raw = typeof reader.result === 'string' ? reader.result : '';
    const commaIdx = raw.indexOf(',');
    const base64 = commaIdx >= 0 ? raw.slice(commaIdx + 1) : raw;
    emit('select-input-image', { base64, fileName: file.name });
  };
  reader.readAsDataURL(file);
  input.value = '';
}

function clearInputImage(): void {
  emit('select-input-image', { base64: null, fileName: null });
}

const imageSrc = computed(() => {
  const b64 = props.result?.outputImageBase64 || props.result?.inputImageBase64 || props.inputImageBase64;
  if (!b64) return null;
  if (b64.startsWith('data:')) return b64;
  return `data:image/png;base64,${b64}`;
});

watch(
  () => [imageSrc.value, props.node?.id],
  () => {
    pixelProbe.reset();
    probeText.value = imageSrc.value ? PIXEL_PROBE_DEFAULT_MESSAGE : PIXEL_PROBE_NO_IMAGE_MESSAGE;
  },
  { immediate: true }
);

const sourceBadge = computed(() => {
  if (!props.result) return { label: '输出图像', tone: 'neutral' as const };
  if (props.imageSourceKind === 'output') return { label: '输出图', tone: 'ok' as const };
  if (props.imageSourceKind === 'input-fallback') return { label: '输入图（回退）', tone: 'warn' as const };
  return { label: '仅结果摘要', tone: 'neutral' as const };
});

const showAllOutputs = ref(false);

const allOutputEntries = computed(() => {
  const data = props.result?.outputData;
  if (!data || typeof data !== 'object') return [];
  return Object.entries(data)
    .filter(([, val]) => val !== undefined && val !== null)
    .map(([key, val]) => ({
      key,
      value: typeof val === 'object' ? JSON.stringify(val) : String(val),
    }));
});

const outputMetrics = computed(() =>
  showAllOutputs.value ? allOutputEntries.value : allOutputEntries.value.slice(0, 6)
);
const hasMoreOutputs = computed(() => allOutputEntries.value.length > 6);

const statusPill = computed(() => {
  if (!props.node) return { text: '未选择' };
  if (props.loading) return { text: '运行中' };
  if (props.pendingDebounce) return { text: '待刷新' };
  if (props.stale) return { text: '需刷新' };
  if (props.error || (props.result && !props.result.success)) return { text: '失败' };
  if (props.result?.success) return { text: '预览成功' };
  return { text: '待机' };
});

const hasChainOps = computed(() => Boolean(props.result?.executedOperators?.length));

function handleImagePointerMove(event: MouseEvent): void {
  if (!imageSrc.value || !previewImgRef.value) {
    probeText.value = PIXEL_PROBE_NO_IMAGE_MESSAGE;
    return;
  }
  const res = pixelProbe.probePoint(
    { clientX: event.clientX, clientY: event.clientY },
    previewImgRef.value
  );
  probeText.value = res.kind === 'outside' ? PIXEL_PROBE_OUTSIDE_MESSAGE : res.message;
}

function handleImagePointerLeave(): void {
  probeText.value = imageSrc.value ? PIXEL_PROBE_DEFAULT_MESSAGE : PIXEL_PROBE_NO_IMAGE_MESSAGE;
}
</script>

<template>
  <section
    class="flex h-full min-w-0 flex-col overflow-hidden bg-bg text-fg"
    data-testid="node-preview-panel"
  >
    <input
      ref="fileInputRef" type="file" accept="image/*" class="hidden"
      :disabled="!canPreview" data-testid="preview-file-input" @change="handleFileChange"
    />

    <!-- Compact 32px Integrated Preview Control Strip -->
    <div class="flex h-8 shrink-0 items-center justify-between gap-1 border-b border-[var(--cv-hairline)] bg-[var(--cv-sidebar-bg)] px-2 text-[11px]">
      <div class="flex items-center gap-1 min-w-0 overflow-hidden">
        <span class="font-semibold text-fg shrink-0">节点预览</span>
        <span
          class="inline-flex items-center gap-1 rounded-full px-1.5 py-0 text-[10px] font-medium shrink-0"
          :class="
            result?.success
              ? 'bg-ok-soft text-ok-soft-fg'
              : error || (result && !result.success)
                ? 'bg-ng-soft text-ng-soft-fg'
                : 'bg-toolbar text-fg-muted'
          "
          data-testid="preview-status-badge"
        >
          <Loader2 v-if="loading" class="size-2.5 animate-spin" />
          {{ statusPill.text }}
        </span>
        <span v-if="result?.executionTimeMs" class="truncate font-mono text-[10.5px] tabular-nums text-fg-subtle">
          {{ formatDurationMs(result.executionTimeMs) }}
        </span>
      </div>

      <div class="flex items-center gap-0.5 shrink-0">
        <button
          type="button" :disabled="!canPreview"
          :title="inputImageName ? `测试图：${inputImageName}` : '导入测试图'"
          class="cv-mac-toolbar-btn size-5.5 disabled:opacity-40 cursor-pointer"
          data-testid="btn-upload-preview-image" @click="triggerFileSelect"
        >
          <ImagePlus class="size-3.5" />
        </button>
        <button
          v-if="upstreamCameraSource && canCaptureCamera"
          type="button" :disabled="capturingFrame || loading"
          :title="capturingFrame ? '相机抓拍中...' : '从绑定相机抓拍一帧预览'"
          aria-label="相机抓拍"
          class="cv-mac-toolbar-btn size-5.5 text-action disabled:opacity-40 cursor-pointer"
          data-testid="btn-capture-camera-preview" @click="captureCameraFrameForPreview"
        >
          <Loader2 v-if="capturingFrame" class="size-3.5 animate-spin" />
          <Camera v-else class="size-3.5" />
        </button>
        <button
          v-if="inputImageName && canPreview" type="button" title="清除测试图"
          class="cv-mac-toolbar-btn size-5.5 cursor-pointer"
          @click="clearInputImage"
        >
          <X class="size-3" />
        </button>
        <button
          type="button" :disabled="!canPreview || !node || loading"
          title="运行单步预览"
          class="cv-mac-toolbar-btn size-5.5 text-action disabled:opacity-40 cursor-pointer"
          data-testid="btn-preview-selected-node" @click="canPreview && emit('manual-preview')"
        >
          <Play class="size-3.5" />
        </button>
        <button
          v-if="loading || pendingDebounce"
          type="button" :disabled="!canPreview"
          title="取消预览"
          class="cv-mac-toolbar-btn size-5.5 cursor-pointer"
          data-testid="btn-cancel-preview" @click="canPreview && emit('cancel-preview')"
        >
          <Square class="size-3" />
        </button>
        <button
          type="button"
          class="rounded-[5px] px-1.5 py-0.5 text-[10.5px] font-medium transition-colors cursor-pointer"
          :class="imageMode === 'fit' ? 'bg-surface-2 text-fg' : 'text-fg-muted hover:text-fg'"
          data-testid="btn-preview-fit" @click="imageMode = 'fit'"
        >
          适应
        </button>
        <button
          type="button"
          class="rounded-[5px] px-1.5 py-0.5 text-[10.5px] font-medium transition-colors cursor-pointer"
          :class="imageMode === 'actual' ? 'bg-surface-2 text-fg' : 'text-fg-muted hover:text-fg'"
          data-testid="btn-preview-actual" @click="imageMode = 'actual'"
        >
          1:1
        </button>
        <label
          class="ml-0.5 inline-flex items-center cursor-pointer"
          title="修改参数后自动预览"
          :class="!canPreview && 'opacity-45 cursor-not-allowed'"
        >
          <input
            type="checkbox"
            :checked="canPreview && autoPreviewEnabled"
            :disabled="!canPreview"
            class="cv-mac-switch cv-mac-switch-sm"
            data-testid="toggle-auto-preview"
            @change="(e) => { if (canPreview) emit('toggle-auto-preview', (e.target as HTMLInputElement).checked); }"
          />
        </label>
      </div>
    </div>

    <!-- Vertically scrollable preview body so assist diagnostics & errors never clip -->
    <div class="flex flex-1 min-h-0 flex-col overflow-y-auto" data-testid="preview-scroll-body">
    <!-- Full-Bleed Theme-Adaptive Preview Stage -->
    <div
      class="relative flex-1 min-h-[160px] w-full shrink-0 bg-[var(--flow-canvas-background)]"
      :class="imageMode === 'actual' ? 'overflow-auto' : 'flex items-center justify-center overflow-hidden'"
      data-testid="preview-image-stage"
      @mousemove="handleImagePointerMove"
      @mouseleave="handleImagePointerLeave"
    >
      <span
        v-if="imageSrc || result"
        class="cv-glass-popover pointer-events-none absolute top-2 left-2 z-10 inline-flex items-center rounded-full px-2 py-0.5 text-[10px] font-medium"
        :class="sourceBadge.tone === 'ok' ? 'text-ok-soft-fg' : sourceBadge.tone === 'warn' ? 'text-warn-soft-fg' : 'text-fg-muted'"
        data-testid="preview-source-badge"
      >
        {{ sourceBadge.label }}
      </span>

      <img
        v-if="imageSrc"
        ref="previewImgRef"
        :src="imageSrc"
        alt="节点预览图像"
        draggable="false"
        data-testid="preview-image"
        :class="
          imageMode === 'fit'
            ? 'h-full w-full object-contain select-none'
            : 'block max-w-none w-auto h-auto select-none'
        "
      />
      <div v-else class="flex h-full w-full flex-col items-center justify-center gap-2 px-4 text-center">
        <span
          class="text-[11.5px] text-fg-subtle"
          :data-testid="upstreamCameraSource && !inputImageBase64 ? 'preview-camera-source-notice' : undefined"
        >
          {{
            !canPreview
              ? '只读浏览模式'
              : !node
                ? '选择画布算子查看预览结果'
                : upstreamCameraSource && !inputImageBase64
                  ? '上游为相机源，请导入样本图或抓拍一帧'
                  : '导入测试图或点击运行预览'
          }}
        </span>
        <div v-if="canPreview && node" class="flex items-center gap-1.5">
          <button
            type="button"
            class="inline-flex h-7 items-center gap-1 rounded-[7px] border border-[var(--cv-hairline-strong)] bg-surface px-2.5 text-[11.5px] font-medium text-fg hover:bg-surface-2 transition-colors cursor-pointer"
            @click="triggerFileSelect"
          >
            <ImagePlus class="size-3.5" />
            <span>导入测试图</span>
          </button>
          <button
            v-if="upstreamCameraSource && canCaptureCamera"
            type="button" :disabled="capturingFrame || loading"
            class="inline-flex h-7 items-center gap-1 rounded-[7px] bg-action px-2.5 text-[11.5px] font-medium text-action-fg hover:bg-action-hover transition-colors cursor-pointer"
            @click="captureCameraFrameForPreview"
          >
            <Camera class="size-3.5" />
            <span>{{ capturingFrame ? '抓拍中...' : '相机抓拍' }}</span>
          </button>
        </div>
      </div>
    </div>

    <!-- Preview warnings & errors always visible regardless of image fallback availability -->
    <div
      v-if="previewWarning || error || captureError"
      class="flex shrink-0 flex-col gap-1 border-t border-[var(--cv-hairline)] bg-ng-soft/60 px-2.5 py-1.5 text-[11px]"
    >
      <p v-if="previewWarning" class="text-warn-soft-fg break-words" data-testid="preview-omitted-warning">
        {{ previewWarning }}
      </p>
      <p v-if="error" class="text-ng-soft-fg break-words" data-testid="preview-error-banner">
        {{ error }}
      </p>
      <p v-if="captureError" class="text-ng-soft-fg break-words" data-testid="preview-camera-capture-error">
        {{ captureError }}
      </p>
    </div>

    <slot name="assist-bar" :node="node" :result="result" />
    <div
      class="flex h-6 shrink-0 items-center justify-between gap-2 border-t border-[var(--cv-hairline)] bg-[var(--cv-sidebar-bg)] px-2.5 font-mono text-[10.5px] tabular-nums text-fg-subtle"
      data-testid="pixel-probe-readout"
    >
      <span class="truncate" :title="probeText">{{ probeText }}</span>
      <span v-if="hasChainOps" class="shrink-0 text-[10px] text-fg-subtle">
        执行链 {{ result!.executedOperators!.length }}
      </span>
    </div>

    <div
      v-if="result && (outputMetrics.length > 0 || node)"
      class="flex shrink-0 items-center gap-2 border-t border-[var(--cv-hairline)] bg-[var(--cv-surface-subtle)] px-2.5 py-1 text-[10.5px]"
      :class="showAllOutputs ? 'flex-wrap' : 'overflow-x-auto whitespace-nowrap'"
      data-testid="preview-module-result"
    >
      <span v-if="node" class="shrink-0 font-medium text-fg-muted">
        {{ node.name || node.title || node.type }}
      </span>
      <span
        v-for="item in outputMetrics"
        :key="item.key"
        class="inline-flex shrink-0 items-center gap-1 rounded bg-toolbar px-1.5 py-0.5 font-mono text-[10px] tabular-nums"
      >
        <span class="text-fg-subtle">{{ item.key }}</span>
        <span class="text-fg">{{ item.value }}</span>
      </span>
      <button
        v-if="hasMoreOutputs"
        type="button"
        class="ml-auto shrink-0 rounded px-1.5 py-0.5 text-[10px] font-medium text-action hover:bg-action-soft cursor-pointer"
        data-testid="btn-preview-toggle-all-outputs"
        @click="showAllOutputs = !showAllOutputs"
      >
        {{ showAllOutputs ? '收起' : `展开全部 (${allOutputEntries.length})` }}
      </button>
    </div>

    <div
      v-if="hasChainOps"
      class="flex shrink-0 items-center gap-1 overflow-x-auto border-t border-[var(--cv-hairline)] bg-bg px-2.5 py-1 whitespace-nowrap"
    >
      <button
        v-for="op in result?.executedOperators ?? []"
        :key="op.operatorId"
        type="button"
        :data-testid="`preview-chain-op-${op.operatorId}`"
        class="inline-flex shrink-0 items-center gap-1 rounded-full bg-toolbar px-2 py-0.5 font-mono text-[10px] text-fg-muted hover:bg-surface-2 hover:text-fg cursor-pointer"
        @click="emit('select-operator', op.operatorId)"
      >
        <span class="size-1.5 rounded-full" :class="op.isSuccess ? 'bg-ok' : 'bg-ng'" />
        {{ op.operatorName }} · {{ op.executionTimeMs }}ms
      </button>
    </div>
    </div>
  </section>
</template>
