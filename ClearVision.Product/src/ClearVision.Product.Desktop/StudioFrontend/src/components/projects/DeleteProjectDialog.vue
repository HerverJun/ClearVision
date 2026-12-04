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
import { Trash2, AlertTriangle, RefreshCw, Loader2, X, Info } from 'lucide-vue-next';
import { useWorkspaceStore } from '@/stores/workspace';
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

const workspace = useWorkspaceStore();

const deleting = ref(false);
const verifying = ref(false);
const uncertainState = ref(false);
const errorMessage = ref('');
const verifyNotice = ref('');

const isCurrentProject = computed(
  () => Boolean(props.project?.id && workspace.currentProject?.id === props.project.id)
);

watch(
  () => [props.open, props.project?.id] as const,
  ([isOpen]) => {
    if (isOpen) {
      deleting.value = false;
      verifying.value = false;
      uncertainState.value = false;
      errorMessage.value = '';
      verifyNotice.value = '';
    }
  }
);

function handleOpenChange(nextOpen: boolean): void {
  if ((deleting.value || verifying.value) && !nextOpen) return;
  emit('update:open', nextOpen);
}

async function handleConfirmDelete(): Promise<void> {
  if (!props.project || deleting.value || verifying.value) return;
  deleting.value = true;
  errorMessage.value = '';
  verifyNotice.value = '';
  uncertainState.value = false;

  try {
    const outcome = await workspace.deleteProject(props.project.id);
    if (outcome.staleSession) {
      emit('update:open', false);
      return;
    }

    if (outcome.deleted) {
      pushToast(
        outcome.alreadyGone
          ? `工程“${props.project.name}”已不存在，列表已同步清理`
          : `已删除工程“${props.project.name}”`,
        'success'
      );
      emit('update:open', false);
      emit('deleted', {
        projectId: props.project.id,
        wasCurrent: Boolean(outcome.wasCurrent),
      });
      return;
    }

    if (outcome.uncertain) {
      uncertainState.value = true;
      errorMessage.value =
        outcome.errorMessage ||
        '删除请求结果未确认，工程可能已删除或仍在服务端，请点击“立即核对状态”确认。';
      return;
    }

    errorMessage.value = outcome.errorMessage || '删除工程失败';
  } finally {
    deleting.value = false;
  }
}

async function handleVerifyStatus(): Promise<void> {
  if (!props.project || verifying.value || deleting.value) return;
  verifying.value = true;
  verifyNotice.value = '';

  try {
    const res = await workspace.verifyProjectAfterUncertainDelete(props.project.id);
    if (res.status === 'stale') {
      emit('update:open', false);
      return;
    }

    if (res.status === 'deleted') {
      pushToast(`经核对，工程“${props.project.name}”已从服务端删除`, 'success');
      emit('update:open', false);
      emit('deleted', {
        projectId: props.project.id,
        wasCurrent: Boolean(res.wasCurrent),
      });
      return;
    }

    if (res.status === 'exists') {
      uncertainState.value = false;
      errorMessage.value = '';
      verifyNotice.value = `经核对，工程“${res.project?.name || props.project.name}”仍在服务端，未被删除。您可以重试删除或取消。`;
      return;
    }

    errorMessage.value = res.errorMessage || '仍无法连接本地服务，请恢复连接后刷新列表核对。';
  } finally {
    verifying.value = false;
  }
}
</script>

