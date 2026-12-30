<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import {
  DialogRoot,
  DialogPortal,
  DialogOverlay,
  DialogContent,
  DialogTitle,
  DialogDescription,
} from 'reka-ui';
import { Trash2, AlertTriangle, Loader2, X } from 'lucide-vue-next';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import type { ProjectSummary } from '@/types/studio';

const props = defineProps<{
  open: boolean;
  project: ProjectSummary | null;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
  deleted: [payload: { projectId: string; wasCurrent: boolean }];
}>();

const projectsStore = useProjectsStore();
const workspace = useWorkspaceStore();

const deleting = ref(false);
const errorMessage = ref('');

const isCurrentProject = computed(
  () => Boolean(props.project?.id && workspace.currentProject?.id === props.project.id)
);

watch(
  () => [props.open, props.project?.id] as const,
  ([isOpen]) => {
    if (isOpen) {
      deleting.value = false;
      errorMessage.value = '';
    }
  }
);

function handleOpenChange(nextOpen: boolean): void {
  if (deleting.value && !nextOpen) return;
  emit('update:open', nextOpen);
}

async function handleConfirmDelete(): Promise<void> {
  if (!props.project || deleting.value) return;
  deleting.value = true;
  errorMessage.value = '';

  try {
    const { wasCurrent, alreadyGone } = await projectsStore.deleteProject(props.project.id);
    pushToast(
      alreadyGone
        ? `工程“${props.project.name}”已不存在，列表已同步清理`
        : `已删除工程“${props.project.name}”`,
      'success'
    );
    emit('update:open', false);
    emit('deleted', {
      projectId: props.project.id,
      wasCurrent,
    });
  } catch (err) {
    if (isStaleSessionError(err)) {
      emit('update:open', false);
      return;
    }
    errorMessage.value = describeApiError(err, '删除工程失败');
  } finally {
    deleting.value = false;
  }
}
</script>

<template>
  <DialogRoot :open="open" @update:open="handleOpenChange">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
      <DialogContent
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] w-[min(440px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[var(--cv-radius-sheet)] border p-6 focus:outline-none"
        data-testid="delete-project-dialog"
      >
        <div class="flex items-start justify-between gap-3">
          <div class="flex items-center gap-3">
            <div class="grid size-10 shrink-0 place-items-center rounded-[12px] bg-ng-soft text-ng">
              <Trash2 class="size-5" />
            </div>
            <div>
              <DialogTitle class="text-[16px] font-semibold tracking-[-0.015em] text-fg">确认删除工程</DialogTitle>
              <DialogDescription class="mt-0.5 text-[12.5px] text-fg-muted">
                删除后将移除工程配置、流程与关联状态，此操作无法撤销
              </DialogDescription>
            </div>
          </div>
          <button
            type="button"
            aria-label="关闭"
            :disabled="deleting"
            class="cv-modal-close-btn grid size-7 shrink-0 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg transition-colors cursor-pointer disabled:opacity-40"
            @click="handleOpenChange(false)"
          >
            <X class="size-4" />
          </button>
        </div>

        <div v-if="project" class="mt-5 grid gap-3.5">
          <dl class="grid grid-cols-1 gap-2 rounded-[14px] bg-toolbar/70 px-3.5 py-3 text-xs">
            <div class="flex min-w-0 items-center justify-between gap-2">
              <dt class="shrink-0 text-fg-subtle">工程名称</dt>
              <dd class="min-w-0 truncate font-semibold text-fg" :title="project.name" data-testid="delete-project-name">
                {{ project.name }}
              </dd>
            </div>
            <div class="flex min-w-0 items-center justify-between gap-2">
              <dt class="shrink-0 text-fg-subtle">工程 ID</dt>
              <dd class="min-w-0 truncate font-mono text-xs text-fg-muted" :title="project.id" data-testid="delete-project-id">
                {{ project.id }}
              </dd>
            </div>
          </dl>

          <div
            v-if="isCurrentProject"
            class="flex items-start gap-2 rounded-xl border border-transparent bg-warn-soft px-3.5 py-2.5 text-xs leading-relaxed text-warn-soft-fg"
            data-testid="delete-current-project-warning"
          >
            <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
            <span>该工程当前已在工作台打开，删除后将自动关闭工作台并清空当前工程状态。</span>
          </div>

          <div
            v-if="errorMessage"
            class="flex items-start gap-2 rounded-xl border border-transparent bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
            role="alert"
            data-testid="delete-error-alert"
          >
            <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
            <span>{{ errorMessage }}</span>
          </div>

          <div class="flex items-center justify-end gap-2 border-t border-[var(--cv-hairline)] pt-4">
            <UiButton
              type="button"
              variant="secondary"
              size="sm"
              class="rounded-full px-4"
              :disabled="deleting"
              data-testid="delete-cancel-btn"
              @click="handleOpenChange(false)"
            >
              取消
            </UiButton>
            <UiButton
              type="button"
              variant="danger"
              size="sm"
              class="rounded-full px-4"
              :disabled="deleting"
              data-testid="delete-confirm-btn"
              @click="handleConfirmDelete"
            >
              <Loader2 v-if="deleting" class="size-3.5 animate-spin" />
              <span>{{ deleting ? '删除中...' : '确认删除' }}</span>
            </UiButton>
          </div>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
