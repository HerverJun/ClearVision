<!--
  Apple Pro Creative App Unified Document Titlebar (Final Cut Pro / Figma / Reality Composer).
  - Document Mode (Workspace / Inspection):
      Leading:  Back to Projects + Brand Mark + Project Context (or Inspection selector slot)
      Center:   Apple Pro Mode Switcher (编排 | 检测 | 追溯 | AI)
      Trailing: Focused Mode Actions + Theme + Quick Search
  - Browser Mode (Projects / Results / Stations / Settings / AI):
      Leading:  Sidebar Toggle + Route Title
      Center:   Active Project Context Pill
      Trailing: Route Actions + Quick Search
-->
<script setup lang="ts">
import { computed, ref } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import {
  Eye,
  PanelLeft,
  Play,
  Search,
  Square,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useInspectionStore } from '@/stores/inspection';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import { useDesktopWindow } from '@/lib/desktopWindow';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import DesktopAppMenu from '@/components/shell/DesktopAppMenu.vue';
import DesktopWindowControls from '@/components/shell/DesktopWindowControls.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';

withDefaults(
  defineProps<{
    theme?: 'dark' | 'light';
    isSidebarCollapsed: boolean;
  }>(),
  {
    theme: 'light',
  }
);

const emit = defineEmits<{
  'toggle-sidebar': [];
  'toggle-theme': [event?: MouseEvent];
  'open-command-palette': [];
  'desktop-force-reload': [];
  'desktop-clear-cache': [];
  'desktop-open-devtools': [];
}>();

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();
const inspection = useInspectionStore();
const projectsStore = useProjectsStore();
const workspace = useWorkspaceStore();
const {
  state: desktop,
  onDragMouseDown,
  onDragDblClick,
  onDragContextMenu,
} = useDesktopWindow();

const stoppingFromTopbar = ref(false);
const isWorkspaceRoute = computed(() => route.name === 'workspace');
const isInspectionRoute = computed(() => route.name === 'inspection');
const isToolbarDenseRoute = computed(
  () => route.name === 'inspection' || route.name === 'results' || route.name === 'stations'
);

const activeProjectInfo = computed(() => {
  if (workspace.currentProject) {
    return {
      id: workspace.currentProject.id,
      name: workspace.currentProject.name,
      dirty: workspace.dirty,
    };
  }
  const inspId = inspection.projectId;
  if (inspId) {
    const found = projectsStore.projects.find((p) => p.id === inspId);
    return { id: inspId, name: found?.name || '当前工程', dirty: false };
  }
  return null;
});

const currentRouteTitle = computed(() => {
  switch (route.name) {
    case 'projects': return '工程管理';
    case 'workspace': return '流程工作台';
    case 'inspection': return '实时检测';
    case 'results': return '历史追溯';
    case 'stations': return '工位监控';
    case 'unsupervised': return '无监督模型';
    case 'ai': return 'AI 视觉助手';
    case 'settings': return '系统设置';
    default: return 'ClearVision';
  }
});

function handleProjectPillClick(): void {
  const active = activeProjectInfo.value;
  if (!active || isWorkspaceRoute.value) return;
  void router.push({ name: 'workspace', params: { id: active.id } });
}

function goBackToInspection(): void {
  const targetId = inspection.projectId ?? activeProjectInfo.value?.id;
  void router.push(targetId ? { name: 'inspection', query: { projectId: targetId } } : { name: 'inspection' });
}

async function handleGlobalStopInspection(): Promise<void> {
  const targetId = inspection.projectId ?? activeProjectInfo.value?.id;
  if (!targetId || stoppingFromTopbar.value) return;
  stoppingFromTopbar.value = true;
  try {
    await inspection.stopRealtime(targetId);
    pushToast('已停止实时检测', 'info');
  } catch (err) {
    if (!isStaleSessionError(err)) {
      pushToast(describeApiError(err, '停止实时检测失败'), 'error');
    }
  } finally {
    stoppingFromTopbar.value = false;
  }
}
</script>

