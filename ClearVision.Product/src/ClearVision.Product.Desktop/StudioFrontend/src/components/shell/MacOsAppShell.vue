<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { m } from 'motion-v';
import { SPRING_MAC_FLUID } from '@/lib/motion';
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
  Eye,
  Search,
  PanelLeft,
  RotateCcw,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useInspectionStore } from '@/stores/inspection';
import { useWorkspaceStore } from '@/stores/workspace';
import { useDesktopWindow } from '@/lib/desktopWindow';
import AccountMenu from '@/components/shell/AccountMenu.vue';
import DesktopAppMenu from '@/components/shell/DesktopAppMenu.vue';
import DesktopWindowControls from '@/components/shell/DesktopWindowControls.vue';
import ClearVisionLogo from '@/components/ui/ClearVisionLogo.vue';
import UiBadge from '@/components/ui/UiBadge.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';

defineProps<{
  theme: 'dark' | 'light';
  brandTitle: string;
}>();

const emit = defineEmits<{
  'open-command-palette': [];
  'toggle-theme': [event?: MouseEvent];
  'toggle-ui-style': [event?: MouseEvent];
  'desktop-force-reload': [];
  'desktop-clear-cache': [];
  'desktop-open-devtools': [];
}>();

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();
const inspectionStore = useInspectionStore();
const workspace = useWorkspaceStore();
const {
  state: desktop,
  onDragMouseDown,
  onDragDblClick,
  onDragContextMenu,
} = useDesktopWindow();

const SIDEBAR_PREF_KEY = 'cv_macos_sidebar_collapsed';
function readSidebarPref(): boolean {
  try {
    return window.localStorage.getItem(SIDEBAR_PREF_KEY) === '1';
  } catch {
    return false;
  }
}

const userCollapsed = ref<boolean>(readSidebarPref());
const workspaceOverride = ref<boolean | null>(null);

const isWorkspaceActive = computed(() => route.name === 'workspace');
const isProjectsActive = computed(() => route.name === 'projects');

// Auto-slim sidebar into icon rail on Workspace to give the flow canvas maximum breathing room
const isSidebarCollapsed = computed(() => {
  if (isWorkspaceActive.value) {
    return workspaceOverride.value !== null ? workspaceOverride.value : true;
  }
  return userCollapsed.value;
});

watch(isWorkspaceActive, () => {
  workspaceOverride.value = null;
});

function toggleSidebar(): void {
  if (isWorkspaceActive.value) {
    workspaceOverride.value = !isSidebarCollapsed.value;
    return;
  }
  userCollapsed.value = !userCollapsed.value;
  try {
    window.localStorage.setItem(SIDEBAR_PREF_KEY, userCollapsed.value ? '1' : '0');
  } catch {
    // ignore storage failure
  }
}

const productionNavItems = [
  { name: 'inspection', label: '实时检测', shortLabel: '检测', icon: Play, testId: 'nav-inspection' },
  { name: 'results', label: '历史追溯', shortLabel: '追溯', icon: History, testId: 'nav-results' },
  { name: 'stations', label: '工位监控', shortLabel: '监控', icon: Server, testId: 'nav-stations' },
  { name: 'unsupervised', label: '无监督模型', shortLabel: '模型', icon: Layers, testId: 'nav-unsupervised' },
] as const;

const hasInlinePageHeader = computed(() =>
  ['projects', 'stations', 'results', 'settings'].includes(String(route.name ?? ''))
);

const currentRouteTitle = computed(() => {
  switch (route.name) {
    case 'projects':
      return '工程';
    case 'workspace':
      return workspace.currentProject?.name || '流程工作台';
    case 'inspection':
      return '实时检测';
    case 'results':
      return '历史追溯';
    case 'stations':
      return '工位监控';
    case 'unsupervised':
      return '无监督模型';
    case 'ai':
      return 'AI 视觉助手';
    case 'settings':
      return '系统设置';
    default:
      return 'ClearVision';
  }
});

function sidebarItemClass(active: boolean): string {
  return active
    ? 'text-action font-semibold'
    : 'text-fg-muted hover:bg-surface-hover/75 hover:text-fg';
}
</script>

