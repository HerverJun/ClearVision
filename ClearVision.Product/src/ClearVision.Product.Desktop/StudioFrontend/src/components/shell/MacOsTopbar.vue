<script setup lang="ts">
import { computed } from 'vue';
import { useRoute } from 'vue-router';
import { ChevronRight, Eye, Search, PanelLeft } from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useWorkspaceStore } from '@/stores/workspace';
import { useDesktopWindow } from '@/lib/desktopWindow';
import DesktopAppMenu from '@/components/shell/DesktopAppMenu.vue';
import DesktopWindowControls from '@/components/shell/DesktopWindowControls.vue';
import UiBadge from '@/components/ui/UiBadge.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';

defineProps<{
  isSidebarCollapsed: boolean;
}>();

const emit = defineEmits<{
  'toggle-sidebar': [];
  'open-command-palette': [];
  'desktop-force-reload': [];
  'desktop-clear-cache': [];
  'desktop-open-devtools': [];
}>();

const route = useRoute();
const auth = useAuthStore();
const workspace = useWorkspaceStore();
const {
  state: desktop,
  onDragMouseDown,
  onDragDblClick,
  onDragContextMenu,
} = useDesktopWindow();

const isWorkspaceRoute = computed(() => route.name === 'workspace');

const currentRouteTitle = computed(() => {
  switch (route.name) {
    case 'projects':
      return '工程管理';
    case 'workspace':
      return '流程工作台';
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
</script>

<template>
  <header
    class="cv-mac-topbar relative z-10 flex h-[48px] shrink-0 items-center justify-between gap-2.5 pl-3 select-none transition-opacity duration-150"
    :class="[
      desktop.isDesktopHost ? 'cv-window-drag pr-0' : 'pr-3.5',
      desktop.isDesktopHost && !desktop.isActive && 'text-fg-muted',
    ]"
    data-testid="studio-titlebar"
    @mousedown="onDragMouseDown"
    @dblclick="onDragDblClick"
    @contextmenu="onDragContextMenu"
  >
    <!-- Leading: Sidebar Toggle + Clean Breadcrumb / Active Project Context -->
    <div
      class="cv-window-no-drag flex min-w-0 items-center gap-1.5 transition-opacity duration-150"
      :class="desktop.isDesktopHost && !desktop.isActive && 'opacity-70'"
    >
      <UiTooltip :content="isSidebarCollapsed ? '展开侧栏' : '收起侧栏'" side="bottom">
        <button
          type="button"
          class="inline-flex size-7.5 shrink-0 items-center justify-center rounded-lg text-fg-muted transition-colors hover:bg-surface-hover/80 hover:text-fg cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/30"
          :aria-label="isSidebarCollapsed ? '展开侧栏' : '收起侧栏'"
          data-testid="btn-toggle-sidebar"
          @click="emit('toggle-sidebar')"
        >
          <PanelLeft class="size-[16px]" :stroke-width="1.85" />
        </button>
      </UiTooltip>

      <!-- Compact Desktop App Menu trigger when sidebar is collapsed -->
      <DesktopAppMenu
        v-if="desktop.isDesktopHost && isSidebarCollapsed"
        :is-debug="desktop.isDebug"
        variant="macos"
        trigger-class="inline-flex size-7.5 shrink-0 items-center justify-center rounded-lg text-fg-muted hover:bg-surface-hover/80 hover:text-fg transition-colors cursor-pointer"
        @open-command-palette="emit('open-command-palette')"
        @desktop-force-reload="emit('desktop-force-reload')"
        @desktop-clear-cache="emit('desktop-clear-cache')"
        @desktop-open-devtools="emit('desktop-open-devtools')"
      />

      <span class="h-3.5 w-px bg-[var(--cv-hairline)] shrink-0" aria-hidden="true" />

      <span
        v-if="!isWorkspaceRoute || !workspace.currentProject"
        class="truncate pl-1 text-[13px] font-medium text-fg-muted"
      >
        {{ currentRouteTitle }}
      </span>

      <ChevronRight
        v-if="workspace.currentProject && !isWorkspaceRoute"
        class="size-3.5 shrink-0 text-fg-subtle/70"
        aria-hidden="true"
      />

      <!-- Active Project Context Chip -->
      <div
        v-if="workspace.currentProject"
        class="cv-mac-glass-pill flex h-7 min-w-0 max-w-[300px] items-center gap-1.5 rounded-full px-2.5"
        data-testid="topbar-project-context"
      >
        <span
          class="size-1.5 shrink-0 rounded-full"
          :class="workspace.dirty ? 'bg-warn' : 'bg-ok'"
          :title="workspace.dirty ? '当前工程有未保存修改' : '当前工程已同步'"
        />
        <span
          class="truncate text-[12px] font-semibold text-fg"
          :title="workspace.currentProject.name"
        >
          {{ workspace.currentProject.name }}
        </span>
        <UiBadge
          v-if="workspace.persistenceRevision !== null"
          mono
          pill
          class="shrink-0 border-transparent bg-toolbar px-1.5 py-0 text-[10.5px]"
          data-testid="workspace-revision-badge"
        >
          rev #{{ workspace.persistenceRevision }}
        </UiBadge>
        <span
          v-if="workspace.dirty"
          class="shrink-0 rounded-full bg-warn-soft px-1.5 py-0 text-[10.5px] font-medium text-warn-soft-fg"
        >
          未保存
        </span>
      </div>
    </div>

    <!-- Center: Native Window Drag Region -->
    <div
      class="flex-1 min-w-6 h-full"
      aria-hidden="true"
      data-testid="titlebar-drag-spacer"
    />

    <!-- Trailing: Teleported Route Actions + Command Palette + Readonly + Window Controls -->
    <div class="cv-window-no-drag flex h-full items-center shrink-0">
      <div
        class="flex items-center gap-2 transition-opacity duration-150"
        :class="[
          desktop.isDesktopHost ? 'pr-2' : '',
          desktop.isDesktopHost && !desktop.isActive && 'opacity-70',
        ]"
      >
        <!-- Route Actions Slot (auto-hides when empty) -->
        <div
          id="studio-topbar-actions"
          data-testid="studio-topbar-actions"
          class="cv-mac-glass-pill flex items-center gap-1 rounded-full px-1.5 py-0.5 empty:hidden min-w-0 shrink-0"
        />

        <UiTooltip content="全局命令与算子快搜" shortcut="Ctrl+K">
          <button
            type="button"
            aria-label="全局命令与算子快搜"
            class="cv-mac-glass-pill inline-flex h-7.5 items-center gap-1.5 rounded-full px-2.5 text-xs text-fg-muted hover:text-fg transition-colors cursor-pointer shrink-0"
            data-testid="btn-command-palette"
            @click="emit('open-command-palette')"
          >
            <Search class="size-3.5 shrink-0" />
            <span class="hidden lg:inline">搜索</span>
            <kbd class="hidden xl:inline rounded bg-toolbar px-1.5 py-0.25 font-mono text-[10px] text-fg-subtle">Ctrl+K</kbd>
          </button>
        </UiTooltip>

        <span
          v-if="auth.isReadOnlyRole"
          class="inline-flex h-7 shrink-0 items-center gap-1 rounded-full bg-info-soft px-2.5 text-[11px] font-medium text-info-soft-fg"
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
</template>
