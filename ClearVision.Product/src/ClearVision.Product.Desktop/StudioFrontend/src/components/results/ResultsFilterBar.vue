<script setup lang="ts">
import { computed, ref } from 'vue';
import { m } from 'motion-v';
import {
  ChevronDown,
  Download,
  FileJson,
  FileSpreadsheet,
  FolderKanban,
  Radio,
  RefreshCw,
  RotateCcw,
  SlidersHorizontal,
  X,
} from 'lucide-vue-next';
import {
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuPortal,
  DropdownMenuRoot,
  DropdownMenuTrigger,
  PopoverContent,
  PopoverPortal,
  PopoverRoot,
  PopoverTrigger,
} from 'reka-ui';
import { SPRING_SNAPPY } from '@/lib/motion';
import UiButton from '@/components/ui/UiButton.vue';
import UiSelect, { type UiSelectOption } from '@/components/ui/UiSelect.vue';
import UiTabs, { type UiTabItem } from '@/components/ui/UiTabs.vue';
import {
  RESULTS_DEFECT_TYPE_OPTIONS,
  RESULTS_STATUS_OPTIONS,
  type ResultsDataSource,
  type ResultsQueryFilters,
  type ResultsTimePreset,
  type StationOption,
} from '@/types/results';
import type { ProjectSummary } from '@/types/studio';

const props = defineProps<{
  filters: ResultsQueryFilters;
  projects: ProjectSummary[];
  stations: StationOption[];
  loading: boolean;
  hasItems: boolean;
  totalCount: number;
  currentPageCount: number;
}>();

const emit = defineEmits<{
  'update:source': [value: ResultsDataSource];
  'update:projectId': [value: string];
  'update:stationId': [value: string];
  'update:status': [value: string];
  'update:defectType': [value: string];
  'update:diagnosticCode': [value: string];
  'update:timeRange': [value: { startTime: string; endTime: string; timePreset: ResultsTimePreset }];
  applyPreset: [preset: ResultsTimePreset];
  resetAdvanced: [];
  search: [];
  exportCurrentPage: [format: 'csv' | 'json'];
}>();

const filterPopoverOpen = ref(false);

const TIME_PRESETS: ReadonlyArray<{ id: ResultsTimePreset; label: string }> = [
  { id: '24h', label: '24 小时' },
  { id: '3d', label: '近 3 天' },
  { id: '7d', label: '近 7 天' },
];

const SOURCE_TABS: readonly UiTabItem[] = [
  { value: 'project', label: '工程', icon: FolderKanban, testId: 'source-tab-project' },
  { value: 'station', label: '工站', icon: Radio, testId: 'source-tab-station' },
];

const stationOptions = computed<UiSelectOption[]>(() => [
  { value: '', label: '全部工站' },
  ...props.stations.map((s) => ({
    value: s.stationId,
    label: s.stationName,
    description: s.lineName || undefined,
    badge: s.isOnline ? '在线' : undefined,
  })),
]);

const statusOptions = computed<UiSelectOption[]>(() =>
  RESULTS_STATUS_OPTIONS.map((o) => ({ value: o.value, label: o.label }))
);

const defectOptions = computed<UiSelectOption[]>(() =>
  RESULTS_DEFECT_TYPE_OPTIONS.map((o) => ({ value: o.value, label: o.label }))
);

function toLocalDateTimeInput(iso: string): string {
  if (!iso) return '';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '';
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
}

function fromLocalDateTimeInput(raw: string): string {
  if (!raw.trim()) return '';
  const d = new Date(raw);
  return Number.isNaN(d.getTime()) ? '' : d.toISOString();
}

const startLocal = computed(() => toLocalDateTimeInput(props.filters.startTime));
const endLocal = computed(() => toLocalDateTimeInput(props.filters.endTime));

function handleStartInput(event: Event): void {
  const iso = fromLocalDateTimeInput((event.target as HTMLInputElement).value);
  if (!iso) return;
  emit('update:timeRange', { startTime: iso, endTime: props.filters.endTime, timePreset: 'custom' });
}

