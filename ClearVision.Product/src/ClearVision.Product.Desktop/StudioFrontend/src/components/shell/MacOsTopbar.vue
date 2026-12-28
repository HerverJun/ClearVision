<!--
  Modern Apple macOS Tahoe Frameless 3-Zone Floating Toolbar.
  Leading: Glass Sidebar Toggle + Primary Route Title (no duplicate in-page title)
  Center:  Xcode 27 Style Centered Liquid Glass Active Project Status Capsule
  Trailing: Independently Grouped Liquid Glass Action Capsules + Circular Search
-->
<script setup lang="ts">
import { computed } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { Eye, Search, PanelLeft } from 'lucide-vue-next';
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
const router = useRouter();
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

function handleProjectPillClick(): void {
  if (!workspace.currentProject || isWorkspaceRoute.value) return;
  void router.push({ name: 'workspace', params: { id: workspace.currentProject.id } });
}
</script>

<template>
  <header
    class="cv-mac-topbar relative z-10 flex h-[52px] shrink-0 items-center justify-between gap-3 pl-3 select-none transition-opacity duration-150"
    :class="[
      desktop.isDesktopHost ? 'cv-window-drag pr-0' : 'pr-3.5',
      desktop.isDesktopHost && !desktop.isActive && 'text-fg-muted',
    ]"
    data-testid="studio-titlebar"
    @mousedown="onDragMouseDown"
    @dblclick="onDragDblClick"
    @contextmenu="onDragContextMenu"
  >
    <!-- Leading: Floating Glass Sidebar Toggle + Single Authoritative Route Title -->
    <div
      class="cv-window-no-drag flex min-w-0 shrink-0 items-center gap-2.5 transition-opacity duration-150"
      :class="desktop.isDesktopHost && !desktop.isActive && 'opacity-70'"
    >
      <UiTooltip :content="isSidebarCollapsed ? '展开侧栏' : '收起侧栏'" side="bottom">
        <button
          type="button"
          class="cv-mac-glass-btn inline-flex size-8 shrink-0 items-center justify-center rounded-full text-fg-muted hover:text-fg cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/35"
          :aria-label="isSidebarCollapsed ? '展开侧栏' : '收起侧栏'"
          data-testid="btn-toggle-sidebar"
          @click="emit('toggle-sidebar')"
        >
          <PanelLeft class="size-[15px]" :stroke-width="1.9" />
        </button>
      </UiTooltip>

      <DesktopAppMenu
        v-if="desktop.isDesktopHost && isSidebarCollapsed"
        :is-debug="desktop.isDebug"
        variant="macos"
        trigger-class="cv-mac-glass-btn inline-flex size-8 shrink-0 items-center justify-center rounded-full text-fg-muted hover:text-fg cursor-pointer"
        @open-command-palette="emit('open-command-palette')"
        @desktop-force-reload="emit('desktop-force-reload')"
        @desktop-clear-cache="emit('desktop-clear-cache')"
        @desktop-open-devtools="emit('desktop-open-devtools')"
      />

      <h1
        v-if="!isWorkspaceRoute || !workspace.currentProject"
        class="truncate text-[15px] font-semibold tracking-[-0.02em] text-fg"
      >
        {{ currentRouteTitle }}
      </h1>
    </div>

    <!-- Center: Xcode 27 Style Centered Project Status Capsule & Native Drag Region -->
    <div
      class="flex flex-1 min-w-6 h-full items-center justify-center px-2"
      data-testid="titlebar-drag-spacer"
    >
      <component
        :is="isWorkspaceRoute ? 'div' : 'button'"
        v-if="workspace.currentProject"
        :type="isWorkspaceRoute ? undefined : 'button'"
        class="cv-window-no-drag cv-mac-glass-pill flex h-8 min-w-0 max-w-[340px] items-center gap-2 rounded-full px-3 transition-all"
        :class="!isWorkspaceRoute && 'cursor-pointer hover:brightness-[1.03]'"
        :title="isWorkspaceRoute ? workspace.currentProject.name : `返回工作台：${workspace.currentProject.name}`"
        data-testid="topbar-project-context"
        @click="handleProjectPillClick"
      >
        <span
          class="size-2 shrink-0 rounded-full"
          :class="workspace.dirty ? 'bg-warn shadow-[0_0_6px_rgba(255,159,10,0.55)]' : 'bg-ok shadow-[0_0_6px_rgba(48,209,88,0.45)]'"
          :title="workspace.dirty ? '当前工程有未保存修改' : '当前工程已同步'"
        />
        <span class="truncate text-[12.5px] font-semibold tracking-[-0.01em] text-fg">
          {{ workspace.currentProject.name }}
        </span>
        <UiBadge
          v-if="workspace.persistenceRevision !== null"
          mono
          pill
          class="shrink-0 border-transparent bg-black/[0.055] dark:bg-white/[0.09] px-1.5 py-0 text-[10.5px] text-fg-muted"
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
      </component>
    </div>

    <!-- Trailing: Independently Grouped Liquid Glass Capsules + Circular Search -->
    <div class="cv-window-no-drag flex h-full items-center shrink-0">
      <div
        class="flex items-center gap-2 transition-opacity duration-150"
        :class="[
          desktop.isDesktopHost ? 'pr-2' : '',
          desktop.isDesktopHost && !desktop.isActive && 'opacity-70',
        ]"
      >
        <!-- Multi-Group Route Actions Slot (each route teleports semantic glass capsule groups) -->
        <div
          id="studio-topbar-actions"
          data-testid="studio-topbar-actions"
          class="flex items-center gap-2 empty:hidden min-w-0 shrink-0"
        />

        <span
          v-if="auth.isReadOnlyRole"
          class="inline-flex h-8 shrink-0 items-center gap-1 rounded-full bg-info-soft px-2.5 text-[11px] font-medium text-info-soft-fg"
          title="当前账号为只读浏览模式"
          data-testid="footer-readonly-badge"
        >
          <Eye class="size-3 shrink-0" />
          <span>只读</span>
        </span>

        <UiTooltip content="全局命令与算子快搜" shortcut="Ctrl+K">
          <button
            type="button"
            aria-label="全局命令与算子快搜"
            class="cv-mac-glass-btn inline-flex size-8 items-center justify-center rounded-full text-fg-muted hover:text-fg cursor-pointer shrink-0 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/35"
            data-testid="btn-command-palette"
            @click="emit('open-command-palette')"
          >
            <Search class="size-[14.5px] shrink-0" :stroke-width="2" />
          </button>
        </UiTooltip>
      </div>

      <DesktopWindowControls v-if="desktop.isDesktopHost" variant="overlay" />
    </div>
  </header>
</template>
