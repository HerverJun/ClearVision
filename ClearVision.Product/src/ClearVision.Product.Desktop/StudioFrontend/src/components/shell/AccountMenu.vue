<script setup lang="ts">
import { computed, ref } from 'vue';
import { useRouter } from 'vue-router';
import {
  DropdownMenuRoot,
  DropdownMenuTrigger,
  DropdownMenuPortal,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DialogRoot,
  DialogPortal,
  DialogOverlay,
  DialogContent,
  DialogTitle,
  DialogDescription,
} from 'reka-ui';
import { ChevronDown, ChevronsUpDown, KeyRound, LogOut, Shield, ShieldCheck, User, Eye } from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useWorkspaceStore } from '@/stores/workspace';
import ChangePasswordDialog from '@/components/shell/ChangePasswordDialog.vue';
import UiButton from '@/components/ui/UiButton.vue';

withDefaults(
  defineProps<{
    variant?: 'topbar' | 'sidebar' | 'sidebar-compact';
  }>(),
  {
    variant: 'topbar',
  }
);

const router = useRouter();
const auth = useAuthStore();
const workspace = useWorkspaceStore();

const changePasswordOpen = ref(false);
const logoutConfirmOpen = ref(false);
const loggingOut = ref(false);

const displayLabel = computed(() => auth.user?.displayName || auth.user?.username || '--');
const avatarInitial = computed(() => {
  const raw = displayLabel.value.trim();
  return raw ? raw.charAt(0).toUpperCase() : 'U';
});
const permissionSummary = computed(() => {
  if (auth.isAdmin) return '管理员权限（工程编辑、调试与系统管理）';
  if (auth.canEditProject) return '工程编辑与节点预览权限';
  return '只读浏览模式（不可编辑或保存工程）';
});

async function executeLogout(): Promise<void> {
  loggingOut.value = true;
  try {
    await auth.logout();
    logoutConfirmOpen.value = false;
    await router.replace({ name: 'login' });
  } finally {
    loggingOut.value = false;
  }
}

function requestLogout(): void {
  if (workspace.dirty && auth.canEditProject) {
    logoutConfirmOpen.value = true;
    return;
  }
  void executeLogout();
}
</script>

