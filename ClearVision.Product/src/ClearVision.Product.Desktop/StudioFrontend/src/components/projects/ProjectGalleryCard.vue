<script setup lang="ts">
import { m } from 'motion-v';
import { Clock, FolderOpen } from 'lucide-vue-next';
import { SPRING_MAC_SHEET } from '@/lib/motion';
import { handleCardPointerLeave, handleCardPointerMove } from '@/lib/pointerGlow';
import ProjectRowActions from '@/components/projects/ProjectRowActions.vue';
import type { ProjectSummary } from '@/types/studio';

defineProps<{
  project: ProjectSummary;
  isCurrent: boolean;
  revisionLabel: string;
  compactDate: string;
  fullDate: string;
  enableLayout: boolean;
  canEdit: boolean;
  canExportRuntime: boolean;
  exportingJson: boolean;
}>();

const emit = defineEmits<{
  open: [projectId: string];
  'export-json': [project: ProjectSummary];
  'export-runtime': [project: ProjectSummary];
  rename: [project: ProjectSummary];
  delete: [project: ProjectSummary];
}>();
</script>

<template>
  <m.article
    :layout="enableLayout ? 'position' : false"
    :transition="SPRING_MAC_SHEET"
    :data-project-id="project.id"
    class="cv-mac-card cv-panel-surface cv-mac-specular group relative flex min-h-[168px] flex-col justify-between overflow-hidden rounded-[16px] border bg-surface p-5 transition-[transform,box-shadow] duration-200 hover:-translate-y-0.5 cursor-pointer"
    :class="isCurrent ? 'border-action/45 ring-2 ring-action/25' : 'border-border'"
    @pointermove="handleCardPointerMove"
    @pointerleave="handleCardPointerLeave"
    @click="emit('open', project.id)"
  >
    <div>
      <div class="flex items-start gap-3.5">
        <span
          class="grid size-10 shrink-0 place-items-center rounded-[11px] transition-all duration-200"
          :class="
            isCurrent
              ? 'bg-gradient-to-b from-[#1b88ff] to-[#007aff] text-white shadow-[0_3px_10px_-2px_rgba(0,122,255,0.45)]'
              : 'bg-action-soft text-action ring-1 ring-inset ring-action/15 dark:bg-action/22 dark:text-[#66b3ff] dark:ring-action/30 group-hover:bg-action/16 dark:group-hover:bg-action/28'
          "
        >
          <FolderOpen class="size-[19px]" :stroke-width="1.85" />
        </span>
        <div class="min-w-0 flex-1">
          <div class="flex items-center gap-2">
            <h2
              class="truncate text-[15px] font-semibold tracking-[-0.018em] text-fg transition-colors group-hover:text-action"
              :title="project.name"
              :data-testid="`project-name-${project.id}`"
            >
              {{ project.name }}
            </h2>
            <span
              v-if="isCurrent"
              class="inline-flex shrink-0 items-center gap-1 rounded-full bg-brand-soft px-2 py-0.5 text-[10.5px] font-semibold text-brand"
              :data-testid="`project-current-badge-${project.id}`"
            >
              <span class="size-1.5 rounded-full bg-brand" aria-hidden="true" />
              当前
            </span>
          </div>
          <div class="mt-1 flex items-center gap-1.5 font-mono text-[11px] text-fg-subtle tabular-nums">
            <span class="rounded-full bg-toolbar px-2 py-0.25 text-fg-muted" :data-testid="`project-rev-${project.id}`">
              {{ revisionLabel }}
            </span>
          </div>
        </div>
      </div>

      <p class="mt-3.5 line-clamp-2 min-h-[38px] text-[13px] leading-relaxed text-fg-muted">
        {{ project.description || '暂无工程描述' }}
      </p>
    </div>

    <div class="mt-4 flex items-center justify-between gap-2 pt-3 border-t border-[var(--cv-hairline)]">
      <span
        class="inline-flex min-w-0 items-center gap-1.5 truncate font-mono text-[11px] tabular-nums text-fg-subtle"
        :title="fullDate"
      >
        <Clock class="size-3 shrink-0 opacity-70" />
        <span class="truncate">{{ compactDate }}</span>
      </span>
      <ProjectRowActions
        :project="project"
        :can-edit="canEdit"
        :can-export-runtime="canExportRuntime"
        :exporting-json="exportingJson"
        variant="card"
        @export-json="emit('export-json', $event)"
        @export-runtime="emit('export-runtime', $event)"
        @rename="emit('rename', $event)"
        @delete="emit('delete', $event)"
        @open="emit('open', $event)"
      />
    </div>
  </m.article>
</template>
