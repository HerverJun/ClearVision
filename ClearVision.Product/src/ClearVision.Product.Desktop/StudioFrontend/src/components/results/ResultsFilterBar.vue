<script setup lang="ts">
import { computed } from 'vue';
import { RefreshCw, Download, FileSpreadsheet, FileJson, FolderKanban, Radio } from 'lucide-vue-next';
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
  search: [];
  exportCurrentPage: [format: 'csv' | 'json'];
}>();

const TIME_PRESETS: ReadonlyArray<{ id: ResultsTimePreset; label: string }> = [
  { id: '24h', label: '近 24 小时' },
  { id: '3d', label: '近 3 天' },
  { id: '7d', label: '近 7 天' },
];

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

const selectCls =
  'h-9 rounded-md border border-border bg-surface px-3 text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/20';
const nativeSelectCls = `${selectCls} cv-native-select cursor-pointer`;

const SOURCE_TABS: readonly UiTabItem[] = [
  { value: 'project', label: '工程来源', icon: FolderKanban, testId: 'source-tab-project' },
  { value: 'station', label: '工站来源', icon: Radio, testId: 'source-tab-station' },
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
</script>

<template>
  <section
    class="rounded-lg border border-border bg-surface p-3 cv-shadow-card"
    data-testid="results-filter-bar"
  >
    <div class="flex flex-wrap items-center justify-between gap-2.5 border-b border-border pb-2.5">
      <!-- 数据来源分段切换 -->
      <div class="flex items-center gap-2.5">
        <UiTabs
          :model-value="filters.source"
          :items="SOURCE_TABS"
          variant="segmented"
          aria-label="数据来源"
          @update:model-value="(v) => emit('update:source', v as ResultsDataSource)"
        />

        <span class="hidden md:inline text-xs text-fg-subtle">
          默认查询 ≤ 7 天窗口（服务端上限 31 天 / 25,000 行）
        </span>
      </div>

      <!-- 查询与当前页导出操作 -->
      <div class="flex flex-wrap items-center gap-1.5">
        <UiButton
          variant="primary"
          size="sm"
          :disabled="loading || (filters.source === 'project' && !filters.projectId)"
          data-testid="btn-results-query"
          @click="emit('search')"
        >
          <RefreshCw class="size-3.5" :class="{ 'animate-spin': loading }" />
          <span>{{ loading ? '查询中...' : '查询' }}</span>
        </UiButton>

        <UiButton
          variant="secondary"
          size="sm"
          :disabled="!hasItems"
          :title="`仅导出当前页已加载的 ${currentPageCount} 条记录（总计 ${totalCount} 条），CSV 自动防公式注入`"
          data-testid="btn-export-current-csv"
          @click="emit('exportCurrentPage', 'csv')"
        >
          <FileSpreadsheet class="size-3.5" />
          <span>导出当前页 CSV</span>
        </UiButton>

        <UiButton
          variant="secondary"
          size="sm"
          :disabled="!hasItems"
          :title="`仅导出当前页已加载的 ${currentPageCount} 条记录（总计 ${totalCount} 条）`"
          data-testid="btn-export-current-json"
          @click="emit('exportCurrentPage', 'json')"
        >
          <FileJson class="size-3.5" />
          <span>导出当前页 JSON</span>
        </UiButton>
      </div>
    </div>

    <!-- 条件筛选行 -->
    <div class="mt-2.5 flex flex-wrap items-end gap-2.5">
      <!-- 工程 / 工站选择器 -->
      <label v-if="filters.source === 'project'" class="flex min-w-[210px] max-w-[300px] flex-col gap-1">
        <span class="text-xs font-medium text-fg-muted">目标工程</span>
        <select
          :value="filters.projectId"
          :class="[nativeSelectCls, 'w-full min-w-0']"
          data-testid="filter-project-select"
          @change="emit('update:projectId', ($event.target as HTMLSelectElement).value)"
        >
          <option value="" disabled>请选择工程</option>
          <option v-for="p in projects" :key="p.id" :value="p.id">
            {{ p.name }}
          </option>
        </select>
      </label>

      <div v-else class="flex flex-col gap-1 min-w-[210px]">
        <span class="text-xs font-medium text-fg-muted">目标工站</span>
        <UiSelect
          :model-value="filters.stationId"
          :options="stationOptions"
          aria-label="目标工站"
          test-id="filter-station-select"
          trigger-class="bg-surface"
          @update:model-value="(v) => emit('update:stationId', v)"
        />
      </div>

      <!-- 状态 -->
      <div class="flex flex-col gap-1 min-w-[140px]">
        <span class="text-xs font-medium text-fg-muted">判定状态</span>
        <UiSelect
          :model-value="filters.status"
          :options="statusOptions"
          aria-label="判定状态"
          test-id="filter-status-select"
          trigger-class="bg-surface"
          @update:model-value="(v) => emit('update:status', v)"
        />
      </div>

      <!-- 工程源：缺陷类型 / 工站源：诊断码 -->
      <div v-if="filters.source === 'project'" class="flex flex-col gap-1 min-w-[170px]">
        <span class="text-xs font-medium text-fg-muted">缺陷类型</span>
        <UiSelect
          :model-value="filters.defectType"
          :options="defectOptions"
          aria-label="缺陷类型"
          test-id="filter-defect-select"
          trigger-class="bg-surface"
          @update:model-value="(v) => emit('update:defectType', v)"
        />
      </div>

      <label v-else class="flex flex-col gap-1 min-w-[165px]">
        <span class="text-xs font-medium text-fg-muted">诊断码</span>
        <input
          type="text"
          :value="filters.diagnosticCode"
          placeholder="如 CAM_TIMEOUT"
          :class="selectCls"
          data-testid="filter-diagnostic-input"
          @input="emit('update:diagnosticCode', ($event.target as HTMLInputElement).value)"
          @keydown.enter="emit('search')"
        />
      </label>

      <!-- 快捷时间窗 -->
      <div class="flex flex-col gap-1">
        <span class="text-xs font-medium text-fg-muted">快捷时间窗</span>
        <div class="inline-flex items-center gap-1">
          <button
            v-for="preset in TIME_PRESETS"
            :key="preset.id"
            type="button"
            :data-testid="`preset-${preset.id}`"
            class="h-9 rounded-md border px-3 text-[13px] font-medium transition-colors cursor-pointer"
            :class="
              filters.timePreset === preset.id
                ? 'border-action/65 bg-action-soft text-action-soft-fg'
                : 'border-border bg-surface text-fg-muted hover:bg-surface-2 hover:text-fg'
            "
            @click="emit('applyPreset', preset.id)"
          >
            {{ preset.label }}
          </button>
        </div>
      </div>

      <!-- 自定义起止时间 -->
      <label class="flex flex-col gap-1">
        <span class="text-xs font-medium text-fg-muted">开始时间</span>
        <input
          type="datetime-local"
          :value="startLocal"
          :class="[selectCls, 'tabular-nums']"
          data-testid="filter-start-time"
          @change="handleStartInput"
        />
      </label>

      <label class="flex flex-col gap-1">
        <span class="text-xs font-medium text-fg-muted">结束时间</span>
        <input
          type="datetime-local"
          :value="endLocal"
          :class="[selectCls, 'tabular-nums']"
          data-testid="filter-end-time"
          @change="handleEndInput"
        />
      </label>

      <div
        v-if="hasItems"
        class="ml-auto hidden xl:flex items-center gap-1 text-xs text-fg-subtle tabular-nums"
      >
        <Download class="size-3" />
        <span>批量导出仅覆盖当前页 {{ currentPageCount }} / {{ totalCount }} 条</span>
      </div>
    </div>
  </section>
</template>
