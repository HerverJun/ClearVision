<script setup lang="ts">
import { computed, ref } from 'vue';
import { AlertTriangle, Aperture, Camera, Crosshair, Info, Play, Square } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import type {
  CameraBindingConfig,
  CameraFrameResult,
  ContinuousPreviewSession,
} from '@/types/camera';

const props = defineProps<{
  binding: CameraBindingConfig | null;
  previewRunning: boolean;
  previewSession: ContinuousPreviewSession | null;
  previewFrame: CameraFrameResult | null;
  previewError: string;
  actualFps: number | null;
  capturing: boolean;
  canPreview: boolean;
  canCapture: boolean;
}>();

const emit = defineEmits<{
  startPreview: [];
  stopPreview: [];
  softCapture: [];
}>();

const showCalibrationNotice = ref(false);

const activeFrameForBinding = computed(() => {
  if (!props.binding || !props.previewFrame) return null;
  if (props.previewFrame.cameraBindingId && props.previewFrame.cameraBindingId !== props.binding.id) {
    return null;
  }
  return props.previewFrame;
});

const frameMetaText = computed(() => {
  const frame = activeFrameForBinding.value;
  if (!frame) return '';
  const parts: string[] = [];
  if (frame.triggerMode) parts.push(`模式：${frame.triggerMode}`);
  if (frame.width && frame.height) parts.push(`分辨率：${frame.width} × ${frame.height}`);
  if (frame.sequence !== null) parts.push(`帧序号：#${frame.sequence}`);
  if (props.previewRunning && props.previewSession) {
    const fpsText = props.actualFps !== null ? `${props.actualFps.toFixed(1)} fps` : '--';
    parts.push(`目标/实测：${props.previewSession.targetFrameRateFps} / ${fpsText}`);
  }
  return parts.join(' · ');
});
</script>

<template>
  <section
    class="flex flex-col rounded-lg border border-border bg-surface cv-shadow-card"
    data-testid="camera-preview-panel"
  >
    <div class="flex flex-wrap items-center justify-between gap-2 border-b border-border px-4 py-2.5">
      <div class="flex items-center gap-2 min-w-0">
        <Camera class="size-3.5 shrink-0 text-action" />
        <h3 class="truncate text-xs font-semibold text-fg">
          画面预览与取图
        </h3>
        <span
          v-if="previewRunning"
          class="inline-flex items-center gap-1 rounded border border-ok/30 bg-ok-soft px-1.5 py-0.5 text-[10px] font-medium text-ok-soft-fg"
          data-testid="camera-preview-running-badge"
        >
          <span class="size-1.5 rounded-full bg-ok animate-pulse" />
          连续预览中
        </span>
      </div>

      <div class="flex flex-wrap items-center gap-1.5">
        <UiButton
          v-if="!previewRunning"
          variant="secondary"
          size="xs"
          :disabled="!binding || !canPreview || capturing"
          :title="canPreview ? '启动连续/外触发共享帧预览会话' : '当前账号没有连续预览操作权限'"
          data-testid="btn-start-continuous-preview"
          @click="emit('startPreview')"
        >
          <Play class="size-3" />
          <span>连续预览</span>
        </UiButton>
        <UiButton
          v-else
          variant="danger"
          size="xs"
          data-testid="btn-stop-continuous-preview"
          @click="emit('stopPreview')"
        >
          <Square class="size-3" />
          <span>停止预览</span>
        </UiButton>

        <UiButton
          variant="secondary"
          size="xs"
          :disabled="!binding || !canCapture || capturing"
          :title="canCapture ? '执行单帧软触发取图（Software 模式）' : '当前账号没有相机采集权限'"
          data-testid="btn-soft-trigger-capture"
          @click="emit('softCapture')"
        >
          <Aperture class="size-3" :class="capturing && 'animate-spin'" />
          <span>{{ capturing ? '取图中...' : '软触发取图' }}</span>
        </UiButton>

        <UiButton
          variant="ghost"
          size="xs"
          :disabled="!binding"
          title="标定工具入口（M2-C 接入）"
          data-testid="btn-calibration-placeholder"
          @click="showCalibrationNotice = !showCalibrationNotice"
        >
          <Crosshair class="size-3" />
          <span>标定工具</span>
        </UiButton>
      </div>
    </div>

    <div class="flex flex-1 flex-col gap-3 p-4">
      <div
        v-if="showCalibrationNotice"
        class="flex items-start gap-2 rounded-md border border-info/30 bg-info-soft px-3 py-2 text-xs text-info-soft-fg"
        data-testid="camera-calibration-placeholder-notice"
      >
        <Info class="mt-0.5 size-3.5 shrink-0" />
        <div class="leading-relaxed">
          <div class="font-medium">二维平面标定向导（M2-C 预留入口）</div>
          <div>标定向导将在后续 M2-C 切片接入；当前可先完成相机绑定、参数保存与画面预览校验。</div>
        </div>
      </div>

      <div
        v-if="previewError"
        class="flex items-start gap-2 rounded-md border border-ng/30 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg"
        data-testid="camera-preview-error"
      >
        <AlertTriangle class="mt-0.5 size-3.5 shrink-0" />
        <span>{{ previewError }}</span>
      </div>

      <div
        class="relative flex min-h-[280px] flex-1 items-center justify-center overflow-hidden rounded-md border border-border bg-bg"
      >
        <img
          v-if="activeFrameForBinding"
          :src="activeFrameForBinding.imageUrl"
          alt="相机预览画面"
          class="max-h-[380px] max-w-full object-contain"
          data-testid="camera-preview-image"
        />
        <div v-else class="flex flex-col items-center gap-2 px-6 text-center text-xs text-fg-subtle">
          <Camera class="size-7 text-fg-subtle/50" />
          <p v-if="!binding">请先在左侧选择一台已绑定相机</p>
          <p v-else-if="previewRunning">已建立连续预览会话，正在等待首帧图像...</p>
          <p v-else-if="capturing">正在执行软触发取图...</p>
          <p v-else>
            {{
              binding.triggerMode === 'Software'
                ? '当前为软件触发模式，可点击“软触发取图”采集预览帧。'
                : '当前为帧驱动模式，可点击“连续预览”查看实时画面。'
            }}
          </p>
        </div>
      </div>

      <div class="flex items-center justify-between gap-2 text-[11px] font-mono tabular-nums text-fg-muted">
        <span class="truncate">{{ frameMetaText || '暂无帧信息' }}</span>
        <span v-if="previewSession" class="shrink-0 text-fg-subtle">会话 {{ previewSession.sessionId.slice(0, 8) }}</span>
      </div>
    </div>
  </section>
</template>
