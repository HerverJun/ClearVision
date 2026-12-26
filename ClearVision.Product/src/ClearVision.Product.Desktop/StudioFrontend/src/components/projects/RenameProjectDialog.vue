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
import { PencilLine, RefreshCw, Loader2, X, AlertTriangle, CheckCircle2 } from 'lucide-vue-next';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import {
  describeApiError,
  isNotFoundError,
  isPersistenceConflictError,
  isStaleSessionError,
} from '@/lib/apiClient';
import { readPersistenceRevision } from '@/lib/utils';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import type { ProjectSummary } from '@/types/studio';

const props = defineProps<{
  open: boolean;
  project: ProjectSummary | null;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
  renamed: [payload: { projectId: string; name: string; persistenceRevision?: number }];
}>();

const projectsStore = useProjectsStore();
const workspace = useWorkspaceStore();

const draftName = ref('');
const serverName = ref('');
const expectedRevision = ref<number | null>(null);
const submitting = ref(false);
const refreshing = ref(false);
const conflictActive = ref(false);
const targetNotFound = ref(false);
const errorMessage = ref('');
const infoMessage = ref('');

const alreadyMatchedServer = computed(
  () =>
    !targetNotFound.value &&
    draftName.value.trim().length > 0 &&
    draftName.value.trim() === serverName.value.trim() &&
    Boolean(infoMessage.value)
);

watch(
  () => [props.open, props.project?.id] as const,
  ([isOpen]) => {
    if (isOpen && props.project) {
      draftName.value = props.project.name;
      serverName.value = props.project.name;
      const isCurrent = workspace.currentProject?.id === props.project.id;
      const listRev = readPersistenceRevision(props.project as unknown as Record<string, unknown>);
      expectedRevision.value =
        isCurrent && workspace.persistenceRevision !== null
          ? workspace.persistenceRevision
          : listRev;
      submitting.value = false;
      refreshing.value = false;
      conflictActive.value = false;
      targetNotFound.value = false;
      errorMessage.value = '';
      infoMessage.value = '';
    }
  },
  { immediate: true }
);

function handleOpenChange(nextOpen: boolean): void {
  if ((submitting.value || refreshing.value) && !nextOpen) return;
  emit('update:open', nextOpen);
}

async function handleRefreshLatest(): Promise<void> {
  if (!props.project || refreshing.value) return;
  refreshing.value = true;
  errorMessage.value = '';
  infoMessage.value = '';

  try {
    const latest = await projectsStore.refreshProjectDetail(props.project.id);
    const latestRev = readPersistenceRevision(latest as unknown as Record<string, unknown>);
    expectedRevision.value = latestRev;
    serverName.value = latest.name;
    conflictActive.value = false;

    const trimmedDraft = draftName.value.trim();
    if (trimmedDraft && trimmedDraft === latest.name.trim()) {
      infoMessage.value = `服务端当前名称已为“${latest.name}”（rev #${latestRev ?? '--'}），无需重复提交。`;
    } else {
      infoMessage.value = `已同步最新版本（rev #${latestRev ?? '--'}），服务端当前名称为“${latest.name}”。您的输入已保留，可直接重试提交。`;
    }
  } catch (err) {
    if (isStaleSessionError(err)) {
      emit('update:open', false);
      return;
    }
    if (isNotFoundError(err)) {
      targetNotFound.value = true;
      conflictActive.value = false;
    }
    errorMessage.value = describeApiError(err, '刷新最新版本失败');
  } finally {
    refreshing.value = false;
  }
}

