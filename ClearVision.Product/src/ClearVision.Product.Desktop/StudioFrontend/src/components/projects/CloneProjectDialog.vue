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
import { AlertCircle, Copy, Loader2, X } from 'lucide-vue-next';
import { useProjectsStore } from '@/stores/projects';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import type { ProjectDetail, ProjectSummary } from '@/types/studio';

const props = defineProps<{
  open: boolean;
  project: ProjectSummary | null;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
  cloned: [payload: { project: ProjectDetail; openAfterClone: boolean }];
}>();

const projectsStore = useProjectsStore();

const name = ref('');
const description = ref('');
const openAfterClone = ref(true);
const submitting = ref(false);
const errorMessage = ref('');

watch(
  () => [props.open, props.project?.id] as const,
  ([isOpen]) => {
    if (isOpen && props.project) {
      name.value = `${props.project.name} (副本)`.slice(0, 200);
      description.value = props.project.description ?? '';
      openAfterClone.value = true;
      submitting.value = false;
      errorMessage.value = '';
    }
  },
  { immediate: true }
);

function handleOpenChange(nextOpen: boolean): void {
  if (submitting.value && !nextOpen) return;
  emit('update:open', nextOpen);
}

async function handleSubmit(): Promise<void> {
  if (!props.project || submitting.value) return;
  errorMessage.value = '';

  const trimmedName = name.value.trim();
  if (!trimmedName) {
    errorMessage.value = '请输入复制后的工程名称';
    return;
  }
  if (trimmedName.length > 200) {
    errorMessage.value = '工程名称不能超过 200 个字符';
    return;
  }

  submitting.value = true;
  try {
    const cloned = await projectsStore.cloneProject(props.project.id, {
      name: trimmedName,
      description: description.value.trim(),
    });
    pushToast(`已复制生成工程“${cloned.name}”`, 'success');
    emit('update:open', false);
    emit('cloned', { project: cloned, openAfterClone: openAfterClone.value });
  } catch (err) {
    if (isStaleSessionError(err)) {
      emit('update:open', false);
      return;
    }
    errorMessage.value = describeApiError(err, '复制工程失败');
  } finally {
    submitting.value = false;
  }
}
</script>

<template>
  <DialogRoot :open="open" @update:open="handleOpenChange">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
      <DialogContent
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] w-[min(460px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[var(--cv-radius-sheet)] border p-6 focus:outline-none"
        data-testid="clone-project-dialog"
      >
        <div class="flex items-start justify-between gap-3">
          <div class="flex items-center gap-3">
            <div class="grid size-10 shrink-0 place-items-center rounded-[12px] bg-action-soft text-action">
              <Copy class="size-5" />
            </div>
            <div>
              <DialogTitle class="text-[16px] font-semibold tracking-[-0.015em] text-fg">复制工程</DialogTitle>
              <DialogDescription class="mt-0.5 text-[12.5px] text-fg-muted">
                完整复制流程、全局变量与标定资产为独立新工程
              </DialogDescription>
            </div>
          </div>
          <button
            type="button"
            aria-label="关闭"
            :disabled="submitting"
            class="cv-modal-close-btn grid size-7 shrink-0 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg transition-colors cursor-pointer disabled:opacity-40"
            @click="handleOpenChange(false)"
          >
            <X class="size-4" />
          </button>
        </div>

        <form class="mt-5 grid gap-4" novalidate data-testid="clone-project-form" @submit.prevent="handleSubmit">
          <div class="group grid gap-1.5">
            <div class="flex items-baseline justify-between gap-2">
              <label for="clone-project-name" class="text-xs font-medium text-fg-muted group-focus-within:text-action">
                新工程名称 <span class="text-ng">*</span>
              </label>
              <span class="font-mono text-xs text-fg-subtle">{{ name.trim().length }}/200</span>
            </div>
            <input
              id="clone-project-name"
              v-model="name"
              type="text"
              maxlength="200"
              autocomplete="off"
              data-testid="clone-project-name-input"
              class="h-9.5 w-full rounded-[10px] border border-border bg-surface px-3 text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            />
          </div>

          <div class="group grid gap-1.5">
            <label for="clone-project-desc" class="text-xs font-medium text-fg-muted group-focus-within:text-action">
              工程描述
            </label>
            <textarea
              id="clone-project-desc"
              v-model="description"
              rows="2"
              maxlength="1000"
              data-testid="clone-project-desc-input"
              class="w-full resize-none rounded-[10px] border border-border bg-surface px-3 py-2 text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            />
          </div>

          <label class="inline-flex items-center gap-2 text-[12.5px] text-fg-muted select-none cursor-pointer">
            <input
              v-model="openAfterClone"
              type="checkbox"
              data-testid="clone-open-after-checkbox"
              class="rounded border-border accent-action"
            />
            <span>复制完成后立即进入工作台</span>
          </label>

          <div
            v-if="errorMessage"
            class="flex items-start gap-2 rounded-xl border border-transparent bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
            role="alert"
            data-testid="clone-project-error"
          >
            <AlertCircle class="mt-0.5 size-3.5 shrink-0 text-ng" />
            <span>{{ errorMessage }}</span>
          </div>

          <div class="flex items-center justify-end gap-2 border-t border-[var(--cv-hairline)] pt-4">
            <UiButton type="button" variant="secondary" size="sm" class="rounded-full px-4" :disabled="submitting" @click="handleOpenChange(false)">
              取消
            </UiButton>
            <UiButton type="submit" variant="primary" size="sm" class="rounded-full px-4" :disabled="submitting" data-testid="clone-submit-btn">
              <Loader2 v-if="submitting" class="size-3.5 animate-spin" />
              <Copy v-else class="size-3.5" />
              <span>{{ submitting ? '复制中...' : '确认复制' }}</span>
            </UiButton>
          </div>
        </form>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
