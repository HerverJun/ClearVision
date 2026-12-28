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
    class="cv-mac-card cv-panel-surface cv-mac-specular group relative flex min-h-[164px] flex-col justify-between overflow-hidden rounded-xl border bg-surface p-4.5 transition-[transform,box-shadow,border-color] duration-200 hover:-translate-y-0.5 cursor-pointer"
    :class="isCurrent ? 'border-action/55 ring-1 ring-action/30' : 'border-border hover:border-border-strong'"
    @pointermove="handleCardPointerMove"
    @pointerleave="handleCardPointerLeave"
    @click="emit('open', project.id)"
  >
    <!-- Subtle Top Status Indicator Bar (21st.dev B3 Inspired) -->
    <span
      aria-hidden="true"
      class="pointer-events-none absolute inset-x-0 top-0 h-[2px] transition-colors duration-200"
      :class="isCurrent ? 'bg-action' : 'bg-transparent group-hover:bg-action/45'"
    />
    <div>
      <div class="flex items-start gap-3">
        <span
          class="grid size-9.5 shrink-0 place-items-center rounded-lg transition-colors"
          :class="isCurrent ? 'bg-action text-action-fg' : 'bg-action-soft/80 text-action group-hover:bg-action-soft'"
        >
          <FolderOpen class="size-[18px]" :stroke-width="1.85" />
        </span>
        <div class="min-w-0 flex-1">
          <div class="flex items-center gap-2">
            <h2
              class="truncate text-[15px] font-semibold tracking-[-0.015em] text-fg transition-colors group-hover:text-action"
              :title="project.name"
              :data-testid="`project-name-${project.id}`"
            >
              {{ project.name }}
            </h2>
            <span
              v-if="isCurrent"
              class="shrink-0 rounded-full bg-action-soft px-2 py-0.5 text-[11px] font-semibold text-action-soft-fg"
              :data-testid="`project-current-badge-${project.id}`"
            >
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

      <p class="mt-3 line-clamp-2 min-h-[38px] text-[13px] leading-relaxed text-fg-muted">
        {{ project.description || '暂无工程描述' }}
      </p>
    </div>

    <div class="mt-3.5 flex items-center justify-between gap-2 border-t border-[var(--cv-hairline)] pt-2.5">
      <span
        class="inline-flex min-w-0 items-center gap-1 truncate font-mono text-[11px] tabular-nums text-fg-subtle"
        :title="fullDate"
      >
        <Clock class="size-3 shrink-0 opacity-75" />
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