<template>
  <header
    class="cv-mac-topbar relative z-20 flex h-[46px] shrink-0 items-center justify-between gap-2 pl-2.5 select-none transition-colors duration-150"
    :class="[
      desktop.isDesktopHost ? 'cv-window-drag pr-0' : 'pr-3',
      desktop.isDesktopHost && !desktop.isActive && 'text-fg-muted',
    ]"
    data-testid="studio-titlebar"
    @mousedown="onDragMouseDown"
    @dblclick="onDragDblClick"
    @contextmenu="onDragContextMenu"
  >
    <!-- Leading Zone -->
    <div
      class="cv-window-no-drag flex min-w-0 shrink items-center gap-1.5 transition-opacity duration-150"
      :class="desktop.isDesktopHost && !desktop.isActive && 'opacity-70'"
      data-testid="topbar-leading-zone"
    >
      <UiTooltip :content="isSidebarCollapsed ? '展开侧栏' : '收起侧栏'" side="bottom">
        <button
          type="button"
          class="cv-mac-toolbar-btn size-7.5 shrink-0 cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/35"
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
        trigger-class="cv-mac-toolbar-btn size-7.5 shrink-0 cursor-pointer"
        @open-command-palette="emit('open-command-palette')"
        @desktop-force-reload="emit('desktop-force-reload')"
        @desktop-clear-cache="emit('desktop-clear-cache')"
        @desktop-open-devtools="emit('desktop-open-devtools')"
      />

      <h1 class="truncate text-[14px] font-semibold tracking-[-0.015em] text-fg">
        {{ currentRouteTitle }}
      </h1>

      <button
        v-if="activeProjectInfo && !isToolbarDenseRoute"
        type="button"
        class="cv-mac-glass-pill ml-1 flex h-7 min-w-0 max-w-[240px] items-center gap-1.5 rounded-[8px] px-2.5 transition-colors cursor-pointer hover:bg-surface-2"
        :title="isWorkspaceRoute ? activeProjectInfo.name : `返回工作台：${activeProjectInfo.name}`"
        data-testid="topbar-project-context"
        @click="handleProjectPillClick"
      >
        <span
          class="size-1.5 shrink-0 rounded-full"
          :class="activeProjectInfo.dirty ? 'bg-warn' : 'bg-brand'"
        />
        <span class="truncate text-[12.5px] font-medium text-fg">
          {{ activeProjectInfo.name }}
        </span>
      </button>
    </div>

    <!-- Center Drag Spacer -->
    <div class="flex flex-1 h-full items-center justify-center min-w-[24px]" data-testid="titlebar-drag-spacer" />

    <!-- Trailing Zone -->
    <div class="cv-window-no-drag flex h-full items-center shrink-0">
      <div
        class="flex items-center gap-1.5 transition-opacity duration-150"
        :class="[
          desktop.isDesktopHost ? 'pr-2' : '',
          desktop.isDesktopHost && !desktop.isActive && 'opacity-70',
        ]"
      >
        <!-- Global Running Inspection Indicator (visible outside InspectionView) -->
        <div
          v-if="inspection.isRealtimeRunning && !isInspectionRoute"
          class="inline-flex h-7 items-center gap-1.5 rounded-[8px] border border-ok/30 bg-ok-soft px-2 text-[11.5px] font-medium text-ok-soft-fg"
          data-testid="topbar-running-inspection-indicator"
        >
          <span class="size-1.5 rounded-full bg-ok animate-pulse" />
          <span class="hidden sm:inline">实时检测运行中</span>
          <button
            type="button"
            class="inline-flex items-center gap-0.5 rounded px-1.5 py-0.5 text-[11px] font-semibold hover:bg-surface/60 cursor-pointer"
            data-testid="topbar-btn-return-inspection"
            @click="goBackToInspection"
          >
            <Play class="size-2.5" />
            <span>返回</span>
          </button>
          <button
            type="button"
            :disabled="stoppingFromTopbar"
            class="inline-flex items-center gap-0.5 rounded px-1.5 py-0.5 text-[11px] font-semibold text-ng hover:bg-ng-soft cursor-pointer disabled:opacity-50"
            data-testid="topbar-btn-stop-inspection"
            @click="handleGlobalStopInspection"
          >
            <Square class="size-2.5" />
            <span>停止</span>
          </button>
        </div>

        <div
          id="studio-topbar-actions"
          data-testid="studio-topbar-actions"
          class="flex items-center gap-1.5 empty:hidden min-w-0 shrink-0"
        />

        <span
          v-if="auth.isReadOnlyRole"
          class="inline-flex h-7 shrink-0 items-center gap-1 rounded-[7px] bg-info-soft px-2 text-[11px] font-medium text-info-soft-fg"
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
            class="cv-mac-toolbar-btn size-7 cursor-pointer shrink-0"
            data-testid="btn-command-palette"
            @click="emit('open-command-palette')"
          >
            <Search class="size-[14px] shrink-0" :stroke-width="2" />
          </button>
        </UiTooltip>
      </div>

      <DesktopWindowControls v-if="desktop.isDesktopHost" variant="overlay" />
    </div>
  </header>
</template>
