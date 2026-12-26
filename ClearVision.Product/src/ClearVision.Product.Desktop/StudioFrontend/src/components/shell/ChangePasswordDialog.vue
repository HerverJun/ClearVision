<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import {
  DialogRoot,
  DialogPortal,
  DialogOverlay,
  DialogContent,
  DialogTitle,
  DialogDescription,
  DialogClose,
} from 'reka-ui';
import { AlertTriangle, Eye, EyeOff, KeyRound, Loader2, X } from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useWorkspaceStore } from '@/stores/workspace';
import UiButton from '@/components/ui/UiButton.vue';

const props = defineProps<{
  open: boolean;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
}>();

const auth = useAuthStore();
const workspace = useWorkspaceStore();

const oldPassword = ref('');
const newPassword = ref('');
const confirmPassword = ref('');
const showOld = ref(false);
const showNew = ref(false);
const showConfirm = ref(false);
const submitting = ref(false);
const errorMessage = ref('');

const minimumLength = computed<number | null>(() => auth.passwordPolicy.minimumLength);
const policyReady = computed(() => typeof minimumLength.value === 'number' && minimumLength.value > 0);
const hasUnsavedWork = computed(() => workspace.dirty && auth.canEditProject);

function resetForm(): void {
  oldPassword.value = '';
  newPassword.value = '';
  confirmPassword.value = '';
  showOld.value = false;
  showNew.value = false;
  showConfirm.value = false;
  errorMessage.value = '';
}

watch(
  () => props.open,
  (isOpen) => {
    if (isOpen) {
      resetForm();
    }
  }
);

function handleOpenChange(next: boolean): void {
  if (submitting.value && !next) return;
  emit('update:open', next);
}

