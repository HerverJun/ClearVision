<script setup lang="ts">
import { ref, computed, watch, onMounted, onBeforeUnmount, provide } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { m } from 'motion-v';
import { SPRING_SNAPPY } from '@/lib/motion';
import {
  Sun,
  Moon,
  FolderKanban,
  Workflow,
  Play,
  History,
  Server,
  Bot,
  Settings,
  User,
  Eye,
  Search,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useGeneralSettingsStore } from '@/stores/generalSettings';
import { useWorkspaceStore } from '@/stores/workspace';
import { STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import { getCurrentTheme, toggleStudioTheme } from '@/lib/theme';
import AccountMenu from '@/components/shell/AccountMenu.vue';
import CommandPalette from '@/components/shell/CommandPalette.vue';
import ClearVisionLogo from '@/components/ui/ClearVisionLogo.vue';
import UiBadge from '@/components/ui/UiBadge.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();
const generalStore = useGeneralSettingsStore();
const workspace = useWorkspaceStore();

const topbarActionsReady = ref(false);
provide(STUDIO_TOPBAR_READY_KEY, topbarActionsReady);

const theme = ref<'dark' | 'light'>(getCurrentTheme());
const commandPaletteOpen = ref(false);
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
    ? 'border-transparent text-action-soft-fg font-semibold'
    : 'border-transparent text-fg-muted hover:bg-surface-2 hover:text-fg';
}

function handleThemeChanged(): void {
  theme.value = getCurrentTheme();
}

function handleGlobalKeydown(event: KeyboardEvent): void {
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') {
    event.preventDefault();
    commandPaletteOpen.value = !commandPaletteOpen.value;
  }
}

watch(
  () => auth.isAuthenticated,
  (authed) => {
    if (authed && !generalStore.loaded && !generalStore.loading) {
      void generalStore.hydrateFromShell().catch(() => {});
    }
  },
  { immediate: true }
);

onMounted(() => {
  topbarActionsReady.value = true;
  theme.value = getCurrentTheme();
  window.addEventListener('cv:theme-changed', handleThemeChanged);
  window.addEventListener('keydown', handleGlobalKeydown);
});

onBeforeUnmount(() => {
  window.removeEventListener('cv:theme-changed', handleThemeChanged);
  window.removeEventListener('keydown', handleGlobalKeydown);
});

function handleToggleTheme(): void {
  theme.value = toggleStudioTheme();
}
</script>

