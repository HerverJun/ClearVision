<script setup lang="ts">
import { computed } from 'vue';
import { ArrowUpRight, Download, Package, PencilLine, Trash2 } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import type { ProjectSummary } from '@/types/studio';

const props = withDefaults(
  defineProps<{
    project: ProjectSummary;
    canEdit: boolean;
    canExportRuntime: boolean;
    exportingJson?: boolean;
    variant?: 'card' | 'table';
  }>(),
  {
    exportingJson: false,
    variant: 'card',
  }
);

const emit = defineEmits<{
  'export-json': [project: ProjectSummary];
  'export-runtime': [project: ProjectSummary];
  rename: [project: ProjectSummary];
  delete: [project: ProjectSummary];
  open: [projectId: string];
}>();

const neutralHoverClass = computed(() =>
  props.variant === 'table'
    ? 'hover:border-border hover:bg-surface hover:text-fg'
    : 'opacity-65 group-hover:opacity-100 focus-visible:opacity-100 hover:border-border hover:bg-toolbar hover:text-fg'
);

const deleteClass = computed(() =>
  props.variant === 'table'
    ? 'hover:border-ng/30 hover:bg-ng-soft hover:text-ng'
    : 'opacity-65 group-hover:opacity-100 focus-visible:opacity-100 hover:border-ng/30 hover:bg-ng-soft hover:text-ng'
);
</script>

<template>
  <div
    class="flex shrink-0 items-center gap-1"
    :class="variant === 'table' ? 'inline-flex justify-end' : ''"
  >
    <button
      type="button"
      title="导出已保存工程 JSON"
      :disabled="exportingJson"
      :data-testid="`export-project-${project.id}`"
      class="inline-flex size-7 items-center justify-center rounded-md border border-transparent text-fg-subtle transition-all cursor-pointer disabled:opacity-40"
      :class="neutralHoverClass"
      @click.stop="emit('export-json', project)"
    >
      <Download class="size-3.5" />
    </button>

    <button
      type="button"
      :disabled="!canExportRuntime"
      :title="canExportRuntime ? '导出工站运行包' : '仅管理员可导出工站运行包'"
      :data-testid="`export-runtime-package-${project.id}`"
      class="inline-flex size-7 items-center justify-center rounded-md border border-transparent text-fg-subtle transition-all cursor-pointer disabled:opacity-35 disabled:cursor-not-allowed"
      :class="neutralHoverClass"
      @click.stop="emit('export-runtime', project)"
    >
      <Package class="size-3.5" />
    </button>

    <button
      type="button"
      :disabled="!canEdit"
      :title="canEdit ? '重命名工程' : '只读模式：重命名需要工程师或管理员权限'"
      :data-testid="`rename-project-${project.id}`"
      class="inline-flex size-7 items-center justify-center rounded-md border border-transparent text-fg-subtle transition-all cursor-pointer disabled:opacity-35 disabled:cursor-not-allowed"
      :class="neutralHoverClass"
      @click.stop="emit('rename', project)"
    >
      <PencilLine class="size-3.5" />
    </button>

    <span class="mx-0.5 h-3.5 w-px bg-border/80" aria-hidden="true" />

    <button
      type="button"
      :disabled="!canEdit"
      :title="canEdit ? '删除工程' : '只读模式：删除需要工程师或管理员权限'"
      :data-testid="`delete-project-${project.id}`"
      class="inline-flex size-7 items-center justify-center rounded-md border border-transparent text-fg-subtle transition-all cursor-pointer disabled:opacity-35 disabled:cursor-not-allowed"
      :class="deleteClass"
      @click.stop="emit('delete', project)"
    >
      <Trash2 class="size-3.5" />
    </button>

    <UiButton
      variant="secondary"
      size="xs"
      :data-testid="`open-project-${project.id}`"
      class="ml-0.5"
      :class="
        variant === 'card'
          ? 'group-hover:border-action/45 group-hover:bg-action-soft group-hover:text-action-soft-fg'
          : 'group-hover:border-border-strong'
      "
      @click.stop="emit('open', project.id)"
    >
      <span>打开</span>
      <ArrowUpRight class="size-3 opacity-75 transition-transform duration-150 group-hover:translate-x-[1px] group-hover:-translate-y-[1px]" />
    </UiButton>
  </div>
</template>
