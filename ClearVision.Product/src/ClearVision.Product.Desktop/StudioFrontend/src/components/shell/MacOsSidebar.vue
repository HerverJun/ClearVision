<script setup lang="ts">
import { computed } from 'vue';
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
    ? 'text-action font-semibold'
    : 'text-fg-muted hover:bg-surface-hover/75 hover:text-fg';
}
</script>

<template>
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
    <nav class="flex flex-1 min-h-0 flex-col gap-4 overflow-y-auto px-2.5 py-2" aria-label="主导航">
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
</template>
