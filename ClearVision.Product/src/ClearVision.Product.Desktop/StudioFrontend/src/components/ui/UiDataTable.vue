<script setup lang="ts" generic="T extends object">
import { computed, ref } from 'vue';
import {
  columnVisibilityFeature,
  createSortedRowModel,
  rowSortingFeature,
  sortFns,
  tableFeatures,
  useTable,
  type ColumnDef,
  type ColumnVisibilityState,
  type SortingState,
} from '@tanstack/vue-table';
import { PopoverContent, PopoverPortal, PopoverRoot, PopoverTrigger } from 'reka-ui';
import { ArrowDown, ArrowUp, ArrowUpDown, Columns3 } from 'lucide-vue-next';

export interface UiDataTableColumn<TRow extends object = Record<string, unknown>> {
  id: string;
  header: string;
  accessor?: (row: TRow) => string | number | boolean | null | undefined;
  sortable?: boolean;
  hideable?: boolean;
  defaultHidden?: boolean;
  align?: 'left' | 'right' | 'center';
  headerClass?: string;
  cellClass?: string;
}

const props = withDefaults(
  defineProps<{
    rows: readonly T[];
    columns: readonly UiDataTableColumn<T>[];
    rowKey: (row: T) => string;
    rowTestId?: (row: T) => string;
    rowAttrs?: (row: T) => Record<string, string | number | boolean | undefined>;
    activeRowKey?: string | null;
    loading?: boolean;
    loadingText?: string;
    emptyText?: string;
    emptyTestId?: string;
    tableClass?: string;
    stickyHeader?: boolean;
    showColumnToggle?: boolean;
    rowClickable?: boolean;
    testId?: string;
  }>(),
  {
    rowTestId: undefined,
    rowAttrs: undefined,
    activeRowKey: null,
    loading: false,
    loadingText: '正在加载数据...',
    emptyText: '暂无数据',
    emptyTestId: undefined,
    tableClass: 'min-w-[680px]',
    stickyHeader: false,
    showColumnToggle: false,
    rowClickable: false,
    testId: undefined,
  }
);

const emit = defineEmits<{
  rowClick: [row: T];
  rowDblclick: [row: T];
}>();

const features = tableFeatures({
  columnVisibilityFeature,
  rowSortingFeature,
  sortedRowModel: createSortedRowModel(),
  sortFns,
});

const sorting = ref<SortingState>([]);
const columnVisibility = ref<ColumnVisibilityState>(
  Object.fromEntries(
    props.columns.filter((c) => c.defaultHidden).map((c) => [c.id, false])
  )
);

const columnMap = computed(() => {
  const map = new Map<string, UiDataTableColumn<T>>();
  for (const col of props.columns) {
    map.set(col.id, col);
  }
  return map;
});

const columnDefs = computed<ColumnDef<typeof features, T, unknown>[]>(() =>
  props.columns.map((col) => ({
    id: col.id,
    header: col.header,
    accessorFn: col.accessor ? (row: T) => col.accessor!(row) ?? '' : () => '',
    enableSorting: Boolean(col.sortable),
    enableHiding: Boolean(col.hideable),
  }))
);

const dataRef = computed<T[]>(() => [...props.rows]);

const table = useTable<typeof features, T>({
  features,
  get data() {
    return dataRef.value;
  },
  get columns() {
    return columnDefs.value;
  },
  getRowId: (row) => props.rowKey(row),
  state: {
    get sorting() {
      return sorting.value;
    },
    get columnVisibility() {
      return columnVisibility.value;
    },
  },
  onSortingChange: (updater) => {
    sorting.value = typeof updater === 'function' ? updater(sorting.value) : updater;
  },
  onColumnVisibilityChange: (updater) => {
    columnVisibility.value =
      typeof updater === 'function' ? updater(columnVisibility.value) : updater;
  },
});

defineSlots<{
  'toolbar-left'?: () => unknown;
  'toolbar-right'?: () => unknown;
  footer?: () => unknown;
  [key: `cell-${string}`]: (props: { row: T }) => unknown;
}>();

const hideableColumns = computed(() =>
  table.getAllLeafColumns().filter((col) => col.getCanHide())
);

const visibleColumnCount = computed(() =>
  Math.max(1, table.getVisibleLeafColumns().length)
);

const sortedRows = computed(() => table.getRowModel().rows);

function alignClass(align?: 'left' | 'right' | 'center'): string {
  if (align === 'right') return 'text-right';
  if (align === 'center') return 'text-center';
  return 'text-left';
}

function ariaSortFor(state: false | 'asc' | 'desc'): 'ascending' | 'descending' | 'none' {
  if (state === 'asc') return 'ascending';
  if (state === 'desc') return 'descending';
  return 'none';
}

function toggleColumnVisibility(colId: string, visible: boolean): void {
  columnVisibility.value = { ...columnVisibility.value, [colId]: visible };
}

function handleRowClick(event: MouseEvent, row: T): void {
  if (!props.rowClickable) return;
  const target = event.target as HTMLElement | null;
  if (target?.closest('button, a, input, select, textarea, [role="button"]')) return;
  emit('rowClick', row);
}

function handleRowDblClick(event: MouseEvent, row: T): void {
  if (!props.rowClickable) return;
  const target = event.target as HTMLElement | null;
  if (target?.closest('button, a, input, select, textarea, [role="button"]')) return;
  emit('rowDblclick', row);
}
</script>

