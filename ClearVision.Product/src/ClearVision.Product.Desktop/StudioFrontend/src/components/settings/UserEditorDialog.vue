<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import {
  DialogClose, DialogContent, DialogDescription, DialogOverlay,
  DialogPortal, DialogRoot, DialogTitle,
} from 'reka-ui';
import {
  AlertTriangle, Eye, EyeOff, KeyRound, Loader2, Trash2, UserPen, UserPlus, X,
} from 'lucide-vue-next';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import { useAuthStore } from '@/stores/auth';
import { useUsersStore } from '@/stores/users';
import UiButton from '@/components/ui/UiButton.vue';
import {
  isCurrentAuthUser, MIN_USERNAME_LENGTH, USER_ROLE_LABELS, USER_ROLES,
  type UpdateUserPayload, type UserItemDto, type UserRoleName,
} from '@/types/users';

export type UserDialogMode = 'create' | 'edit' | 'reset-password' | 'delete';

interface EditUserSnapshot {
  displayName: string;
  role: UserRoleName;
  isActive: boolean;
}

const INPUT_CLS =
  'h-9 rounded-md border border-border bg-surface px-3 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-65';
const PWD_INPUT_CLS =
  'cv-password-input h-9 w-full rounded-md border border-border bg-surface pl-3 pr-9 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-65';
const EYE_BTN_CLS =
  'absolute top-1/2 right-1.5 grid size-7 -translate-y-1/2 place-items-center rounded text-fg-subtle hover:bg-toolbar hover:text-fg cursor-pointer';

const props = defineProps<{
  open: boolean;
  mode: UserDialogMode;
  user: UserItemDto | null;
  passwordMinLength: number;
}>();

const emit = defineEmits<{
  'update:open': [value: boolean];
  completed: [message: string];
}>();

const auth = useAuthStore();
const usersStore = useUsersStore();

const username = ref('');
const displayName = ref('');
const role = ref<UserRoleName>('Operator');
const isActive = ref(true);
const password = ref('');
const confirmPassword = ref('');
const showPassword = ref(false);
const showConfirmPassword = ref(false);
const submitting = ref(false);
const errorMessage = ref('');
const editSnapshot = ref<EditUserSnapshot | null>(null);

const isTargetSelf = computed(
  () => props.mode !== 'create' && isCurrentAuthUser(props.user, auth.user)
);

const dialogMeta = computed(() => {
  switch (props.mode) {
    case 'create':
      return {
        title: '新建用户',
        description: '创建系统账号并分配角色权限',
        submitLabel: '确认创建',
        submittingLabel: '创建中...',
        variant: 'primary' as const,
        icon: UserPlus,
        iconClass: 'border-action/25 bg-action-soft text-action',
      };
    case 'edit':
      return {
        title: '编辑用户',
        description: '调整用户显示名称、角色与启用状态',
        submitLabel: '保存修改',
        submittingLabel: '保存中...',
        variant: 'primary' as const,
        icon: UserPen,
        iconClass: 'border-action/25 bg-action-soft text-action',
      };
    case 'reset-password':
      return {
        title: '重置用户密码',
        description: '由管理员手动设置新密码，服务端不会生成或回显明文密码',
        submitLabel: '确认重置',
        submittingLabel: '重置中...',
        variant: 'primary' as const,
        icon: KeyRound,
        iconClass: 'border-warn/35 bg-warn-soft text-warn',
      };
    case 'delete':
      return {
        title: '确认删除用户',
        description: '该操作将永久删除账号且无法撤销，历史审计记录仍保留用户名',
        submitLabel: '确认删除',
        submittingLabel: '删除中...',
        variant: 'danger' as const,
        icon: Trash2,
        iconClass: 'border-ng/30 bg-ng-soft text-ng',
      };
  }
});

function syncFormFromProps(): void {
  errorMessage.value = '';
  submitting.value = false;
  password.value = '';
  confirmPassword.value = '';
  showPassword.value = false;
  showConfirmPassword.value = false;

  if (props.mode === 'create' || !props.user) {
    username.value = '';
    displayName.value = '';
    role.value = 'Operator';
    isActive.value = true;
    editSnapshot.value = null;
    return;
  }
  username.value = props.user.username;
  displayName.value = props.user.displayName;
  role.value = props.user.role;
  isActive.value = props.user.isActive;
  editSnapshot.value =
    props.mode === 'edit'
      ? {
          displayName: props.user.displayName.trim() || props.user.username,
          role: props.user.role,
          isActive: props.user.isActive,
        }
      : null;
}

