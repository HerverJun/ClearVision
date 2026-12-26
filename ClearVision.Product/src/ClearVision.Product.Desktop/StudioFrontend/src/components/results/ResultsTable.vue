<script setup lang="ts">
import { computed } from 'vue';
import { ChevronLeft, ChevronRight, Eye, GitCompareArrows, Image as ImageIcon } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import UiDataTable, { type UiDataTableColumn } from '@/components/ui/UiDataTable.vue';
import UiSelect, { type UiSelectOption } from '@/components/ui/UiSelect.vue';
import { RESULTS_PAGE_SIZE_OPTIONS, type ResultListRow, type ResultsDataSource } from '@/types/results';

const props = defineProps<{
  items: ResultListRow[];
  source: ResultsDataSource;
  totalCount: number;
  pageIndex: number;
  pageSize: number;
  loading: boolean;
  activeRowKey: string | null;
}>();

const emit = defineEmits<{
  selectDetail: [row: ResultListRow];
  selectCompare: [row: ResultListRow];
  changePage: [pageIndex: number];
  changePageSize: [pageSize: number];
}>();

const pageSizeOptions: readonly UiSelectOption[] = RESULTS_PAGE_SIZE_OPTIONS.map((size) => ({
  value: String(size),
  label: `${size} 条`,
}));

const columns = computed<UiDataTableColumn<ResultListRow>[]>(() => [
  {
    id: 'source',
    header: '来源 / 标识',
    accessor: (row) => (row.source === 'project' ? row.id : row.stationId ?? ''),
  },
  {
    id: 'outcome',
    header: '判定结果',
    sortable: true,
    accessor: (row) => row.outcomeLabel,
    cellClass: 'whitespace-nowrap',
  },
  {
    id: 'timestamp',
    header: '检测时间',
    sortable: true,
    accessor: (row) => {
      const ts = Date.parse(row.timestamp);
      return Number.isFinite(ts) ? ts : 0;
    },
    cellClass: 'whitespace-nowrap font-mono text-xs text-fg-muted tabular-nums',
  },
  {
    id: 'processingTimeMs',
    header: '耗时',
    align: 'right',
    sortable: true,
    accessor: (row) => row.processingTimeMs,
    cellClass: 'whitespace-nowrap font-mono text-fg tabular-nums',
  },
  {
    id: 'details',
    header: props.source === 'project' ? '缺陷 / 资产' : '诊断码 / 序列',
    sortable: true,
    hideable: true,
    accessor: (row) => (row.source === 'project' ? row.defectCount : (row.sequenceId ?? 0)),
  },
  {
    id: 'flowVersionHash',
    header: '流程版本',
    hideable: true,
    accessor: (row) => row.flowVersionHash ?? '',
    cellClass: 'font-mono text-xs text-fg-subtle',
  },
  {
    id: 'actions',
    header: '操作',
    align: 'right',
    cellClass: 'whitespace-nowrap',
  },
]);

const totalPages = computed(() => Math.max(1, Math.ceil(props.totalCount / Math.max(1, props.pageSize))));
const rangeStart = computed(() => (props.totalCount === 0 ? 0 : props.pageIndex * props.pageSize + 1));
const rangeEnd = computed(() => Math.min(props.totalCount, props.pageIndex * props.pageSize + props.items.length));

const visiblePages = computed(() => {
  const total = totalPages.value;
  const current = props.pageIndex;
  const start = Math.max(0, Math.min(current - 2, total - 5));
  const end = Math.min(total - 1, start + 4);
  const out: number[] = [];
  for (let i = start; i <= end; i += 1) out.push(i);
  return out;
});

function outcomeBadgeClass(tone: ResultListRow['outcomeTone']): string {
  switch (tone) {
    case 'ok':
      return 'border-transparent bg-ok-soft text-ok-soft-fg';
    case 'ng':
    case 'error':
      return 'border-transparent bg-ng-soft text-ng-soft-fg';
    case 'warning':
    case 'invalid':
      return 'border-transparent bg-warn-soft text-warn-soft-fg';
    default:
      return 'border-transparent bg-toolbar text-fg-muted';
  }
}

function formatTime(iso: string): string {
  if (!iso) return '--';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  return d.toLocaleString('zh-CN', { hour12: false });
}

function shortHash(value?: string | null): string {
  if (!value) return '--';
  return value.length > 10 ? `${value.slice(0, 10)}…` : value;
}
</script>

