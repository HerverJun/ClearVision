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
import { computed } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import {
  ChevronLeft,
  Eye,
  Moon,
  PanelLeft,
  Search,
  Sun,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useInspectionStore } from '@/stores/inspection';
import { useWorkspaceStore } from '@/stores/workspace';
import { useDesktopWindow } from '@/lib/desktopWindow';
import ClearVisionLogo from '@/components/ui/ClearVisionLogo.vue';
import DesktopAppMenu from '@/components/shell/DesktopAppMenu.vue';
import DesktopWindowControls from '@/components/shell/DesktopWindowControls.vue';
import UiBadge from '@/components/ui/UiBadge.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';

const props = withDefaults(
  defineProps<{
    theme?: 'dark' | 'light';
    isSidebarCollapsed: boolean;
    isDocumentMode?: boolean;
  }>(),
  {
    theme: 'light',
    isDocumentMode: false,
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
const workspace = useWorkspaceStore();
const {
  state: desktop,
  onDragMouseDown,
  onDragDblClick,
  onDragContextMenu,
} = useDesktopWindow();

const isWorkspaceRoute = computed(() => route.name === 'workspace');
const isInspectionRoute = computed(() => route.name === 'inspection');
const isToolbarDenseRoute = computed(
  () => route.name === 'inspection' || route.name === 'results' || route.name === 'stations'
);

const activeProjectId = computed(() => {
  const fromRoute = typeof route.params.id === 'string' && route.params.id ? route.params.id : null;
  const fromQuery = typeof route.query.projectId === 'string' && route.query.projectId ? route.query.projectId : null;
  if (isInspectionRoute.value) {
    return inspection.projectId ?? fromQuery ?? workspace.currentProject?.id ?? null;
  }
  return fromRoute ?? fromQuery ?? workspace.currentProject?.id ?? null;
});

const documentModes = computed(() => [
  {
    id: 'workspace',
    label: '编排',
    active: route.name === 'workspace',
    disabled: !activeProjectId.value,
    go: () => activeProjectId.value && router.push({ name: 'workspace', params: { id: activeProjectId.value } }),
  },
  {
    id: 'inspection',
    label: '检测',
    active: route.name === 'inspection',
    disabled: false,
    go: () => router.push(activeProjectId.value ? { name: 'inspection', query: { projectId: activeProjectId.value } } : { name: 'inspection' }),
  },
  {
    id: 'results',
    label: '追溯',
    active: route.name === 'results',
    disabled: false,
    go: () => router.push(activeProjectId.value ? { name: 'results', query: { projectId: activeProjectId.value } } : { name: 'results' }),
  },
  {
    id: 'ai',
    label: 'AI',
    active: route.name === 'ai',
    disabled: false,
    go: () => router.push({ name: 'ai' }),
  },
]);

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
  if (!workspace.currentProject || isWorkspaceRoute.value) return;
  void router.push({ name: 'workspace', params: { id: workspace.currentProject.id } });
}
</script>

<template>
  <header
    class="cv-mac-topbar relative z-20 flex h-[46px] shrink-0 items-center justify-between gap-1.5 xl:gap-2 pl-2.5 select-none transition-colors duration-150"
    :class="[
      desktop.isDesktopHost ? 'cv-window-drag pr-0' : 'pr-3',
      isInspectionRoute && 'text-slate-100',
      desktop.isDesktopHost && !desktop.isActive && 'text-fg-muted',
    ]"
    :data-darkroom="isInspectionRoute ? 'true' : undefined"
    data-testid="studio-titlebar"
    @mousedown="onDragMouseDown"
    @dblclick="onDragDblClick"
    @contextmenu="onDragContextMenu"
  >
    <!-- Leading Zone (allows project identity / title to shrink cleanly on narrow 1040px windows) -->
    <div
      class="cv-window-no-drag flex min-w-0 shrink items-center gap-1.5 transition-opacity duration-150"
      :class="desktop.isDesktopHost && !desktop.isActive && 'opacity-70'"
      data-testid="topbar-leading-zone"
    >
      <template v-if="props.isDocumentMode">
        <nav aria-label="主导航" class="flex shrink-0 items-center gap-1">
          <UiTooltip content="打开全部模块导航" side="bottom">
            <button
              type="button"
              class="inline-flex size-7 shrink-0 items-center justify-center rounded-[7px] transition-colors cursor-pointer"
              :class="isInspectionRoute ? 'text-slate-400 hover:bg-white/10 hover:text-white' : 'cv-mac-toolbar-btn'"
              aria-label="展开侧栏"
              data-testid="btn-toggle-sidebar"
              @click="emit('toggle-sidebar')"
            >
              <PanelLeft class="size-[15px]" :stroke-width="1.9" />
            </button>
          </UiTooltip>

          <UiTooltip content="返回工程管理" side="bottom">
            <button
              type="button"
              class="inline-flex h-7 shrink-0 items-center gap-1 rounded-[7px] px-1.5 text-[12.5px] font-medium transition-colors cursor-pointer"
              :class="isInspectionRoute ? 'text-slate-300 hover:bg-white/10 hover:text-white' : 'text-fg-muted hover:bg-toolbar hover:text-fg'"
              data-testid="nav-projects"
              @click="router.push({ name: 'projects' })"
            >
              <ChevronLeft class="size-3.5" />
              <span>工程</span>
            </button>
          </UiTooltip>
        </nav>

        <span
          class="h-3.5 w-px shrink-0"
          :class="isInspectionRoute ? 'bg-white/12' : 'bg-[var(--cv-hairline)]'"
          aria-hidden="true"
        />

        <!-- Active Project Identity in Workspace Document Mode -->
        <div
          v-if="isWorkspaceRoute && workspace.currentProject"
          class="flex min-w-0 flex-1 max-w-[260px] items-center gap-1.5 xl:gap-2 pl-0.5 xl:pl-1"
          data-testid="topbar-project-context"
        >
          <ClearVisionLogo class="size-4 shrink-0" />
          <span
            class="min-w-0 truncate text-[13px] font-semibold tracking-[-0.015em] text-fg"
            :title="workspace.currentProject.name"
          >
            {{ workspace.currentProject.name }}
          </span>
          <span
            class="size-1.5 shrink-0 rounded-full"
            :class="workspace.dirty ? 'bg-warn' : 'bg-brand'"
            :title="workspace.dirty ? '未保存修改' : '已同步'"
          />
          <span
            v-if="workspace.persistenceRevision !== null"
            class="hidden xl:inline shrink-0 font-mono text-[11px] tabular-nums text-fg-subtle"
            data-testid="workspace-revision-badge"
          >
            rev #{{ workspace.persistenceRevision }}
          </span>
        </div>

        <!-- Leading Slot for Inspection Mode (Project + Mode selectors) -->
        <div
          id="studio-topbar-leading"
          class="flex items-center gap-1.5 empty:hidden min-w-0"
        />
      </template>

      <template v-else>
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
      </template>
    </div>

    <!-- Center Zone: Apple Pro Mode Switcher (Document Mode) OR Active Project Context Pill (Browser Mode) -->
    <div
      class="flex flex-1 h-full items-center justify-center"
      :class="props.isDocumentMode ? 'shrink-0 min-w-max px-1 xl:px-2' : 'min-w-0 px-2'"
      data-testid="titlebar-drag-spacer"
    >
      <div
        v-if="props.isDocumentMode"
        class="cv-window-no-drag inline-flex h-7.5 shrink-0 items-center rounded-[8px] p-0.5 border"
        :class="isInspectionRoute ? 'border-white/10 bg-white/[0.06]' : 'cv-mac-segment-track'"
        role="tablist"
        aria-label="专业工作模式切换"
        data-testid="document-mode-switcher"
      >
        <button
          v-for="mode in documentModes"
          :key="mode.id"
          type="button"
          role="tab"
          :aria-selected="mode.active"
          :disabled="mode.disabled"
          :data-testid="`mode-switch-${mode.id}`"
          class="inline-flex h-full items-center whitespace-nowrap rounded-[6px] px-2 xl:px-3 text-[12px] font-medium transition-all cursor-pointer disabled:opacity-35 disabled:cursor-not-allowed"
          :class="
            mode.active
              ? isInspectionRoute
                ? 'bg-white/16 text-white shadow-xs'
                : 'cv-mac-segment-thumb text-fg'
              : isInspectionRoute
                ? 'text-slate-400 hover:text-slate-100'
                : 'text-fg-muted hover:text-fg'
          "
          @click="mode.go()"
        >
          {{ mode.label }}
        </button>
      </div>

      <component
        :is="'button'"
        v-else-if="workspace.currentProject && !isToolbarDenseRoute"
        type="button"
        class="cv-window-no-drag cv-mac-glass-pill flex h-7.5 min-w-0 max-w-[340px] items-center gap-2 rounded-[8px] px-2.5 transition-colors cursor-pointer hover:bg-surface-2"
        :title="`返回工作台：${workspace.currentProject.name}`"
        data-testid="topbar-project-context"
        @click="handleProjectPillClick"
      >
        <span
          class="size-1.5 shrink-0 rounded-full"
          :class="workspace.dirty ? 'bg-warn' : 'bg-brand'"
        />
        <span class="truncate text-[12.5px] font-semibold tracking-[-0.01em] text-fg">
          {{ workspace.currentProject.name }}
        </span>
        <UiBadge
          v-if="workspace.persistenceRevision !== null"
          mono
          pill
          class="shrink-0 border-transparent bg-black/[0.05] dark:bg-white/[0.08] px-1.5 py-0 text-[10.5px] text-fg-muted"
          data-testid="workspace-revision-badge"
        >
          rev #{{ workspace.persistenceRevision }}
        </UiBadge>
      </component>
    </div>

    <!-- Trailing Zone -->
    <div class="cv-window-no-drag flex h-full items-center shrink-0">
      <div
        class="flex items-center gap-1.5 transition-opacity duration-150"
        :class="[
          desktop.isDesktopHost ? 'pr-2' : '',
          desktop.isDesktopHost && !desktop.isActive && 'opacity-70',
        ]"
      >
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

        <UiTooltip v-if="props.isDocumentMode && !isInspectionRoute" :content="theme === 'dark' ? '切换浅色' : '切换深色'">
          <button
            type="button"
            class="cv-mac-toolbar-btn size-7 cursor-pointer shrink-0"
            aria-label="切换明暗主题"
            data-testid="btn-toggle-theme"
            @click="emit('toggle-theme', $event)"
          >
            <Sun v-if="theme === 'dark'" class="size-3.5" />
            <Moon v-else class="size-3.5" />
          </button>
        </UiTooltip>

        <UiTooltip content="全局命令与算子快搜" shortcut="Ctrl+K">
          <button
            type="button"
            aria-label="全局命令与算子快搜"
            class="inline-flex size-7 items-center justify-center rounded-[7px] transition-colors cursor-pointer shrink-0"
            :class="isInspectionRoute ? 'text-slate-400 hover:bg-white/10 hover:text-white' : 'cv-mac-toolbar-btn'"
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
