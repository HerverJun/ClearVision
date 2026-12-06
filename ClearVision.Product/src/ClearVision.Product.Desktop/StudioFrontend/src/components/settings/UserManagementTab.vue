<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import {
  AlertTriangle, KeyRound, Loader2, Lock, Pencil,
  RefreshCw, RotateCcw, Save, Shield, Trash2, UserPlus, Users,
} from 'lucide-vue-next';
import { describeApiError, isPersistenceConflictError, isStaleSessionError } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import { useAuthStore } from '@/stores/auth';
import { useUsersStore } from '@/stores/users';
import UiButton from '@/components/ui/UiButton.vue';
import UserEditorDialog, { type UserDialogMode } from '@/components/settings/UserEditorDialog.vue';
import {
  getUserRoleLabel, isCurrentAuthUser, LOGIN_LOCKOUT_DURATION_MINUTES,
  MAX_LOGIN_FAILURE_LOCKOUT_COUNT, MAX_PASSWORD_LENGTH,
  MIN_LOGIN_FAILURE_LOCKOUT_COUNT, MIN_PASSWORD_LENGTH,
  type UserItemDto, type UserRoleName,
} from '@/types/users';

const NUM_INPUT_CLS =
  'h-8 rounded-md border bg-surface px-2.5 font-mono text-xs tabular-nums text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60';
const STRICT_NUMERIC_PATTERN = /^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?$/;

type SecurityFieldKey = 'passwordMinLength' | 'loginFailureLockoutCount';

const auth = useAuthStore();
const usersStore = useUsersStore();

const errorBanner = ref('');
const dialogOpen = ref(false);
const dialogMode = ref<UserDialogMode>('create');
const dialogUser = ref<UserItemDto | null>(null);
const passwordMinLengthInput = ref(String(usersStore.security.passwordMinLength));
const lockoutCountInput = ref(String(usersStore.security.loginFailureLockoutCount));
const localFieldErrors = ref<Record<SecurityFieldKey, string>>({
  passwordMinLength: '',
  loginFailureLockoutCount: '',
});

const canCreateUsers = computed(() => auth.hasCapability(Capabilities.USERS_CREATE));
const canUpdateUsers = computed(() => auth.hasCapability(Capabilities.USERS_UPDATE));
const canDeleteUsers = computed(() => auth.hasCapability(Capabilities.USERS_DELETE));
const canResetPassword = computed(() => auth.hasCapability(Capabilities.USERS_RESET_PASSWORD));
const canUpdateSettings = computed(() => auth.hasCapability(Capabilities.SETTINGS_UPDATE));

const isSecurityReadOnly = computed(() => !canUpdateSettings.value);
const hasLocalFieldErrors = computed(
  () =>
    Boolean(localFieldErrors.value.passwordMinLength) ||
    Boolean(localFieldErrors.value.loginFailureLockoutCount)
);
const hasSecurityChanges = computed(
  () => usersStore.securityDirty || hasLocalFieldErrors.value
);
const canSaveSecurity = computed(
  () =>
    !isSecurityReadOnly.value &&
    usersStore.loaded &&
    usersStore.revision !== null &&
    !usersStore.savingSecurity &&
    !usersStore.loading
);

const effectivePasswordMinLength = computed(() => {
  const candidate =
    usersStore.savedSecurity?.passwordMinLength ??
    auth.passwordPolicy.minimumLength ??
    usersStore.security.passwordMinLength;
  return Number.isInteger(candidate) && candidate >= MIN_PASSWORD_LENGTH
    ? candidate
    : MIN_PASSWORD_LENGTH;
});

function roleBadgeClass(role: UserRoleName): string {
  if (role === 'Admin') return 'border-action/35 bg-action-soft text-action-soft-fg';
  if (role === 'Engineer') return 'border-info/35 bg-info-soft text-info-soft-fg';
  return 'border-border bg-toolbar text-fg-muted';
}

