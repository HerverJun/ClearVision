<script setup lang="ts">
import { computed } from 'vue';
import { AlertTriangle, Aperture, Camera, Crosshair, Play, Square } from 'lucide-vue-next';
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
  openPlanarCalibration: [];
}>();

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
    <div class="flex min-h-[52px] items-center justify-between gap-2 border-b border-[var(--cv-hairline)] px-5 py-3.5">
      <div class="flex min-w-0 items-center gap-2">
        <Camera class="size-4 shrink-0 text-action" />
        <h3 class="truncate text-[14px] font-semibold text-fg">
          画面预览与取图
        </h3>
      </div>

      <span
        v-if="previewRunning"
        class="inline-flex shrink-0 items-center gap-1.5 rounded-full border border-transparent bg-ok-soft px-2.5 py-0.5 text-[11.5px] font-medium text-ok-soft-fg"
        data-testid="camera-preview-running-badge"
      >
        <span class="size-1.5 rounded-full bg-ok animate-pulse" />
        连续预览中
      </span>
      <span
        v-else-if="binding"
        class="shrink-0 rounded-full border border-transparent bg-toolbar px-2.5 py-0.5 text-[11.5px] font-medium text-fg-muted"
      >
        待机
      </span>
    </div>

    <div class="flex flex-1 flex-col gap-3.5 p-5">
      <div
        v-if="previewError"
        class="flex items-start gap-2 rounded-xl border border-transparent bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
        data-testid="camera-preview-error"
      >
        <AlertTriangle class="mt-0.5 size-3.5 shrink-0" />
        <span>{{ previewError }}</span>
      </div>

      <div
        class="relative flex min-h-[280px] flex-1 items-center justify-center overflow-hidden rounded-xl border border-transparent transition-colors"
        :class="activeFrameForBinding ? 'bg-stage-canvas' : 'bg-toolbar/70'"
      >
        <img
          v-if="activeFrameForBinding"
          :src="activeFrameForBinding.imageUrl"
          alt="相机预览画面"
          class="max-h-[380px] max-w-full object-contain"
          data-testid="camera-preview-image"
        />
        <div v-else class="flex flex-col items-center gap-2 px-6 text-center">
          <span class="grid size-11 place-items-center rounded-full bg-surface/85 text-fg-subtle shadow-xs">
            <Camera class="size-5" />
          </span>
          <p class="text-[13px] font-medium text-fg">
            {{
              !binding
                ? '尚未选择相机'
                : previewRunning
                  ? '等待首帧图像'
                  : capturing
                    ? '正在执行软触发取图...'
                    : '暂无预览画面'
            }}
          </p>
          <p class="max-w-xs text-xs leading-relaxed text-fg-subtle">
            <template v-if="!binding">请先在上方已绑定相机列表中选择一台相机</template>
            <template v-else-if="previewRunning">已建立连续预览会话，正在等待相机回传首帧图像...</template>
            <template v-else-if="capturing">正在向相机发送软触发采图指令，请稍候...</template>
            <template v-else>
              {{
                binding.triggerMode === 'Software'
                  ? '当前为软件触发模式，可点击下方「软触发取图」采集预览帧。'
                  : '当前为帧驱动模式，可点击下方「连续预览」查看实时画面。'
              }}
            </template>
          </p>
        </div>
      </div>

      <!-- 舞台下方紧凑单行工具栏 -->
      <div class="flex flex-wrap items-center justify-between gap-2">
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
            :disabled="!binding || !canCapture || capturing || binding.triggerMode !== 'Software'"
            :title="
              !canCapture
                ? '当前账号没有相机采集权限'
                : binding && binding.triggerMode !== 'Software'
                  ? '当前非软件触发模式，请切换为软件触发或使用「连续预览」'
                  : '执行单帧软触发取图'
            "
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
            title="打开二维平面比例偏移标定向导"
            data-testid="btn-open-planar-calibration"
            @click="emit('openPlanarCalibration')"
          >
            <Crosshair class="size-3" />
            <span>平面标定向导</span>
          </UiButton>
        </div>
      </div>

      <div class="flex items-center justify-between gap-2 border-t border-[var(--cv-hairline)] pt-2.5 text-xs font-mono tabular-nums text-fg-muted">
        <span class="truncate">{{ frameMetaText || '暂无帧信息' }}</span>
        <span v-if="previewSession" class="shrink-0 text-fg-subtle">预览会话运行中</span>
      </div>
    </div>
  </section>
</template>
