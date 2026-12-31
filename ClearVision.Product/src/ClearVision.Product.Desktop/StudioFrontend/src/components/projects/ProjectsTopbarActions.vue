<!--
  macOS Finder Unified Toolbar Actions for ProjectsView.
  Fuses search, sort, view mode switch, demo guide, refresh and authoring actions
  into the single 46px MacOsTopbar — zero secondary floating filter bars.
-->
<script setup lang="ts">
import { computed } from 'vue';
import {
  ArrowUpDown,
  BookOpen,
  FolderPlus,
  LayoutGrid,
  LayoutTemplate,
  List,
  RefreshCw,
  Search,
  Upload,
} from 'lucide-vue-next';
import { STUDIO_TOPBAR_ACTIONS_SELECTOR, useViewportWidth } from '@/lib/topbarSlot';
import UiButton from '@/components/ui/UiButton.vue';
import UiSelect, { type UiSelectOption } from '@/components/ui/UiSelect.vue';
import UiTooltip from '@/components/ui/UiTooltip.vue';

const props = defineProps<{
  useMacTopbar: boolean;
  canEdit: boolean;
  keyword: string;
  sortBy: string;
  sortOptions: readonly UiSelectOption[];
  viewMode: 'grid' | 'list';
  loading: boolean;
  filteredCount: number;
  totalCount: number;
}>();

const viewportWidth = useViewportWidth();
const teleportToTopbar = computed(() => props.useMacTopbar && viewportWidth.value >= 1320);

const emit = defineEmits<{
  'update:keyword': [value: string];
  'update:sortBy': [value: string];
  'update:viewMode': [value: 'grid' | 'list'];
  'open-guide': [];
  refresh: [];
  'open-template': [];
  'open-import': [];
  'open-create': [];
}>();
</script>

<template>
  <!-- Unified 46px Topbar Integration (gracefully falls back to wrapping sub-bar below 1320px) -->
  <Teleport :to="STUDIO_TOPBAR_ACTIONS_SELECTOR" :disabled="!teleportToTopbar">
    <div
      class="flex items-center gap-1.5 min-w-0"
      :class="!teleportToTopbar && 'flex-wrap justify-between border-b border-[var(--cv-hairline)] bg-bg px-4 py-2'"
    >
      <div class="relative w-44 xl:w-56">
        <Search class="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
        <input
          :value="keyword"
          type="text"
          placeholder="搜索工程..."
          data-testid="projects-search-input"
          class="h-7 w-full rounded-[7px] border border-[var(--cv-hairline)] bg-toolbar pl-8 pr-2.5 text-[12px] text-fg placeholder:text-fg-subtle focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/18 transition-all"
          @input="emit('update:keyword', ($event.target as HTMLInputElement).value)"
        />
      </div>

      <div class="hidden sm:block w-28">
        <UiSelect
          :model-value="sortBy"
          :options="sortOptions"
          size="sm"
          aria-label="工程排序方式"
          test-id="projects-sort-select"
          trigger-class="h-7 rounded-[7px] border-[var(--cv-hairline)] bg-toolbar pl-2 pr-1.5 text-[12px] hover:bg-surface-2"
          @update:model-value="(v) => emit('update:sortBy', v)"
        >
          <template #prefix>
            <ArrowUpDown class="size-3 shrink-0 text-fg-subtle" />
          </template>
        </UiSelect>
      </div>

      <!-- Finder View Switcher (List / Gallery) -->
      <div class="cv-mac-segment-track inline-flex h-7 items-center p-0.5">
        <UiTooltip content="列表视图">
          <button
            type="button"
            aria-label="列表视图"
            data-testid="btn-view-list"
            class="inline-flex h-full w-6.5 items-center justify-center rounded-[5px] transition-colors cursor-pointer"
            :class="viewMode === 'list' ? 'cv-mac-segment-thumb text-fg' : 'text-fg-subtle hover:text-fg'"
            @click="emit('update:viewMode', 'list')"
          >
            <List class="size-3.5" />
          </button>
        </UiTooltip>
        <UiTooltip content="画廊视图">
          <button
            type="button"
            aria-label="卡片视图"
            data-testid="btn-view-grid"
            class="inline-flex h-full w-6.5 items-center justify-center rounded-[5px] transition-colors cursor-pointer"
            :class="viewMode === 'grid' ? 'cv-mac-segment-thumb text-fg' : 'text-fg-subtle hover:text-fg'"
            @click="emit('update:viewMode', 'grid')"
          >
            <LayoutGrid class="size-3.5" />
          </button>
        </UiTooltip>
      </div>

      <span v-if="teleportToTopbar" class="h-4 w-px bg-[var(--cv-hairline)] shrink-0" aria-hidden="true" />

      <div class="flex items-center gap-0.5">
        <UiTooltip content="示例工程演示引导（只读）">
          <UiButton
            variant="ghost"
            size="xs"
            class="size-7 rounded-[7px] p-0"
            aria-label="演示引导"
            data-testid="btn-demo-guide"
            @click="emit('open-guide')"
          >
            <BookOpen class="size-3.5" />
          </UiButton>
        </UiTooltip>

        <UiTooltip content="刷新工程列表">
          <UiButton
            variant="ghost"
            size="xs"
            class="size-7 rounded-[7px] p-0"
            aria-label="刷新"
            :disabled="loading"
            data-testid="btn-refresh-projects"
            @click="emit('refresh')"
          >
            <RefreshCw class="size-3.5" :class="loading && 'animate-spin'" />
          </UiButton>
        </UiTooltip>

        <UiTooltip :content="canEdit ? '从内置或自定义流程模板创建工程' : '只读模式：需要工程师或管理员权限'">
          <UiButton
            variant="ghost"
            size="xs"
            class="h-7 rounded-[7px] px-2 text-[12px]"
            :disabled="!canEdit"
            data-testid="btn-create-from-template"
            @click="emit('open-template')"
          >
            <LayoutTemplate class="size-3.5 shrink-0" />
            <span class="hidden xl:inline">模板</span>
          </UiButton>
        </UiTooltip>

        <UiTooltip :content="canEdit ? '从 .cvproj.json / .json 导入为新工程' : '只读模式：需要工程师或管理员权限'">
          <UiButton
            variant="ghost"
            size="xs"
            class="h-7 rounded-[7px] px-2 text-[12px]"
            :disabled="!canEdit"
            data-testid="btn-import-project"
            @click="emit('open-import')"
          >
            <Upload class="size-3.5 shrink-0" />
            <span class="hidden xl:inline">导入</span>
          </UiButton>
        </UiTooltip>
      </div>

      <UiTooltip :content="canEdit ? '新建标准工程或示例工程' : '只读模式：需要工程师或管理员权限'">
        <UiButton
          variant="primary"
          size="xs"
          class="h-7 rounded-[7px] px-2.5 text-[12px] font-medium"
          :disabled="!canEdit"
          data-testid="btn-create-project"
          @click="emit('open-create')"
        >
          <FolderPlus class="size-3.5 shrink-0" />
          <span>新建工程</span>
        </UiButton>
      </UiTooltip>
    </div>
  </Teleport>
</template>
