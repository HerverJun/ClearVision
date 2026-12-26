<script setup lang="ts">
import {
  AlertTriangle,
  BoxSelect,
  ClipboardPaste,
  Copy,
  HelpCircle,
  Map as MapIcon,
  Maximize2,
  Minus,
  MoreHorizontal,
  Network,
  Play,
  Plus,
  Power,
  Redo2,
  Trash2,
  Undo2,
} from 'lucide-vue-next';
import {
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuPortal,
  DropdownMenuRoot,
  DropdownMenuTrigger,
} from 'reka-ui';
import { computed } from 'vue';
import UiButton from '@/components/ui/UiButton.vue';
import UiDialog from '@/components/ui/UiDialog.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';
import type { IncompatibleFlowEdgeDiagnostic, StudioFlowNode } from '@/lib/flowGraphBridge';

export interface CanvasContextMenuState {
  open: boolean;
  kind: 'node' | 'pane';
  x: number;
  y: number;
  nodeId: string | null;
}

const props = defineProps<{
  readOnly: boolean;
  canvasWidth?: number;
  canUndo: boolean;
  canRedo: boolean;
  canPaste: boolean;
  canAutoLayout?: boolean;
  boxSelectMode: boolean;
  zoomPercent: number;
  showMinimap: boolean;
  minimapUserVisible: boolean;
  contextMenu: CanvasContextMenuState;
  contextNode: StudioFlowNode | null;
  helpOpen: boolean;
  helpTitle: string;
  helpSubtitle: string;
  helpContent: string;
  incompatibleEdges?: IncompatibleFlowEdgeDiagnostic[];
  selectedEdgeId?: string | null;
}>();

const emit = defineEmits<{
  undo: [];
  redo: [];
  'auto-layout': [];
  'toggle-box-select': [];
  'zoom-in': [];
  'zoom-out': [];
  'reset-zoom': [];
  'fit-view': [];
  'toggle-minimap': [];
  'close-menu': [];
  'run-node': [nodeId: string];
  'toggle-disabled': [nodeId: string];
  'duplicate-node': [nodeId: string];
  'open-help': [nodeId: string];
  'delete-selection': [];
  'paste-nodes': [];
  'update:helpOpen': [value: boolean];
  'copy-help': [];
  'select-incompatible-edge': [edgeId: string];
}>();

const isCompactBar = computed(() => {
  const width = props.canvasWidth ?? 0;
  if (width <= 0) return false;
  return width < 460 || (props.showMinimap && width < 620);
});

const activeDiagnostic = computed(() => {
  const list = props.incompatibleEdges ?? [];
  if (list.length === 0) return null;
  if (props.selectedEdgeId) {
    const matched = list.find((d) => d.edgeId === props.selectedEdgeId);
    if (matched) return matched;
  }
  return list[0] ?? null;
});

function focusNextIncompatibleEdge(): void {
  const list = props.incompatibleEdges ?? [];
  if (list.length === 0) return;
  const currentIdx = props.selectedEdgeId
    ? list.findIndex((d) => d.edgeId === props.selectedEdgeId)
    : -1;
  const next = list[(currentIdx + 1) % list.length];
  if (next) emit('select-incompatible-edge', next.edgeId);
}
</script>

