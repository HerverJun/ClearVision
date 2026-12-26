<script setup lang="ts">
import { ref, watch } from 'vue';
import {
  DialogContent,
  DialogDescription,
  DialogOverlay,
  DialogPortal,
  DialogRoot,
  DialogTitle,
} from 'reka-ui';
import { RotateCcw, X, ZoomIn, ZoomOut } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import type { AgentV2LightboxImage } from '@/types/agentV2';

const props = defineProps<{
  open: boolean;
  image: AgentV2LightboxImage | null;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
}>();

const scale = ref(1);

watch(
  () => [props.open, props.image?.src] as const,
  ([isOpen]) => {
    if (isOpen) {
      scale.value = 1;
    }
  }
);

function setScale(next: number): void {
  scale.value = Math.max(0.25, Math.min(4, Number(next.toFixed(2))));
}

function handleWheel(event: WheelEvent): void {
  const delta = event.deltaY < 0 ? 0.15 : -0.15;
  setScale(scale.value + delta);
}
</script>

<template>
  <DialogRoot :open="open" @update:open="emit('update:open', $event)">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim cv-modal-backdrop-dark fixed inset-0 z-[var(--cv-z-modal-nested)]" />
      <DialogContent
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal-popover)] flex h-[min(90vh,920px)] w-[min(94vw,1220px)] -translate-x-1/2 -translate-y-1/2 flex-col overflow-hidden rounded-[var(--cv-radius-sheet)] border focus:outline-none"
        data-testid="agent-lightbox"
      >
        <div class="flex shrink-0 items-center justify-between gap-3 border-b border-[var(--cv-hairline)] bg-toolbar/70 px-5 py-3">
          <div class="min-w-0">
            <DialogTitle class="truncate text-sm font-semibold tracking-[-0.01em] text-fg" data-testid="agent-lightbox-title">
              {{ image?.title || '试跑标注图像预览' }}
            </DialogTitle>
            <DialogDescription class="truncate text-xs text-fg-subtle" data-testid="agent-lightbox-meta">
              {{ image?.meta || '支持鼠标滚轮或按钮缩放查看图像细节' }}
            </DialogDescription>
          </div>
          <div class="flex shrink-0 items-center gap-1.5">
            <UiButton variant="ghost" size="xs" class="rounded-full" title="缩小" @click="setScale(scale - 0.25)">
              <ZoomOut class="size-3.5" />
            </UiButton>
            <UiButton variant="ghost" size="xs" class="rounded-full" title="重置缩放" @click="setScale(1)">
              <RotateCcw class="size-3" />
              <span class="font-mono tabular-nums">{{ Math.round(scale * 100) }}%</span>
            </UiButton>
            <UiButton variant="ghost" size="xs" class="rounded-full" title="放大" @click="setScale(scale + 0.25)">
              <ZoomIn class="size-3.5" />
            </UiButton>
            <button
              type="button"
              aria-label="关闭"
              data-testid="btn-close-lightbox"
              class="cv-modal-close-btn ml-1 grid size-7 cursor-pointer place-items-center rounded-full text-fg-subtle transition-colors hover:bg-surface-hover hover:text-fg"
              @click="emit('update:open', false)"
            >
              <X class="size-4" />
            </button>
          </div>
        </div>

        <div
          class="relative flex flex-1 items-center justify-center overflow-auto bg-stage-bg p-4"
          @wheel.prevent="handleWheel"
        >
          <img
            v-if="image?.src"
            :src="image.src"
            :alt="image.title || '试跑标注图像'"
            class="max-h-full max-w-full origin-center select-none rounded-xl object-contain transition-transform duration-100 ease-out"
            :style="{ transform: `scale(${scale})` }"
            data-testid="agent-lightbox-img"
          />
          <div v-else class="text-xs text-fg-subtle">暂无可显示的图像内容</div>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
