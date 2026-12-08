<script setup lang="ts">
import { computed } from 'vue';
import {
  DialogRoot,
  DialogPortal,
  DialogOverlay,
  DialogContent,
  DialogTitle,
  DialogDescription,
} from 'reka-ui';
import { AlertTriangle, Loader2 } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import type { LocalProjectDraft } from '@/lib/localDraft';

const props = defineProps<{
  unsavedGuardOpen: boolean;
  unsavedGuardAction: 'leave' | 'switch';
  unsavedGuardSaving: boolean;
  projectName: string;
  reloadConfirmOpen: boolean;
  localDraftOpen: boolean;
  pendingLocalDraft: LocalProjectDraft | null;
  persistenceRevision: number | null;
}>();

const pendingDraftMeta = computed(() => {
  const draft = props.pendingLocalDraft;
  if (!draft) return '';
  const d = new Date(draft.timestamp);
  const ts = Number.isNaN(d.getTime()) ? draft.timestamp : d.toLocaleString('zh-CN', { hour12: false });
  const revDiff =
    draft.basePersistenceRevision !== null &&
    props.persistenceRevision !== null &&
    draft.basePersistenceRevision !== props.persistenceRevision
      ? `，基于 rev #${draft.basePersistenceRevision}，当前服务端 rev #${props.persistenceRevision}`
      : '';
  return `${ts}，${draft.nodeCount} 个节点${revDiff}`;
});

const emit = defineEmits<{
  'unsaved-open-change': [open: boolean];
  'unsaved-stay': [];
  'unsaved-discard': [];
  'unsaved-save': [];
  'update:reloadConfirmOpen': [open: boolean];
  'reload-confirm': [];
  'draft-discard': [];
  'draft-restore': [];
}>();
</script>

<template>
  <!-- Unsaved Changes Navigation Guard Dialog (onBeforeRouteLeave + onBeforeRouteUpdate) -->
  <DialogRoot :open="unsavedGuardOpen" @update:open="(v) => emit('unsaved-open-change', v)">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
      <DialogContent
        class="cv-dialog-anim fixed top-1/2 left-1/2 z-[160] w-[min(430px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[10px] border border-border bg-surface p-5 cv-shadow-float focus:outline-none"
        data-testid="workspace-unsaved-guard-dialog"
      >
        <DialogTitle class="text-sm font-semibold text-fg">
          {{ unsavedGuardAction === 'switch' ? '切换工程前有未保存修改' : '离开工作台前有未保存修改' }}
        </DialogTitle>
        <DialogDescription class="mt-2 text-xs leading-relaxed text-fg-muted">
          当前工程“{{ projectName || '未命名工程' }}”存在尚未保存的流程或参数修改。您可以先保存后再继续，或放弃未保存修改。
        </DialogDescription>
        <div class="mt-5 flex flex-wrap items-center justify-end gap-2">
          <UiButton
            variant="secondary"
            size="sm"
            :disabled="unsavedGuardSaving"
            data-testid="unsaved-guard-stay-btn"
            @click="emit('unsaved-stay')"
          >
            留在当前工程
          </UiButton>
          <UiButton
            variant="danger"
            size="sm"
            :disabled="unsavedGuardSaving"
            data-testid="unsaved-guard-discard-btn"
            @click="emit('unsaved-discard')"
          >
            放弃修改并继续
          </UiButton>
          <UiButton
            variant="primary"
            size="sm"
            :disabled="unsavedGuardSaving"
            data-testid="unsaved-guard-save-btn"
            @click="emit('unsaved-save')"
          >
            <Loader2 v-if="unsavedGuardSaving" class="size-3.5 animate-spin" />
            <span>{{ unsavedGuardSaving ? '保存中...' : '保存并继续' }}</span>
          </UiButton>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>

  <!-- Dirty Reload Confirmation Dialog -->
  <DialogRoot :open="reloadConfirmOpen" @update:open="(v) => emit('update:reloadConfirmOpen', v)">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
      <DialogContent
        class="cv-dialog-anim fixed top-1/2 left-1/2 z-[160] w-[min(420px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[10px] border border-border bg-surface p-5 cv-shadow-float focus:outline-none"
        data-testid="workspace-reload-confirm-dialog"
      >
        <DialogTitle class="text-sm font-semibold text-fg">重新加载将丢弃未保存修改</DialogTitle>
        <DialogDescription class="mt-2 text-xs leading-relaxed text-fg-muted">
          当前工程存在尚未保存的修改。继续重载将丢弃当前画布修改及本机草稿，并拉取服务端最新权威版本。
        </DialogDescription>
        <div class="mt-5 flex items-center justify-end gap-2">
          <UiButton
            variant="secondary"
            size="sm"
            data-testid="reload-confirm-cancel-btn"
            @click="emit('update:reloadConfirmOpen', false)"
          >
            取消
          </UiButton>
          <UiButton
            variant="danger"
            size="sm"
            data-testid="reload-confirm-proceed-btn"
            @click="emit('reload-confirm')"
          >
            丢弃并重载
          </UiButton>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>

  <!-- Local Draft Recovery Modal Dialog -->
  <DialogRoot :open="localDraftOpen">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
      <DialogContent
        class="cv-dialog-anim fixed top-1/2 left-1/2 z-[160] w-[min(430px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[10px] border border-border bg-surface p-5 cv-shadow-float focus:outline-none"
        data-testid="workspace-local-draft-dialog"
        @escape-key-down.prevent
        @pointer-down-outside.prevent
        @interact-outside.prevent
      >
        <DialogTitle class="flex items-center gap-2 text-sm font-semibold text-fg">
          <AlertTriangle class="size-4 shrink-0 text-warn" />
          <span>检测到本机未保存草稿</span>
        </DialogTitle>
        <DialogDescription class="mt-2 text-xs leading-relaxed text-fg-muted">
          发现本机未保存草稿（{{ pendingDraftMeta }}）。请先选择恢复本机草稿或丢弃草稿，再继续操作画布。
        </DialogDescription>
        <div class="mt-5 flex items-center justify-end gap-2">
          <UiButton variant="secondary" size="sm" data-testid="btn-discard-local-draft" @click="emit('draft-discard')">
            丢弃草稿
          </UiButton>
          <UiButton variant="primary" size="sm" data-testid="btn-restore-local-draft" @click="emit('draft-restore')">
            恢复本机草稿
          </UiButton>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
