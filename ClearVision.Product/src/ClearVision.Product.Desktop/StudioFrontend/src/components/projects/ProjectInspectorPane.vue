<script setup lang="ts">
import {
  ArrowUpRight,
  Clock,
  Download,
  FolderOpen,
  Package,
  Pencil,
  Play,
  Trash2,
} from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import type { ProjectSummary } from '@/types/studio';

defineProps<{
  project: ProjectSummary | null;
  isCurrent: boolean;
  revisionLabel: string;
  modifiedDate: string;
  createdDate: string;
  canEdit: boolean;
  canExportRuntime: boolean;
  exportingJson: boolean;
}>();

const emit = defineEmits<{
  open: [id: string];
  'go-inspection': [id: string];
  'export-json': [project: ProjectSummary];
  'export-runtime': [project: ProjectSummary];
  rename: [project: ProjectSummary];
  delete: [project: ProjectSummary];
}>();
</script>

<template>
  <aside
    class="hidden lg:flex w-[296px] shrink-0 flex-col border-l border-[var(--cv-hairline)] bg-[var(--cv-sidebar-bg)]/55 overflow-y-auto"
    data-testid="projects-inspector-pane"
  >
    <div v-if="!project" class="flex flex-1 flex-col items-center justify-center px-6 text-center">
      <FolderOpen class="size-8 text-fg-subtle/40" :stroke-width="1.4" />
      <p class="mt-2.5 text-[13px] font-medium text-fg-muted">选择工程查看详情</p>
      <p class="mt-1 text-[11.5px] text-fg-subtle">点击左侧列表中的任意工程即可预览信息与快捷操作</p>
    </div>

    <div v-else class="flex flex-1 flex-col p-4 gap-4">
      <!-- Finder Quick Look Schematic Preview Thumbnail -->
      <div class="relative flex h-[132px] items-center justify-center overflow-hidden rounded-[10px] border border-[var(--cv-hairline)] bg-[var(--flow-canvas-background)]">
        <div
          class="pointer-events-none absolute inset-0 opacity-60"
          style="background-image: radial-gradient(circle, var(--flow-canvas-grid) 1px, transparent 1px); background-size: 16px 16px;"
          aria-hidden="true"
        />
        <svg viewBox="0 0 240 84" class="relative z-10 h-16 w-48" fill="none" aria-hidden="true">
          <path d="M56 42 H92 M148 42 H184" stroke="var(--cv-ok)" stroke-width="1.6" stroke-linecap="round" opacity="0.85" />
          <rect x="12" y="28" width="44" height="28" rx="6" fill="var(--cv-surface)" stroke="var(--cv-border-strong)" stroke-width="1" />
          <rect x="92" y="24" width="56" height="36" rx="7" fill="var(--cv-surface)" stroke="var(--cv-action)" stroke-width="1.3" />
          <rect x="184" y="28" width="44" height="28" rx="6" fill="var(--cv-surface)" stroke="var(--cv-border-strong)" stroke-width="1" />
          <circle cx="56" cy="42" r="2.5" fill="var(--cv-ok)" />
          <circle cx="92" cy="42" r="2.5" fill="var(--cv-action)" />
          <circle cx="148" cy="42" r="2.5" fill="var(--cv-ok)" />
          <circle cx="184" cy="42" r="2.5" fill="var(--cv-ok)" />
          <rect x="20" y="38" width="22" height="4" rx="2" fill="var(--cv-fg-subtle)" opacity="0.45" />
          <rect x="102" y="35" width="32" height="4.5" rx="2" fill="var(--cv-action)" opacity="0.7" />
          <rect x="102" y="44" width="22" height="3.5" rx="1.5" fill="var(--cv-fg-subtle)" opacity="0.4" />
          <rect x="192" y="38" width="24" height="4" rx="2" fill="var(--cv-fg-subtle)" opacity="0.45" />
        </svg>

        <span
          v-if="isCurrent"
          class="absolute top-2.5 left-2.5 inline-flex items-center gap-1 rounded-full bg-brand-soft px-2 py-0.5 text-[10.5px] font-semibold text-brand"
        >
          <span class="size-1.5 rounded-full bg-brand" />
          当前打开
        </span>
        <span class="absolute top-2.5 right-2.5 rounded-full bg-surface/85 px-2 py-0.5 font-mono text-[10.5px] tabular-nums text-fg-muted border border-[var(--cv-hairline)]">
          {{ revisionLabel }}
        </span>
      </div>

      <!-- Identity & Description -->
      <div class="space-y-1.5">
        <h2 class="text-[15px] font-semibold leading-snug tracking-[-0.015em] text-fg break-words">
          {{ project.name }}
        </h2>
        <p class="text-[12.5px] leading-relaxed text-fg-muted">
          {{ project.description || '暂无工程描述，打开工作台后可继续编排视觉流程与检测规则。' }}
        </p>
      </div>

      <!-- Primary Actions -->
      <div class="grid grid-cols-2 gap-2">
        <UiButton
          variant="primary"
          size="sm"
          class="h-8 rounded-[8px] text-[12.5px]"
          @click="emit('open', project.id)"
        >
          <span>进入工作台</span>
          <ArrowUpRight class="size-3.5" />
        </UiButton>
        <UiButton
          variant="secondary"
          size="sm"
          class="h-8 rounded-[8px] text-[12.5px]"
          @click="emit('go-inspection', project.id)"
        >
          <Play class="size-3.5 text-action" />
          <span>实时检测</span>
        </UiButton>
      </div>

      <!-- Finder Metadata Info Table -->
      <div class="border-t border-[var(--cv-hairline)] pt-3.5 space-y-2">
        <div class="text-[11px] font-semibold tracking-[0.02em] text-fg-subtle">工程信息</div>
        <dl class="divide-y divide-[var(--cv-hairline)] text-[12px]">
          <div class="flex items-center justify-between gap-2 py-1.5">
            <dt class="text-fg-subtle">工程 ID</dt>
            <dd class="truncate font-mono text-[11px] text-fg-muted max-w-[165px]" :title="project.id">{{ project.id }}</dd>
          </div>
          <div class="flex items-center justify-between gap-2 py-1.5">
            <dt class="text-fg-subtle">持久化版本</dt>
            <dd class="font-mono text-[11.5px] tabular-nums text-fg">{{ revisionLabel }}</dd>
          </div>
          <div class="flex items-center justify-between gap-2 py-1.5">
            <dt class="text-fg-subtle inline-flex items-center gap-1"><Clock class="size-3" />最近修改</dt>
            <dd class="font-mono text-[11px] tabular-nums text-fg-muted">{{ modifiedDate }}</dd>
          </div>
          <div class="flex items-center justify-between gap-2 py-1.5">
            <dt class="text-fg-subtle">创建时间</dt>
            <dd class="font-mono text-[11px] tabular-nums text-fg-muted">{{ createdDate }}</dd>
          </div>
        </dl>
      </div>

      <!-- Quick Utility List -->
      <div class="mt-auto border-t border-[var(--cv-hairline)] pt-3 space-y-0.5">
        <button
          type="button"
          :disabled="exportingJson"
          class="flex h-8 w-full items-center gap-2 rounded-[7px] px-2 text-[12.5px] text-fg-muted hover:bg-toolbar hover:text-fg transition-colors cursor-pointer disabled:opacity-45"
          @click="emit('export-json', project)"
        >
          <Download class="size-3.5" />
          <span>导出工程 JSON</span>
        </button>
        <button
          v-if="canExportRuntime"
          type="button"
          class="flex h-8 w-full items-center gap-2 rounded-[7px] px-2 text-[12.5px] text-fg-muted hover:bg-toolbar hover:text-fg transition-colors cursor-pointer"
          @click="emit('export-runtime', project)"
        >
          <Package class="size-3.5" />
          <span>导出工站运行包</span>
        </button>
        <button
          type="button"
          :disabled="!canEdit"
          class="flex h-8 w-full items-center gap-2 rounded-[7px] px-2 text-[12.5px] text-fg-muted hover:bg-toolbar hover:text-fg transition-colors cursor-pointer disabled:opacity-40"
          @click="emit('rename', project)"
        >
          <Pencil class="size-3.5" />
          <span>重命名工程</span>
        </button>
        <button
          type="button"
          :disabled="!canEdit"
          class="flex h-8 w-full items-center gap-2 rounded-[7px] px-2 text-[12.5px] text-ng-soft-fg hover:bg-ng-soft transition-colors cursor-pointer disabled:opacity-40"
          @click="emit('delete', project)"
        >
          <Trash2 class="size-3.5" />
          <span>删除工程</span>
        </button>
      </div>
    </div>
  </aside>
</template>
