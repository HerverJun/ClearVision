<script setup lang="ts">
import { ref, computed, watch, onMounted, onBeforeUnmount, provide } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { m } from 'motion-v';
import {
  DropdownMenuRoot,
  DropdownMenuTrigger,
  DropdownMenuPortal,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
} from 'reka-ui';
import { SPRING_SNAPPY } from '@/lib/motion';
import {
  Sun,
  Moon,
  FolderKanban,
  Workflow,
  Play,
  History,
  Server,
  Layers,
  Bot,
  Settings,
  User,
  Eye,
  Search,
  ChevronDown,
  RefreshCw,
  Trash2,
  Terminal,
  Command,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useGeneralSettingsStore } from '@/stores/generalSettings';
import { useInspectionStore } from '@/stores/inspection';
import { useWorkspaceStore } from '@/stores/workspace';
import { STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import { getCurrentTheme, toggleStudioTheme } from '@/lib/theme';
import { useDesktopWindow } from '@/lib/desktopWindow';
import { pushToast } from '@/lib/toast';
import AccountMenu from '@/components/shell/AccountMenu.vue';
import CommandPalette from '@/components/shell/CommandPalette.vue';
import DesktopWindowControls from '@/components/shell/DesktopWindowControls.vue';
import ClearVisionLogo from '@/components/ui/ClearVisionLogo.vue';
import UiBadge from '@/components/ui/UiBadge.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();
const generalStore = useGeneralSettingsStore();
const inspectionStore = useInspectionStore();
const workspace = useWorkspaceStore();
const {
  state: desktop,
  invokeAppAction,
  onDragMouseDown,
  onDragDblClick,
  onDragContextMenu,
} = useDesktopWindow();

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
  { name: 'unsupervised', label: '模型', icon: Layers, testId: 'nav-unsupervised' },
  { name: 'ai', label: 'AI', icon: Bot, testId: 'nav-ai' },
  { name: 'settings', label: '设置', icon: Settings, testId: 'nav-settings' },
] as const;