<template>
  <div class="flex h-full w-full flex-col bg-bg text-fg overflow-clip">
    <!-- Single 56px ClearVision Quiet Precision Top Bar -->
    <header
      class="flex h-14 shrink-0 items-center justify-between gap-2 xl:gap-2.5 border-b border-border bg-surface px-3 xl:px-4"
    >
      <div class="flex items-center gap-1.5 xl:gap-2 2xl:gap-3 min-w-0 flex-1 overflow-hidden">
        <!-- Brand -->
        <div class="flex items-center gap-1.5 xl:gap-2 select-none shrink-0">
          <ClearVisionLogo class="size-5.5 shrink-0" />
          <span class="max-w-32 xl:max-w-44 2xl:max-w-60 truncate text-[14px] xl:text-[15px] font-semibold tracking-tight text-fg" data-testid="shell-brand-title">{{ brandTitle }}</span>
          <UiBadge tone="action" class="hidden min-[1720px]:inline-flex font-semibold">Studio</UiBadge>
        </div>

        <!-- Primary Nav (Cinnabar outlined active sliding pill, zero dead routes) -->
        <nav class="flex flex-nowrap items-center gap-0.5 2xl:gap-1 shrink-0" aria-label="主导航">
          <button
            type="button"
            class="relative inline-flex h-9 shrink-0 items-center gap-1 2xl:gap-1.5 whitespace-nowrap rounded-md border px-1.5 xl:px-2 2xl:px-2.5 text-[13px] 2xl:text-sm font-medium transition-colors duration-100 cursor-pointer"
            :class="navButtonClass(isProjectsActive)"
            @click="router.push({ name: 'projects' })"
          >
            <m.span
              v-if="isProjectsActive"
              layout-id="shell-nav-pill"
              :transition="SPRING_SNAPPY"
              aria-hidden="true"
              data-testid="nav-active-pill"
              class="pointer-events-none absolute -inset-px rounded-md border border-action/65 bg-action-soft"
            />
            <FolderKanban class="relative z-10 size-4 shrink-0" />
            <span class="relative z-10">工程</span>
          </button>

          <button
            type="button"
            class="relative inline-flex h-9 shrink-0 items-center gap-1 2xl:gap-1.5 whitespace-nowrap rounded-md border px-1.5 xl:px-2 2xl:px-2.5 text-[13px] 2xl:text-sm font-medium transition-colors duration-100 cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
            :disabled="!workspace.currentProject"
            :title="workspace.currentProject ? `打开流程工作台：${workspace.currentProject.name}` : '请先在工程列表中打开工程'"
            :class="navButtonClass(isWorkspaceActive)"
            @click="workspace.currentProject && router.push({ name: 'workspace', params: { id: workspace.currentProject.id } })"
          >
            <m.span
              v-if="isWorkspaceActive"
              layout-id="shell-nav-pill"
              :transition="SPRING_SNAPPY"
              aria-hidden="true"
              data-testid="nav-active-pill"
              class="pointer-events-none absolute -inset-px rounded-md border border-action/65 bg-action-soft"
            />
            <Workflow class="relative z-10 size-4 shrink-0" />
            <span class="relative z-10">流程</span>
          </button>

          <button
            v-for="item in trailingNavItems"
            :key="item.name"
            type="button"
            class="relative inline-flex h-9 shrink-0 items-center gap-1 2xl:gap-1.5 whitespace-nowrap rounded-md border px-1.5 xl:px-2 2xl:px-2.5 text-[13px] 2xl:text-sm font-medium transition-colors duration-100 cursor-pointer"
            :class="navButtonClass(route.name === item.name)"
            :data-testid="item.testId"
            @click="router.push({ name: item.name })"
          >
            <m.span
              v-if="route.name === item.name"
              layout-id="shell-nav-pill"
              :transition="SPRING_SNAPPY"
              aria-hidden="true"
              data-testid="nav-active-pill"
              class="pointer-events-none absolute -inset-px rounded-md border border-action/65 bg-action-soft"
            />
            <component :is="item.icon" class="relative z-10 size-4 shrink-0" />
            <span class="relative z-10">{{ item.label }}</span>
          </button>
        </nav>

        <div
          v-if="isWorkspaceActive && workspace.currentProject"
          class="hidden min-[1440px]:flex items-center gap-2 min-w-0 max-w-[160px] min-[1680px]:max-w-[220px] border-l border-border pl-3"
          data-testid="topbar-project-context"
        >
          <span
            class="size-2 shrink-0 rounded-full"
            :class="workspace.dirty ? 'bg-warn' : 'bg-ok'"
            :title="workspace.dirty ? '当前工程有未保存修改' : '当前工程已同步'"
          />
          <span
            class="truncate text-[13px] font-medium text-fg"
            :title="workspace.currentProject.name"
          >
            {{ workspace.currentProject.name }}
          </span>
        </div>
      </div>

      <!-- Right: Workspace Teleport Action Slot + Global Utility Controls -->
      <div class="flex items-center gap-1.5 xl:gap-2 min-w-0 shrink-0">
        <!-- Stable Teleport Anchor for Active Route Actions (e.g. Workspace Save / Preview / Reload / Fit) -->
        <div
          id="studio-topbar-actions"
          data-testid="studio-topbar-actions"
          class="flex items-center gap-1 xl:gap-1.5 min-w-0 shrink-0"
        />

        <span class="h-4 w-px bg-border shrink-0" aria-hidden="true" />

        <UiTooltip content="全局命令与算子快搜" shortcut="Ctrl+K">
          <button
            type="button"
            aria-label="全局命令与算子快搜"
            title="全局命令与算子快搜（Ctrl+K）"
            class="inline-flex h-8.5 items-center gap-1.5 rounded-md border border-border bg-toolbar px-2 xl:px-2.5 text-xs text-fg-muted hover:border-border-strong hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer shrink-0"
            data-testid="btn-command-palette"
            @click="commandPaletteOpen = true"
          >
            <Search class="size-3.5 shrink-0" />
            <span class="hidden min-[1680px]:inline">快速跳转</span>
            <kbd class="hidden min-[1760px]:inline rounded border border-border bg-surface px-1 py-0.25 font-mono text-xs text-fg-subtle">Ctrl+K</kbd>
          </button>
        </UiTooltip>

        <button
          type="button"
          :title="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
          :aria-label="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
          class="inline-flex size-8.5 items-center justify-center rounded-md border border-transparent text-fg-muted hover:border-border hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer shrink-0"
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

    <!-- 30px Precision Status Footer -->
    <footer
      class="flex h-[30px] shrink-0 items-center justify-between gap-3 border-t border-border bg-surface px-4 text-xs text-fg-muted"
    >
      <div class="flex items-center gap-2.5 min-w-0">
        <span class="inline-flex items-center gap-1.5 text-fg">
          <User class="size-3.5 text-fg-subtle" />
          <span class="max-w-36 truncate font-medium">
            {{ auth.user?.displayName || auth.user?.username || '--' }}
          </span>
          <span class="text-xs text-fg-subtle">({{ auth.roleLabel }})</span>
        </span>
        <span class="h-3.5 w-px bg-border" aria-hidden="true" />
        <span
          v-if="auth.isReadOnlyRole"
          class="inline-flex items-center gap-1 text-info-soft-fg font-medium"
          data-testid="footer-readonly-badge"
        >
          <Eye class="size-3.5" />
          只读模式
        </span>
        <span v-else-if="workspace.dirty" class="inline-flex items-center gap-1.5 text-warn-soft-fg font-medium">
          <span class="size-2 rounded-full bg-warn" />
          有未保存修改
        </span>
        <span v-else-if="workspace.currentProject" class="inline-flex items-center gap-1.5 text-ok-soft-fg">
          <span class="size-2 rounded-full bg-ok" />
          就绪
        </span>
        <span v-else class="text-fg-subtle">就绪</span>
      </div>

      <div class="flex items-center gap-2.5 min-w-0 shrink-0 tabular-nums">
        <span class="hidden sm:inline text-fg-subtle">ClearVision</span>
        <span v-if="workspace.currentProject" class="h-3.5 w-px bg-border hidden sm:inline" aria-hidden="true" />
        <span
          v-if="workspace.currentProject"
          class="max-w-64 truncate font-medium text-fg"
          data-testid="footer-project-name"
        >
          {{ workspace.currentProject.name }}
        </span>
        <UiBadge
          v-if="workspace.persistenceRevision !== null"
          mono
          data-testid="workspace-revision-badge"
        >
          rev #{{ workspace.persistenceRevision }}
        </UiBadge>
      </div>
    </footer>

    <CommandPalette v-model:open="commandPaletteOpen" @toggle-theme="handleToggleTheme" />
  </div>
</template>