<template>
  <DropdownMenuRoot>
    <DropdownMenuTrigger as-child>
      <button
        v-if="variant === 'sidebar'"
        type="button"
        class="flex w-full items-center gap-2.5 rounded-xl px-2 py-2 text-left text-fg transition-colors hover:bg-surface-hover/80 cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/30"
        :title="`${displayLabel}（${auth.roleLabel}）`"
        data-testid="account-menu-trigger"
      >
        <span
          class="grid size-8 shrink-0 place-items-center rounded-full text-xs font-semibold"
          :class="
            auth.isReadOnlyRole
              ? 'bg-info-soft text-info-soft-fg'
              : 'bg-action-soft text-action-soft-fg'
          "
        >
          {{ avatarInitial }}
        </span>
        <span class="min-w-0 flex-1">
          <span class="block truncate text-[12.5px] font-semibold leading-tight text-fg">{{ displayLabel }}</span>
          <span
            class="mt-0.5 block truncate text-[11px] leading-tight text-fg-subtle"
            data-testid="account-role-badge"
          >
            {{ auth.roleLabel }}
          </span>
        </span>
        <ChevronsUpDown class="size-3.5 shrink-0 text-fg-subtle" />
      </button>

      <button
        v-else-if="variant === 'sidebar-compact'"
        type="button"
        class="mx-auto grid size-9 place-items-center rounded-full text-xs font-semibold transition-colors hover:ring-2 hover:ring-action/30 cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/35"
        :class="
          auth.isReadOnlyRole
            ? 'bg-info-soft text-info-soft-fg'
            : 'bg-action-soft text-action-soft-fg'
        "
        :title="`${displayLabel}（${auth.roleLabel}）`"
        data-testid="account-menu-trigger"
      >
        <span>{{ avatarInitial }}</span>
        <span class="sr-only" data-testid="account-role-badge">{{ auth.roleLabel }}</span>
      </button>

      <button
        v-else
        type="button"
        class="inline-flex h-[30px] max-w-[136px] xl:max-w-[210px] items-center gap-1.5 rounded-md border border-border bg-surface/85 px-2 text-[12.5px] text-fg hover:border-border-strong hover:bg-surface transition-colors cursor-pointer shrink-0 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/25"
        :title="`${displayLabel}（${auth.roleLabel}）`"
        data-testid="account-menu-trigger"
      >
        <User class="size-3.5 shrink-0 text-fg-muted" />
        <span class="hidden min-[1280px]:inline max-w-24 truncate font-medium">{{ displayLabel }}</span>
        <span
          class="hidden min-[1560px]:inline-flex shrink-0 items-center rounded border px-1.5 py-0.25 text-[11px] font-medium leading-tight"
          :class="
            auth.isReadOnlyRole
              ? 'border-info/30 bg-info-soft text-info-soft-fg'
              : 'border-action/25 bg-action-soft text-action-soft-fg'
          "
          data-testid="account-role-badge"
        >
          {{ auth.roleLabel }}
        </span>
        <ChevronDown class="size-3.5 shrink-0 text-fg-subtle" />
      </button>
    </DropdownMenuTrigger>

    <DropdownMenuPortal>
      <DropdownMenuContent
        :side="variant === 'topbar' ? 'bottom' : 'right'"
        :align="variant === 'topbar' ? 'end' : 'end'"
        :side-offset="8"
        class="cv-popover-anim cv-glass-popover z-[var(--cv-z-popover)] w-72 overflow-hidden rounded-[var(--cv-radius-panel)] border border-border-strong/75 p-1.5"
        data-testid="account-menu-content"
      >
        <!-- Account & Role Summary -->
        <div class="rounded-[10px] bg-toolbar px-3 py-2.5">
          <div class="flex items-center justify-between gap-2">
            <span class="truncate text-sm font-semibold text-fg" data-testid="account-menu-username">
              {{ displayLabel }}
            </span>
            <span
              class="inline-flex shrink-0 items-center gap-1 rounded-full border border-transparent px-2 py-0.5 text-[11.5px] font-semibold"
              :class="
                auth.isAdmin
                  ? 'bg-action-soft text-action-soft-fg'
                  : auth.canEditProject
                    ? 'bg-ok-soft text-ok-soft-fg'
                    : 'bg-info-soft text-info-soft-fg'
              "
              data-testid="account-menu-role"
            >
              <ShieldCheck v-if="auth.isAdmin" class="size-3.5" />
              <Shield v-else-if="auth.canEditProject" class="size-3.5" />
              <Eye v-else class="size-3.5" />
              <span>{{ auth.roleLabel }}</span>
            </span>
          </div>
          <div class="mt-0.5 font-mono text-xs text-fg-subtle truncate">
            @{{ auth.user?.username || '--' }}
          </div>
          <p class="mt-1.5 text-xs leading-snug text-fg-muted" data-testid="account-menu-permission-summary">
            {{ permissionSummary }}
          </p>
        </div>

        <DropdownMenuSeparator class="my-1.5 h-px bg-[var(--cv-hairline)]" />

        <DropdownMenuItem
          class="flex h-9 cursor-pointer select-none items-center gap-2 rounded-[8px] px-2.5 text-[13px] text-fg outline-none data-[highlighted]:bg-surface-2"
          data-testid="account-menu-change-password"
          @select="changePasswordOpen = true"
        >
          <KeyRound class="size-4 text-fg-muted" />
          <span>修改密码</span>
        </DropdownMenuItem>

        <DropdownMenuSeparator class="my-1.5 h-px bg-[var(--cv-hairline)]" />

        <DropdownMenuItem
          class="flex h-9 cursor-pointer select-none items-center gap-2 rounded-[8px] px-2.5 text-[13px] text-ng-soft-fg outline-none data-[highlighted]:bg-ng-soft"
          data-testid="account-menu-logout"
          @select="requestLogout"
        >
          <LogOut class="size-4 text-ng" />
          <span>退出登录</span>
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenuPortal>
  </DropdownMenuRoot>

  <!-- Change Password Dialog -->
  <ChangePasswordDialog v-model:open="changePasswordOpen" />

  <!-- Unsaved Work Confirmation Before Logout -->
  <DialogRoot v-model:open="logoutConfirmOpen">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
      <DialogContent
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] w-[min(440px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[var(--cv-radius-sheet)] border p-6 focus:outline-none"
        data-testid="logout-dirty-confirm-dialog"
      >
        <DialogTitle class="text-base font-semibold text-fg">当前工程有未保存修改</DialogTitle>
        <DialogDescription class="mt-2 text-[13px] leading-relaxed text-fg-muted">
          退出登录会立即清理本地工作台状态，尚未保存的流程与参数修改将会丢失。确定要退出登录吗？
        </DialogDescription>
        <div class="mt-5 flex items-center justify-end gap-2">
          <UiButton
            variant="secondary"
            size="sm"
            :disabled="loggingOut"
            data-testid="logout-confirm-cancel"
            @click="logoutConfirmOpen = false"
          >
            留在工作台
          </UiButton>
          <UiButton
            variant="danger"
            size="sm"
            :disabled="loggingOut"
            data-testid="logout-confirm-proceed"
            @click="executeLogout"
          >
            {{ loggingOut ? '退出中...' : '放弃修改并退出' }}
          </UiButton>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