function formatLastLogin(value: string | null): string {
  if (!value) return '从未登录';
  const dt = new Date(value);
  return Number.isNaN(dt.getTime()) ? value : dt.toLocaleString('zh-CN');
}

function parseStrictIntegerField(
  raw: string,
  min: number,
  max: number
): { value: number | null; error: string } {
  const trimmed = raw.trim();
  if (!trimmed || !STRICT_NUMERIC_PATTERN.test(trimmed)) {
    return { value: null, error: '请输入有效的整数' };
  }
  const n = Number(trimmed);
  if (!Number.isFinite(n)) {
    return { value: null, error: '请输入有效的整数' };
  }
  if (!Number.isInteger(n)) {
    return { value: null, error: '请输入整数，不支持小数' };
  }
  if (n < min || n > max) {
    return { value: null, error: `请输入 ${min} - ${max} 之间的整数` };
  }
  return { value: n, error: '' };
}

function getFieldErrors(field: SecurityFieldKey): string[] {
  const local = localFieldErrors.value[field];
  if (local) return [local];
  const target = `security.${field}`.toLowerCase();
  return usersStore.validationErrors
    .filter((issue) => issue.field.toLowerCase() === target)
    .map((issue) => issue.message);
}

function handleSecurityInput(field: SecurityFieldKey, raw: string): void {
  if (field === 'passwordMinLength') {
    passwordMinLengthInput.value = raw;
  } else {
    lockoutCountInput.value = raw;
  }
  const [min, max] =
    field === 'passwordMinLength'
      ? [MIN_PASSWORD_LENGTH, MAX_PASSWORD_LENGTH]
      : [MIN_LOGIN_FAILURE_LOCKOUT_COUNT, MAX_LOGIN_FAILURE_LOCKOUT_COUNT];
  const parsed = parseStrictIntegerField(raw, min, max);
  localFieldErrors.value[field] = parsed.error;
  if (parsed.value !== null) {
    usersStore.updateSecurityDraft({ [field]: parsed.value });
  }
}

function syncSecurityInputsFromStore(): void {
  passwordMinLengthInput.value = String(usersStore.security.passwordMinLength);
  lockoutCountInput.value = String(usersStore.security.loginFailureLockoutCount);
  localFieldErrors.value = {
    passwordMinLength: '',
    loginFailureLockoutCount: '',
  };
}

function handleDiscardSecurityChanges(): void {
  usersStore.discardSecurityChanges();
  syncSecurityInputsFromStore();
}

function openDialog(mode: UserDialogMode, target: UserItemDto | null): void {
  dialogMode.value = mode;
  dialogUser.value = target;
  dialogOpen.value = true;
}

function handleDialogCompleted(message: string): void {
  errorBanner.value = '';
  pushToast(message, 'success');
}

async function handleLoadAll(): Promise<void> {
  errorBanner.value = '';
  const prevSaved = usersStore.savedSecurity ? { ...usersStore.savedSecurity } : null;
  try {
    await usersStore.loadAll();
    if (!prevSaved) {
      syncSecurityInputsFromStore();
      return;
    }
    const latestSaved = usersStore.savedSecurity ?? usersStore.security;
    const fields = [
      ['passwordMinLength', passwordMinLengthInput, MIN_PASSWORD_LENGTH, MAX_PASSWORD_LENGTH],
      ['loginFailureLockoutCount', lockoutCountInput, MIN_LOGIN_FAILURE_LOCKOUT_COUNT, MAX_LOGIN_FAILURE_LOCKOUT_COUNT],
    ] as const;
    for (const [field, inputRef, min, max] of fields) {
      const parsed = parseStrictIntegerField(inputRef.value, min, max);
      if (parsed.value === null) {
        localFieldErrors.value[field] = parsed.error;
        continue;
      }
      localFieldErrors.value[field] = '';
      if (parsed.value === prevSaved[field]) {
        inputRef.value = String(latestSaved[field]);
      }
    }
    if (hasSecurityChanges.value) {
      pushToast('已同步最新服务端配置并仅保留您编辑过的安全策略字段，请复核后再保存。', 'info', 4500);
    }
  } catch (err) {
    if (isStaleSessionError(err)) return;
    errorBanner.value = describeApiError(err, '加载用户列表与安全策略失败');
    pushToast(errorBanner.value, 'error');
  }
}

