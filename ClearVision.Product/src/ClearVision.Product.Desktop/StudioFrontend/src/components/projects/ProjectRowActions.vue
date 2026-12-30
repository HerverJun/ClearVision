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

const auxGroupClass = computed(() =>
  props.variant === 'card'
    ? 'opacity-0 group-hover:opacity-100 group-focus-within:opacity-100 [@media(hover:none)]:opacity-100 transition-opacity duration-150'
    : ''
);

const neutralBtnClass = computed(() =>
  props.variant === 'table'
    ? 'hover:bg-surface hover:text-fg'
    : 'hover:bg-toolbar hover:text-fg'
);

const deleteBtnClass = 'hover:bg-ng-soft hover:text-ng';
</script>

<template>
  <div
    class="flex shrink-0 items-center gap-1"
    :class="variant === 'table' ? 'inline-flex justify-end' : ''"
  >
    <div class="flex items-center gap-0.5" :class="auxGroupClass">
      <button
        type="button"
        title="导出已保存工程 JSON"
        :disabled="exportingJson"
        :data-testid="`export-project-${project.id}`"
        class="inline-flex size-7 items-center justify-center rounded-full text-fg-subtle transition-colors cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/30 disabled:opacity-40"
        :class="neutralBtnClass"
        @click.stop="emit('export-json', project)"
      >
        <Download class="size-3.5" />
      </button>

      <button
        type="button"
        :disabled="!canExportRuntime"
        :title="canExportRuntime ? '导出工站运行包' : '仅管理员可导出工站运行包'"
        :data-testid="`export-runtime-package-${project.id}`"
        class="inline-flex size-7 items-center justify-center rounded-full text-fg-subtle transition-colors cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/30 disabled:opacity-35 disabled:cursor-not-allowed"
        :class="neutralBtnClass"
        @click.stop="emit('export-runtime', project)"
      >
        <Package class="size-3.5" />
      </button>

      <button
        type="button"
        :disabled="!canEdit"
        :title="canEdit ? '重命名工程' : '只读模式：重命名需要工程师或管理员权限'"
        :data-testid="`rename-project-${project.id}`"
        class="inline-flex size-7 items-center justify-center rounded-full text-fg-subtle transition-colors cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/30 disabled:opacity-35 disabled:cursor-not-allowed"
        :class="neutralBtnClass"
        @click.stop="emit('rename', project)"
      >
        <PencilLine class="size-3.5" />
      </button>

      <span class="mx-0.5 h-3.5 w-px bg-[var(--cv-hairline)]" aria-hidden="true" />

      <button
        type="button"
        :disabled="!canEdit"
        :title="canEdit ? '删除工程' : '只读模式：删除需要工程师或管理员权限'"
        :data-testid="`delete-project-${project.id}`"
        class="inline-flex size-7 items-center justify-center rounded-full text-fg-subtle transition-colors cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ng/30 disabled:opacity-35 disabled:cursor-not-allowed"
        :class="deleteBtnClass"
        @click.stop="emit('delete', project)"
      >
        <Trash2 class="size-3.5" />
      </button>
    </div>

    <UiButton
      variant="secondary"
      size="xs"
      :data-testid="`open-project-${project.id}`"
      class="ml-0.5 rounded-full px-3"
      :class="
        variant === 'card'
          ? 'cv-project-open-btn group-hover:[background-image:none] group-hover:border-transparent group-hover:bg-action group-hover:text-action-fg group-hover:shadow-none'
          : 'group-hover:border-border-strong'
      "
      @click.stop="emit('open', project.id)"
    >
      <span>打开</span>
      <ArrowUpRight class="size-3 opacity-80 transition-transform duration-150 group-hover:translate-x-[1px] group-hover:-translate-y-[1px]" />
    </UiButton>
  </div>
</template>
