<!--
  Pure macOS Native Edge-to-Edge Source-List Sidebar (v2).
  Inspired by Apple HIG Source Lists, Xcode Navigator & 21st.dev/@arunjdass + @dhxwhy.
  Full-height 1px hairline split; auto-slims to 54px Icon Rail on secondary-rail routes.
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
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useInspectionStore } from '@/stores/inspection';
import { useWorkspaceStore } from '@/stores/workspace';
import { Capabilities } from '@/lib/permissions';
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

const isWorkspaceActive = computed(() => route.name === 'workspace');
const isProjectsActive = computed(() => route.name === 'projects');

const activeProjectId = computed(() => {
  const fromRoute = typeof route.params.id === 'string' && route.params.id ? route.params.id : null;
  const fromQuery = typeof route.query.projectId === 'string' && route.query.projectId ? route.query.projectId : null;
  if (route.name === 'inspection') {
    return inspectionStore.projectId ?? fromQuery ?? workspace.currentProject?.id ?? null;
  }
  return fromRoute ?? fromQuery ?? workspace.currentProject?.id ?? inspectionStore.projectId ?? null;
});

const canUseAuthoringTools = computed(() => !auth.isAuthenticated || auth.canEditProject);
const canViewStations = computed(
  () =>
    !auth.isAuthenticated ||
    auth.hasCapability(Capabilities.STATION_SENSITIVE_READ) ||
    auth.hasCapability(Capabilities.STATION_PACKAGES_READ)
);
const canViewResults = computed(
  () => !auth.isAuthenticated || auth.hasCapability(Capabilities.INSPECTION_RESULTS_READ)
);
const canOpenSettings = computed(() => !auth.isAuthenticated || !auth.isReadOnlyRole);

const productionNavItems = computed(() =>
  [
    { name: 'inspection', label: '实时检测', icon: Play, testId: 'nav-inspection', visible: true },
    { name: 'results', label: '历史追溯', icon: History, testId: 'nav-results', visible: canViewResults.value },
    { name: 'stations', label: '工位监控', icon: Server, testId: 'nav-stations', visible: canViewStations.value },
    { name: 'unsupervised', label: '无监督模型', icon: Layers, testId: 'nav-unsupervised', visible: canUseAuthoringTools.value },
  ].filter((item) => item.visible)
);

function navigateProductionRoute(name: string): void {
  if ((name === 'inspection' || name === 'results') && activeProjectId.value) {
    void router.push({ name, query: { projectId: activeProjectId.value } });
    return;
  }
  void router.push({ name });
}

function sidebarItemClass(active: boolean): string {
  return active
    ? 'text-action-soft-fg dark:text-fg font-semibold'
    : 'text-fg-muted hover:bg-black/[0.045] dark:hover:bg-white/[0.06] hover:text-fg';
}
</script>