async function handleSaveSecurityPolicy(): Promise<void> {
  errorBanner.value = '';
  const minLen = parseStrictIntegerField(
    passwordMinLengthInput.value,
    MIN_PASSWORD_LENGTH,
    MAX_PASSWORD_LENGTH
  );
  const lockout = parseStrictIntegerField(
    lockoutCountInput.value,
    MIN_LOGIN_FAILURE_LOCKOUT_COUNT,
    MAX_LOGIN_FAILURE_LOCKOUT_COUNT
  );
  localFieldErrors.value = {
    passwordMinLength: minLen.error,
    loginFailureLockoutCount: lockout.error,
  };
  if (minLen.value === null || lockout.value === null) {
    return;
  }
  usersStore.updateSecurityDraft({
    passwordMinLength: minLen.value,
    loginFailureLockoutCount: lockout.value,
  });

  try {
    const result = await usersStore.saveSecurityPolicy();
    syncSecurityInputsFromStore();
    pushToast(result.message, 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    if (isPersistenceConflictError(err)) {
      pushToast('安全策略存在版本冲突，当前输入已保留，请先刷新最新配置。', 'warning', 5000);
      return;
    }
    errorBanner.value = describeApiError(err, '保存全局安全策略失败');
    pushToast(errorBanner.value, 'error');
  }
}

onMounted(() => {
  void handleLoadAll();
});
</script>

<template>
  <div class="flex h-full flex-col gap-4 overflow-y-auto bg-bg p-4" data-testid="user-management-tab">
    <div
      v-if="errorBanner"
      class="flex items-start gap-2 rounded-lg border border-ng/30 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
      role="alert" data-testid="users-error-banner"
    >
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
      <span>{{ errorBanner }}</span>
    </div>

    <!-- 上半区：账号与角色管理 -->
    <section class="rounded-lg border border-border bg-surface p-4 cv-shadow-card">
      <div class="flex flex-wrap items-start justify-between gap-3">
        <div class="min-w-0 space-y-1">
          <div class="flex flex-wrap items-center gap-2">
            <Users class="size-4 shrink-0 text-action" />
            <h2 class="text-sm font-semibold text-fg">账号与角色管理</h2>
            <span class="rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-[11px] tabular-nums text-fg-muted" data-testid="users-count-badge">
              共 {{ usersStore.users.length }} 个账号
            </span>
          </div>
          <p class="text-xs text-fg-muted">
            管理系统操作人员账号、角色权限与启停状态；变更当前登录账号会立即吊销当前会话。
          </p>
        </div>

        <div class="flex flex-wrap items-center gap-2">
          <UiButton variant="secondary" size="sm" :disabled="usersStore.loading || usersStore.mutating || usersStore.savingSecurity" data-testid="btn-users-reload" @click="handleLoadAll()">
            <RefreshCw class="size-3.5" :class="usersStore.loading && 'animate-spin'" />
            <span>刷新</span>
          </UiButton>
          <UiButton
            variant="primary" size="sm" :disabled="!canCreateUsers || usersStore.mutating"
            :title="canCreateUsers ? '新建用户账号' : '当前账号缺少创建用户权限（users.create）'"
            data-testid="btn-users-create" @click="openDialog('create', null)"
          >
            <UserPlus class="size-3.5" />
            <span>新建用户</span>
          </UiButton>
        </div>
      </div>

      <div class="mt-4 overflow-x-auto rounded-md border border-border">
        <table class="w-full border-collapse text-left text-xs" data-testid="users-table">
          <thead>
            <tr class="border-b border-border bg-toolbar text-[11px] font-medium text-fg-muted">
              <th class="px-3 py-2">用户名</th>
              <th class="px-3 py-2">显示名称</th>
              <th class="px-3 py-2">角色</th>
              <th class="px-3 py-2">状态</th>
              <th class="px-3 py-2">最近登录</th>
              <th class="px-3 py-2 text-right">操作</th>
            </tr>
          </thead>
          <tbody class="divide-y divide-border/70">
            <tr v-if="usersStore.loading && usersStore.users.length === 0">
              <td colspan="6" class="px-3 py-8 text-center text-fg-subtle">
                <span class="inline-flex items-center gap-2"><Loader2 class="size-3.5 animate-spin" />正在加载用户列表...</span>
              </td>
            </tr>
            <tr v-else-if="usersStore.users.length === 0">
              <td colspan="6" class="px-3 py-8 text-center text-fg-subtle">暂无用户记录</td>
            </tr>
            <tr v-for="user in usersStore.users" :key="user.id" class="hover:bg-toolbar/50 transition-colors" :data-testid="`user-row-${user.username}`">
              <td class="px-3 py-2.5">
                <div class="flex items-center gap-2">
                  <span class="grid size-6 shrink-0 place-items-center rounded-full border text-[11px] font-semibold uppercase" :class="roleBadgeClass(user.role)">
                    {{ user.username.charAt(0) || '?' }}
                  </span>
                  <span class="font-medium text-fg">{{ user.username }}</span>
                  <span v-if="isCurrentAuthUser(user, auth.user)" class="rounded border border-info/30 bg-info-soft px-1.5 py-0.5 text-[10px] font-medium text-info-soft-fg" data-testid="user-current-badge">
                    当前账号
                  </span>
                </div>
              </td>
              <td class="px-3 py-2.5 text-fg-muted">{{ user.displayName }}</td>
              <td class="px-3 py-2.5">
                <span class="inline-flex rounded border px-1.5 py-0.5 text-[11px] font-medium" :class="roleBadgeClass(user.role)" :data-testid="`user-role-${user.username}`">
                  {{ getUserRoleLabel(user.role) }}
                </span>
              </td>
              <td class="px-3 py-2.5">
                <span
                  class="inline-flex items-center gap-1.5 rounded-full border px-2 py-0.5 text-[11px] font-medium"
                  :class="user.isActive ? 'border-ok/30 bg-ok-soft text-ok-soft-fg' : 'border-ng/30 bg-ng-soft text-ng-soft-fg'"
                  :data-testid="`user-status-${user.username}`"
                >
                  <span class="size-1.5 rounded-full" :class="user.isActive ? 'bg-ok' : 'bg-ng'" />
                  <span>{{ user.isActive ? '已启用' : '已停用' }}</span>
                </span>
              </td>
              <td class="px-3 py-2.5 font-mono text-[11px] tabular-nums text-fg-subtle">{{ formatLastLogin(user.lastLoginAt) }}</td>
              <td class="px-3 py-2.5">
                <div class="flex items-center justify-end gap-1">
                  <UiButton variant="ghost" size="xs" :disabled="!canUpdateUsers || usersStore.mutating" :title="canUpdateUsers ? '编辑用户' : '缺少编辑用户权限（users.update）'" :data-testid="`btn-edit-user-${user.username}`" @click="openDialog('edit', user)">
                    <Pencil class="size-3" /><span>编辑</span>
                  </UiButton>
                  <UiButton variant="ghost" size="xs" :disabled="!canResetPassword || usersStore.mutating" :title="canResetPassword ? '重置密码' : '缺少重置密码权限（users.reset-password）'" :data-testid="`btn-reset-pwd-${user.username}`" @click="openDialog('reset-password', user)">
                    <KeyRound class="size-3" /><span>重置密码</span>
                  </UiButton>
                  <UiButton variant="danger" size="xs" :disabled="!canDeleteUsers || usersStore.mutating" :title="canDeleteUsers ? '删除用户' : '缺少删除用户权限（users.delete）'" :data-testid="`btn-delete-user-${user.username}`" @click="openDialog('delete', user)">
                    <Trash2 class="size-3" /><span>删除</span>
                  </UiButton>
                </div>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </section>

    <!-- 下半区：全局安全策略 -->
    <section class="rounded-lg border border-border bg-surface p-4 cv-shadow-card" data-testid="security-policy-section">
      <div class="space-y-1">
        <div class="flex flex-wrap items-center gap-2">
          <Shield class="size-4 shrink-0 text-action" />
          <h3 class="text-sm font-semibold text-fg">全局安全策略</h3>
          <span class="rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-[11px] tabular-nums text-fg-muted" data-testid="security-revision-badge">
            rev #{{ usersStore.revision ?? '--' }}
          </span>
          <span v-if="hasSecurityChanges" class="rounded border border-warn/35 bg-warn-soft px-1.5 py-0.5 text-[11px] font-medium text-warn-soft-fg" data-testid="security-dirty-badge">
            未保存修改
          </span>
        </div>
        <p class="text-xs text-fg-muted">
          配置密码复杂度下限与登录失败锁定阈值，保存后立即应用于新建用户、重置密码与修改密码流程。
        </p>
      </div>

      <div v-if="isSecurityReadOnly" class="mt-3 flex items-start gap-2 rounded-md border border-info/30 bg-info-soft px-3 py-2 text-xs text-info-soft-fg" role="status" data-testid="security-readonly-banner">
        <Lock class="mt-0.5 size-3.5 shrink-0 text-info" />
        <span>当前账号缺少系统设置修改权限（settings.update），安全策略为只读状态。</span>
      </div>

      <div v-if="usersStore.conflictRevision !== null" class="mt-3 flex flex-wrap items-center justify-between gap-3 rounded-md border border-ng/35 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg" role="alert" data-testid="security-conflict-banner">
        <div class="flex items-start gap-2 min-w-0">
          <AlertTriangle class="mt-0.5 size-4 shrink-0 text-ng" />
          <div>
            <p class="font-semibold">安全策略版本冲突（服务端已更新至 rev #{{ usersStore.conflictRevision }}）</p>
            <p class="mt-0.5 opacity-90">您当前的未保存输入已保留，尚未覆盖服务端配置。点击「刷新最新配置」将同步服务端最新基线并仅保留您编辑过的字段，请复核后再保存。</p>
          </div>
        </div>
        <UiButton variant="danger" size="xs" :disabled="usersStore.loading || usersStore.savingSecurity || usersStore.mutating" data-testid="btn-security-refresh-latest" @click="handleLoadAll()">
          <RefreshCw class="size-3.5" :class="usersStore.loading && 'animate-spin'" />
          <span>刷新最新配置</span>
        </UiButton>
      </div>

      <div class="mt-4 grid grid-cols-1 gap-4 md:grid-cols-3">
        <div class="grid gap-1">
          <label for="security-password-min-length" class="text-xs font-medium text-fg-muted">
            密码最小长度（{{ MIN_PASSWORD_LENGTH }} - {{ MAX_PASSWORD_LENGTH }} 位）
          </label>
          <input
            id="security-password-min-length" type="text" inputmode="numeric"
            :value="passwordMinLengthInput" :disabled="isSecurityReadOnly || usersStore.savingSecurity"
            data-testid="security-password-min-length"
            :class="[NUM_INPUT_CLS, getFieldErrors('passwordMinLength').length ? 'border-ng' : 'border-border']"
            @input="handleSecurityInput('passwordMinLength', ($event.target as HTMLInputElement).value)"
          />
          <p class="text-[11px] leading-relaxed text-fg-subtle">
            允许范围 {{ MIN_PASSWORD_LENGTH }} - {{ MAX_PASSWORD_LENGTH }} 位；保存后立即同步到当前会话密码校验策略。
          </p>
          <p v-for="(msg, idx) in getFieldErrors('passwordMinLength')" :key="idx" class="text-[11px] text-ng-soft-fg" data-testid="security-password-min-length-error">{{ msg }}</p>
        </div>

        <div class="grid gap-1">
          <label for="security-lockout-count" class="text-xs font-medium text-fg-muted">
            登录失败锁定次数（{{ MIN_LOGIN_FAILURE_LOCKOUT_COUNT }} - {{ MAX_LOGIN_FAILURE_LOCKOUT_COUNT }} 次）
          </label>
          <input
            id="security-lockout-count" type="text" inputmode="numeric"
            :value="lockoutCountInput" :disabled="isSecurityReadOnly || usersStore.savingSecurity"
            data-testid="security-lockout-count"
            :class="[NUM_INPUT_CLS, getFieldErrors('loginFailureLockoutCount').length ? 'border-ng' : 'border-border']"
            @input="handleSecurityInput('loginFailureLockoutCount', ($event.target as HTMLInputElement).value)"
          />
          <p class="text-[11px] leading-relaxed text-fg-subtle">
            允许范围 {{ MIN_LOGIN_FAILURE_LOCKOUT_COUNT }} - {{ MAX_LOGIN_FAILURE_LOCKOUT_COUNT }} 次；连续输错达到上限后锁定账号 {{ LOGIN_LOCKOUT_DURATION_MINUTES }} 分钟。
          </p>
          <p v-for="(msg, idx) in getFieldErrors('loginFailureLockoutCount')" :key="idx" class="text-[11px] text-ng-soft-fg" data-testid="security-lockout-count-error">{{ msg }}</p>
        </div>

        <div class="grid gap-1">
          <div class="flex items-center justify-between gap-2">
            <label for="security-session-timeout" class="text-xs font-medium text-fg-muted">会话自动超时（分钟）</label>
            <span class="rounded border border-border bg-toolbar px-1.5 py-0.5 text-[10px] text-fg-subtle">桌面端不适用</span>
          </div>
          <input
            id="security-session-timeout" type="number" :value="usersStore.security.sessionTimeoutMinutes"
            disabled data-testid="security-session-timeout"
            class="h-8 rounded-md border border-border bg-toolbar px-2.5 font-mono text-xs tabular-nums text-fg-subtle opacity-70 cursor-not-allowed"
          />
          <p class="text-[11px] leading-relaxed text-fg-subtle">
            历史兼容只读项，桌面端不适用；会话在程序运行期间保持有效，保存时不会提交此字段。
          </p>
        </div>
      </div>

      <footer class="mt-4 flex flex-wrap items-center justify-between gap-3 border-t border-border/80 pt-3">
        <p class="text-[11px] text-fg-subtle">仅提交安全策略域（saveScope = users，乐观锁版本控制），不覆盖其他系统设置。</p>
        <div class="flex items-center gap-2">
          <UiButton variant="secondary" size="sm" :disabled="isSecurityReadOnly || !hasSecurityChanges || usersStore.savingSecurity" data-testid="btn-discard-security-policy" @click="handleDiscardSecurityChanges">
            <RotateCcw class="size-3.5" /><span>还原修改</span>
          </UiButton>
          <UiButton
            variant="primary" size="sm" :disabled="!canSaveSecurity"
            :title="isSecurityReadOnly ? '当前账号缺少系统设置修改权限（settings.update）' : '保存安全策略'"
            data-testid="btn-save-security-policy" @click="handleSaveSecurityPolicy"
          >
            <Loader2 v-if="usersStore.savingSecurity" class="size-3.5 animate-spin" />
            <Save v-else class="size-3.5" />
            <span>{{ usersStore.savingSecurity ? '保存中...' : '保存安全策略' }}</span>
          </UiButton>
        </div>
      </footer>
    </section>

    <UserEditorDialog
      v-model:open="dialogOpen" :mode="dialogMode" :user="dialogUser"
      :password-min-length="effectivePasswordMinLength" @completed="handleDialogCompleted"
    />
  </div>
</template>