<template>
  <div class="flex h-full w-full bg-bg text-fg overflow-clip" data-testid="macos-app-shell">
    <!-- Floating Translucent macOS Sidebar (Source List) -->
    <aside
      class="cv-mac-sidebar relative z-20 m-2 mr-0 flex shrink-0 flex-col rounded-2xl transition-[width] duration-300 ease-[cubic-bezier(0.22,1,0.36,1)] select-none"
      :class="isSidebarCollapsed ? 'w-[66px]' : 'w-[224px]'"
      aria-label="侧栏主导航"
      data-testid="macos-sidebar"
    >
      <!-- Sidebar Top Brand Header (Native Window Drag Aware) -->
      <div
        class="flex h-[50px] shrink-0 items-center justify-between gap-1.5 px-3"
        :class="desktop.isDesktopHost && 'cv-window-drag'"
        @mousedown="onDragMouseDown"
        @dblclick="onDragDblClick"
        @contextmenu="onDragContextMenu"
      >
        <div
          class="cv-window-no-drag flex min-w-0 items-center gap-2.5"
          :class="isSidebarCollapsed && 'mx-auto'"
          :title="brandTitle"
        >
          <span class="grid size-8 shrink-0 place-items-center rounded-[10px] bg-surface shadow-xs">
            <ClearVisionLogo class="size-[20px]" />
          </span>
          <span
            class="truncate text-[14px] font-semibold tracking-[-0.015em] text-fg"
            :class="isSidebarCollapsed && 'sr-only'"
            data-testid="shell-brand-title"
          >
            {{ brandTitle }}
          </span>
        </div>

        <DesktopAppMenu
          v-if="desktop.isDesktopHost && !isSidebarCollapsed"
          :is-debug="desktop.isDebug"
          variant="macos"
          trigger-class="cv-window-no-drag inline-flex size-7 shrink-0 items-center justify-center rounded-lg text-fg-subtle hover:bg-surface-hover hover:text-fg transition-colors cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/30"
          @open-command-palette="emit('open-command-palette')"
          @desktop-force-reload="emit('desktop-force-reload')"
          @desktop-clear-cache="emit('desktop-clear-cache')"
          @desktop-open-devtools="emit('desktop-open-devtools')"
        />
      </div>

      <!-- Grouped Source List Navigation -->
      <nav
        class="flex flex-1 min-h-0 flex-col gap-4 overflow-y-auto px-2.5 py-2"
        aria-label="主导航"
      >
        <!-- Group 1: Authoring & AI -->
        <div class="space-y-0.5">
          <div
            v-if="!isSidebarCollapsed"
            class="px-2.5 pb-1 text-[11px] font-semibold tracking-wide text-fg-subtle/90"
          >
            创作与编排
          </div>

          <UiTooltip :content="isSidebarCollapsed ? '工程管理' : ''" side="right">
            <button
              type="button"
              class="relative flex h-9 w-full items-center rounded-[10px] text-[13.5px] font-medium transition-colors cursor-pointer"
              :class="[
                sidebarItemClass(isProjectsActive),
                isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2.5',
              ]"
              :aria-current="isProjectsActive ? 'page' : undefined"
              data-testid="nav-projects"
              @click="router.push({ name: 'projects' })"
            >
              <m.span
                v-if="isProjectsActive"
                layout-id="shell-nav-pill"
                :transition="SPRING_MAC_FLUID"
                aria-hidden="true"
                data-testid="nav-active-pill"
                class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[10px]"
              />
              <FolderKanban class="relative z-10 size-[17px] shrink-0" :stroke-width="1.9" />
              <span :class="isSidebarCollapsed ? 'sr-only' : 'relative z-10 truncate'">工程管理</span>
            </button>
          </UiTooltip>

          <UiTooltip
            :content="
              workspace.currentProject
                ? `流程工作台：${workspace.currentProject.name}`
                : '请先在工程管理中打开工程'
            "
            side="right"
          >
            <button
              type="button"
              class="relative flex h-9 w-full items-center rounded-[10px] text-[13.5px] font-medium transition-colors cursor-pointer disabled:opacity-38 disabled:cursor-not-allowed"
              :disabled="!workspace.currentProject"
              :class="[
                sidebarItemClass(isWorkspaceActive),
                isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2.5',
              ]"
              :aria-current="isWorkspaceActive ? 'page' : undefined"
              data-testid="nav-workspace"
              @click="workspace.currentProject && router.push({ name: 'workspace', params: { id: workspace.currentProject.id } })"
            >
              <m.span
                v-if="isWorkspaceActive"
                layout-id="shell-nav-pill"
                :transition="SPRING_MAC_FLUID"
                aria-hidden="true"
                data-testid="nav-active-pill"
                class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[10px]"
              />
              <Workflow class="relative z-10 size-[17px] shrink-0" :stroke-width="1.9" />
              <span :class="isSidebarCollapsed ? 'sr-only' : 'relative z-10 truncate'">流程工作台</span>
              <span
                v-if="!isSidebarCollapsed && workspace.currentProject"
                class="relative z-10 ml-auto size-1.5 shrink-0 rounded-full"
                :class="workspace.dirty ? 'bg-warn' : 'bg-ok'"
              />
            </button>
          </UiTooltip>

          <UiTooltip :content="isSidebarCollapsed ? 'AI 视觉助手' : ''" side="right">
            <button
              type="button"
              class="relative flex h-9 w-full items-center rounded-[10px] text-[13.5px] font-medium transition-colors cursor-pointer"
              :class="[
                sidebarItemClass(route.name === 'ai'),
                isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2.5',
              ]"
              :aria-current="route.name === 'ai' ? 'page' : undefined"
              data-testid="nav-ai"
              @click="router.push({ name: 'ai' })"
            >
              <m.span
                v-if="route.name === 'ai'"
                layout-id="shell-nav-pill"
                :transition="SPRING_MAC_FLUID"
                aria-hidden="true"
                data-testid="nav-active-pill"
                class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[10px]"
              />
              <Bot class="relative z-10 size-[17px] shrink-0" :stroke-width="1.9" />
              <span :class="isSidebarCollapsed ? 'sr-only' : 'relative z-10 truncate'">AI 视觉助手</span>
            </button>
          </UiTooltip>
        </div>

        <!-- Group 2: Production & Operations -->
        <div class="space-y-0.5">
          <div
            v-if="!isSidebarCollapsed"
            class="px-2.5 pb-1 text-[11px] font-semibold tracking-wide text-fg-subtle/90"
          >
            产线与监控
          </div>
          <div v-else class="mx-2 my-1 h-px bg-border/80" aria-hidden="true" />

          <UiTooltip
            v-for="item in productionNavItems"
            :key="item.name"
            :content="isSidebarCollapsed ? item.label : ''"
            side="right"
          >
            <button
              type="button"
              class="relative flex h-9 w-full items-center rounded-[10px] text-[13.5px] font-medium transition-colors cursor-pointer"
              :class="[
                sidebarItemClass(route.name === item.name),
                isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2.5',
              ]"
              :aria-current="route.name === item.name ? 'page' : undefined"
              :data-testid="item.testId"
              @click="router.push({ name: item.name })"
            >
              <m.span
                v-if="route.name === item.name"
                layout-id="shell-nav-pill"
                :transition="SPRING_MAC_FLUID"
                aria-hidden="true"
                data-testid="nav-active-pill"
                class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[10px]"
              />
              <component :is="item.icon" class="relative z-10 size-[17px] shrink-0" :stroke-width="1.9" />
              <span :class="isSidebarCollapsed ? 'sr-only' : 'relative z-10 truncate'">{{ item.label }}</span>
              <span
                v-if="item.name === 'inspection' && inspectionStore.isRealtimeRunning"
                class="relative z-10 flex size-2 shrink-0"
                :class="isSidebarCollapsed ? 'absolute top-2 right-2' : 'ml-auto'"
                data-testid="nav-inspection-live-dot"
                title="实时检测运行中"
              >
                <span class="absolute inline-flex h-full w-full animate-ping motion-reduce:animate-none rounded-full bg-ok opacity-75" />
                <span class="relative inline-flex size-2 rounded-full bg-ok" />
              </span>
            </button>
          </UiTooltip>
        </div>

        <!-- Group 3: System -->
        <div class="mt-auto space-y-0.5 pt-2">
          <div
            v-if="!isSidebarCollapsed"
            class="px-2.5 pb-1 text-[11px] font-semibold tracking-wide text-fg-subtle/90"
          >
            系统
          </div>
          <div v-else class="mx-2 my-1 h-px bg-border/80" aria-hidden="true" />

          <UiTooltip :content="isSidebarCollapsed ? '系统设置' : ''" side="right">
            <button
              type="button"
              class="relative flex h-9 w-full items-center rounded-[10px] text-[13.5px] font-medium transition-colors cursor-pointer"
              :class="[
                sidebarItemClass(route.name === 'settings'),
                isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2.5',
              ]"
              :aria-current="route.name === 'settings' ? 'page' : undefined"
              data-testid="nav-settings"
              @click="router.push({ name: 'settings' })"
            >
              <m.span
                v-if="route.name === 'settings'"
                layout-id="shell-nav-pill"
                :transition="SPRING_MAC_FLUID"
                aria-hidden="true"
                data-testid="nav-active-pill"
                class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[10px]"
              />
              <Settings class="relative z-10 size-[17px] shrink-0" :stroke-width="1.9" />
              <span :class="isSidebarCollapsed ? 'sr-only' : 'relative z-10 truncate'">系统设置</span>
            </button>
          </UiTooltip>
        </div>
      </nav>

      <!-- Sidebar Footer: Quick Theme / Classic Rollback & Account -->
      <div class="shrink-0 space-y-1.5 border-t border-border/70 p-2">
        <div
          class="flex items-center gap-1"
          :class="isSidebarCollapsed ? 'flex-col' : 'justify-between px-0.5'"
        >
          <UiTooltip content="一键回归经典稳定工作台 UI" side="right">
            <button
              type="button"
              class="cv-mac-tactile inline-flex h-8 items-center justify-center gap-1.5 rounded-lg text-xs font-medium text-fg-muted transition-colors hover:bg-surface-hover/80 hover:text-fg cursor-pointer"
              :class="isSidebarCollapsed ? 'w-9 px-0' : 'flex-1 px-2.5'"
              aria-label="回归经典稳定工作台"
              title="回归经典稳定工作台 UI"
              data-testid="btn-shell-toggle-ui-style"
              @click="emit('toggle-ui-style', $event)"
            >
              <RotateCcw class="size-3.5 shrink-0" />
              <span v-if="!isSidebarCollapsed" class="truncate">经典 UI</span>
            </button>
          </UiTooltip>

          <UiTooltip :content="theme === 'dark' ? '切换浅色主题' : '切换深色主题'" side="right">
            <button
              type="button"
              :title="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
              :aria-label="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
              class="cv-mac-tactile inline-flex size-8 shrink-0 items-center justify-center rounded-lg text-fg-muted transition-colors hover:bg-surface-hover/80 hover:text-fg cursor-pointer"
              data-testid="btn-toggle-theme"
              @click="emit('toggle-theme', $event)"
            >
              <Sun v-if="theme === 'dark'" class="size-4" />
              <Moon v-else class="size-4" />
            </button>
          </UiTooltip>
        </div>

        <AccountMenu :variant="isSidebarCollapsed ? 'sidebar-compact' : 'sidebar'" />
      </div>
    </aside>

    <!-- Right Unified Content Stage -->
    <div class="flex min-w-0 flex-1 flex-col overflow-hidden">
      <!-- Unified 50px Translucent Floating Toolbar & Native Window Drag Region -->
      <header
        class="cv-mac-topbar relative z-10 flex h-[50px] shrink-0 items-center justify-between gap-3 pl-3 select-none transition-opacity duration-150"
        :class="[
          desktop.isDesktopHost ? 'cv-window-drag pr-0' : 'pr-4',
          desktop.isDesktopHost && !desktop.isActive && 'text-fg-muted',
        ]"
        data-testid="studio-titlebar"
        @mousedown="onDragMouseDown"
        @dblclick="onDragDblClick"
        @contextmenu="onDragContextMenu"
      >
        <!-- Leading: Sidebar Toggle + Active Route / Project Context Pill -->
        <div
          class="cv-window-no-drag flex min-w-0 items-center gap-2 transition-opacity duration-150"
          :class="desktop.isDesktopHost && !desktop.isActive && 'opacity-70'"
        >
          <UiTooltip :content="isSidebarCollapsed ? '展开侧栏' : '收起侧栏'" side="bottom">
            <button
              type="button"
              class="inline-flex size-8 shrink-0 items-center justify-center rounded-full text-fg-muted transition-colors hover:bg-surface-hover/80 hover:text-fg cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/30"
              :aria-label="isSidebarCollapsed ? '展开侧栏' : '收起侧栏'"
              data-testid="btn-toggle-sidebar"
              @click="toggleSidebar"
            >
              <PanelLeft class="size-[17px]" :stroke-width="1.85" />
            </button>
          </UiTooltip>

          <!-- Compact Desktop App Menu trigger when sidebar is collapsed -->
          <DesktopAppMenu
            v-if="desktop.isDesktopHost && isSidebarCollapsed"
            :is-debug="desktop.isDebug"
            variant="macos"
            trigger-class="inline-flex size-8 shrink-0 items-center justify-center rounded-full text-fg-muted hover:bg-surface-hover/80 hover:text-fg transition-colors cursor-pointer"
            @open-command-palette="emit('open-command-palette')"
            @desktop-force-reload="emit('desktop-force-reload')"
            @desktop-clear-cache="emit('desktop-clear-cache')"
            @desktop-open-devtools="emit('desktop-open-devtools')"
          />

          <!-- Project Context Chip (Workspace or Active Project) -->
          <div
            v-if="workspace.currentProject"
            class="cv-mac-glass-pill flex h-8 min-w-0 max-w-[340px] items-center gap-2 rounded-full px-3"
            data-testid="topbar-project-context"
          >
            <span
              class="size-2 shrink-0 rounded-full"
              :class="workspace.dirty ? 'bg-warn' : 'bg-ok'"
              :title="workspace.dirty ? '当前工程有未保存修改' : '当前工程已同步'"
            />
            <span
              class="truncate text-[12.5px] font-semibold text-fg"
              :title="workspace.currentProject.name"
            >
              {{ workspace.currentProject.name }}
            </span>
            <UiBadge
              v-if="workspace.persistenceRevision !== null"
              mono
              pill
              class="shrink-0 border-transparent bg-toolbar px-1.5 py-0.25 text-[11px]"
              data-testid="workspace-revision-badge"
            >
              rev #{{ workspace.persistenceRevision }}
            </UiBadge>
            <span
              v-if="workspace.dirty"
              class="shrink-0 rounded-full bg-warn-soft px-1.5 py-0.25 text-[10.5px] font-medium text-warn-soft-fg"
            >
              未保存
            </span>
          </div>

          <span
            v-else-if="!hasInlinePageHeader"
            class="truncate text-[13.5px] font-semibold tracking-[-0.01em] text-fg-muted"
          >
            {{ currentRouteTitle }}
          </span>
        </div>

        <!-- Center: Generous Native Window Drag Region -->
        <div
          class="flex-1 min-w-8 h-full"
          aria-hidden="true"
          data-testid="titlebar-drag-spacer"
        />

        <!-- Trailing: Teleported Route Actions Pill + Spotlight Search + Readonly + Window Controls -->
        <div class="cv-window-no-drag flex h-full items-center shrink-0">
          <div
            class="flex items-center gap-2 transition-opacity duration-150"
            :class="[
              desktop.isDesktopHost ? 'pr-2.5' : '',
              desktop.isDesktopHost && !desktop.isActive && 'opacity-70',
            ]"
          >
            <!-- Floating Liquid Glass Pill for Route Actions (auto-hides when empty) -->
            <div
              id="studio-topbar-actions"
              data-testid="studio-topbar-actions"
              class="cv-mac-glass-pill flex items-center gap-1 rounded-full px-1.5 py-1 empty:hidden min-w-0 shrink-0"
            />

            <UiTooltip content="全局命令与算子快搜" shortcut="Ctrl+K">
              <button
                type="button"
                aria-label="全局命令与算子快搜"
                title="全局命令与算子快搜（Ctrl+K）"
                class="cv-mac-glass-pill inline-flex h-8 items-center gap-1.5 rounded-full px-3 text-xs text-fg-muted hover:text-fg transition-colors cursor-pointer shrink-0"
                data-testid="btn-command-palette"
                @click="emit('open-command-palette')"
              >
                <Search class="size-3.5 shrink-0" />
                <span class="hidden lg:inline">搜索</span>
                <kbd class="hidden xl:inline rounded-full bg-toolbar px-1.5 py-0.25 font-mono text-[10.5px] text-fg-subtle">Ctrl+K</kbd>
              </button>
            </UiTooltip>

            <span
              v-if="auth.isReadOnlyRole"
              class="inline-flex h-7 shrink-0 items-center gap-1 rounded-full bg-info-soft px-2.5 text-[11.5px] font-medium text-info-soft-fg"
              title="当前账号为只读浏览模式"
              data-testid="footer-readonly-badge"
            >
              <Eye class="size-3 shrink-0" />
              <span>只读</span>
            </span>
          </div>

          <DesktopWindowControls v-if="desktop.isDesktopHost" variant="overlay" />
        </div>
      </header>

      <!-- Main Route Viewport -->
      <main class="flex-1 min-h-0 overflow-hidden">
        <slot />
      </main>
    </div>
  </div>
</template>
