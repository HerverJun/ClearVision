<script setup lang="ts">
import { computed } from 'vue';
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
  Layers,
  Bot,
  Settings,
  Eye,
  Search,
  Sparkles,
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
</script>

<template>
  <div class="flex h-full w-full flex-col bg-bg text-fg overflow-clip" data-testid="classic-app-shell">
    <!-- Classic Unified 42px Frameless Desktop Title & Primary Navigation Chrome -->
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
      <div
        class="cv-window-no-drag flex h-full items-center gap-2 min-w-0 shrink-0 transition-opacity duration-150"
        :class="desktop.isDesktopHost && !desktop.isActive && 'opacity-70'"
      >
        <div class="flex items-center gap-1.5 shrink-0" :title="brandTitle">
          <ClearVisionLogo class="size-[19px] shrink-0" />
          <span
            class="hidden min-[1180px]:inline max-w-36 2xl:max-w-52 truncate text-[13.5px] font-semibold tracking-tight text-fg"
            data-testid="shell-brand-title"
          >
            {{ brandTitle }}
          </span>

          <DesktopAppMenu
            v-if="desktop.isDesktopHost"
            :is-debug="desktop.isDebug"
            variant="classic"
            :side-offset="6"
            trigger-class="inline-flex size-6 items-center justify-center rounded text-fg-subtle hover:bg-surface-hover hover:text-fg transition-colors cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/30"
            @open-command-palette="emit('open-command-palette')"
            @desktop-force-reload="emit('desktop-force-reload')"
            @desktop-clear-cache="emit('desktop-clear-cache')"
            @desktop-open-devtools="emit('desktop-open-devtools')"
          />
        </div>

        <span class="h-3.5 w-px bg-border shrink-0" aria-hidden="true" />

        <nav class="flex flex-nowrap items-center gap-0.5 shrink-0" aria-label="主导航">
          <button
            type="button"
            class="relative inline-flex h-[30px] shrink-0 items-center gap-1 xl:gap-1.5 whitespace-nowrap rounded-md border px-2 xl:px-2.5 text-[12.5px] xl:text-[13px] font-medium transition-colors duration-100 cursor-pointer"
            :class="navButtonClass(isProjectsActive)"
            data-testid="nav-projects"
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
            class="relative inline-flex h-[30px] shrink-0 items-center gap-1 xl:gap-1.5 whitespace-nowrap rounded-md border px-2 xl:px-2.5 text-[12.5px] xl:text-[13px] font-medium transition-colors duration-100 cursor-pointer disabled:opacity-40 disabled:cursor-not-allowed"
            :disabled="!workspace.currentProject"
            :title="workspace.currentProject ? `打开流程工作台：${workspace.currentProject.name}` : '请先在工程列表中打开工程'"
            :class="navButtonClass(isWorkspaceActive)"
            data-testid="nav-workspace"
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
            class="relative inline-flex h-[30px] shrink-0 items-center gap-1 xl:gap-1.5 whitespace-nowrap rounded-md border px-2 xl:px-2.5 text-[12.5px] xl:text-[13px] font-medium transition-colors duration-100 cursor-pointer"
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

      <div
        class="flex-1 min-w-8 h-full"
        aria-hidden="true"
        data-testid="titlebar-drag-spacer"
      />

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
              @click="emit('open-command-palette')"
            >
              <Search class="size-3.5 shrink-0" />
              <span class="hidden xl:inline">快速跳转</span>
              <kbd class="hidden min-[1440px]:inline rounded border border-border bg-toolbar px-1 py-0.25 font-mono text-[11px] text-fg-subtle">Ctrl+K</kbd>
            </button>
          </UiTooltip>

          <UiTooltip content="切换至 Apple macOS 原生风格">
            <button
              type="button"
              aria-label="切换至 Apple macOS 原生风格"
              title="切换至 Apple macOS 原生风格"
              class="inline-flex size-[30px] items-center justify-center rounded-md border border-transparent text-fg-muted hover:border-border hover:bg-surface hover:text-fg transition-colors cursor-pointer shrink-0"
              data-testid="btn-shell-toggle-ui-style"
              @click="emit('toggle-ui-style', $event)"
            >
              <Sparkles class="size-[15px]" />
            </button>
          </UiTooltip>

          <button
            type="button"
            :title="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
            :aria-label="theme === 'dark' ? '切换浅色主题' : '切换深色主题'"
            class="inline-flex size-[30px] items-center justify-center rounded-md border border-transparent text-fg-muted hover:border-border hover:bg-surface hover:text-fg transition-colors cursor-pointer shrink-0"
            data-testid="btn-toggle-theme"
            @click="emit('toggle-theme', $event)"
          >
            <Sun v-if="theme === 'dark'" class="size-[15px]" />
            <Moon v-else class="size-[15px]" />
          </button>

          <span
            v-if="auth.isReadOnlyRole"
            class="inline-flex h-[26px] shrink-0 items-center gap-1 rounded-md border border-info/30 bg-info-soft px-2 text-[11.5px] font-medium text-info-soft-fg"
            title="当前账号为只读浏览模式"
            data-testid="footer-readonly-badge"
          >
            <Eye class="size-3 shrink-0" />
            <span>只读</span>
          </span>

          <AccountMenu />
        </div>

        <template v-if="desktop.isDesktopHost">
          <span class="h-4 w-px bg-border/80 shrink-0" aria-hidden="true" />
          <DesktopWindowControls variant="chrome" />
        </template>
      </div>
    </header>

    <div
      class="cv-context-toolbar flex h-[38px] shrink-0 items-center justify-between gap-3 border-b border-border bg-surface px-3.5"
      data-testid="studio-context-toolbar"
    >
      <div
        v-if="workspace.currentProject"
        class="flex items-center gap-2 min-w-0 max-w-[360px]"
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
        <UiBadge
          v-if="workspace.persistenceRevision !== null"
          mono
          class="shrink-0"
          data-testid="workspace-revision-badge"
        >
          rev #{{ workspace.persistenceRevision }}
        </UiBadge>
        <span
          v-if="workspace.dirty"
          class="shrink-0 rounded bg-warn-soft px-1.5 py-0.25 text-[11px] font-medium text-warn-soft-fg"
        >
          未保存
        </span>
      </div>
      <div v-else class="min-w-0" />

      <div
        id="studio-topbar-actions"
        data-testid="studio-topbar-actions"
        class="flex items-center gap-1.5 min-w-0 shrink-0"
      />
    </div>

    <main class="flex-1 min-h-0 overflow-hidden">
      <slot />
    </main>
  </div>
</template>