<template>
  <DialogRoot :open="open" @update:open="handleOpenChange">
    <DialogPortal>
      <DialogOverlay class="fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
      <DialogContent
        class="fixed top-1/2 left-1/2 z-[160] w-[min(430px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[10px] border border-border bg-surface p-5 cv-shadow-float focus:outline-none"
        data-testid="delete-project-dialog"
      >
        <div class="flex items-start justify-between gap-3">
          <div class="flex items-center gap-2.5">
            <div class="grid size-8 place-items-center rounded-md border border-ng/30 bg-ng-soft text-ng">
              <Trash2 class="size-4" />
            </div>
            <div>
              <DialogTitle class="text-sm font-semibold text-fg">确认删除工程</DialogTitle>
              <DialogDescription class="text-[11px] text-fg-subtle">
                删除后将移除工程配置、流程与关联状态，此操作无法撤销
              </DialogDescription>
            </div>
          </div>
          <button
            type="button"
            aria-label="关闭"
            :disabled="deleting || verifying"
            class="grid size-7 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg transition-colors cursor-pointer disabled:opacity-40"
            @click="handleOpenChange(false)"
          >
            <X class="size-4" />
          </button>
        </div>

        <div v-if="project" class="mt-4 grid gap-3">
          <dl class="grid gap-1.5 rounded-md border border-border bg-toolbar px-3 py-2.5 text-xs">
            <div class="flex items-center justify-between gap-2">
              <dt class="text-fg-subtle">工程名称</dt>
              <dd class="truncate font-semibold text-fg" data-testid="delete-project-name">
                {{ project.name }}
              </dd>
            </div>
            <div class="flex items-center justify-between gap-2">
              <dt class="text-fg-subtle">工程 ID</dt>
              <dd class="truncate font-mono text-[11px] text-fg-muted" data-testid="delete-project-id">
                {{ project.id }}
              </dd>
            </div>
          </dl>

          <div
            v-if="isCurrentProject"
            class="flex items-start gap-2 rounded-md border border-warn/35 bg-warn-soft px-3 py-2 text-xs leading-relaxed text-warn-soft-fg"
            data-testid="delete-current-project-warning"
          >
            <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
            <span>该工程当前已在工作台打开，删除后将自动关闭工作台并清空当前工程状态。</span>
          </div>

          <!-- Uncertain Result Alert (HTTP 5xx / Network Failure) -->
          <div
            v-if="uncertainState"
            class="grid gap-2 rounded-md border border-warn/40 bg-warn-soft px-3 py-2.5 text-xs text-warn-soft-fg"
            role="alert"
            data-testid="delete-uncertain-alert"
          >
            <div class="flex items-start gap-2">
              <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
              <span>{{ errorMessage }}</span>
            </div>
            <div class="flex justify-end">
              <UiButton
                type="button"
                variant="secondary"
                size="xs"
                :disabled="verifying"
                data-testid="delete-verify-status-btn"
                @click="handleVerifyStatus"
              >
                <RefreshCw class="size-3" :class="verifying && 'animate-spin'" />
                <span>{{ verifying ? '核对中...' : '立即核对状态' }}</span>
              </UiButton>
            </div>
          </div>

          <!-- Definite Failure Alert (e.g. 409 GV031 running / 403) -->
          <div
            v-else-if="errorMessage"
            class="flex items-start gap-2 rounded-md border border-ng/30 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg"
            role="alert"
            data-testid="delete-error-alert"
          >
            <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
            <span>{{ errorMessage }}</span>
          </div>

          <!-- Post-Verify Still Exists Notice -->
          <div
            v-if="verifyNotice"
            class="flex items-start gap-2 rounded-md border border-info/30 bg-info-soft px-3 py-2 text-xs text-info-soft-fg"
            data-testid="delete-verify-exists-notice"
          >
            <Info class="mt-0.5 size-3.5 shrink-0 text-info" />
            <span>{{ verifyNotice }}</span>
          </div>

          <div class="mt-1 flex items-center justify-end gap-2">
            <UiButton
              type="button"
              variant="secondary"
              size="sm"
              :disabled="deleting || verifying"
              data-testid="delete-cancel-btn"
              @click="handleOpenChange(false)"
            >
              取消
            </UiButton>
            <UiButton
              v-if="!uncertainState"
              type="button"
              variant="danger"
              size="sm"
              :disabled="deleting || verifying"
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