<template>
  <UiDataTable
    :rows="items"
    :columns="columns"
    :row-key="(row) => row.key"
    :row-test-id="(row) => `result-row-${row.id}`"
    :active-row-key="activeRowKey"
    :loading="loading"
    loading-text="正在查询追溯记录..."
    empty-text="暂无符合筛选条件的追溯记录"
    empty-test-id="results-table-empty"
    test-id="results-table"
    sticky-header
    show-column-toggle
    row-clickable
    @row-click="emit('selectDetail', $event)"
  >
    <template #toolbar-left>
      <div class="flex items-baseline gap-2">
        <span class="text-sm font-semibold text-fg">追溯记录</span>
        <span class="font-mono text-xs text-fg-subtle tabular-nums">
          {{ totalCount.toLocaleString() }} 条
        </span>
      </div>
    </template>

    <template #toolbar-right>
      <div class="flex items-center gap-2 text-[13px] text-fg-muted">
        <span>每页</span>
        <div class="w-24">
          <UiSelect
            :model-value="String(pageSize)"
            :options="pageSizeOptions"
            size="sm"
            aria-label="每页显示条数"
            test-id="results-page-size-select"
            trigger-class="bg-surface"
            @update:model-value="(v) => emit('changePageSize', Number(v))"
          />
        </div>
      </div>
    </template>

    <template #cell-source="{ row }">
      <div class="flex items-center gap-2">
        <span
          class="size-1.5 shrink-0 rounded-full"
          :class="row.source === 'project' ? 'bg-action' : 'bg-brand'"
          :title="row.source === 'project' ? '工程来源' : '工站来源'"
          aria-hidden="true"
        />
        <span class="font-mono text-xs text-fg truncate max-w-[170px]" :title="row.id">
          {{ row.source === 'project' ? row.id.slice(0, 12) : row.stationId }}
        </span>
      </div>
      <div v-if="row.source === 'station' && row.lineName" class="mt-0.5 pl-3.5 text-xs text-fg-subtle">
        {{ row.lineName }}
      </div>
    </template>

    <template #cell-outcome="{ row }">
      <span
        class="inline-flex items-center rounded-full border px-2.5 py-0.5 text-xs font-semibold"
        :class="outcomeBadgeClass(row.outcomeTone)"
      >
        {{ row.outcomeLabel }}
      </span>
      <span v-if="row.diagnosticCode" class="ml-1.5 font-mono text-xs text-fg-subtle">
        {{ row.diagnosticCode }}
      </span>
    </template>

    <template #cell-timestamp="{ row }">
      {{ formatTime(row.timestamp) }}
    </template>

    <template #cell-processingTimeMs="{ row }">
      {{ row.processingTimeMs }} ms
    </template>

    <template #cell-details="{ row }">
      <div v-if="row.source === 'project'" class="flex items-center gap-1.5">
        <span
          class="inline-flex items-center rounded-full px-2.5 py-0.5 text-xs tabular-nums"
          :class="row.defectCount > 0 ? 'bg-ng-soft text-ng-soft-fg font-semibold' : 'bg-toolbar text-fg-subtle'"
        >
          {{ row.defectCount }} 缺陷
        </span>
        <span
          v-if="row.hasImage"
          class="inline-flex items-center gap-0.5 rounded-full bg-action-soft px-2 py-0.5 text-xs font-medium text-action-soft-fg"
          title="含受鉴权检测图像"
        >
          <ImageIcon class="size-3" />
          图
        </span>
      </div>
      <div v-else class="text-xs text-fg-muted tabular-nums">
        <span class="font-mono">#{{ row.sequenceId }}</span>
        <span v-if="row.diagnosticMessage" class="ml-1.5 text-fg-subtle truncate max-w-[180px] inline-block align-bottom">
          {{ row.diagnosticMessage }}
        </span>
      </div>
    </template>

    <template #cell-flowVersionHash="{ row }">
      <span :title="row.flowVersionHash ?? ''">{{ shortHash(row.flowVersionHash) }}</span>
    </template>

    <template #cell-actions="{ row }">
      <div class="inline-flex items-center justify-end gap-1.5">
        <UiButton
          variant="secondary"
          size="xs"
          class="rounded-full px-2.5"
          :data-testid="`btn-row-detail-${row.id}`"
          @click="emit('selectDetail', row)"
        >
          <Eye class="size-3" />
          详情
        </UiButton>
        <UiButton
          v-if="row.source === 'project'"
          variant="ghost"
          size="xs"
          class="rounded-full px-2.5"
          :data-testid="`btn-row-compare-${row.id}`"
          @click="emit('selectCompare', row)"
        >
          <GitCompareArrows class="size-3" />
          基线对比
        </UiButton>
      </div>
    </template>

    <template #footer>
      <!-- 服务端分页栏 -->
      <div
        class="flex flex-wrap items-center justify-between gap-2 border-t border-[var(--cv-hairline)] bg-transparent px-4 py-2.5 text-[13px]"
        data-testid="results-pagination"
      >
        <span class="text-xs text-fg-subtle tabular-nums">
          第 {{ pageIndex + 1 }} / {{ totalPages }} 页 · 显示 {{ rangeStart }}–{{ rangeEnd }}
        </span>

        <div class="flex items-center gap-1.5">
          <UiButton
            variant="secondary"
            size="xs"
            class="rounded-full px-3"
            :disabled="loading || pageIndex <= 0"
            data-testid="btn-page-prev"
            @click="emit('changePage', pageIndex - 1)"
          >
            <ChevronLeft class="size-3.5" />
            上一页
          </UiButton>

          <button
            v-for="p in visiblePages"
            :key="p"
            type="button"
            :disabled="loading"
            class="h-7.5 min-w-8 rounded-full border border-transparent px-2 text-xs tabular-nums transition-colors cursor-pointer"
            :class="
              p === pageIndex
                ? 'bg-action-soft font-semibold text-action-soft-fg'
                : 'bg-toolbar/70 text-fg-muted hover:bg-surface-2 hover:text-fg'
            "
            @click="emit('changePage', p)"
          >
            {{ p + 1 }}
          </button>

          <UiButton
            variant="secondary"
            size="xs"
            class="rounded-full px-3"
            :disabled="loading || pageIndex + 1 >= totalPages"
            data-testid="btn-page-next"
            @click="emit('changePage', pageIndex + 1)"
          >
            下一页
            <ChevronRight class="size-3.5" />
          </UiButton>
        </div>
      </div>
    </template>
  </UiDataTable>
</template>