function navButtonClass(active: boolean): string {
  return active
    ? 'border-transparent text-action-soft-fg font-semibold'
    : 'border-transparent text-fg-muted hover:bg-surface-hover/80 hover:text-fg';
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

function handleDesktopForceReload(): void {
  if (invokeAppAction('forceReload')) {
    pushToast('正在清除缓存并刷新界面...', 'info', 2000);
  }
}

function handleDesktopClearCache(): void {
  if (invokeAppAction('clearCache')) {
    pushToast('已请求清除 WebView2 磁盘缓存', 'success', 2200);
  }
}

function handleDesktopOpenDevTools(): void {
  invokeAppAction('openDevTools');
}
</script>

<template>
  <div class="flex h-full w-full flex-col bg-bg text-fg overflow-clip">
    <!-- Unified 42px Frameless Desktop Title & Primary Navigation Chrome -->
    <header
      class="flex h-[42px] shrink-0 items-center justify-between border-b border-chrome-border bg-chrome pl-3 select-none transition-opacity duration-150"
      :class="[
        desktop.isDesktopHost ? 'cv-window-drag pr-0' : 'pr-3',
        desktop.isDesktopHost && !desktop.isActive && 'text-fg-muted',
      ]"
      data-testid="studio-titlebar"
      @mousedown="onDragMouseDown"
      @dblclick="onDragDblClick"
      @contextmenu="onDragContextMenu"
    >
      <!-- Left: Brand Identity + Optional Desktop System Menu + Primary Navigation -->
      <div
        class="cv-window-no-drag flex h-full items-center gap-2 min-w-0 shrink-0 transition-opacity duration-150"
        :class="desktop.isDesktopHost && !desktop.isActive && 'opacity-70'"
      >
        <div class="flex items-center gap-1.5 shrink-0">
          <ClearVisionLogo class="size-[19px] shrink-0" />
          <span
            class="max-w-36 lg:max-w-52 truncate text-[13.5px] font-semibold tracking-tight text-fg"
            data-testid="shell-brand-title"
          >
            {{ brandTitle }}
          </span>

          <!-- Subtle Desktop App Utilities Menu (replaces legacy WinForms MenuStrip) -->
          <DropdownMenuRoot v-if="desktop.isDesktopHost">
            <DropdownMenuTrigger as-child>
              <button
                type="button"
                class="inline-flex size-6 items-center justify-center rounded text-fg-subtle hover:bg-surface-hover hover:text-fg transition-colors cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/30"
                title="应用与窗口工具"
                aria-label="应用与窗口工具"
                data-testid="btn-desktop-app-menu"
              >
                <ChevronDown class="size-3.5" />
              </button>
            </DropdownMenuTrigger>
            <DropdownMenuPortal>
              <DropdownMenuContent
                align="start"
                :side-offset="6"
                class="cv-popover-anim cv-glass-popover cv-window-no-drag z-[170] w-56 overflow-hidden rounded-lg border border-border p-1.5"
                data-testid="desktop-app-menu-content"
              >
                <DropdownMenuItem
                  class="flex h-8.5 cursor-pointer select-none items-center justify-between gap-2 rounded-md px-2.5 text-[12.5px] text-fg outline-none data-[highlighted]:bg-surface-2"
                  data-testid="app-menu-command-palette"
                  @select="commandPaletteOpen = true"
                >
                  <span class="inline-flex items-center gap-2">
                    <Command class="size-3.5 text-fg-muted" />
                    <span>命令面板与快搜</span>
                  </span>
                  <kbd class="rounded border border-border bg-toolbar px-1 py-0.25 font-mono text-[11px] text-fg-subtle">Ctrl+K</kbd>
                </DropdownMenuItem>

                <DropdownMenuSeparator class="my-1 h-px bg-border" />

                <DropdownMenuItem
                  class="flex h-8.5 cursor-pointer select-none items-center justify-between gap-2 rounded-md px-2.5 text-[12.5px] text-fg outline-none data-[highlighted]:bg-surface-2"
                  data-testid="app-menu-force-reload"
                  @select="handleDesktopForceReload"
                >
                  <span class="inline-flex items-center gap-2">
                    <RefreshCw class="size-3.5 text-fg-muted" />
                    <span>强制刷新（清除缓存）</span>
                  </span>
                  <kbd class="rounded border border-border bg-toolbar px-1 py-0.25 font-mono text-[11px] text-fg-subtle">Ctrl+F5</kbd>
                </DropdownMenuItem>

                <DropdownMenuItem
                  class="flex h-8.5 cursor-pointer select-none items-center gap-2 rounded-md px-2.5 text-[12.5px] text-fg outline-none data-[highlighted]:bg-surface-2"
                  data-testid="app-menu-clear-cache"
                  @select="handleDesktopClearCache"
                >
                  <Trash2 class="size-3.5 text-fg-muted" />
                  <span>清除缓存</span>
                </DropdownMenuItem>

                <template v-if="desktop.isDebug">
                  <DropdownMenuSeparator class="my-1 h-px bg-border" />
                  <DropdownMenuItem
                    class="flex h-8.5 cursor-pointer select-none items-center justify-between gap-2 rounded-md px-2.5 text-[12.5px] text-fg outline-none data-[highlighted]:bg-surface-2"
                    data-testid="app-menu-devtools"
                    @select="handleDesktopOpenDevTools"
                  >
                    <span class="inline-flex items-center gap-2">
                      <Terminal class="size-3.5 text-fg-muted" />
                      <span>开发者工具</span>
                    </span>
                    <kbd class="rounded border border-border bg-toolbar px-1 py-0.25 font-mono text-[11px] text-fg-subtle">F12</kbd>
                  </DropdownMenuItem>
                </template>
              </DropdownMenuContent>
            </DropdownMenuPortal>
          </DropdownMenuRoot>
        </div>

        <span class="h-3.5 w-px bg-border shrink-0" aria-hidden="true" />

        <!-- Primary Nav (Quiet Precision compact segments with cinnabar sliding pill) -->
        <nav class="flex flex-nowrap items-center gap-0.5 shrink-0" aria-label="主导航">
          <button
            type="button"
            class="relative inline-flex h-[30px] shrink-0 items-center gap-1.5 whitespace-nowrap rounded-md border px-2.5 text-[13px] font-medium transition-colors duration-100 cursor-pointer"
            :class="navButtonClass(isProjectsActive)"
            @click="router.push({ name: 'projects' })"
          >
            <m.span
              v-if="isProjectsActive"
              layout-id="shell-nav-pill"
              :transition="SPRING_SNAPPY"
              aria-hidden="true"
              data-testid="nav-active-pill"
              class="pointer-events-none absolute -inset-px rounded-md border border-action/55 bg-action-soft"
            />
            <FolderKanban class="relative z-10 size-3.5 shrink-0" />
            <span class="relative z-10">工程</span>
          </button>

          <button
            type="button"
            class="relative inline-flex h-[30px] shrink-0 items-center gap-1.5 whitespace-nowrap rounded-md border px-2.5 text-[13px] font-medium transition-colors duration-100 cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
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
              class="pointer-events-none absolute -inset-px rounded-md border border-action/55 bg-action-soft"
            />
            <Workflow class="relative z-10 size-3.5 shrink-0" />
            <span class="relative z-10">流程</span>
          </button>

          <button
            v-for="item in trailingNavItems"
            :key="item.name"
            type="button"
            class="relative inline-flex h-[30px] shrink-0 items-center gap-1.5 whitespace-nowrap rounded-md border px-2.5 text-[13px] font-medium transition-colors duration-100 cursor-pointer"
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
              class="pointer-events-none absolute -inset-px rounded-md border border-action/55 bg-action-soft"
            />
            <component :is="item.icon" class="relative z-10 size-3.5 shrink-0" />
            <span class="relative z-10">{{ item.label }}</span>
            <span
              v-if="item.name === 'inspection' && inspectionStore.isRealtimeRunning"
              class="relative z-10 ml-0.5 flex size-2 shrink-0"
              data-testid="nav-inspection-live-dot"
              title="实时检测运行中"
            >
              <span class="absolute inline-flex h-full w-full animate-ping motion-reduce:animate-none rounded-full bg-ok opacity-70" />
              <span class="relative inline-flex size-2 rounded-full bg-ok" />
            </span>
          </button>
        </nav>
      </div>

      <!-- Center: Generous Native Window Drag Region -->
      <div
        class="flex-1 min-w-8 h-full"
        aria-hidden="true"
        data-testid="titlebar-drag-spacer"
      />

      <!-- Right: Global Utility Controls + Native-Precision Window Controls -->
      <div class="cv-window-no-drag flex h-full items-center shrink-0">
        <div
          class="flex items-center gap-1.5 transition-opacity duration-150"
          :class="[
            desktop.isDesktopHost ? 'pr-2.5' : '',
            desktop.isDesktopHost && !desktop.isActive && 'opacity-70',
          ]"
        >
          <UiTooltip content="全局命令与算子快搜" shortcut="Ctrl+K">
            <button
              type="button"
              aria-label="全局命令与算子快搜"
              title="全局命令与算子快搜（Ctrl+K）"
              class="inline-flex h-[30px] items-center gap-1.5 rounded-md border border-border bg-surface/85 px-2.5 text-xs text-fg-muted hover:border-border-strong hover:bg-surface hover:text-fg transition-colors cursor-pointer shrink-0"
              data-testid="btn-command-palette"
              @click="commandPaletteOpen = true"
            >
              <Search class="size-3.5 shrink-0" />
              <span class="hidden xl:inline">快速跳转</span>
              <kbd class="hidden min-[1440px]:inline rounded border border-border bg-toolbar px-1 py-0.25 font-mono text-[11px] text-fg-subtle">Ctrl+K</kbd>
            </button>
          </UiTooltip>

          <button
            type="button"
            :title="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
            :aria-label="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
            class="inline-flex size-[30px] items-center justify-center rounded-md border border-transparent text-fg-muted hover:border-border hover:bg-surface hover:text-fg transition-colors cursor-pointer shrink-0"
            data-testid="btn-toggle-theme"
            @click="handleToggleTheme"
          >
            <Sun v-if="theme === 'dark'" class="size-[15px]" />
            <Moon v-else class="size-[15px]" />
          </button>

          <AccountMenu />
        </div>

        <template v-if="desktop.isDesktopHost">
          <span class="h-4 w-px bg-border/80 shrink-0" aria-hidden="true" />
          <DesktopWindowControls variant="chrome" />
        </template>
      </div>
    </header>

    <!-- Context Action Bar: Auto-hidden (0px) outside routes that teleport into #studio-topbar-actions -->
    <div
      class="cv-context-toolbar flex h-[38px] shrink-0 items-center justify-between gap-3 border-b border-border bg-surface px-3.5"
      data-testid="studio-context-toolbar"
    >
      <div
        v-if="workspace.currentProject"
        class="flex items-center gap-2 min-w-0 max-w-[300px]"
        data-testid="topbar-project-context"
      >
        <span
          class="size-2 shrink-0 rounded-full"
          :class="workspace.dirty ? 'bg-warn' : 'bg-ok'"
          :title="workspace.dirty ? '当前工程有未保存修改' : '当前工程已同步'"
        />
        <span
          class="truncate text-[13px] font-semibold text-fg"
          :title="workspace.currentProject.name"
        >
          {{ workspace.currentProject.name }}
        </span>
        <span
          v-if="workspace.dirty"
          class="shrink-0 rounded bg-warn-soft px-1.5 py-0.25 text-[11px] font-medium text-warn-soft-fg"
        >
          未保存
        </span>
      </div>
      <div v-else class="min-w-0" />

      <!-- Stable Teleport Anchor for Active Route Actions (e.g. Workspace Save / Preview / Reload / Fit) -->
      <div
        id="studio-topbar-actions"
        data-testid="studio-topbar-actions"
        class="flex items-center gap-1.5 min-w-0 shrink-0"
      />
    </div>

    <main class="flex-1 min-h-0 overflow-hidden">
      <slot />
    </main>

    <!-- 26px Precision Status Footer -->
    <footer
      class="flex h-[26px] shrink-0 items-center justify-between gap-3 border-t border-chrome-border bg-chrome px-3.5 text-[11.5px] text-fg-muted select-none"
    >
      <div class="flex items-center gap-2.5 min-w-0">
        <span class="inline-flex items-center gap-1.5 text-fg">
          <User class="size-3 text-fg-subtle" />
          <span class="max-w-36 truncate font-medium">
            {{ auth.user?.displayName || auth.user?.username || '--' }}
          </span>
          <span class="text-[11px] text-fg-subtle">({{ auth.roleLabel }})</span>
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
        <span v-else-if="workspace.dirty" class="inline-flex items-center gap-1.5 text-warn-soft-fg font-medium">
          <span class="size-1.5 rounded-full bg-warn" />
          有未保存修改
        </span>
        <span v-else-if="workspace.currentProject" class="inline-flex items-center gap-1.5 text-ok-soft-fg">
          <span class="size-1.5 rounded-full bg-ok" />
          就绪
        </span>
        <span v-else class="text-fg-subtle">就绪</span>
      </div>

      <div class="flex items-center gap-2.5 min-w-0 shrink-0 tabular-nums">
        <span class="hidden sm:inline text-fg-subtle">{{ brandTitle }}</span>
        <span v-if="workspace.currentProject" class="h-3 w-px bg-border hidden sm:inline" aria-hidden="true" />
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
