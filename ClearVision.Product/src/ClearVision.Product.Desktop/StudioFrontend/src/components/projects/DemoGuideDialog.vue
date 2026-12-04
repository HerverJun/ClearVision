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
import { useWorkspaceStore } from '@/stores/workspace';
import { isStaleSessionError } from '@/lib/apiClient';
import UiButton from '@/components/ui/UiButton.vue';
import type { DemoGuideDto } from '@/types/studio';

const props = defineProps<{
  open: boolean;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
}>();

const workspace = useWorkspaceStore();

const loading = ref(false);
const errorMessage = ref('');
const guide = ref<DemoGuideDto | null>(null);

async function loadGuide(): Promise<void> {
  loading.value = true;
  errorMessage.value = '';
  try {
    const result = await workspace.fetchDemoGuide();
    if (result) {
      guide.value = result;
    }
  } catch (err) {
    if (isStaleSessionError(err)) return;
    errorMessage.value = err instanceof Error ? err.message : '获取演示引导说明失败';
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
      <DialogOverlay class="fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
      <DialogContent
        class="fixed top-1/2 left-1/2 z-[160] flex max-h-[82vh] w-[min(560px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 flex-col rounded-[10px] border border-border bg-surface p-5 cv-shadow-float focus:outline-none"
        data-testid="demo-guide-dialog"
      >
        <div class="flex shrink-0 items-start justify-between gap-3">
          <div class="flex items-center gap-2.5">
            <div class="grid size-8 place-items-center rounded-md border border-action/25 bg-action-soft text-action">
              <BookOpen class="size-4" />
            </div>
            <div>
              <DialogTitle class="text-sm font-semibold text-fg">
                {{ guide?.title || 'ClearVision 演示指南' }}
              </DialogTitle>
              <DialogDescription class="text-[11px] text-fg-subtle">
                {{ guide?.description || '工业视觉检测示例工程快速上手说明（只读）' }}
              </DialogDescription>
            </div>
          </div>
          <button
            type="button"
            aria-label="关闭"
            class="grid size-7 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg transition-colors cursor-pointer"
            @click="emit('update:open', false)"
          >
            <X class="size-4" />
          </button>
        </div>

        <div class="mt-4 flex-1 overflow-y-auto pr-0.5">
          <div
            v-if="loading"
            class="flex items-center justify-center gap-2 py-12 text-xs text-fg-subtle"
          >
            <RefreshCw class="size-4 animate-spin text-action" />
            <span>正在加载演示引导...</span>
          </div>

          <div
            v-else-if="errorMessage"
            class="grid gap-3 rounded-md border border-ng/30 bg-ng-soft p-3.5 text-xs text-ng-soft-fg"
          >
            <div class="flex items-start gap-2">
              <AlertCircle class="mt-0.5 size-4 shrink-0 text-ng" />
              <span>{{ errorMessage }}</span>
            </div>
            <div class="flex justify-end">
              <UiButton variant="danger" size="xs" @click="loadGuide">重试加载</UiButton>
            </div>
          </div>

          <div v-else-if="guide" class="grid gap-4">
            <ol class="grid gap-2.5" data-testid="demo-guide-steps">
              <li
                v-for="item in guide.steps"
                :key="item.step"
                class="flex items-start gap-3 rounded-lg border border-border bg-toolbar/60 p-3"
              >
                <span class="grid size-6 shrink-0 place-items-center rounded-full bg-action text-[11px] font-bold text-white">
                  {{ item.step }}
                </span>
                <div class="min-w-0 grid gap-0.5">
                  <div class="text-xs font-semibold text-fg">{{ item.title }}</div>
                  <p class="text-xs leading-relaxed text-fg-muted">{{ item.description }}</p>
                  <p v-if="item.expectedResult" class="text-[11px] text-fg-subtle">
                    预期结果：{{ item.expectedResult }}
                  </p>
                </div>
              </li>
            </ol>

            <div
              v-if="guide.tips?.length"
              class="rounded-lg border border-border bg-surface-2/60 p-3"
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

        <div class="mt-4 flex shrink-0 justify-end">
          <UiButton variant="secondary" size="sm" data-testid="demo-guide-close-btn" @click="emit('update:open', false)">
            我知道了
          </UiButton>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
