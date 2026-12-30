<script setup lang="ts">
import { computed, inject } from 'vue';
import { Camera, Loader2, Trash2, X } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import { AGENT_CAMERA_CAPTURE_KEY } from '@/lib/agentV2ApplyGuard';
import type { AgentV2Attachment, AgentV2LightboxImage } from '@/types/agentV2';
import type { CameraBindingConfig } from '@/types/camera';

const props = withDefaults(
  defineProps<{
    attachments: AgentV2Attachment[];
    activeAttachment?: AgentV2Attachment | null;
    disabled: boolean;
    softTriggerCameras?: CameraBindingConfig[];
    selectedCameraId?: string;
    canCameraCapture?: boolean;
    capturing?: boolean;
  }>(),
  {
    activeAttachment: null,
    softTriggerCameras: undefined,
    selectedCameraId: undefined,
    canCameraCapture: undefined,
    capturing: undefined,
  }
);

const emit = defineEmits<{
  select: [imageId: string];
  remove: [imageId: string];
  preview: [image: AgentV2LightboxImage];
  capture: [cameraBindingId: string];
  'update:selectedCameraId': [cameraBindingId: string];
}>();

const injectedCamera = inject(AGENT_CAMERA_CAPTURE_KEY, null);
const usesInjectedCamera = computed(
  () => props.canCameraCapture === undefined && props.softTriggerCameras === undefined && Boolean(injectedCamera)
);

const effectiveCanCapture = computed(() =>
  props.canCameraCapture !== undefined ? props.canCameraCapture : (injectedCamera?.canCapture.value ?? false)
);
const effectiveCameras = computed<CameraBindingConfig[]>(() =>
  props.softTriggerCameras !== undefined ? props.softTriggerCameras : (injectedCamera?.cameras.value ?? [])
);
const effectiveCapturing = computed(() =>
  props.capturing !== undefined ? props.capturing : (injectedCamera?.capturing.value ?? false)
);
const showCameraCapture = computed(() => effectiveCanCapture.value && effectiveCameras.value.length > 0);

const resolvedCameraId = computed(() => {
  const raw = props.selectedCameraId !== undefined ? props.selectedCameraId : (injectedCamera?.selectedCameraId.value ?? '');
  if (raw && effectiveCameras.value.some((cam) => cam.id === raw)) return raw;
  return effectiveCameras.value[0]?.id ?? '';
});

const selectedCameraName = computed(
  () => effectiveCameras.value.find((cam) => cam.id === resolvedCameraId.value)?.displayName ?? ''
);

function handleCameraSelectChange(event: Event): void {
  const nextId = (event.target as HTMLSelectElement).value;
  if (props.selectedCameraId === undefined) injectedCamera?.setSelectedCameraId(nextId);
  emit('update:selectedCameraId', nextId);
}

function handleCaptureClick(): void {
  if (props.disabled || effectiveCapturing.value || !resolvedCameraId.value) return;
  if (usesInjectedCamera.value && injectedCamera) {
    void injectedCamera.captureCamera(resolvedCameraId.value);
    return;
  }
  emit('capture', resolvedCameraId.value);
}

function previewAttachment(att: AgentV2Attachment): void {
  if (!att.previewUrl) return;
  emit('preview', {
    src: att.previewUrl,
    title: att.fileName,
    meta: `样本原图 · ${att.width}×${att.height}`,
  });
}
</script>

