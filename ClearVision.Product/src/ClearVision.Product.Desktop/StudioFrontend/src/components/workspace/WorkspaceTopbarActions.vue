<script setup lang="ts">
import { inject, ref } from 'vue';
import {
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuPortal,
  DropdownMenuRoot,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from 'reka-ui';
import {
  Save,
  Maximize2,
  RefreshCw,
  Play,
  Download,
  Variable,
  ShieldCheck,
  LayoutTemplate,
  Package,
  MoreHorizontal,
  SlidersHorizontal,
  PanelRight,
  Focus,
} from 'lucide-vue-next';
import { STUDIO_TOPBAR_ACTIONS_SELECTOR, STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import UiButton from '@/components/ui/UiButton.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';

withDefaults(
  defineProps<{
    hasProject: boolean;
    hasSelectedNode: boolean;
    dirty: boolean;
    saving: boolean;
    loadingProject: boolean;
    exportingDraft: boolean;
    previewLoading: boolean;
    canPreview: boolean;
    isReadOnly: boolean;
    isAdmin: boolean;
    inspectorCollapsed?: boolean;
    previewCollapsed?: boolean;
    focusMode?: boolean;
    canToggleFocusMode?: boolean;
    globalVariableCount?: number;
  }>(),
  {
    inspectorCollapsed: false,
    previewCollapsed: false,
    focusMode: false,
    canToggleFocusMode: true,
    globalVariableCount: 0,
  }
);

const emit = defineEmits<{
  'open-template-library': [];
  'open-global-variables': [];
  'open-final-decision': [];
  'fit-canvas': [];
  'export-json': [];
  'open-runtime-package-export': [];
  'go-inspection': [];
  'toggle-inspector': [];
  'toggle-preview': [];
  'toggle-focus-mode': [];
  reload: [];
  preview: [];
  save: [];
}>();

const topbarActionsReady = inject(STUDIO_TOPBAR_READY_KEY, ref(false));
</script>

<template>
  <Teleport v-if="topbarActionsReady" :to="STUDIO_TOPBAR_ACTIONS_SELECTOR">
    <!-- Panel Collapse Controls (Precision Segmented Toggle) -->
    <div class="hidden md:inline-flex items-center gap-0.5 rounded-full bg-toolbar p-0.5">
      <UiTooltip :content="inspectorCollapsed ? '展开属性检查器' : '折叠属性检查器'">
        <button
          type="button"
          :title="inspectorCollapsed ? '展开属性检查器' : '折叠属性检查器'"
          :aria-label="inspectorCollapsed ? '展开属性检查器' : '折叠属性检查器'"
          :aria-pressed="!inspectorCollapsed"
          data-testid="btn-toggle-inspector-panel"
          class="inline-flex size-6.5 items-center justify-center rounded-full transition-colors cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/40"
          :class="!inspectorCollapsed ? 'bg-surface text-action cv-shadow-card dark:bg-white/16 dark:text-fg' : 'text-fg-muted hover:text-fg'"
          @click="emit('toggle-inspector')"
        >
          <SlidersHorizontal class="size-3.5" />
        </button>
      </UiTooltip>
      <UiTooltip :content="focusMode ? '退出专注模式（恢复侧栏）' : canToggleFocusMode ? '专注模式（收起两侧面板）' : '两侧面板已收起'">
        <button
          type="button"
          :disabled="!canToggleFocusMode"
          :title="focusMode ? '退出专注模式（恢复侧栏）' : canToggleFocusMode ? '专注模式（收起两侧面板）' : '两侧面板已收起'"
          :aria-label="focusMode ? '退出专注模式' : '专注模式'"
          :aria-pressed="focusMode"
          data-testid="btn-toggle-focus-mode"
          class="inline-flex size-6.5 items-center justify-center rounded-full transition-colors cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/40 disabled:opacity-40 disabled:cursor-not-allowed"
          :class="focusMode ? 'bg-surface text-action cv-shadow-card dark:bg-white/16 dark:text-fg' : 'text-fg-muted hover:text-fg'"
          @click="emit('toggle-focus-mode')"
        >
          <Focus class="size-3.5" />
        </button>
      </UiTooltip>
      <UiTooltip :content="previewCollapsed ? '展开预览工作台' : '折叠预览工作台'">
        <button
          type="button"
          :title="previewCollapsed ? '展开预览工作台' : '折叠预览工作台'"
          :aria-label="previewCollapsed ? '展开预览工作台' : '折叠预览工作台'"
          :aria-pressed="!previewCollapsed"
          data-testid="btn-toggle-preview-panel"
          class="inline-flex size-6.5 items-center justify-center rounded-full transition-colors cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/40"
          :class="!previewCollapsed ? 'bg-surface text-action cv-shadow-card dark:bg-white/16 dark:text-fg' : 'text-fg-muted hover:text-fg'"
          @click="emit('toggle-preview')"
        >
          <PanelRight class="size-3.5" />
        </button>
      </UiTooltip>
    </div>

    <span class="hidden md:inline-block h-3.5 w-px bg-[var(--cv-hairline)] shrink-0" aria-hidden="true" />

    <!-- Primary Flow Configuration Entrypoints (compact icon-only below 1280px to keep 1024px clean) -->
    <UiTooltip content="打开流程模板库（套用模板或保存为模板）">
      <UiButton
        variant="ghost"
        size="xs"
        class="h-7 rounded-full px-2 min-[1280px]:px-2.5"
        aria-label="流程模板库"
        title="打开流程模板库（套用模板或保存为模板）"
        :disabled="!hasProject"
        data-testid="btn-open-template-library"
        @click="emit('open-template-library')"
      >
        <LayoutTemplate class="size-3.5 shrink-0" />
        <span class="hidden min-[1280px]:inline">模板库</span>
      </UiButton>
    </UiTooltip>

    <UiTooltip content="管理工程全局变量与算子绑定">
      <UiButton
        variant="ghost"
        size="xs"
        class="h-7 rounded-full px-2 min-[1280px]:px-2.5"
        aria-label="全局变量"
        title="管理工程全局变量与算子绑定"
        :disabled="!hasProject"
        data-testid="btn-open-global-variables"
        @click="emit('open-global-variables')"
      >
        <Variable class="size-3.5 shrink-0" />
        <span class="hidden min-[1280px]:inline">全局变量</span>
        <span
          v-if="globalVariableCount > 0"
          data-testid="topbar-gvar-count"
          class="inline-flex h-4 min-w-4 items-center justify-center rounded-full bg-action-soft px-1 font-mono text-[10px] font-semibold tabular-nums text-action-soft-fg"
        >
          {{ globalVariableCount }}
        </span>
      </UiButton>
    </UiTooltip>

    <UiTooltip content="配置工程最终 OK/NG 判定来源">
      <UiButton
        variant="ghost"
        size="xs"
        class="h-7 rounded-full px-2 min-[1280px]:px-2.5"
        aria-label="最终判定"
        title="配置工程最终 OK/NG 判定来源"
        :disabled="!hasProject"
        data-testid="btn-open-final-decision"
        @click="emit('open-final-decision')"
      >
        <ShieldCheck class="size-3.5 shrink-0" />
        <span class="hidden min-[1280px]:inline">最终判定</span>
      </UiButton>
    </UiTooltip>

    <!-- Overflow Menu for Low-Frequency Canvas & Export Actions -->
    <DropdownMenuRoot>
      <UiTooltip content="更多工程与画布操作">
        <DropdownMenuTrigger as-child>
          <UiButton
            variant="ghost"
            size="xs"
            class="rounded-full px-2"
            aria-label="更多工程操作"
            title="更多工程与画布操作"
            data-testid="btn-workspace-more-actions"
          >
            <MoreHorizontal class="size-4 shrink-0" />
          </UiButton>
        </DropdownMenuTrigger>
      </UiTooltip>
      <DropdownMenuPortal>
        <DropdownMenuContent
          align="end"
          :side-offset="6"
          class="cv-popover-anim cv-glass-popover z-[var(--cv-z-popover)] w-52 overflow-hidden rounded-xl border border-border-strong/75 p-1.5"
          data-testid="workspace-more-actions-menu"
        >
          <DropdownMenuItem
            class="flex h-9 cursor-pointer select-none items-center gap-2 rounded-md px-2.5 text-[13px] text-fg outline-none data-[highlighted]:bg-surface-2"
            data-testid="btn-fit-canvas"
            @select="emit('fit-canvas')"
          >
            <Maximize2 class="size-4 text-fg-muted" />
            <span>适应画布视口</span>
          </DropdownMenuItem>

          <DropdownMenuItem
            :disabled="!hasProject"
            class="flex h-9 cursor-pointer select-none items-center gap-2 rounded-md px-2.5 text-[13px] text-fg outline-none data-[highlighted]:bg-surface-2 data-[disabled]:opacity-45 data-[disabled]:pointer-events-none"
            data-testid="btn-workspace-go-inspection"
            @select="emit('go-inspection')"
          >
            <Play class="size-4 text-action" />
            <span>前往实时检测运行</span>
          </DropdownMenuItem>

          <DropdownMenuSeparator class="my-1 h-px bg-border" />

          <DropdownMenuItem
            :disabled="!hasProject || exportingDraft"
            class="flex h-9 cursor-pointer select-none items-center gap-2 rounded-md px-2.5 text-[13px] text-fg outline-none data-[highlighted]:bg-surface-2 data-[disabled]:opacity-45 data-[disabled]:pointer-events-none"
            data-testid="btn-export-draft-json"
            @select="emit('export-json')"
          >
            <Download class="size-4 text-fg-muted" />
            <span>{{ dirty ? '导出当前草稿 JSON' : '导出工程 JSON' }}</span>
          </DropdownMenuItem>

          <DropdownMenuItem
            v-if="isAdmin"
            :disabled="!hasProject"
            class="flex h-9 cursor-pointer select-none items-center gap-2 rounded-md px-2.5 text-[13px] text-fg outline-none data-[highlighted]:bg-surface-2 data-[disabled]:opacity-45 data-[disabled]:pointer-events-none"
            data-testid="btn-open-runtime-package-export"
            @select="emit('open-runtime-package-export')"
          >
            <Package class="size-4 text-fg-muted" />
            <span>导出工站运行包</span>
          </DropdownMenuItem>
        </DropdownMenuContent>
      </DropdownMenuPortal>
    </DropdownMenuRoot>

    <span class="h-3.5 w-px bg-[var(--cv-hairline)] shrink-0" aria-hidden="true" />

    <!-- Core Execution & Persistence Actions (Always visible) -->
    <UiTooltip content="从服务端重新加载最新权威工程">
      <UiButton
        variant="ghost"
        size="xs"
        class="h-7 rounded-full px-2"
        aria-label="重载工程"
        title="从服务端重新加载最新权威工程"
        :disabled="loadingProject"
        data-testid="btn-reload-project"
        @click="emit('reload')"
      >
        <RefreshCw class="size-3.5 shrink-0" :class="loadingProject && 'animate-spin'" />
        <span class="hidden min-[1160px]:inline">重载</span>
      </UiButton>
    </UiTooltip>

    <UiTooltip :content="!canPreview ? '只读浏览模式：节点预览需要工程师或管理员权限' : '预览当前选中节点'">
      <UiButton
        variant="ghost"
        size="xs"
        class="h-7 rounded-full px-2.5"
        aria-label="预览选中节点"
        :title="!canPreview ? '只读浏览模式：节点预览需要工程师或管理员权限' : '预览当前选中节点'"
        :disabled="!canPreview || !hasSelectedNode || previewLoading"
        data-testid="btn-topbar-preview"
        @click="emit('preview')"
      >
        <Play class="size-3.5 shrink-0 text-action" />
        <span class="hidden min-[1040px]:inline">预览</span>
      </UiButton>
    </UiTooltip>

    <UiTooltip :content="isReadOnly ? '只读模式：保存工程需要工程师或管理员权限' : dirty ? '保存未提交的工程修改' : '当前工程已保存'" shortcut="Ctrl+S">
      <UiButton
        :variant="dirty ? 'primary' : 'ghost'"
        size="xs"
        :class="dirty ? 'h-7 rounded-full px-3' : 'h-7 rounded-full px-3 bg-toolbar/75 text-fg-muted hover:text-fg'"
        :disabled="isReadOnly || saving || !hasProject"
        data-testid="btn-save-project"
        @click="emit('save')"
      >
        <Save class="size-3.5 shrink-0" />
        <span>{{ saving ? '保存中...' : '保存' }}</span>
      </UiButton>
    </UiTooltip>
  </Teleport>
</template>
