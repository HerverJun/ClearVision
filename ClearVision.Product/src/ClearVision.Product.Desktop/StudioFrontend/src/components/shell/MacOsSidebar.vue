<!--
  Modern Apple macOS Tahoe Floating Translucent Source-List Sidebar.
  Inspired by Apple HIG Sidebars & Xcode 27 Navigator chrome.
  Strictly isolated to macOS UI style; preserves all nav testids & sr-only labels.
-->
<script setup lang="ts">
import { computed } from 'vue';
import { useRoute, useRouter } from 'vue-router';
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
  RotateCcw,
} from 'lucide-vue-next';
import { useInspectionStore } from '@/stores/inspection';
import { useWorkspaceStore } from '@/stores/workspace';
import { useDesktopWindow } from '@/lib/desktopWindow';
import AccountMenu from '@/components/shell/AccountMenu.vue';
import DesktopAppMenu from '@/components/shell/DesktopAppMenu.vue';
import ClearVisionLogo from '@/components/ui/ClearVisionLogo.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';

defineProps<{
  theme: 'dark' | 'light';
  brandTitle: string;
  isSidebarCollapsed: boolean;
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
const inspectionStore = useInspectionStore();
const workspace = useWorkspaceStore();
const {
  state: desktop,
  onDragMouseDown,
  onDragDblClick,
  onDragContextMenu,
} = useDesktopWindow();

const isWorkspaceActive = computed(() => route.name === 'workspace');
const isProjectsActive = computed(() => route.name === 'projects');

const productionNavItems = [
  { name: 'inspection', label: '实时检测', icon: Play, testId: 'nav-inspection' },
  { name: 'results', label: '历史追溯', icon: History, testId: 'nav-results' },
  { name: 'stations', label: '工位监控', icon: Server, testId: 'nav-stations' },
  { name: 'unsupervised', label: '无监督模型', icon: Layers, testId: 'nav-unsupervised' },
] as const;

function sidebarItemClass(active: boolean): string {
  return active
    ? 'text-action dark:text-fg font-semibold'
    : 'text-fg-muted hover:bg-black/[0.045] dark:hover:bg-white/[0.06] hover:text-fg';
}
</script>

<template>
  <aside
    class="cv-mac-sidebar relative z-20 flex shrink-0 flex-col transition-[width] duration-250 ease-[cubic-bezier(0.22,1,0.36,1)] select-none"
    :class="isSidebarCollapsed ? 'w-[66px]' : 'w-[224px]'"
    aria-label="侧栏主导航"
    data-testid="macos-sidebar"
  >
    <!-- Frameless Brand Header aligned with 52px Topbar (no hard horizontal rule) -->
    <div
      class="flex h-[52px] shrink-0 items-center justify-between gap-1.5 px-3"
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
        <span class="grid size-8 shrink-0 place-items-center rounded-[10px] bg-surface/92 shadow-[0_2px_8px_-3px_rgba(182,69,60,0.22)] ring-1 ring-brand/15 dark:bg-white/[0.08] dark:shadow-[0_3px_10px_-3px_rgba(224,106,95,0.28)] dark:ring-brand/28">
          <ClearVisionLogo class="size-[18px]" />
        </span>
        <span
          class="flex min-w-0 items-center gap-1.5 text-[14px] font-semibold tracking-[-0.02em] text-fg"
          :class="isSidebarCollapsed && 'sr-only'"
          data-testid="shell-brand-title"
        >
          <span class="truncate">{{ brandTitle }}</span>
          <span
            aria-hidden="true"
            class="size-1.5 shrink-0 rounded-full bg-brand shadow-[0_0_6px_rgba(182,69,60,0.45)] dark:shadow-[0_0_8px_rgba(224,106,95,0.55)]"
          />
        </span>
      </div>

      <DesktopAppMenu
        v-if="desktop.isDesktopHost && !isSidebarCollapsed"
        :is-debug="desktop.isDebug"
        variant="macos"
        trigger-class="cv-window-no-drag inline-flex size-7 shrink-0 items-center justify-center rounded-full text-fg-subtle hover:bg-black/[0.05] dark:hover:bg-white/[0.08] hover:text-fg transition-colors cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/30"
        @open-command-palette="emit('open-command-palette')"
        @desktop-force-reload="emit('desktop-force-reload')"
        @desktop-clear-cache="emit('desktop-clear-cache')"
        @desktop-open-devtools="emit('desktop-open-devtools')"
      />
    </div>

    <!-- Grouped Source List Navigation (Deterministic CSS active highlight) -->
    <nav class="flex flex-1 min-h-0 flex-col gap-4 overflow-y-auto px-2.5 py-2" aria-label="主导航">
      <!-- Group 1: Authoring & AI -->
      <div class="space-y-0.5">
        <div
          v-if="!isSidebarCollapsed"
          class="px-2.5 pb-1 text-[11px] font-semibold tracking-[0.02em] text-fg-subtle"
        >
          创作与编排
        </div>

        <UiTooltip :content="isSidebarCollapsed ? '工程管理' : ''" side="right">
          <button
            type="button"
            class="relative flex h-9 w-full items-center rounded-[10px] text-[13px] font-medium transition-colors duration-150 cursor-pointer"
            :class="[
              sidebarItemClass(isProjectsActive),
              isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2.5',
            ]"
            :aria-current="isProjectsActive ? 'page' : undefined"
            data-testid="nav-projects"
            @click="router.push({ name: 'projects' })"
          >
            <span
              v-if="isProjectsActive"
              aria-hidden="true"
              data-testid="nav-active-pill"
              class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[10px]"
            />
            <FolderKanban
              class="relative z-10 size-[16px] shrink-0"
              :class="isProjectsActive && 'text-action'"
              :stroke-width="1.9"
            />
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
            class="relative flex h-9 w-full items-center rounded-[10px] text-[13px] font-medium transition-colors duration-150 cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
            :disabled="!workspace.currentProject"
            :class="[
              sidebarItemClass(isWorkspaceActive),
              isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2.5',
            ]"
            :aria-current="isWorkspaceActive ? 'page' : undefined"
            data-testid="nav-workspace"
            @click="workspace.currentProject && router.push({ name: 'workspace', params: { id: workspace.currentProject.id } })"
          >
            <span
              v-if="isWorkspaceActive"
              aria-hidden="true"
              data-testid="nav-active-pill"
              class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[10px]"
            />
            <Workflow
              class="relative z-10 size-[16px] shrink-0"
              :class="isWorkspaceActive && 'text-action'"
              :stroke-width="1.9"
            />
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
            class="relative flex h-9 w-full items-center rounded-[10px] text-[13px] font-medium transition-colors duration-150 cursor-pointer"
            :class="[
              sidebarItemClass(route.name === 'ai'),
              isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2.5',
            ]"
            :aria-current="route.name === 'ai' ? 'page' : undefined"
            data-testid="nav-ai"
            @click="router.push({ name: 'ai' })"
          >
            <span
              v-if="route.name === 'ai'"
              aria-hidden="true"
              data-testid="nav-active-pill"
              class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[10px]"
            />
            <Bot
              class="relative z-10 size-[16px] shrink-0"
              :class="route.name === 'ai' && 'text-action'"
              :stroke-width="1.9"
            />
            <span :class="isSidebarCollapsed ? 'sr-only' : 'relative z-10 truncate'">AI 视觉助手</span>
          </button>
        </UiTooltip>
      </div>

      <!-- Group 2: Production & Operations -->
      <div class="space-y-0.5">
        <div
          v-if="!isSidebarCollapsed"
          class="px-2.5 pb-1 text-[11px] font-semibold tracking-[0.02em] text-fg-subtle"
        >
          产线与监控
        </div>
        <div v-else class="mx-2.5 my-1 h-px bg-[var(--cv-hairline)]" aria-hidden="true" />

        <UiTooltip
          v-for="item in productionNavItems"
          :key="item.name"
          :content="isSidebarCollapsed ? item.label : ''"
          side="right"
        >
          <button
            type="button"
            class="relative flex h-9 w-full items-center rounded-[10px] text-[13px] font-medium transition-colors duration-150 cursor-pointer"
            :class="[
              sidebarItemClass(route.name === item.name),
              isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2.5',
            ]"
            :aria-current="route.name === item.name ? 'page' : undefined"
            :data-testid="item.testId"
            @click="router.push({ name: item.name })"
          >
            <span
              v-if="route.name === item.name"
              aria-hidden="true"
              data-testid="nav-active-pill"
              class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[10px]"
            />
            <component
              :is="item.icon"
              class="relative z-10 size-[16px] shrink-0"
              :class="route.name === item.name && 'text-action'"
              :stroke-width="1.9"
            />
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
          class="px-2.5 pb-1 text-[11px] font-semibold tracking-[0.02em] text-fg-subtle"
        >
          系统
        </div>
        <div v-else class="mx-2.5 my-1 h-px bg-[var(--cv-hairline)]" aria-hidden="true" />

        <UiTooltip :content="isSidebarCollapsed ? '系统设置' : ''" side="right">
          <button
            type="button"
            class="relative flex h-9 w-full items-center rounded-[10px] text-[13px] font-medium transition-colors duration-150 cursor-pointer"
            :class="[
              sidebarItemClass(route.name === 'settings'),
              isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2.5',
            ]"
            :aria-current="route.name === 'settings' ? 'page' : undefined"
            data-testid="nav-settings"
            @click="router.push({ name: 'settings' })"
          >
            <span
              v-if="route.name === 'settings'"
              aria-hidden="true"
              data-testid="nav-active-pill"
              class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[10px]"
            />
            <Settings
              class="relative z-10 size-[16px] shrink-0"
              :class="route.name === 'settings' && 'text-action'"
              :stroke-width="1.9"
            />
            <span :class="isSidebarCollapsed ? 'sr-only' : 'relative z-10 truncate'">系统设置</span>
          </button>
        </UiTooltip>
      </div>
    </nav>

    <!-- Soft Floating Footer: Classic Rollback, Theme & Account -->
    <div class="shrink-0 space-y-1.5 px-2.5 pb-2.5 pt-2">
      <div class="mx-1 mb-1.5 h-px bg-[var(--cv-hairline)]" aria-hidden="true" />
      <div
        class="flex items-center gap-1"
        :class="isSidebarCollapsed ? 'flex-col' : 'justify-between'"
      >
        <UiTooltip content="一键回归经典稳定工作台 UI" side="right">
          <button
            type="button"
            class="cv-mac-tactile inline-flex items-center gap-2 rounded-[10px] text-xs font-medium text-fg-muted transition-colors hover:bg-black/[0.045] dark:hover:bg-white/[0.07] hover:text-fg cursor-pointer"
            :class="isSidebarCollapsed ? 'size-8.5 justify-center px-0' : 'h-8 flex-1 justify-start px-2.5'"
            aria-label="回归经典稳定工作台"
            data-testid="btn-shell-toggle-ui-style"
            @click="emit('toggle-ui-style', $event)"
          >
            <RotateCcw class="size-3.5 shrink-0" />
            <span v-if="!isSidebarCollapsed" class="truncate">经典 UI</span>
          </button>
        </UiTooltip>

        <button
          type="button"
          :title="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
          :aria-label="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
          class="cv-mac-tactile inline-flex shrink-0 items-center justify-center rounded-[10px] text-fg-muted transition-colors hover:bg-black/[0.045] dark:hover:bg-white/[0.07] hover:text-fg cursor-pointer"
          :class="isSidebarCollapsed ? 'size-8.5' : 'size-8'"
          data-testid="btn-toggle-theme"
          @click="emit('toggle-theme', $event)"
        >
          <Sun v-if="theme === 'dark'" class="size-4" />
          <Moon v-else class="size-4" />
        </button>
      </div>

      <AccountMenu :variant="isSidebarCollapsed ? 'sidebar-compact' : 'sidebar'" />
    </div>
  </aside>
</template>