watch(() => [props.open, props.mode, props.user?.id] as const, ([isOpen]) => {
  if (isOpen) syncFormFromProps();
}, { immediate: true });

function handleOpenChange(next: boolean): void {
  if (submitting.value && !next) return;
  emit('update:open', next);
}

async function handleSubmit(): Promise<void> {
  if (submitting.value) return;
  errorMessage.value = '';

  let editPatch: UpdateUserPayload | null = null;
  if (props.mode === 'create') {
    if (username.value.trim().length < MIN_USERNAME_LENGTH) {
      errorMessage.value = `用户名长度至少为 ${MIN_USERNAME_LENGTH} 位`;
      return;
    }
    if (password.value.trim().length < props.passwordMinLength) {
      errorMessage.value = `初始密码长度不能少于 ${props.passwordMinLength} 位`;
      return;
    }
  } else if (props.mode === 'edit' && props.user) {
    const snapshot = editSnapshot.value;
    if (!snapshot) return;
    const nextDisplayName = displayName.value.trim() || props.user.username;
    const patch: UpdateUserPayload = {};
    if (nextDisplayName !== snapshot.displayName) {
      patch.displayName = nextDisplayName;
    }
    if (role.value !== snapshot.role) {
      patch.role = role.value;
    }
    if (isActive.value !== snapshot.isActive) {
      patch.isActive = isActive.value;
    }
    if (Object.keys(patch).length === 0) {
      pushToast('未做修改', 'info');
      emit('update:open', false);
      return;
    }
    editPatch = patch;
  } else if (props.mode === 'reset-password') {
    if (password.value.trim().length < props.passwordMinLength) {
      errorMessage.value = `新密码长度不能少于 ${props.passwordMinLength} 位`;
      return;
    }
    if (password.value !== confirmPassword.value) {
      errorMessage.value = '两次输入的新密码不一致';
      return;
    }
  }

  submitting.value = true;
  const wasTargetSelf = isTargetSelf.value;
  const targetUsername = props.user?.username ?? '';
  try {
    let successMsg = '';
    if (props.mode === 'create') {
      const created = await usersStore.createUser({
        username: username.value.trim(),
        password: password.value,
        displayName: displayName.value.trim() || username.value.trim(),
        role: role.value,
      });
      successMsg = `已创建用户“${created.username}”`;
    } else if (props.mode === 'edit' && props.user && editPatch) {
      const updated = await usersStore.updateUser(props.user.id, editPatch);
      successMsg = `已更新用户“${updated.username}”`;
    } else if (props.mode === 'reset-password' && props.user) {
      await usersStore.resetUserPassword(props.user.id, password.value);
      successMsg = `已重置用户“${props.user.username}”的密码`;
    } else if (props.mode === 'delete' && props.user) {
      const targetName = props.user.username;
      await usersStore.deleteUser(props.user.id);
      successMsg = `已删除用户“${targetName}”`;
    }

    emit('update:open', false);
    if (wasTargetSelf) {
      if (props.mode === 'edit') {
        await auth.revokeCurrentSession({
          notice: '当前登录账号信息已更新，会话已失效，请重新登录。',
          tone: 'info',
          prefillUsername: isActive.value ? targetUsername : null,
        });
      } else if (props.mode === 'reset-password') {
        await auth.revokeCurrentSession({
          notice: '当前登录账号密码已重置，会话已失效，请使用新密码重新登录。',
          tone: 'success',
          prefillUsername: targetUsername,
        });
      } else if (props.mode === 'delete') {
        await auth.revokeCurrentSession({
          notice: '当前登录账号已删除，会话已失效，请使用其他账号登录。',
          tone: 'warning',
          prefillUsername: null,
        });
      }
      return;
    }
    if (successMsg) emit('completed', successMsg);
  } catch (err) {
    if (isStaleSessionError(err)) {
      emit('update:open', false);
      return;
    }
    errorMessage.value = describeApiError(err, '用户操作失败');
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
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] max-h-[88vh] w-[min(450px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 overflow-y-auto rounded-xl border p-5 focus:outline-none"
        data-testid="user-editor-dialog"
      >
        <div class="flex items-start justify-between gap-3">
          <div class="flex items-center gap-2.5">
            <span class="grid size-8 shrink-0 place-items-center rounded-full border border-transparent" :class="dialogMeta.iconClass">
              <component :is="dialogMeta.icon" class="size-4" />
            </span>
            <div>
              <DialogTitle class="text-sm font-semibold text-fg">{{ dialogMeta.title }}</DialogTitle>
              <DialogDescription class="mt-0.5 text-xs text-fg-muted">{{ dialogMeta.description }}</DialogDescription>
            </div>
          </div>
          <DialogClose as-child>
            <button
              type="button" aria-label="关闭" :disabled="submitting"
              class="cv-modal-close-btn grid size-7 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg transition-colors cursor-pointer disabled:opacity-40"
            >
              <X class="size-4" />
            </button>
          </DialogClose>
        </div>

        <div
          v-if="isTargetSelf"
          class="mt-4 flex items-start gap-2 rounded-xl bg-warn-soft/85 px-3.5 py-2.5 text-xs leading-relaxed text-warn-soft-fg"
          role="alert" data-testid="self-session-revocation-warning"
        >
          <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
          <span>修改当前登录账号将立即吊销本次会话，需重新登录。</span>
        </div>

        <form class="mt-4 grid gap-3.5" novalidate data-testid="user-dialog-form" @submit.prevent="handleSubmit">
          <template v-if="mode === 'create' || mode === 'edit'">
            <div class="grid gap-1">
              <label for="user-dlg-username" class="text-xs font-medium text-fg-muted">用户名（登录账号）</label>
              <input
                id="user-dlg-username" v-model="username" type="text" autocomplete="off"
                :disabled="mode === 'edit' || submitting" placeholder="至少 3 位字符"
                data-testid="user-dialog-username" :class="INPUT_CLS"
              />
            </div>

            <div class="grid gap-1">
              <label for="user-dlg-display-name" class="text-xs font-medium text-fg-muted">显示名称</label>
              <input
                id="user-dlg-display-name" v-model="displayName" type="text" :disabled="submitting"
                placeholder="可选，留空默认使用用户名" data-testid="user-dialog-display-name" :class="INPUT_CLS"
              />
            </div>

            <div class="grid gap-1">
              <label for="user-dlg-role" class="text-xs font-medium text-fg-muted">用户角色</label>
              <select
                id="user-dlg-role" v-model="role" :disabled="submitting"
                data-testid="user-dialog-role" class="cv-native-select appearance-none pr-8" :class="INPUT_CLS"
              >
                <option v-for="item in USER_ROLES" :key="item" :value="item">
                  {{ USER_ROLE_LABELS[item] }} ({{ item }})
                </option>
              </select>
            </div>

            <div v-if="mode === 'create'" class="grid gap-1">
              <div class="flex items-baseline justify-between gap-2">
                <label for="user-dlg-password" class="text-xs font-medium text-fg-muted">初始密码</label>
                <span class="text-xs text-fg-subtle" data-testid="user-dialog-password-hint">至少 {{ passwordMinLength }} 位</span>
              </div>
              <div class="relative">
                <input
                  id="user-dlg-password" v-model="password" :type="showPassword ? 'text' : 'password'"
                  :disabled="submitting" autocomplete="new-password" placeholder="请输入初始密码"
                  data-testid="user-dialog-password" :class="PWD_INPUT_CLS"
                />
                <button type="button" tabindex="-1" :aria-label="showPassword ? '隐藏密码' : '显示密码'" :class="EYE_BTN_CLS" @click="showPassword = !showPassword">
                  <EyeOff v-if="showPassword" class="size-3.5" /><Eye v-else class="size-3.5" />
                </button>
              </div>
            </div>

            <label v-else class="flex items-center justify-between gap-3 rounded-xl bg-toolbar/55 px-3.5 py-2.5 text-xs text-fg cursor-pointer">
              <span>账号处于启用状态（允许登录系统）</span>
              <input v-model="isActive" type="checkbox" :disabled="submitting" data-testid="user-dialog-active" class="cv-mac-switch cv-mac-switch-sm shrink-0 accent-action cursor-pointer" />
            </label>
          </template>

          <template v-else-if="mode === 'reset-password' && user">
            <dl class="grid grid-cols-1 gap-1 rounded-xl bg-toolbar/55 px-3.5 py-2.5 text-xs">
              <div class="flex min-w-0 items-center justify-between gap-2">
                <dt class="shrink-0 text-fg-subtle">目标账号</dt>
                <dd class="min-w-0 truncate font-semibold text-fg" :title="`${user.username}（${user.displayName}）`">{{ user.username }}（{{ user.displayName }}）</dd>
              </div>
            </dl>

            <div class="grid gap-1">
              <div class="flex items-baseline justify-between gap-2">
                <label for="user-dlg-new-password" class="text-xs font-medium text-fg-muted">新密码</label>
                <span class="text-xs text-fg-subtle" data-testid="user-dialog-password-hint">至少 {{ passwordMinLength }} 位</span>
              </div>
              <div class="relative">
                <input
                  id="user-dlg-new-password" v-model="password" :type="showPassword ? 'text' : 'password'"
                  :disabled="submitting" autocomplete="new-password" placeholder="请输入新密码"
                  data-testid="user-dialog-new-password" :class="PWD_INPUT_CLS"
                />
                <button type="button" tabindex="-1" :aria-label="showPassword ? '隐藏新密码' : '显示新密码'" :class="EYE_BTN_CLS" @click="showPassword = !showPassword">
                  <EyeOff v-if="showPassword" class="size-3.5" /><Eye v-else class="size-3.5" />
                </button>
              </div>
            </div>

            <div class="grid gap-1">
              <label for="user-dlg-confirm-password" class="text-xs font-medium text-fg-muted">确认新密码</label>
              <div class="relative">
                <input
                  id="user-dlg-confirm-password" v-model="confirmPassword" :type="showConfirmPassword ? 'text' : 'password'"
                  :disabled="submitting" autocomplete="new-password" placeholder="请再次输入新密码"
                  data-testid="user-dialog-confirm-password" :class="PWD_INPUT_CLS"
                />
                <button type="button" tabindex="-1" :aria-label="showConfirmPassword ? '隐藏确认密码' : '显示确认密码'" :class="EYE_BTN_CLS" @click="showConfirmPassword = !showConfirmPassword">
                  <EyeOff v-if="showConfirmPassword" class="size-3.5" /><Eye v-else class="size-3.5" />
                </button>
              </div>
            </div>
          </template>

          <dl v-else-if="mode === 'delete' && user" class="grid grid-cols-1 gap-1.5 rounded-xl bg-toolbar/55 px-3.5 py-3 text-xs">
            <div class="flex min-w-0 items-center justify-between gap-2">
              <dt class="shrink-0 text-fg-subtle">用户名</dt>
              <dd class="min-w-0 truncate font-semibold text-fg" :title="user.username" data-testid="user-dialog-target-username">{{ user.username }}</dd>
            </div>
            <div class="flex min-w-0 items-center justify-between gap-2">
              <dt class="shrink-0 text-fg-subtle">显示名称</dt>
              <dd class="min-w-0 truncate text-fg" :title="user.displayName">{{ user.displayName }}</dd>
            </div>
            <div class="flex min-w-0 items-center justify-between gap-2">
              <dt class="shrink-0 text-fg-subtle">当前角色 / 状态</dt>
              <dd class="min-w-0 truncate text-fg">{{ USER_ROLE_LABELS[user.role] }} · {{ user.isActive ? '已启用' : '已停用' }}</dd>
            </div>
          </dl>

          <div
            v-if="errorMessage"
            class="flex items-start gap-2 rounded-xl bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
            role="alert" data-testid="user-dialog-error"
          >
            <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
            <span>{{ errorMessage }}</span>
          </div>

          <div class="mt-1 flex items-center justify-end gap-2">
            <UiButton type="button" variant="secondary" size="sm" :disabled="submitting" data-testid="user-dialog-cancel" @click="handleOpenChange(false)">
              取消
            </UiButton>
            <UiButton type="submit" :variant="dialogMeta.variant" size="sm" :disabled="submitting" data-testid="user-dialog-submit">
              <Loader2 v-if="submitting" class="size-3.5 animate-spin" />
              <span>{{ submitting ? dialogMeta.submittingLabel : dialogMeta.submitLabel }}</span>
            </UiButton>
          </div>
        </form>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
