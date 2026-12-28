<!--
  macOS HIG Floating Toolbar Actions for ProjectsView.
  Teleports grouped Liquid Glass action capsules into MacOsTopbar trailing zone,
  keeping ProjectsView concise and eliminating duplicate page headers.
-->
<script setup lang="ts">
import { FolderPlus, LayoutTemplate, Upload } from 'lucide-vue-next';
import { STUDIO_TOPBAR_ACTIONS_SELECTOR } from '@/lib/topbarSlot';
import UiButton from '@/components/ui/UiButton.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';

defineProps<{
  useMacTopbar: boolean;
  canEdit: boolean;
  filteredCount: number;
  totalCount: number;
}>();

const emit = defineEmits<{
  'open-template': [];
  'open-import': [];
  'open-create': [];
}>();
</script>

<template>
  <!-- macOS Unified Topbar Integration -->
  <Teleport v-if="useMacTopbar" :to="STUDIO_TOPBAR_ACTIONS_SELECTOR">
    <div class="cv-mac-glass-pill flex h-8 items-center gap-0.5 rounded-full px-1">
      <UiTooltip :content="canEdit ? '从内置或自定义流程模板创建工程' : '只读模式：从模板新建需要工程师或管理员权限'">
        <UiButton
          variant="ghost"
          size="xs"
          class="h-6.5 rounded-full px-2.5 text-[12px]"
          :disabled="!canEdit"
          data-testid="btn-create-from-template"
          @click="emit('open-template')"
        >
          <LayoutTemplate class="size-3.5 shrink-0" />
          <span>模板</span>
        </UiButton>
      </UiTooltip>

      <UiTooltip :content="canEdit ? '从 .cvproj.json / .json 导入为新工程' : '只读模式：导入工程需要工程师或管理员权限'">
        <UiButton
          variant="ghost"
          size="xs"
          class="h-6.5 rounded-full px-2.5 text-[12px]"
          :disabled="!canEdit"
          data-testid="btn-import-project"
          @click="emit('open-import')"
        >
          <Upload class="size-3.5 shrink-0" />
          <span>导入</span>
        </UiButton>
      </UiTooltip>
    </div>

    <UiTooltip :content="canEdit ? '新建标准工程或示例工程' : '只读模式：新建工程需要工程师或管理员权限'">
      <UiButton
        variant="primary"
        size="xs"
        class="h-8 rounded-full px-3.5 text-[12.5px] font-medium"
        :disabled="!canEdit"
        data-testid="btn-create-project"
        @click="emit('open-create')"
      >
        <FolderPlus class="size-3.5 shrink-0" />
        <span>新建工程</span>
      </UiButton>
    </UiTooltip>
  </Teleport>

  <!-- Classic / Standalone Fallback Header -->
  <div v-else class="flex flex-wrap items-end justify-between gap-4 pt-1">
    <div class="min-w-0">
      <div class="flex items-baseline gap-3">
        <h1 class="text-[24px] font-semibold tracking-[-0.025em] text-fg leading-tight">工程管理</h1>
        <span
          class="font-mono text-xs tabular-nums text-fg-subtle"
          data-testid="projects-count-badge"
        >
          {{ filteredCount }} / {{ totalCount }} 个工程
        </span>
      </div>
      <p class="mt-1 text-[13px] text-fg-muted">管理视觉检测流程工程、模板与工站运行包</p>
    </div>

    <div class="flex flex-wrap items-center gap-2">
      <UiButton
        variant="secondary"
        size="sm"
        class="rounded-full px-3.5"
        :disabled="!canEdit"
        :title="canEdit ? '从内置或自定义流程模板创建工程' : '只读模式：从模板新建需要工程师或管理员权限'"
        data-testid="btn-create-from-template"
        @click="emit('open-template')"
      >
        <LayoutTemplate class="size-3.5" />
        <span>模板</span>
      </UiButton>

      <UiButton
        variant="secondary"
        size="sm"
        class="rounded-full px-3.5"
        :disabled="!canEdit"
        :title="canEdit ? '从 .cvproj.json / .json 导入为新工程' : '只读模式：导入工程需要工程师或管理员权限'"
        data-testid="btn-import-project"
        @click="emit('open-import')"
      >
        <Upload class="size-3.5" />
        <span>导入</span>
      </UiButton>

      <UiButton
        variant="primary"
        size="sm"
        class="rounded-full px-4"
        :disabled="!canEdit"
        :title="canEdit ? '新建标准工程或示例工程' : '只读模式：新建工程需要工程师或管理员权限'"
        data-testid="btn-create-project"
        @click="emit('open-create')"
      >
        <FolderPlus class="size-3.5" />
        <span>新建工程</span>
      </UiButton>
    </div>
  </div>
</template>
