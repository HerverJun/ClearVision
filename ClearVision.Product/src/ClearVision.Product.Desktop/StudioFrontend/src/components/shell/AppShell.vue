<script setup lang="ts">
import { ref, computed, onMounted, onBeforeUnmount, provide } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import {
  DialogRoot,
  DialogPortal,
  DialogOverlay,
  DialogContent,
  DialogTitle,
  DialogDescription,
} from 'reka-ui';
import {
  Sun,
  Moon,
  ArrowLeftRight,
  FolderKanban,
  Workflow,
  Play,
  History,
  Server,
  Bot,
  Settings,
  User,
  Eye,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useGeneralSettingsStore } from '@/stores/generalSettings';
import { useWorkspaceStore } from '@/stores/workspace';
import { Capabilities } from '@/lib/permissions';
import { STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import { getCurrentTheme, toggleStudioTheme } from '@/lib/theme';
import AccountMenu from '@/components/shell/AccountMenu.vue';
import UiButton from '@/components/ui/UiButton.vue';

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();
const generalStore = useGeneralSettingsStore();
const workspace = useWorkspaceStore();

const topbarActionsReady = ref(false);
provide(STUDIO_TOPBAR_READY_KEY, topbarActionsReady);

const theme = ref<'dark' | 'light'>(getCurrentTheme());
const legacySwitchConfirmOpen = ref(false);
const brandTitle = computed(() =>
  generalStore.loaded && generalStore.config.softwareTitle ? generalStore.config.softwareTitle : 'ClearVision'
);

const isWorkspaceActive = computed(() => route.name === 'workspace');
const isProjectsActive = computed(() => route.name === 'projects');

const trailingNavItems = [
  { name: 'inspection', label: '检测', icon: Play, testId: 'nav-inspection' },
  { name: 'results', label: '追溯', icon: History, testId: 'nav-results' },
  { name: 'stations', label: '监控', icon: Server, testId: 'nav-stations' },
  { name: 'ai', label: 'AI', icon: Bot, testId: 'nav-ai' },
  { name: 'settings', label: '设置', icon: Settings, testId: 'nav-settings' },
] as const;

function navButtonClass(active: boolean): string {
  return active
    ? 'border-action/65 bg-action-soft text-action-soft-fg font-semibold'
    : 'border-transparent text-fg-muted hover:bg-surface-2 hover:text-fg';
}

function handleThemeChanged(): void {
  theme.value = getCurrentTheme();
}

onMounted(() => {
  topbarActionsReady.value = true;
  theme.value = getCurrentTheme();
  window.addEventListener('cv:theme-changed', handleThemeChanged);
});

onBeforeUnmount(() => {
  window.removeEventListener('cv:theme-changed', handleThemeChanged);
});

function handleToggleTheme(): void {
  const next = toggleStudioTheme();
  theme.value = next;
  void generalStore.syncThemeFromShell(next, auth.hasCapability(Capabilities.SETTINGS_UPDATE));
}

function proceedSwitchLegacy(): void {
  legacySwitchConfirmOpen.value = false;
  window.location.assign('/index.html');
}

function requestSwitchToLegacyFrontend(): void {
  if (workspace.dirty && auth.canEditProject) {
    legacySwitchConfirmOpen.value = true;
    return;
  }
  proceedSwitchLegacy();
}
</script>

<template>
  <div class="flex h-full w-full flex-col bg-bg text-fg overflow-hidden">
    <!-- Single 52px ClearVision Quiet Precision Top Bar -->
    <header
      class="flex h-[52px] shrink-0 items-center justify-between gap-2 border-b border-border bg-surface px-3.5"
    >
      <div class="flex items-center gap-2.5 min-w-0 shrink-0">
        <!-- Brand -->
        <div class="flex items-center gap-2 select-none shrink-0">
          <span class="max-w-44 truncate text-[15px] font-bold tracking-tight text-fg" data-testid="shell-brand-title">{{ brandTitle }}</span>
          <span
            class="hidden lg:inline-flex items-center rounded border border-action/25 bg-action-soft px-1.5 py-0.5 text-[10px] font-semibold text-action-soft-fg"
          >
            Studio
          </span>
        </div>

        <!-- Primary Nav (Cinnabar outlined active pill, zero dead routes) -->
        <nav class="flex flex-nowrap items-center gap-1 shrink-0" aria-label="主导航">
          <button
            type="button"
            class="inline-flex h-8 shrink-0 items-center gap-1 whitespace-nowrap rounded-md border px-2 text-xs font-medium transition-colors duration-100 cursor-pointer"
            :class="navButtonClass(isProjectsActive)"
            @click="router.push({ name: 'projects' })"
          >
            <FolderKanban class="size-3.5 shrink-0" />
            <span>工程</span>
          </button>

          <button
            type="button"
            class="inline-flex h-8 shrink-0 items-center gap-1 whitespace-nowrap rounded-md border px-2 text-xs font-medium transition-colors duration-100 cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
            :disabled="!workspace.currentProject"
            :title="workspace.currentProject ? `打开流程工作台：${workspace.currentProject.name}` : '请先在工程列表中打开工程'"
            :class="navButtonClass(isWorkspaceActive)"
            @click="workspace.currentProject && router.push({ name: 'workspace', params: { id: workspace.currentProject.id } })"
          >
            <Workflow class="size-3.5 shrink-0" />
            <span>流程</span>
          </button>

          <button
            v-for="item in trailingNavItems"
            :key="item.name"
            type="button"
            class="inline-flex h-8 shrink-0 items-center gap-1 whitespace-nowrap rounded-md border px-2 text-xs font-medium transition-colors duration-100 cursor-pointer"
            :class="navButtonClass(route.name === item.name)"
            :data-testid="item.testId"
            @click="router.push({ name: item.name })"
          >
            <component :is="item.icon" class="size-3.5 shrink-0" />
            <span>{{ item.label }}</span>
          </button>
        </nav>
      </div>

      <!-- Right: Workspace Teleport Action Slot + Global Utility Controls -->
      <div class="flex items-center gap-2 min-w-0 shrink-0">
        <!-- Stable Teleport Anchor for Active Route Actions (e.g. Workspace Save / Preview / Reload / Fit) -->
        <div
          id="studio-topbar-actions"
          data-testid="studio-topbar-actions"
          class="flex items-center gap-1 min-w-0 shrink-0"
        />

        <span class="h-4 w-px bg-border shrink-0" aria-hidden="true" />

        <UiButton
          variant="secondary"
          size="xs"
          title="切回旧版正式前端 (/index.html)"
          data-testid="btn-switch-legacy"
          @click="requestSwitchToLegacyFrontend"
        >
          <ArrowLeftRight class="size-3.5 shrink-0" />
          <span class="hidden md:inline">旧入口</span>
        </UiButton>

        <button
          type="button"
          class="inline-flex size-7 items-center justify-center rounded-md border border-transparent text-fg-muted hover:border-border hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer shrink-0"
          :title="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
          data-testid="btn-toggle-theme"
          @click="handleToggleTheme"
        >
          <Sun v-if="theme === 'dark'" class="size-4" />
          <Moon v-else class="size-4" />
        </button>

        <AccountMenu />
      </div>
    </header>

    <main class="flex-1 min-h-0 overflow-hidden">
      <slot />
    </main>

    <!-- 26px Precision Status Footer (aligned with legacy footer height & layout) -->
    <footer
      class="flex h-[26px] shrink-0 items-center justify-between gap-3 border-t border-border bg-surface px-3 text-[11px] text-fg-muted"
    >
      <div class="flex items-center gap-2.5 min-w-0">
        <span class="inline-flex items-center gap-1 text-fg">
          <User class="size-3 text-fg-subtle" />
          <span class="max-w-28 truncate font-medium">
            {{ auth.user?.displayName || auth.user?.username || '--' }}
          </span>
          <span class="text-[10px] text-fg-subtle">({{ auth.roleLabel }})</span>
        </span>
        <span class="h-3 w-px bg-border" aria-hidden="true" />
        <span
          v-if="auth.isReadOnlyRole"
          class="inline-flex items-center gap-1 text-info-soft-fg font-medium"
          data-testid="footer-readonly-badge"
        >
          <Eye class="size-3" />
          只读模式
        </span>
        <span v-else-if="workspace.dirty" class="inline-flex items-center gap-1 text-warn-soft-fg font-medium">
          <span class="size-1.5 rounded-full bg-warn" />
          有未保存修改
        </span>
        <span v-else-if="workspace.currentProject" class="inline-flex items-center gap-1 text-ok-soft-fg">
          <span class="size-1.5 rounded-full bg-ok" />
          就绪
        </span>
        <span v-else class="text-fg-subtle">就绪</span>
      </div>

      <div class="flex items-center gap-2.5 min-w-0 shrink-0 tabular-nums">
        <span class="hidden sm:inline text-fg-subtle">ClearVision</span>
        <span v-if="workspace.currentProject" class="h-3 w-px bg-border hidden sm:inline" aria-hidden="true" />
        <span
          v-if="workspace.currentProject"
          class="max-w-48 truncate font-medium text-fg"
          data-testid="footer-project-name"
        >
          {{ workspace.currentProject.name }}
        </span>
        <span
          v-if="workspace.persistenceRevision !== null"
          class="rounded border border-border bg-toolbar px-1.5 py-0.25 font-mono text-[10px] text-fg-muted"
          data-testid="workspace-revision-badge"
        >
          rev #{{ workspace.persistenceRevision }}
        </span>
      </div>
    </footer>

    <!-- Unsaved Work Confirmation Before Switching Back to Legacy Frontend -->
    <DialogRoot v-model:open="legacySwitchConfirmOpen">
      <DialogPortal>
        <DialogOverlay class="fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
        <DialogContent
          class="fixed top-1/2 left-1/2 z-[160] w-[min(400px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[10px] border border-border bg-surface p-5 cv-shadow-float focus:outline-none"
          data-testid="legacy-switch-dirty-confirm-dialog"
        >
          <DialogTitle class="text-sm font-semibold text-fg">当前工程有未保存修改</DialogTitle>
          <DialogDescription class="mt-2 text-xs leading-relaxed text-fg-muted">
            切回旧入口会离开当前工作台，尚未保存的修改将会丢失。确定要直接切换吗？
          </DialogDescription>
          <div class="mt-5 flex items-center justify-end gap-2">
            <UiButton
              variant="secondary"
              size="sm"
              data-testid="legacy-switch-cancel"
              @click="legacySwitchConfirmOpen = false"
            >
              留在工作台
            </UiButton>
            <UiButton
              variant="danger"
              size="sm"
              data-testid="legacy-switch-proceed"
              @click="proceedSwitchLegacy"
            >
              放弃修改并切换
            </UiButton>
          </div>
        </DialogContent>
      </DialogPortal>
    </DialogRoot>
  </div>
</template>
