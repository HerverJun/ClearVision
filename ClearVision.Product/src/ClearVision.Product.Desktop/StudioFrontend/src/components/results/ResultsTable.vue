<script setup lang="ts">
import { computed } from 'vue';
import { ChevronLeft, ChevronRight, Eye, GitCompareArrows, Image as ImageIcon } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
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
      return 'border-ok/35 bg-ok-soft text-ok-soft-fg';
    case 'ng':
    case 'error':
      return 'border-ng/35 bg-ng-soft text-ng-soft-fg';
    case 'warning':
    case 'invalid':
      return 'border-warn/35 bg-warn-soft text-warn-soft-fg';
    default:
      return 'border-border bg-toolbar text-fg-muted';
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
  <section class="rounded-lg border border-border bg-surface cv-shadow-card overflow-hidden" data-testid="results-table">
    <div class="flex items-center justify-between gap-2 border-b border-border bg-toolbar/60 px-4 py-2.5">
      <div class="text-sm font-semibold text-fg">
        追溯记录列表
        <span class="ml-1.5 text-xs font-normal text-fg-subtle tabular-nums">
          （共 {{ totalCount.toLocaleString() }} 条，当前显示第 {{ rangeStart }}–{{ rangeEnd }} 条）
        </span>
      </div>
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
    </div>

    <div class="overflow-x-auto">
      <table class="w-full border-collapse text-left text-[13px]">
        <thead class="border-b border-border bg-toolbar/40 text-xs font-semibold text-fg-muted">
          <tr>
            <th class="px-3.5 py-2.5 whitespace-nowrap">来源 / 标识</th>
            <th class="px-3 py-2.5 whitespace-nowrap">判定结果</th>
            <th class="px-3 py-2.5 whitespace-nowrap">检测时间</th>
            <th class="px-3 py-2.5 whitespace-nowrap text-right">耗时</th>
            <th class="px-3 py-2.5 whitespace-nowrap">
              {{ source === 'project' ? '缺陷 / 资产' : '诊断码 / 序列' }}
            </th>
            <th class="px-3 py-2.5 whitespace-nowrap">流程版本</th>
            <th class="px-3.5 py-2.5 whitespace-nowrap text-right">操作</th>
          </tr>
        </thead>

        <tbody class="divide-y divide-border/70">
          <tr v-if="loading && items.length === 0">
            <td colspan="7" class="px-4 py-10 text-center text-xs text-fg-subtle">
              正在查询追溯记录...
            </td>
          </tr>

          <tr v-else-if="items.length === 0">
            <td colspan="7" class="px-4 py-10 text-center text-xs text-fg-subtle" data-testid="results-table-empty">
              暂无符合筛选条件的追溯记录
            </td>
          </tr>

          <tr
            v-for="row in items"
            :key="row.key"
            class="transition-colors hover:bg-surface-hover/70"
            :class="activeRowKey === row.key ? 'bg-action-soft/50' : ''"
            :data-testid="`result-row-${row.id}`"
          >
            <td class="px-3.5 py-2.5 align-middle">
              <div class="flex items-center gap-1.5">
                <span
                  class="rounded border px-1.5 py-0.5 text-xs font-medium shrink-0"
                  :class="
                    row.source === 'project'
                      ? 'border-info/30 bg-info-soft text-info-soft-fg'
                      : 'border-brand/30 bg-brand-soft text-brand'
                  "
                >
                  {{ row.source === 'project' ? '工程' : '工站' }}
                </span>
                <span class="font-mono text-xs text-fg truncate max-w-[170px]" :title="row.id">
                  {{ row.source === 'project' ? row.id.slice(0, 12) : row.stationId }}
                </span>
              </div>
              <div v-if="row.source === 'station' && row.lineName" class="mt-0.5 text-xs text-fg-subtle">
                产线：{{ row.lineName }}
              </div>
            </td>

            <td class="px-3 py-2.5 align-middle whitespace-nowrap">
              <span
                class="inline-flex items-center rounded-full border px-2 py-0.5 text-xs font-semibold"
                :class="outcomeBadgeClass(row.outcomeTone)"
              >
                {{ row.outcomeLabel }}
              </span>
              <span v-if="row.diagnosticCode" class="ml-1.5 font-mono text-xs text-fg-subtle">
                {{ row.diagnosticCode }}
              </span>
            </td>

            <td class="px-3 py-2.5 align-middle whitespace-nowrap font-mono text-xs text-fg-muted tabular-nums">
              {{ formatTime(row.timestamp) }}
            </td>

            <td class="px-3 py-2.5 align-middle whitespace-nowrap text-right font-mono text-fg tabular-nums">
              {{ row.processingTimeMs }} ms
            </td>

            <td class="px-3 py-2.5 align-middle">
              <div v-if="row.source === 'project'" class="flex items-center gap-1.5">
                <span
                  class="rounded px-1.5 py-0.5 text-xs tabular-nums"
                  :class="row.defectCount > 0 ? 'bg-ng-soft text-ng-soft-fg font-semibold' : 'bg-toolbar text-fg-subtle'"
                >
                  {{ row.defectCount }} 缺陷
                </span>
                <span
                  v-if="row.hasImage"
                  class="inline-flex items-center gap-0.5 text-xs text-info-soft-fg"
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
            </td>

            <td class="px-3 py-2.5 align-middle font-mono text-xs text-fg-subtle" :title="row.flowVersionHash ?? ''">
              {{ shortHash(row.flowVersionHash) }}
            </td>

            <td class="px-3.5 py-2.5 align-middle whitespace-nowrap text-right">
              <div class="inline-flex items-center justify-end gap-1.5">
                <UiButton
                  variant="secondary"
                  size="xs"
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
                  :data-testid="`btn-row-compare-${row.id}`"
                  @click="emit('selectCompare', row)"
                >
                  <GitCompareArrows class="size-3" />
                  基线对比
                </UiButton>
              </div>
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <!-- 服务端分页栏 -->
    <div
      class="flex flex-wrap items-center justify-between gap-2 border-t border-border bg-toolbar/40 px-4 py-2.5 text-[13px]"
      data-testid="results-pagination"
    >
      <span class="text-fg-subtle tabular-nums">
        第 {{ pageIndex + 1 }} / {{ totalPages }} 页（服务端分页）
      </span>

      <div class="flex items-center gap-1.5">
        <UiButton
          variant="secondary"
          size="xs"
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
          class="h-7.5 min-w-8 rounded-md border px-2 text-xs tabular-nums transition-colors cursor-pointer"
          :class="
            p === pageIndex
              ? 'border-action/65 bg-action-soft font-semibold text-action-soft-fg'
              : 'border-border bg-surface text-fg-muted hover:bg-surface-2 hover:text-fg'
          "
          @click="emit('changePage', p)"
        >
          {{ p + 1 }}
        </button>

        <UiButton
          variant="secondary"
          size="xs"
          :disabled="loading || pageIndex + 1 >= totalPages"
          data-testid="btn-page-next"
          @click="emit('changePage', pageIndex + 1)"
        >
          下一页
          <ChevronRight class="size-3.5" />
        </UiButton>
      </div>
    </div>
  </section>
</template>