async function handleSubmit(): Promise<void> {
  if (!props.project || submitting.value || refreshing.value || targetNotFound.value) return;
  errorMessage.value = '';

  const trimmed = draftName.value.trim();
  if (!trimmed) {
    errorMessage.value = '工程名称不能为空';
    return;
  }
  if (trimmed.length > 200) {
    errorMessage.value = '工程名称不能超过 200 个字符';
    return;
  }
  if (trimmed === serverName.value.trim() && !conflictActive.value) {
    pushToast('工程名称未发生变化', 'info', 2000);
    emit('update:open', false);
    return;
  }

  let revisionToSend = expectedRevision.value;
  if (revisionToSend === null) {
    refreshing.value = true;
    try {
      const latest = await projectsStore.refreshProjectDetail(props.project.id);
      revisionToSend = readPersistenceRevision(latest as unknown as Record<string, unknown>);
      expectedRevision.value = revisionToSend;
      serverName.value = latest.name;
    } catch (err) {
      if (isStaleSessionError(err)) {
        emit('update:open', false);
        return;
      }
      if (isNotFoundError(err)) {
        targetNotFound.value = true;
      }
      errorMessage.value = describeApiError(err, '无法获取工程当前版本');
      return;
    } finally {
      refreshing.value = false;
    }

    if (revisionToSend === null) {
      errorMessage.value = '无法获取工程当前版本，请刷新工程列表后重试';
      return;
    }
  }

  submitting.value = true;
  try {
    const updated = await projectsStore.renameProject(props.project.id, trimmed, revisionToSend);
    const updatedRev = readPersistenceRevision(updated as unknown as Record<string, unknown>);
    pushToast(`工程已重命名为“${trimmed}”`, 'success');
    emit('update:open', false);
    emit('renamed', {
      projectId: props.project.id,
      name: trimmed,
      persistenceRevision: updatedRev ?? undefined,
    });
  } catch (err) {
    if (isStaleSessionError(err)) {
      emit('update:open', false);
      return;
    }
    if (isPersistenceConflictError(err)) {
      conflictActive.value = true;
      infoMessage.value = '';
      errorMessage.value = describeApiError(err, '工程版本冲突，您的输入已保留，请刷新最新版本后重试');
      return;
    }
    if (isNotFoundError(err)) {
      targetNotFound.value = true;
      conflictActive.value = false;
    }
    errorMessage.value = describeApiError(err, '重命名工程失败');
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
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] w-[min(450px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[var(--cv-radius-sheet)] border p-6 focus:outline-none"
        data-testid="rename-project-dialog"
      >
        <div class="flex items-start justify-between gap-3">
          <div class="flex items-center gap-3">
            <div class="grid size-10 shrink-0 place-items-center rounded-[12px] bg-action-soft text-action">
              <PencilLine class="size-5" />
            </div>
            <div>
              <DialogTitle class="text-[16px] font-semibold tracking-[-0.015em] text-fg">重命名工程</DialogTitle>
              <DialogDescription class="mt-0.5 text-[12.5px] text-fg-muted">
                仅更新工程名称，不修改流程与参数 · 当前基线
                <span class="font-mono" data-testid="rename-revision-label">
                  rev #{{ expectedRevision ?? '--' }}
                </span>
              </DialogDescription>
            </div>
          </div>
          <button
            type="button"
            aria-label="关闭"
            :disabled="submitting || refreshing"
            class="cv-modal-close-btn grid size-7 shrink-0 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg transition-colors cursor-pointer disabled:opacity-40"
            @click="handleOpenChange(false)"
          >
            <X class="size-4" />
          </button>
        </div>

        <form class="mt-5 grid grid-cols-1 gap-4" novalidate data-testid="rename-project-form" @submit.prevent="handleSubmit">
          <div class="min-w-0 break-all rounded-xl bg-toolbar/70 px-3.5 py-2.5 text-[12.5px] text-fg-muted">
            服务端当前名称：<span class="font-medium text-fg" data-testid="rename-server-name">{{ serverName || '--' }}</span>
          </div>

          <div class="group grid gap-1.5">
            <div class="flex items-baseline justify-between gap-2">
              <label for="rename-project-input" class="text-xs font-medium text-fg-muted group-focus-within:text-action">
                新工程名称 <span class="text-ng">*</span>
              </label>
              <span class="font-mono text-xs text-fg-subtle">{{ draftName.trim().length }}/200</span>
            </div>
            <input
              id="rename-project-input"
              v-model="draftName"
              type="text"
              maxlength="200"
              autocomplete="off"
              :disabled="targetNotFound || submitting"
              placeholder="请输入新的工程名称"
              data-testid="rename-project-input"
              class="h-9.5 w-full rounded-[10px] border border-border bg-surface px-3 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors disabled:opacity-60"
            />
          </div>

          <!-- Refresh Info / Already Matched Notice -->
          <div
            v-if="infoMessage"
            class="flex items-start gap-2 rounded-xl border border-transparent bg-ok-soft px-3.5 py-2.5 text-xs leading-relaxed text-ok-soft-fg"
            data-testid="rename-info-banner"
          >
            <CheckCircle2 class="mt-0.5 size-3.5 shrink-0 text-ok" />
            <span>{{ infoMessage }}</span>
          </div>

          <!-- Conflict / Error Alert -->
          <div
            v-if="errorMessage"
            class="grid gap-2.5 rounded-xl border border-transparent bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
            role="alert"
            data-testid="rename-error-alert"
          >
            <div class="flex items-start gap-2">
              <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
              <span>{{ errorMessage }}</span>
            </div>
            <div v-if="conflictActive" class="flex justify-end">
              <UiButton
                type="button"
                variant="danger"
                size="xs"
                class="rounded-full px-3"
                :disabled="refreshing"
                data-testid="rename-refresh-latest-btn"
                @click="handleRefreshLatest"
              >
                <RefreshCw class="size-3" :class="refreshing && 'animate-spin'" />
                <span>{{ refreshing ? '刷新中...' : '刷新最新版本' }}</span>
              </UiButton>
            </div>
          </div>

          <div class="flex items-center justify-end gap-2 border-t border-[var(--cv-hairline)] pt-4">
            <UiButton
              type="button"
              variant="secondary"
              size="sm"
              class="rounded-full px-4"
              :disabled="submitting || refreshing"
              data-testid="rename-cancel-btn"
              @click="handleOpenChange(false)"
            >
              {{ targetNotFound || alreadyMatchedServer ? '关闭' : '取消' }}
            </UiButton>
            <UiButton
              v-if="!alreadyMatchedServer"
              type="submit"
              variant="primary"
              size="sm"
              class="rounded-full px-4"
              :disabled="submitting || refreshing || targetNotFound"
              data-testid="rename-submit-btn"
            >
              <Loader2 v-if="submitting" class="size-3.5 animate-spin" />
              <span>{{ submitting ? '保存中...' : '确认重命名' }}</span>
            </UiButton>
          </div>
        </form>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
