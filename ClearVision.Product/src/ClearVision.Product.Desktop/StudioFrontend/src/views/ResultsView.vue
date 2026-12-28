<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import { useRoute } from 'vue-router';
import { ShieldAlert, AlertTriangle, RotateCcw } from 'lucide-vue-next';
import { getCurrentUiStyle, type StudioUiStyle } from '@/lib/uiStyle';
import { useAuthStore } from '@/stores/auth';
import { useProjectsStore } from '@/stores/projects';
import { useWorkspaceStore } from '@/stores/workspace';
import { useResultsStore } from '@/stores/results';
import { Capabilities } from '@/lib/permissions';
import { describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import ResultsFilterBar from '@/components/results/ResultsFilterBar.vue';
import ResultsKpiStrip from '@/components/results/ResultsKpiStrip.vue';
import ResultsTrendCharts from '@/components/results/ResultsTrendCharts.vue';
import ResultsTable from '@/components/results/ResultsTable.vue';
import ResultDetailDrawer from '@/components/results/ResultDetailDrawer.vue';
import ResultCompareDialog from '@/components/results/ResultCompareDialog.vue';
import type { ResultListRow, ResultsDataSource, ResultsTimePreset } from '@/types/results';

const route = useRoute();
const auth = useAuthStore();
const projectsStore = useProjectsStore();
const workspaceStore = useWorkspaceStore();
const resultsStore = useResultsStore();

function readQueryString(key: string): string {
  const raw = route.query[key];
  const value = Array.isArray(raw) ? raw[0] : raw;
  return typeof value === 'string' ? value.trim() : '';
}

const canReadResults = computed(
  () => !auth.isAuthenticated || auth.hasCapability(Capabilities.INSPECTION_RESULTS_READ)
);

const isLoading = computed(() => resultsStore.loadingList || resultsStore.loadingAnalytics);
const uiStyle = ref<StudioUiStyle>(getCurrentUiStyle());
function syncUiStyle(): void {
  uiStyle.value = getCurrentUiStyle();
}

async function initializeData(): Promise<void> {
  if (!canReadResults.value) return;
  try {
    if (resultsStore.filters.timePreset !== 'custom') {
      resultsStore.applyTimePreset(resultsStore.filters.timePreset);
    }
    if (projectsStore.projects.length === 0) {
      await projectsStore.fetchProjects();
    }
    const queryStationId = readQueryString('stationId');
    const queryProjectId = readQueryString('projectId');
    if (queryStationId) {
      resultsStore.setSource('station');
      resultsStore.filters.stationId = queryStationId;
    } else if (queryProjectId) {
      resultsStore.setSource('project');
      resultsStore.filters.projectId = queryProjectId;
    }
    const validIds = new Set(projectsStore.projects.map((p) => p.id));
    if (!resultsStore.filters.projectId || !validIds.has(resultsStore.filters.projectId)) {
      const currentId = workspaceStore.currentProject?.id;
      resultsStore.filters.projectId =
        (currentId && validIds.has(currentId) ? currentId : '') || projectsStore.projects[0]?.id || '';
    }
    void resultsStore.loadStations().catch(() => {});
    if (resultsStore.filters.source === 'station' || resultsStore.filters.projectId) {
      await resultsStore.query(0);
    }
  } catch (err) {
    if (isStaleSessionError(err)) return;
    const message = describeApiError(err, '初始化结果追溯数据失败');
    resultsStore.listError = message;
    pushToast(message, 'error');
  }
}

onMounted(() => {
  syncUiStyle();
  window.addEventListener('cv:ui-style-changed', syncUiStyle);
  void initializeData();
});

onBeforeUnmount(() => {
  window.removeEventListener('cv:ui-style-changed', syncUiStyle);
  resultsStore.closeDetail();
  resultsStore.closeCompareDialog();
});

async function handleSourceChange(source: ResultsDataSource): Promise<void> {
  resultsStore.setSource(source);
  if (source === 'station') {
    if (resultsStore.stations.length === 0) {
      await resultsStore.loadStations().catch(() => {});
    }
    await resultsStore.query(0);
    return;
  }
  if (!resultsStore.filters.projectId) {
    resultsStore.filters.projectId =
      workspaceStore.currentProject?.id ?? projectsStore.projects[0]?.id ?? '';
  }
  if (resultsStore.filters.projectId) {
    await resultsStore.query(0);
  }
}

async function handleProjectChange(projectId: string): Promise<void> {
  resultsStore.filters.projectId = projectId;
  await resultsStore.query(0);
}

async function handleStationChange(stationId: string): Promise<void> {
  resultsStore.filters.stationId = stationId;
  await resultsStore.query(0);
}

async function handleStatusChange(status: string): Promise<void> {
  resultsStore.filters.status = status;
  await resultsStore.query(0);
}

async function handleDefectChange(defectType: string): Promise<void> {
  resultsStore.filters.defectType = defectType;
  await resultsStore.query(0);
}

function handleTimeRangeUpdate(payload: {
  startTime: string;
  endTime: string;
  timePreset: ResultsTimePreset;
}): void {
  resultsStore.filters.startTime = payload.startTime;
  resultsStore.filters.endTime = payload.endTime;
  resultsStore.filters.timePreset = payload.timePreset;
}

async function handleApplyPreset(preset: ResultsTimePreset): Promise<void> {
  resultsStore.applyTimePreset(preset);
  await resultsStore.query(0);
}

async function handleRestore7dWindow(): Promise<void> {
  resultsStore.applyTimePreset('7d');
  await resultsStore.query(0);
}

async function handleResetAdvancedFilters(): Promise<void> {
  resultsStore.filters.status = 'all';
  resultsStore.filters.defectType = 'all';
  resultsStore.filters.diagnosticCode = '';
  resultsStore.applyTimePreset('7d');
  await resultsStore.query(0);
}

async function handleChangePage(pageIndex: number): Promise<void> {
  await resultsStore.query(pageIndex);
}

async function handleChangePageSize(pageSize: number): Promise<void> {
  resultsStore.filters.pageSize = pageSize;
  await resultsStore.query(0);
}

function handleExportCurrentPage(format: 'csv' | 'json'): void {
  if (resultsStore.items.length === 0) return;
  const res = resultsStore.exportCurrentPage(format);
  pushToast(`已导出 ${res.scopeLabel}：${res.fileName}`, 'success');
}

async function handleReloadImage(): Promise<void> {
  const row = resultsStore.activeRow;
  if (!row || row.source !== 'project' || !row.projectId) return;
  try {
    await resultsStore.loadDetailImage(row.projectId, row.id, resultsStore.detail?.imageReference);
  } catch (err) {
    if (!isStaleSessionError(err)) pushToast(resultsStore.imageError || '加载图像失败', 'error');
  }
}

async function handleLoadEvidence(): Promise<void> {
  const row = resultsStore.activeRow;
  if (!row || row.source !== 'project' || !row.projectId) return;
  try {
    await resultsStore.loadEvidenceManifest(row.projectId, row.id);
  } catch (err) {
    if (!isStaleSessionError(err)) pushToast(resultsStore.evidenceError || '加载证据清单失败', 'error');
  }
}

async function handleExportEvidence(): Promise<void> {
  const row = resultsStore.activeRow;
  if (!row || row.source !== 'project' || !row.projectId) return;
  try {
    const res = await resultsStore.downloadEvidenceZip(row.projectId, row.id);
    const hashTip = res.sha256 ? `（SHA-256: ${res.sha256.slice(0, 12)}…）` : '';
    pushToast(`已导出证据包：${res.fileName}${hashTip}`, 'success');
  } catch (err) {
    if (!isStaleSessionError(err)) pushToast(resultsStore.evidenceError || '导出证据包失败', 'error');
  }
}

async function handleFindPreviousSuccess(target: ResultListRow): Promise<void> {
  if (target.source !== 'project' || !target.projectId) return;
  try {
    const refRes = await resultsStore.findPreviousSuccess(target.projectId, target.id);
    if (refRes.found && refRes.referenceSummary?.resultId) {
      await resultsStore.compareResults(target.projectId, refRes.referenceSummary.resultId, target.id);
    }
  } catch (err) {
    if (!isStaleSessionError(err)) pushToast(resultsStore.compareError || '基线对比失败', 'error');
  }
}

function handleOpenCompare(row: ResultListRow): void {
  resultsStore.openCompareDialog(row);
  void handleFindPreviousSuccess(row);
}

async function handleManualCompare(payload: { leftId: string; rightId: string }): Promise<void> {
  const target = resultsStore.compareTarget;
  if (!target?.projectId) return;
  try {
    await resultsStore.compareResults(target.projectId, payload.leftId, payload.rightId);
  } catch (err) {
    if (!isStaleSessionError(err)) pushToast(resultsStore.compareError || '加载对比失败', 'error');
  }
}
</script>

<template>
  <div class="h-full overflow-y-auto bg-bg px-5 pt-1.5 pb-6 sm:px-6" data-testid="results-view">
    <div class="mx-auto flex w-full max-w-[1600px] flex-col gap-4">
      <!-- 权限不足提示 -->
      <section
        v-if="!canReadResults"
        class="mx-auto mt-16 max-w-md rounded-2xl border border-warn/40 bg-surface p-6 text-center cv-shadow-card"
        data-testid="results-permission-denied"
      >
        <div class="mx-auto mb-3 grid size-10 place-items-center rounded-full border border-warn/35 bg-warn-soft text-warn">
          <ShieldAlert class="size-5" />
        </div>
        <h1 class="text-sm font-semibold text-fg">当前账号无追溯结果查看权限</h1>
        <p class="mt-1.5 text-xs leading-relaxed text-fg-muted">
          访问检测历史、统计分析与证据归档需要 <code class="font-mono text-xs">{{ Capabilities.INSPECTION_RESULTS_READ }}</code> 权限，请联系管理员调整角色权限。
        </p>
      </section>

      <template v-else>
        <!-- Classic Fallback Title Header (omitted in macOS mode to eliminate duplicate title) -->
        <div v-if="uiStyle !== 'macos'" class="min-w-0 pt-2">
          <h1 class="text-[24px] font-semibold tracking-[-0.025em] text-fg leading-tight">历史追溯</h1>
          <p class="mt-1 text-[13px] text-fg-muted">分析检测良率趋势、缺陷分布与单次视觉证据包</p>
        </div>

        <!-- 顶部筛选条 -->
        <ResultsFilterBar
          :filters="resultsStore.filters"
          :projects="projectsStore.projects"
          :stations="resultsStore.stations"
          :loading="isLoading"
          :has-items="resultsStore.items.length > 0"
          :total-count="resultsStore.totalCount"
          :current-page-count="resultsStore.items.length"
          @update:source="handleSourceChange"
          @update:project-id="handleProjectChange"
          @update:station-id="handleStationChange"
          @update:status="handleStatusChange"
          @update:defect-type="handleDefectChange"
          @update:diagnostic-code="resultsStore.filters.diagnosticCode = $event"
          @update:time-range="handleTimeRangeUpdate"
          @apply-preset="handleApplyPreset"
          @reset-advanced="handleResetAdvancedFilters"
          @search="resultsStore.query(0)"
          @export-current-page="handleExportCurrentPage"
        />

        <!-- 预算 400 报错横幅 -->
        <div
          v-if="resultsStore.budgetError"
          class="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-ng/40 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
          role="alert"
          data-testid="results-budget-error"
        >
          <div class="flex items-center gap-2 min-w-0">
            <AlertTriangle class="size-4 shrink-0 text-ng" />
            <span>{{ resultsStore.budgetError }}</span>
          </div>
          <UiButton variant="secondary" size="xs" @click="handleRestore7dWindow">
            <RotateCcw class="size-3" />
            恢复近 7 天窗口
          </UiButton>
        </div>

        <!-- 常规错误提示 -->
        <div
          v-else-if="resultsStore.listError || resultsStore.analyticsError"
          class="flex items-center gap-2 rounded-lg border border-warn/40 bg-warn-soft px-3.5 py-2 text-xs text-warn-soft-fg"
          role="alert"
        >
          <AlertTriangle class="size-4 shrink-0 text-warn" />
          <span>{{ resultsStore.listError || resultsStore.analyticsError }}</span>
        </div>

        <!-- 无缝一体 KPI 指标横带（动态滚动数字 + 分段占比条） -->
        <ResultsKpiStrip :statistics="resultsStore.statistics" :loading="isLoading" />

        <!-- 纯 SVG 趋势与分布图 -->
        <ResultsTrendCharts
          :source="resultsStore.filters.source"
          :statistics="resultsStore.statistics"
          :trend-points="resultsStore.trendPoints"
          :defect-distribution="resultsStore.defectDistribution"
          :loading="resultsStore.loadingAnalytics"
        />

        <!-- 服务端分页结果表 -->
        <ResultsTable
          :items="resultsStore.items"
          :source="resultsStore.filters.source"
          :total-count="resultsStore.totalCount"
          :page-index="resultsStore.filters.pageIndex"
          :page-size="resultsStore.filters.pageSize"
          :loading="resultsStore.loadingList"
          :active-row-key="resultsStore.activeRow?.key ?? null"
          @select-detail="resultsStore.openRowDetail"
          @select-compare="handleOpenCompare"
          @change-page="handleChangePage"
          @change-page-size="handleChangePageSize"
        />

        <!-- 详情抽屉 -->
        <ResultDetailDrawer
          :open="resultsStore.detailOpen"
          :row="resultsStore.activeRow"
          :detail="resultsStore.detail"
          :loading-detail="resultsStore.loadingDetail"
          :detail-error="resultsStore.detailError"
          :image-url="resultsStore.detailImageUrl"
          :loading-image="resultsStore.loadingImage"
          :image-error="resultsStore.imageError"
          :evidence-manifest="resultsStore.evidenceManifest"
          :loading-evidence="resultsStore.loadingEvidence"
          :exporting-evidence="resultsStore.exportingEvidence"
          :last-evidence-export="resultsStore.lastEvidenceExport"
          :evidence-error="resultsStore.evidenceError"
          @close="resultsStore.closeDetail"
          @reload-image="handleReloadImage"
          @load-evidence="handleLoadEvidence"
          @export-evidence="handleExportEvidence"
          @open-compare="handleOpenCompare"
        />

        <!-- 基线对比弹窗 -->
        <ResultCompareDialog
          :open="resultsStore.compareOpen"
          :target="resultsStore.compareTarget"
          :candidates="resultsStore.items"
          :previous-success="resultsStore.previousSuccess"
          :comparison="resultsStore.comparison"
          :loading-previous-success="resultsStore.loadingPreviousSuccess"
          :loading-comparison="resultsStore.loadingComparison"
          :error-message="resultsStore.compareError"
          @update:open="resultsStore.compareOpen = $event"
          @find-previous-success="handleFindPreviousSuccess"
          @compare="handleManualCompare"
        />
      </template>
    </div>
  </div>
</template>