<template>
  <div
    class="cv-data-table rounded-lg border border-border bg-surface cv-shadow-card overflow-hidden"
    :data-testid="testId"
  >
    <div
      v-if="$slots['toolbar-left'] || $slots['toolbar-right'] || (showColumnToggle && hideableColumns.length > 0)"
      class="cv-data-table-toolbar flex flex-wrap items-center justify-between gap-2 border-b border-border bg-toolbar/60 px-4 py-2.5"
    >
      <div class="min-w-0">
        <slot name="toolbar-left" />
      </div>

      <div class="flex items-center gap-2 shrink-0">
        <slot name="toolbar-right" />

        <PopoverRoot v-if="showColumnToggle && hideableColumns.length > 0">
          <PopoverTrigger
            type="button"
            data-testid="btn-table-columns"
            class="inline-flex h-8 items-center gap-1.5 rounded-full border border-border bg-surface px-3 text-xs font-medium text-fg-muted transition-colors hover:border-border-strong hover:bg-surface-2 hover:text-fg cursor-pointer"
          >
            <Columns3 class="size-3.5" />
            <span>显示列</span>
          </PopoverTrigger>
          <PopoverPortal>
            <PopoverContent
              align="end"
              :side-offset="4"
              data-testid="table-columns-popover"
              class="cv-popover-anim cv-glass-popover z-[var(--cv-z-modal-popover)] w-44 rounded-[14px] border border-border-strong/75 p-1.5 focus:outline-none"
            >
              <div class="px-2 py-1 text-[11px] font-semibold text-fg-subtle">
                切换可见列
              </div>
              <label
                v-for="col in hideableColumns"
                :key="col.id"
                class="flex cursor-pointer items-center gap-2 rounded-lg px-2 py-1.5 text-xs text-fg transition-colors hover:bg-surface-2"
              >
                <input
                  type="checkbox"
                  class="accent-action cursor-pointer"
                  :checked="col.getIsVisible()"
                  :data-testid="`toggle-col-${col.id}`"
                  @change="(e) => toggleColumnVisibility(col.id, (e.target as HTMLInputElement).checked)"
                />
                <span class="truncate">{{ columnMap.get(col.id)?.header ?? col.id }}</span>
              </label>
            </PopoverContent>
          </PopoverPortal>
        </PopoverRoot>
      </div>
    </div>

    <div class="overflow-x-auto">
      <table class="w-full border-collapse text-left text-[13px]" :class="tableClass">
        <thead
          class="cv-data-table-head border-b border-border bg-toolbar/50 text-[11.5px] font-semibold text-fg-subtle"
          :class="stickyHeader && 'sticky top-0 z-10'"
        >
          <tr v-for="headerGroup in table.getHeaderGroups()" :key="headerGroup.id">
            <th
              v-for="header in headerGroup.headers"
              :key="header.id"
              scope="col"
              class="px-3.5 py-2.5 whitespace-nowrap"
              :class="[
                alignClass(columnMap.get(header.column.id)?.align),
                columnMap.get(header.column.id)?.headerClass,
              ]"
              :aria-sort="header.column.getCanSort() ? ariaSortFor(header.column.getIsSorted()) : undefined"
            >
              <button
                v-if="header.column.getCanSort()"
                type="button"
                :data-testid="`sort-col-${header.column.id}`"
                class="inline-flex items-center gap-1 font-semibold transition-colors hover:text-fg cursor-pointer select-none"
                :class="columnMap.get(header.column.id)?.align === 'right' && 'ml-auto flex-row-reverse'"
                @click="header.column.getToggleSortingHandler()?.($event)"
              >
                <span>{{ columnMap.get(header.column.id)?.header }}</span>
                <ArrowUp
                  v-if="header.column.getIsSorted() === 'asc'"
                  class="size-3.5 text-action"
                />
                <ArrowDown
                  v-else-if="header.column.getIsSorted() === 'desc'"
                  class="size-3.5 text-action"
                />
                <ArrowUpDown v-else class="size-3 text-fg-subtle/80" />
              </button>
              <span v-else>{{ columnMap.get(header.column.id)?.header }}</span>
            </th>
          </tr>
        </thead>

        <tbody class="divide-y divide-border/70">
          <tr v-if="loading && sortedRows.length === 0">
            <td :colspan="visibleColumnCount" class="px-4 py-10 text-center text-xs text-fg-subtle">
              {{ loadingText }}
            </td>
          </tr>

          <tr v-else-if="sortedRows.length === 0">
            <td
              :colspan="visibleColumnCount"
              class="px-4 py-10 text-center text-xs text-fg-subtle"
              :data-testid="emptyTestId"
            >
              {{ emptyText }}
            </td>
          </tr>

          <tr
            v-for="row in sortedRows"
            :key="row.id"
            class="transition-colors hover:bg-surface-hover/70"
            :class="[activeRowKey === row.id ? 'bg-action-soft/50' : '', rowClickable ? 'cursor-pointer' : '']"
            :data-testid="rowTestId ? rowTestId(row.original) : undefined"
            v-bind="rowAttrs ? rowAttrs(row.original) : undefined"
            @click="handleRowClick($event, row.original)"
            @dblclick="handleRowDblClick($event, row.original)"
          >
            <td
              v-for="cell in row.getVisibleCells()"
              :key="cell.id"
              class="px-3.5 py-3 align-middle"
              :class="[
                alignClass(columnMap.get(cell.column.id)?.align),
                columnMap.get(cell.column.id)?.cellClass,
              ]"
            >
              <slot :name="`cell-${cell.column.id}`" :row="row.original">
                {{ String(cell.getValue() ?? '--') }}
              </slot>
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <slot name="footer" />
  </div>
</template>