<template>
  <aside
    class="cv-mac-sidebar relative z-20 flex shrink-0 flex-col transition-[width] duration-200 ease-[cubic-bezier(0.22,1,0.36,1)] select-none"
    :class="isSidebarCollapsed ? 'w-[54px]' : 'w-[216px]'"
    aria-label="侧栏主导航"
    data-testid="macos-sidebar"
  >
    <!-- 48px Brand Header aligned edge-to-edge with 48px Unified Topbar -->
    <div
      class="flex h-[48px] shrink-0 items-center justify-between gap-1.5 border-b border-[var(--cv-hairline)]"
      :class="[isSidebarCollapsed ? 'px-2 justify-center' : 'px-3', desktop.isDesktopHost && 'cv-window-drag']"
      @mousedown="onDragMouseDown"
      @dblclick="onDragDblClick"
      @contextmenu="onDragContextMenu"
    >
      <div
        class="cv-window-no-drag flex min-w-0 items-center gap-2"
        :title="brandTitle"
      >
        <ClearVisionLogo class="size-[19px] shrink-0" />
        <span
          class="flex min-w-0 items-center gap-1.5 text-[13.5px] font-semibold tracking-[-0.02em] text-fg"
          :class="isSidebarCollapsed && 'sr-only'"
          data-testid="shell-brand-title"
        >
          <span class="truncate">{{ brandTitle }}</span>
          <span
            aria-hidden="true"
            class="size-1.5 shrink-0 rounded-full bg-brand"
          />
        </span>
      </div>

      <DesktopAppMenu
        v-if="desktop.isDesktopHost && !isSidebarCollapsed"
        :is-debug="desktop.isDebug"
        variant="macos"
        trigger-class="cv-window-no-drag cv-mac-toolbar-btn size-7 shrink-0 cursor-pointer"
        @open-command-palette="emit('open-command-palette')"
        @desktop-force-reload="emit('desktop-force-reload')"
        @desktop-clear-cache="emit('desktop-clear-cache')"
        @desktop-open-devtools="emit('desktop-open-devtools')"
      />
    </div>

    <!-- Compact Source List Navigation -->
    <nav class="flex flex-1 min-h-0 flex-col gap-3.5 overflow-y-auto px-2 py-2.5" aria-label="主导航">
      <!-- Group 1: Authoring & AI -->
      <div class="space-y-0.5">
        <div
          v-if="!isSidebarCollapsed"
          class="px-2 pb-1 text-[11px] font-semibold tracking-[0.02em] text-fg-subtle"
        >
          创作与编排
        </div>

        <UiTooltip :content="isSidebarCollapsed ? '工程管理' : ''" side="right">
          <button
            type="button"
            class="relative flex h-8 w-full items-center rounded-[7px] text-[13px] font-medium transition-colors duration-120 cursor-pointer"
            :class="[
              sidebarItemClass(isProjectsActive),
              isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2',
            ]"
            :aria-current="isProjectsActive ? 'page' : undefined"
            data-testid="nav-projects"
            @click="router.push({ name: 'projects' })"
          >
            <span
              v-if="isProjectsActive"
              aria-hidden="true"
              data-testid="nav-active-pill"
              class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[7px]"
            />
            <FolderKanban
              class="relative z-10 size-[15px] shrink-0"
              :class="isProjectsActive && 'text-action'"
              :stroke-width="1.9"
            />
            <span :class="isSidebarCollapsed ? 'sr-only' : 'relative z-10 truncate'">工程管理</span>
          </button>
        </UiTooltip>

        <UiTooltip
          :content="
            activeProjectId
              ? `流程工作台：${workspace.currentProject?.name || '已选工程'}`
              : '请先在工程管理中打开工程'
          "
          side="right"
        >
          <button
            type="button"
            class="relative flex h-8 w-full items-center rounded-[7px] text-[13px] font-medium transition-colors duration-120 cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
            :disabled="!activeProjectId"
            :class="[
              sidebarItemClass(isWorkspaceActive),
              isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2',
            ]"
            :aria-current="isWorkspaceActive ? 'page' : undefined"
            data-testid="nav-workspace"
            @click="activeProjectId && router.push({ name: 'workspace', params: { id: activeProjectId } })"
          >
            <span
              v-if="isWorkspaceActive"
              aria-hidden="true"
              data-testid="nav-active-pill"
              class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[7px]"
            />
            <Workflow
              class="relative z-10 size-[15px] shrink-0"
              :class="isWorkspaceActive && 'text-action'"
              :stroke-width="1.9"
            />
            <span :class="isSidebarCollapsed ? 'sr-only' : 'relative z-10 truncate'">流程工作台</span>
            <span
              v-if="!isSidebarCollapsed && workspace.currentProject"
              class="relative z-10 ml-auto size-1.5 shrink-0 rounded-full"
              :class="workspace.dirty ? 'bg-warn' : 'bg-brand'"
            />
          </button>
        </UiTooltip>

        <UiTooltip v-if="canUseAuthoringTools" :content="isSidebarCollapsed ? 'AI 视觉助手' : ''" side="right">
          <button
            type="button"
            class="relative flex h-8 w-full items-center rounded-[7px] text-[13px] font-medium transition-colors duration-120 cursor-pointer"
            :class="[
              sidebarItemClass(route.name === 'ai'),
              isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2',
            ]"
            :aria-current="route.name === 'ai' ? 'page' : undefined"
            data-testid="nav-ai"
            @click="router.push({ name: 'ai' })"
          >
            <span
              v-if="route.name === 'ai'"
              aria-hidden="true"
              data-testid="nav-active-pill"
              class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[7px]"
            />
            <Bot
              class="relative z-10 size-[15px] shrink-0"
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
          class="px-2 pb-1 text-[11px] font-semibold tracking-[0.02em] text-fg-subtle"
        >
          产线与监控
        </div>
        <div v-else class="mx-2 my-1 h-px bg-[var(--cv-hairline)]" aria-hidden="true" />

        <UiTooltip
          v-for="item in productionNavItems"
          :key="item.name"
          :content="isSidebarCollapsed ? item.label : ''"
          side="right"
        >
          <button
            type="button"
            class="relative flex h-8 w-full items-center rounded-[7px] text-[13px] font-medium transition-colors duration-120 cursor-pointer"
            :class="[
              sidebarItemClass(route.name === item.name),
              isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2',
            ]"
            :aria-current="route.name === item.name ? 'page' : undefined"
            :data-testid="item.testId"
            @click="navigateProductionRoute(item.name)"
          >
            <span
              v-if="route.name === item.name"
              aria-hidden="true"
              data-testid="nav-active-pill"
              class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[7px]"
            />
            <component
              :is="item.icon"
              class="relative z-10 size-[15px] shrink-0"
              :class="route.name === item.name && 'text-action'"
              :stroke-width="1.9"
            />
            <span :class="isSidebarCollapsed ? 'sr-only' : 'relative z-10 truncate'">{{ item.label }}</span>
            <span
              v-if="item.name === 'inspection' && inspectionStore.isRealtimeRunning"
              class="relative z-10 flex size-2 shrink-0"
              :class="isSidebarCollapsed ? 'absolute top-1.5 right-1.5' : 'ml-auto'"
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
      <div v-if="canOpenSettings" class="mt-auto space-y-0.5 pt-2">
        <div
          v-if="!isSidebarCollapsed"
          class="px-2 pb-1 text-[11px] font-semibold tracking-[0.02em] text-fg-subtle"
        >
          系统
        </div>
        <div v-else class="mx-2 my-1 h-px bg-[var(--cv-hairline)]" aria-hidden="true" />

        <UiTooltip :content="isSidebarCollapsed ? '系统设置' : ''" side="right">
          <button
            type="button"
            class="relative flex h-8 w-full items-center rounded-[7px] text-[13px] font-medium transition-colors duration-120 cursor-pointer"
            :class="[
              sidebarItemClass(route.name === 'settings'),
              isSidebarCollapsed ? 'justify-center px-0' : 'gap-2.5 px-2',
            ]"
            :aria-current="route.name === 'settings' ? 'page' : undefined"
            data-testid="nav-settings"
            @click="router.push({ name: 'settings' })"
          >
            <span
              v-if="route.name === 'settings'"
              aria-hidden="true"
              data-testid="nav-active-pill"
              class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[7px]"
            />
            <Settings
              class="relative z-10 size-[15px] shrink-0"
              :class="route.name === 'settings' && 'text-action'"
              :stroke-width="1.9"
            />
            <span :class="isSidebarCollapsed ? 'sr-only' : 'relative z-10 truncate'">系统设置</span>
          </button>
        </UiTooltip>
      </div>
    </nav>

    <!-- Hairline Footer: Account & Theme Toggle -->
    <div class="shrink-0 border-t border-[var(--cv-hairline)] p-2">
      <div
        class="flex items-center gap-1"
        :class="isSidebarCollapsed ? 'flex-col' : 'justify-between'"
      >
        <div class="min-w-0 flex-1">
          <AccountMenu :variant="isSidebarCollapsed ? 'sidebar-compact' : 'sidebar'" />
        </div>

        <UiTooltip :content="theme === 'dark' ? '切换浅色主题' : '切换深色主题'" side="right">
          <button
            type="button"
            :title="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
            :aria-label="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
            class="cv-mac-toolbar-btn size-8 shrink-0 cursor-pointer"
            data-testid="btn-toggle-theme"
            @click="emit('toggle-theme', $event)"
          >
            <Sun v-if="theme === 'dark'" class="size-4" />
            <Moon v-else class="size-4" />
          </button>
        </UiTooltip>
      </div>
    </div>
  </aside>
</template>