async function handleSubmit(): Promise<void> {
  errorMessage.value = '';

  if (!policyReady.value || minimumLength.value === null) {
    errorMessage.value = '密码策略尚未加载，暂时无法修改密码。';
    return;
  }

  const oldVal = oldPassword.value;
  const newVal = newPassword.value;
  const confirmVal = confirmPassword.value;

  if (!oldVal || !newVal || !confirmVal) {
    errorMessage.value = '请完整填写当前密码、新密码和确认新密码';
    return;
  }
  if (newVal.trim().length < minimumLength.value) {
    errorMessage.value = `新密码长度不能少于 ${minimumLength.value} 位`;
    return;
  }
  if (newVal === oldVal) {
    errorMessage.value = '新密码不能与当前密码相同';
    return;
  }
  if (newVal !== confirmVal) {
    errorMessage.value = '两次输入的新密码不一致';
    return;
  }

  submitting.value = true;
  try {
    await auth.changePassword(oldVal, newVal);
    resetForm();
    emit('update:open', false);
  } catch (err) {
    errorMessage.value = err instanceof Error ? err.message : '修改密码失败';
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
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] max-h-[88vh] w-[min(440px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 overflow-y-auto rounded-[var(--cv-radius-sheet)] border p-6 focus:outline-none"
        data-testid="change-password-dialog"
      >
        <div class="flex items-start justify-between gap-3">
          <div class="flex items-center gap-3">
            <span class="grid size-10 shrink-0 place-items-center rounded-[12px] bg-action-soft text-action">
              <KeyRound class="size-4.5" />
            </span>
            <div>
              <DialogTitle class="text-[16px] font-semibold tracking-[-0.015em] text-fg">修改密码</DialogTitle>
              <DialogDescription class="mt-0.5 text-xs text-fg-muted">
                当前账号：{{ auth.user?.username || '--' }}（{{ auth.roleLabel }}）
              </DialogDescription>
            </div>
          </div>
          <DialogClose as-child>
            <button
              type="button"
              :disabled="submitting"
              aria-label="关闭"
              class="cv-modal-close-btn inline-flex size-7 items-center justify-center rounded-md text-fg-subtle hover:bg-surface-2 hover:text-fg disabled:opacity-40 cursor-pointer transition-colors"
            >
              <X class="size-4" />
            </button>
          </DialogClose>
        </div>

        <!-- Session Revocation Warning -->
        <div
          v-if="hasUnsavedWork"
          class="mt-4 flex items-start gap-2 rounded-xl bg-warn-soft px-3.5 py-2.5 text-xs leading-relaxed text-warn-soft-fg"
          data-testid="change-password-dirty-warning"
        >
          <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
          <span>修改密码后当前登录会话将立即失效并需重新登录，工作台未保存的修改将会丢失，建议先保存工程。</span>
        </div>
        <div
          v-else
          class="mt-4 rounded-xl bg-toolbar px-3.5 py-2.5 text-xs leading-relaxed text-fg-muted"
        >
          修改密码成功后，服务端会立即吊销当前账号的所有在线会话，请使用新密码重新登录。
        </div>

        <form class="mt-4 grid gap-3.5" novalidate data-testid="change-password-form" @submit.prevent="handleSubmit">
          <!-- Old Password -->
          <div class="group grid gap-1">
            <label for="cp-old-password" class="text-xs font-medium text-fg-muted group-focus-within:text-action">
              当前密码
            </label>
            <div class="relative">
              <input
                id="cp-old-password"
                v-model="oldPassword"
                :type="showOld ? 'text' : 'password'"
                autocomplete="current-password"
                placeholder="请输入当前密码"
                data-testid="cp-old-password"
                class="cv-password-input h-9.5 w-full rounded-[var(--cv-radius-control)] border border-border bg-surface pl-3 pr-9 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
              />
              <button
                type="button"
                tabindex="-1"
                :aria-label="showOld ? '隐藏当前密码' : '显示当前密码'"
                class="absolute top-1/2 right-1.5 grid size-6.5 -translate-y-1/2 place-items-center rounded-lg text-fg-subtle hover:bg-surface-hover hover:text-fg cursor-pointer transition-colors"
                @click="showOld = !showOld"
              >
                <EyeOff v-if="showOld" class="size-3.5" />
                <Eye v-else class="size-3.5" />
              </button>
            </div>
          </div>

          <!-- New Password -->
          <div class="group grid gap-1">
            <div class="flex items-baseline justify-between gap-2">
              <label for="cp-new-password" class="text-xs font-medium text-fg-muted group-focus-within:text-action">
                新密码
              </label>
              <span class="text-xs text-fg-subtle" data-testid="cp-policy-hint">
                {{ policyReady ? `至少 ${minimumLength} 位` : '策略未就绪' }}
              </span>
            </div>
            <div class="relative">
              <input
                id="cp-new-password"
                v-model="newPassword"
                :type="showNew ? 'text' : 'password'"
                autocomplete="new-password"
                placeholder="请输入新密码"
                data-testid="cp-new-password"
                class="cv-password-input h-9.5 w-full rounded-[var(--cv-radius-control)] border border-border bg-surface pl-3 pr-9 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
              />
              <button
                type="button"
                tabindex="-1"
                :aria-label="showNew ? '隐藏新密码' : '显示新密码'"
                class="absolute top-1/2 right-1.5 grid size-6.5 -translate-y-1/2 place-items-center rounded-lg text-fg-subtle hover:bg-surface-hover hover:text-fg cursor-pointer transition-colors"
                @click="showNew = !showNew"
              >
                <EyeOff v-if="showNew" class="size-3.5" />
                <Eye v-else class="size-3.5" />
              </button>
            </div>
          </div>

          <!-- Confirm New Password -->
          <div class="group grid gap-1">
            <label for="cp-confirm-password" class="text-xs font-medium text-fg-muted group-focus-within:text-action">
              确认新密码
            </label>
            <div class="relative">
              <input
                id="cp-confirm-password"
                v-model="confirmPassword"
                :type="showConfirm ? 'text' : 'password'"
                autocomplete="new-password"
                placeholder="请再次输入新密码"
                data-testid="cp-confirm-password"
                class="cv-password-input h-9.5 w-full rounded-[var(--cv-radius-control)] border border-border bg-surface pl-3 pr-9 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
              />
              <button
                type="button"
                tabindex="-1"
                :aria-label="showConfirm ? '隐藏确认密码' : '显示确认密码'"
                class="absolute top-1/2 right-1.5 grid size-6.5 -translate-y-1/2 place-items-center rounded-lg text-fg-subtle hover:bg-surface-hover hover:text-fg cursor-pointer transition-colors"
                @click="showConfirm = !showConfirm"
              >
                <EyeOff v-if="showConfirm" class="size-3.5" />
                <Eye v-else class="size-3.5" />
              </button>
            </div>
          </div>

          <div
            v-if="errorMessage"
            class="rounded-xl bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
            role="alert"
            data-testid="cp-error-alert"
          >
            {{ errorMessage }}
          </div>

          <div class="mt-2 flex items-center justify-end gap-2 border-t border-[var(--cv-hairline)] pt-4">
            <UiButton
              type="button"
              variant="secondary"
              size="sm"
              :disabled="submitting"
              @click="handleOpenChange(false)"
            >
              取消
            </UiButton>
            <UiButton
              type="submit"
              variant="primary"
              size="sm"
              :disabled="submitting || !policyReady"
              data-testid="cp-submit-btn"
            >
              <Loader2 v-if="submitting" class="size-3.5 animate-spin" />
              <span>{{ submitting ? '提交中...' : '确认修改' }}</span>
            </UiButton>
          </div>
        </form>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