<template>
  <div v-if="activeAttachment" class="space-y-1.5" data-testid="ai-active-attachment-bar">
    <div class="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-[var(--cv-hairline)] bg-toolbar/70 px-3 py-2">
      <button
        type="button"
        class="flex min-w-0 flex-1 cursor-pointer items-center gap-2.5 text-left"
        @click="previewAttachment(activeAttachment)"
      >
        <img
          v-if="activeAttachment.previewUrl"
          :src="activeAttachment.previewUrl"
          :alt="activeAttachment.fileName"
          class="size-9 shrink-0 rounded-lg border border-[var(--cv-hairline)] object-cover"
        />
        <div class="min-w-0">
          <div class="truncate text-xs font-medium text-fg">{{ activeAttachment.fileName }}</div>
          <div class="font-mono text-[11px] text-fg-subtle tabular-nums">
            <template v-if="attachments.length > 1">
              {{ activeAttachment.width }}×{{ activeAttachment.height }} · 已加载 {{ attachments.length }} 张样本图，发送时将一并传给视觉模型（支持双图/多图对比试跑）
            </template>
            <template v-else>
              {{ activeAttachment.width }}×{{ activeAttachment.height }} · 本轮及后续试跑默认使用此样本图
            </template>
          </div>
        </div>
      </button>

      <div class="flex shrink-0 items-center gap-1.5">
        <template v-if="showCameraCapture">
          <select
            v-if="effectiveCameras.length > 1"
            :value="resolvedCameraId"
            :disabled="disabled || effectiveCapturing"
            aria-label="选择软触发相机"
            data-testid="ai-camera-capture-select"
            class="cv-native-select cv-native-select-compact appearance-none h-7 max-w-[148px] cursor-pointer truncate rounded-full border border-border/70 bg-surface pl-2.5 pr-6 text-[11px] text-fg-muted focus:border-action focus:outline-none disabled:cursor-not-allowed disabled:opacity-50"
            @change="handleCameraSelectChange"
          >
            <option v-for="cam in effectiveCameras" :key="cam.id" :value="cam.id" class="bg-surface text-fg">
              {{ cam.displayName || cam.id }}
            </option>
          </select>
          <UiButton
            variant="secondary"
            size="xs"
            class="rounded-full px-2.5"
            :disabled="disabled || effectiveCapturing"
            :title="selectedCameraName ? `从相机「${selectedCameraName}」软触发拍图作为样本` : '从绑定相机软触发拍图'"
            data-testid="btn-camera-capture"
            @click="handleCaptureClick"
          >
            <Loader2 v-if="effectiveCapturing" class="size-3 animate-spin" />
            <Camera v-else class="size-3" />
            <span>相机拍图</span>
          </UiButton>
        </template>
        <UiButton
          variant="ghost"
          size="xs"
          class="rounded-full px-2.5"
          :disabled="disabled"
          data-testid="btn-remove-attachment"
          @click="emit('remove', activeAttachment.imageId)"
        >
          <Trash2 class="size-3" />
          <span>移除</span>
        </UiButton>
      </div>
    </div>

    <div
      v-if="attachments.length > 1"
      class="flex flex-wrap items-center gap-1.5 px-0.5"
      data-testid="ai-attachment-switcher"
    >
      <span class="text-[11px] text-fg-subtle">已上传样本（{{ attachments.length }}）：</span>
      <div
        v-for="(att, idx) in attachments"
        :key="att.imageId"
        class="inline-flex max-w-[210px] items-center rounded-full border text-xs transition-colors"
        :class="att.imageId === activeAttachment.imageId ? 'border-action bg-action-soft text-action-soft-fg font-medium' : 'border-border bg-surface text-fg-muted hover:border-border-strong hover:text-fg'"
      >
        <button
          type="button"
          :disabled="disabled"
          :data-testid="`ai-attachment-chip-${att.imageId}`"
          class="inline-flex min-w-0 cursor-pointer items-center gap-1.5 py-0.5 pl-2 pr-1.5 disabled:opacity-50"
          @click="emit('select', att.imageId)"
        >
          <span class="font-mono text-[10px] opacity-75">#{{ idx + 1 }}</span>
          <img
            v-if="att.previewUrl"
            :src="att.previewUrl"
            :alt="att.fileName"
            class="size-4 shrink-0 rounded-full object-cover"
          />
          <span class="truncate">{{ att.fileName }}</span>
        </button>
        <button
          type="button"
          :disabled="disabled"
          :aria-label="`移除 ${att.fileName}`"
          :data-testid="`btn-remove-attachment-chip-${att.imageId}`"
          class="mr-1 grid size-4 shrink-0 cursor-pointer place-items-center rounded-full opacity-70 transition-colors hover:bg-border/60 hover:opacity-100 disabled:opacity-40"
          @click.stop="emit('remove', att.imageId)"
        >
          <X class="size-2.5" />
        </button>
      </div>
    </div>
  </div>

  <div
    v-else-if="showCameraCapture"
    class="flex flex-wrap items-center justify-between gap-2 rounded-xl border border-[var(--cv-hairline)] bg-surface/85 px-3.5 py-2 text-xs backdrop-blur-sm"
    data-testid="ai-camera-capture-bar"
  >
    <div class="flex min-w-0 items-center gap-1.5 text-fg-muted">
      <Camera class="size-3.5 shrink-0 text-action" />
      <span class="truncate">
        {{ effectiveCameras.length === 1 ? `已就绪软触发相机：${selectedCameraName}` : `已就绪 ${effectiveCameras.length} 台软触发相机` }}
      </span>
    </div>
    <div class="flex shrink-0 items-center gap-1.5">
      <select
        v-if="effectiveCameras.length > 1"
        :value="resolvedCameraId"
        :disabled="disabled || effectiveCapturing"
        aria-label="选择软触发相机"
        data-testid="ai-camera-capture-select"
        class="cv-native-select cv-native-select-compact appearance-none h-7 max-w-[168px] cursor-pointer truncate rounded-full border border-border/70 bg-toolbar/75 pl-2.5 pr-6 text-[11px] text-fg-muted focus:border-action focus:outline-none disabled:cursor-not-allowed disabled:opacity-50"
        @change="handleCameraSelectChange"
      >
        <option v-for="cam in effectiveCameras" :key="cam.id" :value="cam.id" class="bg-surface text-fg">
          {{ cam.displayName || cam.id }}
        </option>
      </select>
      <UiButton
        variant="secondary"
        size="xs"
        class="rounded-full px-2.5"
        :disabled="disabled || effectiveCapturing"
        :title="selectedCameraName ? `从相机「${selectedCameraName}」软触发拍图作为样本` : '从绑定相机软触发拍图'"
        data-testid="btn-camera-capture"
        @click="handleCaptureClick"
      >
        <Loader2 v-if="effectiveCapturing" class="size-3 animate-spin" />
        <Camera v-else class="size-3" />
        <span>相机拍图</span>
      </UiButton>
    </div>
  </div>
</template>
