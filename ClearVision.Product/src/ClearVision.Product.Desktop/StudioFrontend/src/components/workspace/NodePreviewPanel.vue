<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { getActivePinia } from 'pinia';
import {
  Play,
  Square,
  ImagePlus,
  Camera,
  X,
  ChevronDown,
  ChevronRight,
  AlertTriangle,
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
import { getOperatorTypeDisplayName } from '@/engine/shared/operatorDisplayNames.js';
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
const showChain = ref(true);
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
  if (!props.result) {
    return { label: '输出图像', tone: 'neutral' as const };
  }
  if (props.imageSourceKind === 'output') {
    return { label: '输出图', tone: 'ok' as const };
  }
  if (props.imageSourceKind === 'input-fallback') {
    return { label: '输入图（回退）', tone: 'warn' as const };
  }
  return { label: '仅结果摘要', tone: 'neutral' as const };
});

const statusPill = computed(() => {
  if (!props.node) return { text: '未选择', cls: 'bg-surface-2 text-fg-muted border-border' };
  if (props.loading) return { text: '运行中', cls: 'bg-info-soft text-info-soft-fg border-info/30' };
  if (props.pendingDebounce) return { text: '待刷新', cls: 'bg-warn-soft text-warn-soft-fg border-warn/30' };
  if (props.stale) return { text: '需重新预览', cls: 'bg-warn-soft text-warn-soft-fg border-warn/30' };
  if (props.error || (props.result && !props.result.success)) {
    return { text: '预览失败', cls: 'bg-ng-soft text-ng-soft-fg border-ng/30' };
  }
  if (props.result?.success) {
    return { text: '预览成功', cls: 'bg-ok-soft text-ok-soft-fg border-ok/30' };
  }
  return { text: '等待预览', cls: 'bg-surface-2 text-fg-muted border-border' };
});

const nodeDisplayName = computed(() => {
  if (!props.node) return '未命名算子';
  return props.node.title || props.node.name || getOperatorTypeDisplayName(props.node.type, props.node.type);
});

const outputEntries = computed(() => {
  const data = props.result?.outputData;
  if (!data || typeof data !== 'object') return [];
  return Object.entries(data)
    .filter(([key]) => !key.startsWith('_') && !/image|mat|bytes|base64/i.test(key))
    .slice(0, 16)
    .map(([key, value]) => ({
      key,
      value: typeof value === 'object' ? JSON.stringify(value) : String(value ?? ''),
    }));
});

function handleImagePointerMove(event: MouseEvent): void {
  if (!imageSrc.value || !previewImgRef.value) {
    probeText.value = PIXEL_PROBE_NO_IMAGE_MESSAGE;
    return;
  }
  const res = pixelProbe.probePoint(
    { clientX: event.clientX, clientY: event.clientY },
    previewImgRef.value
  );
  if (res.kind === 'outside') {
    probeText.value = PIXEL_PROBE_OUTSIDE_MESSAGE;
    return;
  }
  probeText.value = res.message;
}

function handleImagePointerLeave(): void {
  probeText.value = imageSrc.value ? PIXEL_PROBE_DEFAULT_MESSAGE : PIXEL_PROBE_NO_IMAGE_MESSAGE;
}
</script>