function handleEndInput(event: Event): void {
  const iso = fromLocalDateTimeInput((event.target as HTMLInputElement).value);
  if (!iso) return;
  emit('update:timeRange', { startTime: props.filters.startTime, endTime: iso, timePreset: 'custom' });
}

interface ActiveFilterChip {
  key: 'status' | 'defectType' | 'diagnosticCode' | 'customTime';
  label: string;
}

const activeChips = computed<ActiveFilterChip[]>(() => {
  const chips: ActiveFilterChip[] = [];
  if (props.filters.status && props.filters.status !== 'all') {
    const label = RESULTS_STATUS_OPTIONS.find((o) => o.value === props.filters.status)?.label || props.filters.status;
    chips.push({ key: 'status', label: `判定：${label}` });
  }
  if (props.filters.source === 'project' && props.filters.defectType && props.filters.defectType !== 'all') {
    const label = RESULTS_DEFECT_TYPE_OPTIONS.find((o) => o.value === props.filters.defectType)?.label || props.filters.defectType;
    chips.push({ key: 'defectType', label: `缺陷：${label}` });
  }
  if (props.filters.source === 'station' && props.filters.diagnosticCode.trim()) {
    chips.push({ key: 'diagnosticCode', label: `诊断码：${props.filters.diagnosticCode.trim()}` });
  }
  if (props.filters.timePreset === 'custom') {
    chips.push({ key: 'customTime', label: '自定义时间窗' });
  }
  return chips;
});

function clearChip(key: ActiveFilterChip['key']): void {
  if (key === 'status') emit('update:status', 'all');
  else if (key === 'defectType') emit('update:defectType', 'all');
  else if (key === 'diagnosticCode') {
    emit('update:diagnosticCode', '');
    emit('search');
  } else if (key === 'customTime') {
    emit('applyPreset', '7d');
  }
}

const inputCls =
  'h-8.5 w-full rounded-md border border-border bg-surface px-2.5 text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15';
</script>

