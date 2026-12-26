<script setup lang="ts">
import { ref, watch } from 'vue';
import {
  DialogRoot,
  DialogPortal,
  DialogOverlay,
  DialogContent,
  DialogTitle,
  DialogDescription,
} from 'reka-ui';
import { BookOpen, Lightbulb, RefreshCw, AlertCircle, X } from 'lucide-vue-next';
import { useProjectsStore } from '@/stores/projects';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import UiButton from '@/components/ui/UiButton.vue';
import type { DemoGuideDto } from '@/types/studio';

const props = defineProps<{
  open: boolean;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
}>();

const projectsStore = useProjectsStore();

const loading = ref(false);
const errorMessage = ref('');
const guide = ref<DemoGuideDto | null>(null);

async function loadGuide(): Promise<void> {
  loading.value = true;
  errorMessage.value = '';
  try {
    guide.value = await projectsStore.fetchDemoGuide();
  } catch (err) {
    if (isStaleSessionError(err)) return;
    errorMessage.value = describeApiError(err, '获取演示引导说明失败');
  } finally {
    loading.value = false;
  }
}

watch(
  () => props.open,
  (isOpen) => {
    if (isOpen && !guide.value) {
      void loadGuide();
    }
  }
);
</script>

<template>
  <DialogRoot :open="open" @update:open="(v) => emit('update:open', v)">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
      <DialogContent
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] flex max-h-[82vh] w-[min(560px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 flex-col rounded-[var(--cv-radius-sheet)] border p-6 focus:outline-none"
        data-testid="demo-guide-dialog"
      >
        <div class="flex shrink-0 items-start justify-between gap-3">
          <div class="flex items-center gap-3">
            <div class="grid size-10 shrink-0 place-items-center rounded-[12px] bg-action-soft text-action">
              <BookOpen class="size-5" />
            </div>
            <div>
              <DialogTitle class="text-[16px] font-semibold tracking-[-0.015em] text-fg">
                {{ guide?.title || 'ClearVision 演示指南' }}
              </DialogTitle>
              <DialogDescription class="mt-0.5 text-[12.5px] text-fg-muted">
                {{ guide?.description || '工业视觉检测示例工程快速上手说明（只读）' }}
              </DialogDescription>
            </div>
          </div>
          <button
            type="button"
            aria-label="关闭"
            class="cv-modal-close-btn grid size-7 shrink-0 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg transition-colors cursor-pointer"
            @click="emit('update:open', false)"
          >
            <X class="size-4" />
          </button>
        </div>

        <div class="mt-5 flex-1 overflow-y-auto pr-0.5">
          <div
            v-if="loading"
            class="flex items-center justify-center gap-2 py-12 text-xs text-fg-subtle"
          >
            <RefreshCw class="size-4 animate-spin text-action" />
            <span>正在加载演示引导...</span>
          </div>

          <div
            v-else-if="errorMessage"
            class="grid gap-3 rounded-xl border border-transparent bg-ng-soft p-3.5 text-xs text-ng-soft-fg"
          >
            <div class="flex items-start gap-2">
              <AlertCircle class="mt-0.5 size-4 shrink-0 text-ng" />
              <span>{{ errorMessage }}</span>
            </div>
            <div class="flex justify-end">
              <UiButton variant="danger" size="xs" class="rounded-full px-3" @click="loadGuide">重试加载</UiButton>
            </div>
          </div>

          <div v-else-if="guide" class="grid gap-4">
            <ol class="grid gap-2.5" data-testid="demo-guide-steps">
              <li
                v-for="item in guide.steps"
                :key="item.step"
                class="flex items-start gap-3 rounded-[14px] bg-toolbar/65 p-3.5"
              >
                <span class="grid size-6 shrink-0 place-items-center rounded-full bg-action text-xs font-bold text-white">
                  {{ item.step }}
                </span>
                <div class="min-w-0 grid gap-0.5">
                  <div class="text-[13px] font-semibold text-fg">{{ item.title }}</div>
                  <p class="text-xs leading-relaxed text-fg-muted">{{ item.description }}</p>
                  <p v-if="item.expectedResult" class="text-xs text-fg-subtle">
                    预期结果：{{ item.expectedResult }}
                  </p>
                </div>
              </li>
            </ol>

            <div
              v-if="guide.tips?.length"
              class="rounded-[14px] bg-warn-soft/50 p-3.5"
              data-testid="demo-guide-tips"
            >
              <div class="mb-2 flex items-center gap-1.5 text-xs font-semibold text-fg">
                <Lightbulb class="size-3.5 text-warn" />
                <span>操作提示</span>
              </div>
              <ul class="grid gap-1 text-xs leading-relaxed text-fg-muted">
                <li v-for="(tip, idx) in guide.tips" :key="idx" class="flex items-start gap-1.5">
                  <span class="mt-1.5 size-1 shrink-0 rounded-full bg-fg-subtle" />
                  <span>{{ tip }}</span>
                </li>
              </ul>
            </div>
          </div>
        </div>

        <div class="mt-4 flex shrink-0 justify-end border-t border-[var(--cv-hairline)] pt-4">
          <UiButton variant="secondary" size="sm" class="rounded-full px-4" data-testid="demo-guide-close-btn" @click="emit('update:open', false)">
            我知道了
          </UiButton>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