<template>
  <section
    class="cv-panel-surface flex h-full min-w-0 flex-col overflow-hidden rounded-lg border border-border bg-surface"
    data-testid="node-preview-panel"
  >
    <!-- Preview Workbench Header (Aligned with legacy PreviewPanelCapabilityOwner) -->
    <div class="shrink-0 border-b border-border bg-toolbar/45 px-3.5 py-2 space-y-2">
      <div class="flex items-center justify-between gap-2">
        <div class="flex items-center gap-2 min-w-0">
          <span class="text-[13px] font-semibold text-fg shrink-0">预览工作台</span>
          <span
            class="inline-flex items-center gap-1 rounded-full border px-2 py-0.5 text-xs font-medium shrink-0"
            :class="statusPill.cls"
            data-testid="preview-status-badge"
          >
            <Loader2 v-if="loading" class="size-3 animate-spin" />
            {{ statusPill.text }}
          </span>
        </div>

        <label
          class="inline-flex items-center gap-1.5 text-[13px] text-fg-muted select-none shrink-0"
          :class="canPreview ? 'cursor-pointer' : 'opacity-50 cursor-not-allowed'"
        >
          <input
            type="checkbox"
            :checked="canPreview && autoPreviewEnabled"
            :disabled="!canPreview"
            class="size-4 rounded accent-[var(--cv-action)] cursor-pointer disabled:cursor-not-allowed"
            data-testid="toggle-auto-preview"
            @change="(e) => { if (canPreview) emit('toggle-auto-preview', (e.target as HTMLInputElement).checked); }"
          />
          <span>自动预览</span>
        </label>
      </div>

      <!-- Action Strip -->
      <div class="flex flex-wrap items-center justify-between gap-1.5">
        <div class="flex items-center gap-1.5 min-w-0">
          <input
            ref="fileInputRef"
            type="file"
            accept="image/*"
            class="hidden"
            :disabled="!canPreview"
            data-testid="preview-file-input"
            @change="handleFileChange"
          />
          <button
            type="button"
            :disabled="!canPreview"
            class="inline-flex h-7.5 items-center gap-1.5 rounded-md border px-2.5 text-xs font-medium transition-colors disabled:opacity-45 disabled:cursor-not-allowed cursor-pointer"
            :class="
              inputImageName
                ? 'border-info/35 bg-info-soft text-info-soft-fg'
                : 'border-border bg-toolbar text-fg-muted hover:border-border-strong hover:text-fg'
            "
            data-testid="btn-upload-preview-image"
            @click="triggerFileSelect"
          >
            <ImagePlus class="size-3.5 shrink-0" />
            <span class="truncate max-w-28">{{ inputImageName || '导入测试图' }}</span>
          </button>
          <button
            v-if="inputImageName && canPreview"
            type="button"
            title="清除测试图"
            class="inline-flex size-7 items-center justify-center rounded-md border border-border text-fg-subtle hover:bg-surface-2 hover:text-fg cursor-pointer"
            @click="clearInputImage"
          >
            <X class="size-3.5" />
          </button>
        </div>

        <div class="flex items-center gap-1.5 shrink-0">
          <button
            type="button"
            :disabled="!canPreview || !node || loading"
            :title="!canPreview ? '只读浏览模式：节点预览需要工程师或管理员权限' : '执行节点预览'"
            class="inline-flex h-7.5 items-center gap-1.5 rounded-md border border-border bg-surface px-2.5 text-xs font-medium text-fg hover:border-border-strong hover:bg-surface-2 disabled:opacity-45 disabled:cursor-not-allowed cursor-pointer transition-colors"
            data-testid="btn-preview-selected-node"
            @click="canPreview && emit('manual-preview')"
          >
            <Play class="size-3.5 text-action" />
            <span>手动预览</span>
          </button>
          <button
            type="button"
            :disabled="!canPreview || (!loading && !pendingDebounce)"
            class="inline-flex h-7.5 items-center gap-1.5 rounded-md border border-border bg-surface px-2.5 text-xs font-medium text-fg-muted hover:border-border-strong hover:bg-surface-2 hover:text-fg disabled:opacity-40 disabled:cursor-not-allowed cursor-pointer transition-colors"
            data-testid="btn-cancel-preview"
            @click="canPreview && emit('cancel-preview')"
          >
            <Square class="size-3" />
            <span>取消</span>
          </button>
        </div>
      </div>

      <!-- Read-Only Operator Preview Restriction Notice -->
      <div
        v-if="!canPreview"
        class="flex items-start gap-1.5 rounded-md border border-info/30 bg-info-soft px-2.5 py-1.5 text-xs leading-snug text-info-soft-fg"
        data-testid="preview-permission-notice"
      >
        <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-info" />
        <span>当前角色为只读浏览模式，节点预览走草稿执行准入，需要工程师或管理员权限。</span>
      </div>

      <!-- Upstream Camera Source Guidance Banner -->
      <div
        v-else-if="upstreamCameraSource && !inputImageBase64"
        class="space-y-1.5 rounded-md border border-warn/30 bg-warn-soft px-2.5 py-2 text-xs leading-snug text-warn-soft-fg"
        data-testid="preview-camera-source-notice"
      >
        <div class="flex items-start gap-1.5">
          <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
          <span>
            {{
              canCaptureCamera
                ? '当前上游为相机采集源，导入测试图或从绑定相机抓拍一帧后即可安全预览下游节点。'
                : '当前上游为相机采集源，请先导入测试图后再预览下游节点。'
            }}
          </span>
        </div>
        <div v-if="canCaptureCamera" class="flex items-center gap-2 pl-5">
          <button
            type="button"
            :disabled="capturingFrame || loading"
            class="inline-flex h-6.5 items-center gap-1 rounded border border-warn/40 bg-surface px-2 text-xs font-medium text-fg hover:border-border-strong hover:bg-surface-2 disabled:opacity-45 disabled:cursor-not-allowed cursor-pointer transition-colors"
            data-testid="btn-capture-camera-preview"
            @click="captureCameraFrameForPreview"
          >
            <Loader2 v-if="capturingFrame" class="size-3 animate-spin" />
            <Camera v-else class="size-3 text-action" />
            <span>{{ capturingFrame ? '抓拍中...' : '从绑定相机抓一帧预览' }}</span>
          </button>
        </div>
        <div v-if="captureError" class="pl-5 text-ng-soft-fg" data-testid="preview-camera-capture-error">
          {{ captureError }}
        </div>
      </div>

      <!-- High-Cost / Camera Auto-Preview Restriction Banner (from legacy getOperatorPreviewCostPolicy) -->
      <div
        v-else-if="node && !costPolicy.autoPreviewAllowed && costPolicy.reason"
        class="flex items-start gap-1.5 rounded-md border border-warn/30 bg-warn-soft px-2.5 py-1.5 text-xs leading-snug text-warn-soft-fg"
        data-testid="preview-cost-policy-notice"
      >
        <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
        <span>{{ costPolicy.reason }}</span>
      </div>
    </div>

    <!-- Scrollable Preview Workbench Body -->
    <div class="flex-1 min-h-0 overflow-y-auto p-2.5 space-y-2.5">
      <!-- Dedicated 16:9 Pure-Black Vision Image Stage -->
      <div class="overflow-hidden rounded-md border border-border bg-stage-bg">
        <!-- Stage Top Bar: Source Tag + Fit / 1:1 -->
        <div class="flex h-8 items-center justify-between border-b border-white/10 bg-stage-chrome px-2.5 text-xs">
          <span
            class="inline-flex items-center rounded px-1.5 py-0.5 text-xs font-semibold"
            :class="
              sourceBadge.tone === 'ok'
                ? 'bg-ok/25 text-stage-ok'
                : sourceBadge.tone === 'warn'
                  ? 'bg-warn/25 text-stage-warn'
                  : 'bg-white/10 text-slate-300'
            "
            data-testid="preview-source-badge"
          >
            {{ sourceBadge.label }}
          </span>

          <div class="flex items-center gap-1">
            <button
              type="button"
              class="rounded border px-1.5 py-0.5 text-xs font-medium transition-colors cursor-pointer"
              :class="
                imageMode === 'fit'
                  ? 'border-white/30 bg-white/15 text-white'
                  : 'border-white/10 bg-transparent text-slate-400 hover:text-white'
              "
              data-testid="btn-preview-fit"
              @click="imageMode = 'fit'"
            >
              适应窗口
            </button>
            <button
              type="button"
              class="rounded border px-1.5 py-0.5 text-xs font-medium transition-colors cursor-pointer"
              :class="
                imageMode === 'actual'
                  ? 'border-white/30 bg-white/15 text-white'
                  : 'border-white/10 bg-transparent text-slate-400 hover:text-white'
              "
              data-testid="btn-preview-actual"
              @click="imageMode = 'actual'"
            >
              原始大小
            </button>
          </div>
        </div>

        <!-- Stage Canvas Area -->
        <div
          class="relative aspect-[4/3] min-h-[228px] max-h-[52vh] w-full bg-stage-canvas"
          :class="imageMode === 'actual' ? 'overflow-auto' : 'flex items-center justify-center overflow-hidden'"
          data-testid="preview-image-stage"
          @mousemove="handleImagePointerMove"
          @mouseleave="handleImagePointerLeave"
        >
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
          <div v-else class="flex h-full w-full flex-col items-center justify-center px-4 text-center">
            <svg viewBox="0 0 64 48" class="mb-2.5 h-12 w-16 text-slate-500/55" fill="none" aria-hidden="true">
              <path d="M10 16V8h8M54 16V8h-8M10 32v8h8M54 32v8h-8" stroke="currentColor" stroke-width="1.2" stroke-linecap="round" stroke-linejoin="round" />
              <circle cx="32" cy="24" r="9.5" stroke="currentColor" stroke-width="1" stroke-dasharray="2.5 2.5" />
              <path d="M32 11v5M32 32v5M19 24h5M40 24h5" stroke="currentColor" stroke-width="1" stroke-linecap="round" opacity="0.8" />
              <circle cx="32" cy="24" r="1.6" fill="var(--cv-action)" opacity="0.7" />
            </svg>
            <span class="text-xs text-slate-400">
              {{
                !canPreview
                  ? '只读浏览模式：节点预览需要工程师或管理员权限'
                  : !node
                    ? '请选择一个算子'
                    : previewWarning
                      ? '仅结果摘要（图像载荷已省略）'
                    : result
                      ? '该节点本次执行未产出图像，以下为结构化结果摘要'
                      : '请导入测试图或点击「手动预览」'
              }}
            </span>
            <p
              v-if="previewWarning"
              class="mt-2 max-w-xs rounded border border-amber-400/30 bg-amber-500/15 px-2.5 py-1 text-xs text-amber-200"
              data-testid="preview-omitted-warning"
            >
              {{ previewWarning }}
            </p>
          </div>
        </div>

        <!-- Bottom Constant Pixel Coordinate & RGB Probe Readout (powered by legacy imagePixelProbe.mjs) -->
        <div
          class="flex min-h-[26px] items-center border-t border-white/10 bg-stage-chrome px-2.5 py-1 font-mono text-xs tabular-nums text-slate-300"
          data-testid="pixel-probe-readout"
        >
          <span class="truncate" :title="probeText">{{ probeText }}</span>
        </div>
      </div>

      <!-- Error Banner -->
      <div
        v-if="error"
        class="rounded-md border border-ng/30 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg"
        data-testid="preview-error-banner"
      >
        {{ error }}
      </div>

      <!-- Reserved Assist Bar Slot -->
      <slot name="assist-bar" :node="node" :result="result" />

      <!-- Structured Module Result Card -->
      <div class="rounded-md border border-border bg-surface p-3 space-y-2.5">
        <div class="flex items-center justify-between">
          <span class="text-[13px] font-semibold text-fg">模块结果</span>
          <span class="rounded-full border px-2 py-0.5 text-xs" :class="statusPill.cls">
            {{ statusPill.text }}
          </span>
        </div>

        <div v-if="node && stale" class="text-xs text-warn-soft-fg">
          参数或流程已变更，需重新预览
        </div>

        <dl class="grid grid-cols-[84px_minmax(0,1fr)] gap-x-2 gap-y-1.5 text-[13px]">
          <dt class="text-fg-subtle">状态</dt>
          <dd class="font-medium text-fg">{{ statusPill.text }}</dd>

          <dt class="text-fg-subtle">耗时</dt>
          <dd class="font-mono tabular-nums text-fg">{{ formatDurationMs(result?.executionTimeMs) }}</dd>

          <dt class="text-fg-subtle">节点名称</dt>
          <dd class="truncate font-medium text-fg">{{ node ? nodeDisplayName : '未命名算子' }}</dd>

          <dt class="text-fg-subtle">算子类型</dt>
          <dd class="truncate font-mono text-xs text-fg-muted">{{ node?.type || '-' }}</dd>

          <dt class="text-fg-subtle">最近运行</dt>
          <dd class="font-mono text-xs tabular-nums text-fg-muted">{{ lastUpdatedAt || '-' }}</dd>
        </dl>

        <div v-if="outputEntries.length > 0" class="border-t border-border pt-2.5 space-y-1.5">
          <div class="text-[13px] font-semibold text-fg">关键输出</div>
          <div class="divide-y divide-border/70 rounded border border-border bg-toolbar/60">
            <div
              v-for="entry in outputEntries"
              :key="entry.key"
              class="flex items-start justify-between gap-2 px-2.5 py-1.5 text-xs"
            >
              <span class="font-mono text-fg-muted shrink-0">{{ entry.key }}</span>
              <span class="font-mono font-medium tabular-nums text-fg text-right break-all">{{ entry.value }}</span>
            </div>
          </div>
        </div>
      </div>

      <!-- Collapsible Upstream Chain & Timing -->
      <div class="rounded-md border border-border bg-surface">
        <button
          type="button"
          class="flex w-full items-center justify-between px-3 py-2.5 text-[13px] font-semibold text-fg hover:bg-toolbar transition-colors cursor-pointer"
          @click="showChain = !showChain"
        >
          <span class="inline-flex items-center gap-1.5">
            <ChevronDown v-if="showChain" class="size-4 text-fg-subtle" />
            <ChevronRight v-else class="size-4 text-fg-subtle" />
            <span>上游执行链与耗时</span>
          </span>
          <span class="font-mono text-xs font-normal tabular-nums text-fg-subtle">
            {{ result?.executedOperators?.length ? `${result.executedOperators.length} 步` : '暂无耗时' }}
          </span>
        </button>

        <div v-if="showChain && result?.executedOperators?.length" class="border-t border-border px-2.5 py-2 flex flex-wrap gap-1.5">
          <button
            v-for="op in result.executedOperators"
            :key="op.operatorId"
            type="button"
            :title="`点击切换查看「${op.operatorName}」预览`"
            :data-testid="`preview-chain-op-${op.operatorId}`"
            class="inline-flex items-center gap-1 rounded border px-1.5 py-0.5 font-mono text-xs tabular-nums transition-all cursor-pointer hover:brightness-95"
            :class="[
              op.isSuccess
                ? 'border-ok/25 bg-ok-soft text-ok-soft-fg'
                : 'border-ng/25 bg-ng-soft text-ng-soft-fg',
              node?.id === op.operatorId && 'ring-1 ring-action/70 font-semibold',
            ]"
            @click="emit('select-operator', op.operatorId)"
          >
            <span class="size-1.5 rounded-full" :class="op.isSuccess ? 'bg-ok' : 'bg-ng'" />
            {{ op.operatorName }} · {{ op.executionTimeMs }}ms
          </button>
        </div>
      </div>
    </div>
  </section>
</template>