<template>
  <section class="space-y-2" data-testid="results-filter-bar">
    <!-- Single-row Liquid Glass floating control bar -->
    <div class="cv-mac-glass-pill flex flex-wrap items-center justify-between gap-2.5 rounded-[16px] px-3.5 py-2">
      <div class="flex flex-wrap items-center gap-2 min-w-0">
        <UiTabs
          :model-value="filters.source"
          :items="SOURCE_TABS"
          variant="segmented"
          aria-label="数据来源"
          @update:model-value="(v) => emit('update:source', v as ResultsDataSource)"
        />

        <span class="hidden sm:inline-block h-4 w-px bg-border shrink-0" aria-hidden="true" />

        <!-- Project (native select for E2E parity) / Station selector -->
        <select
          v-if="filters.source === 'project'"
          :value="filters.projectId"
          aria-label="目标工程"
          data-testid="filter-project-select"
          class="cv-native-select appearance-none h-8.5 min-w-[180px] max-w-[260px] rounded-full! border border-transparent bg-toolbar pl-3.5 pr-8 text-[13px] text-fg transition-colors hover:bg-surface-2 focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/20 cursor-pointer"
          @change="emit('update:projectId', ($event.target as HTMLSelectElement).value)"
        >
          <option value="" disabled>请选择工程</option>
          <option v-for="p in projects" :key="p.id" :value="p.id">{{ p.name }}</option>
        </select>

        <div v-else class="w-48">
          <UiSelect
            :model-value="filters.stationId"
            :options="stationOptions"
            size="sm"
            aria-label="目标工站"
            test-id="filter-station-select"
            trigger-class="h-8.5 rounded-full border-transparent bg-toolbar pl-3.5 pr-3 text-[13px] hover:bg-surface-2 focus:border-action focus:bg-surface focus:ring-2 focus:ring-action/20"
            @update:model-value="(v) => emit('update:stationId', v)"
          />
        </div>

        <!-- Animated sliding time-window segmented pill -->
        <div
          class="cv-mac-segment-track inline-flex h-8.5 items-center rounded-full bg-toolbar p-0.5"
          role="group"
          aria-label="快捷时间窗"
        >
          <button
            v-for="preset in TIME_PRESETS"
            :key="preset.id"
            type="button"
            :data-testid="`preset-${preset.id}`"
            class="relative inline-flex h-7 items-center rounded-full px-3 text-xs font-medium whitespace-nowrap transition-colors cursor-pointer"
            :class="filters.timePreset === preset.id ? 'text-fg' : 'text-fg-muted hover:text-fg'"
            @click="emit('applyPreset', preset.id)"
          >
            <m.span
              v-if="filters.timePreset === preset.id"
              layout-id="results-time-pill"
              :transition="SPRING_SNAPPY"
              aria-hidden="true"
              class="cv-mac-segment-thumb pointer-events-none absolute inset-0 rounded-full bg-surface cv-shadow-card"
            />
            <span class="relative z-10">{{ preset.label }}</span>
          </button>
        </div>
      </div>

      <div class="flex shrink-0 items-center gap-1.5">
        <!-- Advanced Filters Popover -->
        <PopoverRoot v-model:open="filterPopoverOpen">
          <PopoverTrigger as-child>
            <UiButton
              variant="secondary"
              size="sm"
              data-testid="btn-results-filters"
              class="rounded-full px-3.5"
              :class="activeChips.length > 0 ? 'border-action/50 text-action-soft-fg bg-action-soft/60 hover:bg-action-soft' : ''"
            >
              <SlidersHorizontal class="size-3.5" />
              <span>筛选</span>
              <span
                v-if="activeChips.length > 0"
                class="inline-flex h-4 min-w-4 items-center justify-center rounded-full bg-action px-1 font-mono text-[10px] font-semibold text-action-fg tabular-nums"
              >
                {{ activeChips.length }}
              </span>
            </UiButton>
          </PopoverTrigger>
          <PopoverPortal>
            <PopoverContent
              align="end"
              :side-offset="6"
              class="cv-popover-anim cv-glass-popover z-[var(--cv-z-modal-popover)] w-80 rounded-xl border border-border-strong/75 p-3.5 space-y-3"
              data-testid="results-filter-popover"
            >
              <div class="flex items-center justify-between border-b border-border/70 pb-2">
                <span class="text-xs font-semibold text-fg">筛选条件</span>
                <button
                  v-if="activeChips.length > 0"
                  type="button"
                  class="inline-flex items-center gap-1 text-xs text-fg-muted hover:text-action cursor-pointer"
                  @click="emit('resetAdvanced')"
                >
                  <RotateCcw class="size-3" />
                  <span>重置</span>
                </button>
              </div>

              <div class="space-y-1">
                <span class="text-xs text-fg-muted">判定状态</span>
                <UiSelect
                  :model-value="filters.status"
                  :options="statusOptions"
                  size="sm"
                  aria-label="判定状态"
                  test-id="filter-status-select"
                  trigger-class="bg-surface"
                  @update:model-value="(v) => emit('update:status', v)"
                />
              </div>

              <div v-if="filters.source === 'project'" class="space-y-1">
                <span class="text-xs text-fg-muted">缺陷类型</span>
                <UiSelect
                  :model-value="filters.defectType"
                  :options="defectOptions"
                  size="sm"
                  aria-label="缺陷类型"
                  test-id="filter-defect-select"
                  trigger-class="bg-surface"
                  @update:model-value="(v) => emit('update:defectType', v)"
                />
              </div>

              <label v-else class="block space-y-1">
                <span class="text-xs text-fg-muted">诊断码</span>
                <input
                  type="text"
                  :value="filters.diagnosticCode"
                  placeholder="如 CAM_TIMEOUT"
                  :class="inputCls"
                  data-testid="filter-diagnostic-input"
                  @input="emit('update:diagnosticCode', ($event.target as HTMLInputElement).value)"
                  @keydown.enter="emit('search'); filterPopoverOpen = false"
                />
              </label>

              <div class="grid grid-cols-1 gap-2 border-t border-border/70 pt-2.5">
                <label class="space-y-1">
                  <span class="text-xs text-fg-muted">开始时间（单次最长 31 天）</span>
                  <input
                    type="datetime-local"
                    :value="startLocal"
                    :class="[inputCls, 'tabular-nums']"
                    data-testid="filter-start-time"
                    @change="handleStartInput"
                  />
                </label>
                <label class="space-y-1">
                  <span class="text-xs text-fg-muted">结束时间</span>
                  <input
                    type="datetime-local"
                    :value="endLocal"
                    :class="[inputCls, 'tabular-nums']"
                    data-testid="filter-end-time"
                    @change="handleEndInput"
                  />
                </label>
              </div>
            </PopoverContent>
          </PopoverPortal>
        </PopoverRoot>

        <!-- Refresh / Query -->
        <UiButton
          variant="primary"
          size="sm"
          class="rounded-full px-4"
          :disabled="loading || (filters.source === 'project' && !filters.projectId)"
          data-testid="btn-results-query"
          @click="emit('search')"
        >
          <RefreshCw class="size-3.5" :class="loading && 'animate-spin'" />
          <span>{{ loading ? '查询中' : '查询' }}</span>
        </UiButton>

        <!-- Compact Export Dropdown -->
        <DropdownMenuRoot>
          <DropdownMenuTrigger as-child>
            <UiButton
              variant="secondary"
              size="sm"
              class="rounded-full px-3.5"
              :disabled="!hasItems"
              :title="hasItems ? `导出当前页 ${currentPageCount} 条（共 ${totalCount} 条）` : '暂无可导出记录'"
              data-testid="btn-export-menu"
            >
              <Download class="size-3.5" />
              <span class="hidden sm:inline">导出</span>
              <ChevronDown class="size-3 opacity-70" />
            </UiButton>
          </DropdownMenuTrigger>
          <DropdownMenuPortal>
            <DropdownMenuContent
              align="end"
              :side-offset="6"
              class="cv-popover-anim cv-glass-popover z-[var(--cv-z-modal-popover)] min-w-[168px] rounded-[14px] p-1.5"
            >
              <DropdownMenuItem
                class="flex h-8.5 cursor-pointer select-none items-center gap-2 rounded-md px-2.5 text-[13px] text-fg outline-none data-[highlighted]:bg-surface-2"
                data-testid="btn-export-current-csv"
                @select="emit('exportCurrentPage', 'csv')"
              >
                <FileSpreadsheet class="size-3.5 text-fg-muted" />
                <span>导出当前页 CSV</span>
              </DropdownMenuItem>
              <DropdownMenuItem
                class="flex h-8.5 cursor-pointer select-none items-center gap-2 rounded-md px-2.5 text-[13px] text-fg outline-none data-[highlighted]:bg-surface-2"
                data-testid="btn-export-current-json"
                @select="emit('exportCurrentPage', 'json')"
              >
                <FileJson class="size-3.5 text-fg-muted" />
                <span>导出当前页 JSON</span>
              </DropdownMenuItem>
            </DropdownMenuContent>
          </DropdownMenuPortal>
        </DropdownMenuRoot>
      </div>
    </div>

    <!-- Animated active filter chips (shown only when advanced filters are active) -->
    <TransitionGroup
      tag="div"
      name="cv-chip"
      class="flex flex-wrap items-center gap-1.5"
    >
      <span
        v-for="chip in activeChips"
        :key="chip.key"
        class="inline-flex items-center gap-1 rounded-full border border-border bg-surface px-2.5 py-0.5 text-xs text-fg-muted cv-shadow-card"
      >
        <span>{{ chip.label }}</span>
        <button
          type="button"
          class="grid size-4 cursor-pointer place-items-center rounded-full hover:bg-surface-2 hover:text-fg"
          :aria-label="`清除 ${chip.label}`"
          @click="clearChip(chip.key)"
        >
          <X class="size-3" />
        </button>
      </span>
    </TransitionGroup>
  </section>
</template>