<template>
  <!-- 顶部提示层：只读徽标与不兼容连线告警互斥排版，窄画布下绝不互相遮挡 -->
  <div
    v-if="readOnly || (activeDiagnostic && (incompatibleEdges?.length ?? 0) > 0)"
    class="pointer-events-none absolute inset-x-3 top-3 z-20 flex items-start justify-between gap-2"
  >
    <div
      v-if="readOnly"
      class="cv-glass-popover inline-flex shrink-0 items-center gap-1.5 rounded-full border border-info/35 px-2.5 py-1 text-xs font-medium text-info-soft-fg"
      data-testid="canvas-readonly-badge"
    >
      <span class="size-1.5 rounded-full bg-info" />
      <span>只读浏览模式</span>
    </div>

    <div
      v-if="activeDiagnostic && (incompatibleEdges?.length ?? 0) > 0"
      class="cv-glass-popover pointer-events-auto ml-auto flex min-w-0 max-w-[min(540px,100%)] items-center gap-2 rounded-lg border border-ng/40 px-3 py-1.5 text-xs text-fg"
      data-testid="canvas-incompatible-edges-banner"
      role="alert"
    >
      <AlertTriangle class="size-3.5 shrink-0 text-ng" />
      <span class="min-w-0 flex-1 truncate" :title="activeDiagnostic.message">
        <strong class="font-semibold text-ng">不兼容连线 ({{ incompatibleEdges?.length }})：</strong>
        <span>{{ activeDiagnostic.message }}</span>
      </span>
      <button
        type="button"
        data-testid="canvas-incompatible-edge-locate"
        class="shrink-0 rounded px-1.5 py-0.5 text-xs font-medium text-ng hover:bg-ng-soft transition-colors cursor-pointer"
        @click="focusNextIncompatibleEdge"
      >
        {{ (incompatibleEdges?.length ?? 0) > 1 ? '定位下一条' : '定位连线' }}
      </button>
    </div>
  </div>

  <!-- 底部悬浮工具条（Liquid Glass 全圆胶囊；窄画布自动折叠次级工具避免与小地图冲突） -->
  <div
    class="cv-glass-popover absolute left-3.5 bottom-3.5 z-[var(--cv-z-canvas-float)] inline-flex items-center gap-0.5 rounded-full border border-border/75 px-1.5 py-1"
    data-testid="canvas-zoom-controls"
  >
    <template v-if="!readOnly">
      <UiTooltip content="撤销" shortcut="Ctrl+Z" side="top">
        <button
          type="button"
          aria-label="撤销"
          data-testid="canvas-btn-undo"
          :disabled="!canUndo"
          class="inline-flex size-7.5 items-center justify-center rounded-full text-fg-muted hover:bg-surface-2 hover:text-fg disabled:opacity-35 disabled:pointer-events-none transition-colors cursor-pointer"
          @click="emit('undo')"
        >
          <Undo2 class="size-4" />
        </button>
      </UiTooltip>
      <UiTooltip content="重做" shortcut="Ctrl+Y" side="top">
        <button
          type="button"
          aria-label="重做"
          data-testid="canvas-btn-redo"
          :disabled="!canRedo"
          class="inline-flex size-7.5 items-center justify-center rounded-full text-fg-muted hover:bg-surface-2 hover:text-fg disabled:opacity-35 disabled:pointer-events-none transition-colors cursor-pointer"
          @click="emit('redo')"
        >
          <Redo2 class="size-4" />
        </button>
      </UiTooltip>
      <span class="mx-0.5 h-4 w-px bg-[var(--cv-hairline)]" aria-hidden="true" />
    </template>

    <UiTooltip :content="boxSelectMode ? '当前：框选模式（点击切回拖拽平移）' : '切换框选多选模式（或按住 Shift 拖选）'" side="top">
      <button
        type="button"
        aria-label="切换框选模式"
        data-testid="canvas-btn-box-select"
        :aria-pressed="boxSelectMode"
        class="inline-flex size-7.5 items-center justify-center rounded-full transition-colors cursor-pointer"
        :class="boxSelectMode ? 'bg-action-soft text-action' : 'text-fg-muted hover:bg-surface-2 hover:text-fg'"
        @click="emit('toggle-box-select')"
      >
        <BoxSelect class="size-4" />
      </button>
    </UiTooltip>

    <span class="mx-0.5 h-4 w-px bg-[var(--cv-hairline)]" aria-hidden="true" />

    <UiTooltip content="缩小视图" side="top">
      <button
        type="button"
        aria-label="缩小视图"
        class="inline-flex size-7.5 items-center justify-center rounded-full text-fg-muted hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer"
        @click="emit('zoom-out')"
      >
        <Minus class="size-4" />
      </button>
    </UiTooltip>
    <UiTooltip content="重置为 100%" side="top">
      <button
        type="button"
        aria-label="重置为 100%"
        class="inline-flex h-7.5 min-w-11 items-center justify-center rounded-full px-2 font-mono text-xs font-medium tabular-nums text-fg hover:bg-surface-2 transition-colors cursor-pointer"
        data-testid="canvas-zoom-value"
        @click="emit('reset-zoom')"
      >
        {{ zoomPercent }}%
      </button>
    </UiTooltip>
    <UiTooltip content="放大视图" side="top">
      <button
        type="button"
        aria-label="放大视图"
        class="inline-flex size-7.5 items-center justify-center rounded-full text-fg-muted hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer"
        @click="emit('zoom-in')"
      >
        <Plus class="size-4" />
      </button>
    </UiTooltip>
    <span class="mx-0.5 h-4 w-px bg-[var(--cv-hairline)]" aria-hidden="true" />
    <template v-if="!isCompactBar">
      <UiTooltip content="适应画布视口" side="top">
        <button
          type="button"
          aria-label="适应画布视口"
          class="inline-flex size-7.5 items-center justify-center rounded-full text-fg-muted hover:bg-action-soft hover:text-action transition-colors cursor-pointer"
          @click="emit('fit-view')"
        >
          <Maximize2 class="size-4" />
        </button>
      </UiTooltip>
      <UiTooltip v-if="!readOnly" content="自动整理布局（支持撤销）" side="top">
        <button
          type="button"
          aria-label="自动整理布局"
          data-testid="canvas-btn-auto-layout"
          :disabled="!canAutoLayout"
          class="inline-flex size-7.5 items-center justify-center rounded-full text-fg-muted hover:bg-action-soft hover:text-action disabled:opacity-35 disabled:pointer-events-none transition-colors cursor-pointer"
          @click="emit('auto-layout')"
        >
          <Network class="size-4" />
        </button>
      </UiTooltip>
      <UiTooltip :content="minimapUserVisible ? '隐藏小地图' : '显示小地图'" side="top">
        <button
          type="button"
          aria-label="切换小地图"
          data-testid="canvas-btn-minimap"
          class="inline-flex size-7.5 items-center justify-center rounded-full transition-colors cursor-pointer"
          :class="showMinimap ? 'bg-surface-2 text-fg' : 'text-fg-muted hover:bg-surface-2 hover:text-fg'"
          @click="emit('toggle-minimap')"
        >
          <MapIcon class="size-4" />
        </button>
      </UiTooltip>
    </template>
    <DropdownMenuRoot v-else>
      <UiTooltip content="更多画布工具" side="top">
        <DropdownMenuTrigger as-child>
          <button
            type="button"
            aria-label="更多画布工具"
            data-testid="canvas-btn-more-tools"
            class="inline-flex size-7.5 items-center justify-center rounded-full text-fg-muted hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer"
          >
            <MoreHorizontal class="size-4" />
          </button>
        </DropdownMenuTrigger>
      </UiTooltip>
      <DropdownMenuPortal>
        <DropdownMenuContent
          side="top"
          align="end"
          :side-offset="8"
          class="cv-popover-anim cv-glass-popover z-[var(--cv-z-popover)] w-48 overflow-hidden rounded-xl border border-border-strong/75 p-1.5"
          data-testid="canvas-more-tools-menu"
        >
          <DropdownMenuItem
            class="flex h-8.5 cursor-pointer select-none items-center gap-2 rounded-lg px-2.5 text-[13px] text-fg outline-none data-[highlighted]:bg-surface-2"
            data-testid="canvas-menu-fit-view"
            @select="emit('fit-view')"
          >
            <Maximize2 class="size-4 text-fg-muted" />
            <span>适应画布视口</span>
          </DropdownMenuItem>
          <DropdownMenuItem
            v-if="!readOnly"
            :disabled="!canAutoLayout"
            class="flex h-8.5 cursor-pointer select-none items-center gap-2 rounded-lg px-2.5 text-[13px] text-fg outline-none data-[highlighted]:bg-surface-2 data-[disabled]:opacity-40 data-[disabled]:pointer-events-none"
            data-testid="canvas-btn-auto-layout"
            @select="emit('auto-layout')"
          >
            <Network class="size-4 text-fg-muted" />
            <span>自动整理布局</span>
          </DropdownMenuItem>
          <DropdownMenuItem
            class="flex h-8.5 cursor-pointer select-none items-center gap-2 rounded-lg px-2.5 text-[13px] text-fg outline-none data-[highlighted]:bg-surface-2"
            data-testid="canvas-btn-minimap"
            @select="emit('toggle-minimap')"
          >
            <MapIcon class="size-4 text-fg-muted" />
            <span>{{ minimapUserVisible ? '隐藏小地图' : '显示小地图' }}</span>
          </DropdownMenuItem>
        </DropdownMenuContent>
      </DropdownMenuPortal>
    </DropdownMenuRoot>
  </div>

  <!-- 右键上下文菜单（节点 / 画布空白） -->
  <div
    v-if="contextMenu.open"
    data-testid="canvas-context-menu"
    class="cv-popover-anim cv-glass-popover absolute z-[var(--cv-z-context)] min-w-[184px] rounded-xl border border-border-strong/75 p-1.5 text-[13px]"
    :style="{ left: `${contextMenu.x}px`, top: `${contextMenu.y}px` }"
  >
    <template v-if="contextMenu.kind === 'node' && contextNode">
      <button
        v-if="!readOnly"
        type="button"
        data-testid="ctx-run-node"
        class="flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-left text-fg hover:bg-action-soft hover:text-action-soft-fg transition-colors cursor-pointer"
        @click="emit('run-node', contextNode.id); emit('close-menu')"
      >
        <Play class="size-3.5 text-ok" />
        <span>单步预览运行</span>
      </button>
      <button
        v-if="!readOnly"
        type="button"
        data-testid="ctx-toggle-disabled"
        class="flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-left text-fg hover:bg-surface-2 transition-colors cursor-pointer"
        @click="emit('toggle-disabled', contextNode.id); emit('close-menu')"
      >
        <Power class="size-3.5 text-fg-muted" />
        <span>{{ contextNode.data?.disabled ? '启用算子' : '禁用算子' }}</span>
      </button>
      <button
        v-if="!readOnly"
        type="button"
        data-testid="ctx-duplicate-node"
        class="flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-left text-fg hover:bg-surface-2 transition-colors cursor-pointer"
        @click="emit('duplicate-node', contextNode.id); emit('close-menu')"
      >
        <Copy class="size-3.5 text-fg-muted" />
        <span>创建副本</span>
        <span class="ml-auto font-mono text-xs text-fg-subtle">Ctrl+D</span>
      </button>
      <button
        type="button"
        data-testid="ctx-node-help"
        class="flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-left text-fg hover:bg-surface-2 transition-colors cursor-pointer"
        @click="emit('open-help', contextNode.id); emit('close-menu')"
      >
        <HelpCircle class="size-3.5 text-info" />
        <span>查看算子说明</span>
      </button>
      <template v-if="!readOnly && !contextNode.data?.systemNode">
        <div class="my-1 h-px bg-border" />
        <button
          type="button"
          data-testid="ctx-delete-node"
          class="flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-left text-ng-soft-fg hover:bg-ng-soft transition-colors cursor-pointer"
          @click="emit('delete-selection'); emit('close-menu')"
        >
          <Trash2 class="size-3.5" />
          <span>删除节点</span>
          <span class="ml-auto font-mono text-xs opacity-75">Del</span>
        </button>
      </template>
    </template>

    <template v-else>
      <button
        v-if="!readOnly"
        type="button"
        data-testid="ctx-paste-nodes"
        :disabled="!canPaste"
        class="flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-left text-fg hover:bg-surface-2 disabled:opacity-40 disabled:pointer-events-none transition-colors cursor-pointer"
        @click="emit('paste-nodes'); emit('close-menu')"
      >
        <ClipboardPaste class="size-3.5 text-fg-muted" />
        <span>粘贴算子</span>
        <span class="ml-auto font-mono text-xs text-fg-subtle">Ctrl+V</span>
      </button>
      <button
        v-if="!readOnly"
        type="button"
        data-testid="ctx-auto-layout"
        :disabled="!canAutoLayout"
        class="flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-left text-fg hover:bg-surface-2 disabled:opacity-40 disabled:pointer-events-none transition-colors cursor-pointer"
        @click="emit('auto-layout'); emit('close-menu')"
      >
        <Network class="size-3.5 text-fg-muted" />
        <span>自动整理布局</span>
      </button>
      <button
        type="button"
        data-testid="ctx-fit-view"
        class="flex w-full items-center gap-2 rounded-md px-2.5 py-1.5 text-left text-fg hover:bg-surface-2 transition-colors cursor-pointer"
        @click="emit('fit-view'); emit('close-menu')"
      >
        <Maximize2 class="size-3.5 text-fg-muted" />
        <span>适应画布视口</span>
      </button>
    </template>
  </div>

  <!-- 结构化算子帮助弹窗 -->
  <UiDialog
    :open="helpOpen"
    :title="helpTitle"
    :description="helpSubtitle"
    size="md"
    test-id="canvas-node-help-dialog"
    @update:open="(v) => emit('update:helpOpen', v)"
  >
    <pre class="whitespace-pre-wrap break-words rounded-md border border-border bg-toolbar/70 p-3.5 font-sans text-[13px] leading-relaxed text-fg">{{ helpContent }}</pre>
    <template #footer>
      <UiButton variant="secondary" size="sm" @click="emit('copy-help')">
        <Copy class="size-3.5" />
        <span>复制说明</span>
      </UiButton>
      <UiButton variant="primary" size="sm" @click="emit('update:helpOpen', false)">
        关闭
      </UiButton>
    </template>
  </UiDialog>
</template>
