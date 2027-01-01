<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { DialogDescription, DialogTitle } from 'reka-ui';
import {
  Image as ImageIcon,
  RefreshCw,
  GitCompareArrows,
  ShieldCheck,
  Download,
  AlertTriangle,
  Loader2,
  Maximize2,
  Minimize2,
  FileArchive,
} from 'lucide-vue-next';
import UiBadge from '@/components/ui/UiBadge.vue';
import UiButton from '@/components/ui/UiButton.vue';
import UiDrawer from '@/components/ui/UiDrawer.vue';
import type {
  EvidenceExportResult,
  EvidenceManifestResponse,
  InspectionHistoryDetail,
  ResultListRow,
  SafeJsonPreview,
  StationResultItem,
} from '@/types/results';

const props = defineProps<{
  open: boolean;
  row: ResultListRow | null;
  detail: InspectionHistoryDetail | null;
  loadingDetail: boolean;
  detailError: string;
  imageUrl: string | null;
  loadingImage: boolean;
  imageError: string;
  evidenceManifest: EvidenceManifestResponse | null;
  loadingEvidence: boolean;
  exportingEvidence: boolean;
  lastEvidenceExport: EvidenceExportResult | null;
  evidenceError: string;
}>();

const emit = defineEmits<{
  close: [];
  reloadImage: [];
  loadEvidence: [];
  exportEvidence: [];
  openCompare: [row: ResultListRow];
}>();

const imageExpanded = ref(false);

watch(
  () => props.row?.key,
  () => {
    imageExpanded.value = false;
  }
);

const isProject = computed(() => props.row?.source === 'project');
const stationRaw = computed<StationResultItem | null>(() =>
  props.row?.source === 'station' ? (props.row.raw as StationResultItem) : null
);

const EXECUTION_OUTCOME_LABELS: Readonly<Record<string, string>> = {
  succeeded: '执行成功',
  ok: '执行成功',
  failed: '执行失败',
  error: '执行异常',
  skipped: '已跳过',
  cancelled: '已取消',
  canceled: '已取消',
};

const DECISION_OUTCOME_LABELS: Readonly<Record<string, string>> = {
  ok: '合格',
  pass: '合格',
  ng: '不合格',
  fail: '不合格',
  invalid: '无效',
  unknown: '未知',
};

function formatExecutionOutcome(raw?: string | null): string {
  const key = String(raw ?? '').trim().toLowerCase();
  if (!key) return '--';
  return EXECUTION_OUTCOME_LABELS[key] ?? String(raw);
}

function formatDecisionOutcome(raw?: string | null): string {
  const key = String(raw ?? '').trim().toLowerCase();
  if (!key) return '--';
  return DECISION_OUTCOME_LABELS[key] ?? String(raw);
}

function formatTime(iso?: string | null): string {
  if (!iso) return '--';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleString('zh-CN', { hour12: false });
}

function formatBytes(bytes?: number | null): string {
  if (bytes === undefined || bytes === null) return '--';
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

function formatPreviewJson(preview?: SafeJsonPreview | null): string {
  if (!preview || !preview.isPresent || preview.value === null || preview.value === undefined) return '';
  try {
    return JSON.stringify(preview.value, null, 2);
  } catch {
    return String(preview.value);
  }
}

const badgeTone = computed<'ok' | 'ng' | 'warn' | 'neutral'>(() => {
  switch (props.row?.outcomeTone) {
    case 'ok':
      return 'ok';
    case 'ng':
    case 'error':
      return 'ng';
    case 'warning':
    case 'invalid':
      return 'warn';
    default:
      return 'neutral';
  }
});

const evidenceItems = computed(() => props.evidenceManifest?.manifest?.items ?? []);
</script>

<template>
  <UiDrawer
    :open="Boolean(open && row)"
    :title="isProject ? '工程检测详情' : '工站采集详情'"
    size="lg"
    test-id="result-detail-drawer"
    close-test-id="drawer-close-btn"
    header-class="bg-toolbar/70"
    body-class="p-4 grid grid-cols-1 gap-4 content-start [&>*]:min-w-0"
    @update:open="(v) => !v && emit('close')"
  >
    <template v-if="row" #header>
      <div class="flex flex-wrap items-center gap-2">
        <UiBadge :tone="badgeTone" pill class="font-semibold">
          {{ row.outcomeLabel }}
        </UiBadge>
        <DialogTitle class="text-sm font-semibold text-fg">
          {{ isProject ? '工程检测详情' : '工站采集详情' }}
        </DialogTitle>
      </div>
      <DialogDescription class="mt-1 text-xs text-fg-subtle tabular-nums">
        检测时间：{{ formatTime(row.timestamp) }} · 耗时：{{ row.processingTimeMs }} ms
      </DialogDescription>
    </template>

    <template v-if="row && isProject" #header-actions>
      <UiButton
        variant="secondary"
        size="xs"
        data-testid="drawer-open-compare-btn"
        @click="emit('openCompare', row)"
      >
        <GitCompareArrows class="size-3.5" />
        基线对比
      </UiButton>
    </template>

    <template v-if="row">
          <div
            v-if="detailError"
            class="flex items-start gap-2 rounded-md border border-ng/35 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg"
            role="alert"
          >
            <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
            <span>{{ detailError }}</span>
          </div>

          <!-- 工程源：受鉴权图像预览 -->
          <section v-if="isProject" class="min-w-0 rounded-lg border border-border bg-toolbar/40 p-3">
            <div class="mb-2 flex flex-wrap items-center justify-between gap-2">
              <div class="flex min-w-0 items-center gap-1.5 text-xs font-semibold text-fg">
                <ImageIcon class="size-3.5 shrink-0 text-info" />
                <span class="truncate">检测图像预览</span>
              </div>
              <div class="flex shrink-0 flex-wrap items-center gap-1">
                <UiButton
                  v-if="imageUrl"
                  variant="ghost"
                  size="xs"
                  @click="imageExpanded = !imageExpanded"
                >
                  <Minimize2 v-if="imageExpanded" class="size-3" />
                  <Maximize2 v-else class="size-3" />
                  {{ imageExpanded ? '适配' : '放大' }}
                </UiButton>
                <UiButton
                  v-if="detail?.hasImage && !detail?.imageMissing"
                  variant="ghost"
                  size="xs"
                  :disabled="loadingImage"
                  @click="emit('reloadImage')"
                >
                  <RefreshCw class="size-3" :class="{ 'animate-spin': loadingImage }" />
                  重新加载
                </UiButton>
              </div>
            </div>

            <div
              v-if="loadingImage || loadingDetail"
              class="grid h-44 place-items-center rounded border border-border bg-surface text-xs text-fg-subtle"
            >
              <span class="inline-flex items-center gap-1.5">
                <Loader2 class="size-4 animate-spin" />
                正在加载图像...
              </span>
            </div>

            <div
              v-else-if="imageUrl"
              class="overflow-auto rounded border border-border bg-stage-canvas p-2 text-center"
              :class="imageExpanded ? 'max-h-[460px]' : 'max-h-64'"
            >
              <img
                :src="imageUrl"
                alt="检测结果图像"
                data-testid="detail-auth-image"
                class="mx-auto rounded object-contain"
                :class="imageExpanded ? 'max-w-none' : 'max-h-60 max-w-full'"
              />
            </div>

            <div
              v-else-if="imageError"
              class="flex items-center gap-2 rounded border border-ng/30 bg-ng-soft px-3 py-3 text-xs text-ng-soft-fg"
            >
              <AlertTriangle class="size-3.5 shrink-0 text-ng" />
              <span>{{ imageError }}</span>
            </div>

            <div
              v-else
              class="grid h-24 place-items-center rounded border border-dashed border-border bg-surface/60 text-xs text-fg-subtle"
            >
              {{ detail?.imageMissingMessage || '当前记录无可用检测图像' }}
            </div>
          </section>

          <!-- 追溯与运行元数据 -->
          <section class="min-w-0 rounded-lg border border-border bg-surface p-3">
            <h3 class="mb-2 text-xs font-semibold text-fg">追溯与判定元数据</h3>
            <dl class="grid grid-cols-2 gap-x-4 gap-y-2 text-xs [&>div]:min-w-0">
              <div>
                <dt class="text-xs text-fg-subtle">执行 / 判定状态</dt>
                <dd class="font-medium text-fg">
                  {{ formatExecutionOutcome(detail?.executionOutcome || row.executionOutcome) }} /
                  {{ formatDecisionOutcome(detail?.decisionOutcome || row.decisionOutcome) }}
                </dd>
              </div>
              <div>
                <dt class="text-xs text-fg-subtle">置信度 / 耗时</dt>
                <dd class="font-mono text-fg tabular-nums">
                  {{ (detail?.confidenceScore ?? row.confidenceScore) != null ? ((detail?.confidenceScore ?? row.confidenceScore)! * 100).toFixed(1) + '%' : '--' }}
                  · {{ detail?.processingTimeMs ?? row.processingTimeMs }} ms
                </dd>
              </div>
              <div>
                <dt class="text-xs text-fg-subtle">流程版本哈希</dt>
                <dd class="truncate font-mono text-xs text-fg-muted" :title="detail?.traceability?.flowVersionHash || row.flowVersionHash || ''">
                  {{ detail?.traceability?.flowVersionHash || row.flowVersionHash || '--' }}
                </dd>
              </div>
              <div>
                <dt class="text-xs text-fg-subtle">{{ isProject ? '标定包 ID' : '工站 / 产线' }}</dt>
                <dd class="truncate font-mono text-xs text-fg-muted">
                  {{
                    isProject
                      ? (detail?.traceability?.calibrationBundleId || detail?.calibrationBundleId || '--')
                      : `${row.stationId || '--'}${row.lineName ? ` / ${row.lineName}` : ''}`
                  }}
                </dd>
              </div>
              <div>
                <dt class="text-xs text-fg-subtle">诊断 / 原因码</dt>
                <dd class="truncate font-mono text-xs text-fg-muted" :title="detail?.diagnosticCode || row.diagnosticCode || ''">
                  {{ detail?.diagnosticCode || row.diagnosticCode || '--' }}
                </dd>
              </div>
              <div>
                <dt class="text-xs text-fg-subtle">{{ isProject ? '会话 / 运行 ID' : '序列号 / 包版本' }}</dt>
                <dd class="truncate font-mono text-xs text-fg-muted">
                  {{
                    isProject
                      ? (detail?.traceability?.sessionId || detail?.sessionId || '--')
                      : `#${row.sequenceId ?? '--'}${stationRaw?.packageVersion ? ` · v${stationRaw.packageVersion}` : ''}`
                  }}
                </dd>
              </div>
            </dl>
            <p
              v-if="detail?.errorMessage || detail?.diagnosticMessage || row.diagnosticMessage"
              class="mt-2 rounded border border-warn/30 bg-warn-soft px-2.5 py-1.5 text-xs text-warn-soft-fg"
            >
              诊断说明：{{ detail?.errorMessage || detail?.diagnosticMessage || row.diagnosticMessage }}
            </p>
          </section>

          <!-- 工程源：缺陷列表 -->
          <section v-if="isProject" class="min-w-0 rounded-lg border border-border bg-surface p-3">
            <div class="mb-2 flex items-center justify-between">
              <h3 class="text-xs font-semibold text-fg">缺陷明细（{{ detail?.defects?.length ?? row.defectCount }}）</h3>
            </div>
            <div v-if="!detail?.defects?.length" class="text-xs text-fg-subtle">无缺陷明细记录</div>
            <div v-else class="overflow-x-auto">
              <table class="w-full border-collapse text-left text-xs">
                <thead class="border-b border-border text-fg-subtle">
                  <tr>
                    <th class="py-1.5 pr-2">类型</th>
                    <th class="py-1.5 px-2">区域 (x, y, w×h)</th>
                    <th class="py-1.5 px-2 text-right">置信度</th>
                    <th class="py-1.5 pl-2">描述</th>
                  </tr>
                </thead>
                <tbody class="divide-y divide-border/60">
                  <tr v-for="d in detail.defects" :key="d.id">
                    <td class="py-1.5 pr-2 font-medium text-ng-soft-fg">{{ d.type }}</td>
                    <td class="py-1.5 px-2 font-mono text-fg-muted tabular-nums">
                      ({{ d.x.toFixed(0) }}, {{ d.y.toFixed(0) }}) {{ d.width.toFixed(0) }}×{{ d.height.toFixed(0) }}
                    </td>
                    <td class="py-1.5 px-2 text-right font-mono tabular-nums">
                      {{ (d.confidenceScore * 100).toFixed(1) }}%
                    </td>
                    <td class="py-1.5 pl-2 text-fg-muted">{{ d.description || '--' }}</td>
                  </tr>
                </tbody>
              </table>
            </div>
          </section>

          <!-- 结构化输出预览 -->
          <section class="min-w-0 rounded-lg border border-border bg-surface p-3">
            <h3 class="mb-2 text-xs font-semibold text-fg">结构化输出与分析预览</h3>
            <template v-if="isProject">
              <div v-if="detail?.outputDataPreview?.isPresent" class="mb-2.5">
                <div class="mb-1 flex items-center justify-between text-xs text-fg-muted">
                  <span>输出数据</span>
                  <span v-if="detail.outputDataPreview.wasTruncated || detail.outputDataPreview.wasRedacted" class="text-warn-soft-fg">
                    {{ detail.outputDataPreview.wasRedacted ? '已脱敏 ' : '' }}{{ detail.outputDataPreview.wasTruncated ? '已截断' : '' }}
                  </span>
                </div>
                <pre class="max-h-44 overflow-auto rounded border border-border bg-toolbar p-2 font-mono text-xs text-fg">{{ formatPreviewJson(detail.outputDataPreview) }}</pre>
              </div>
              <div v-if="detail?.analysisDataPreview?.isPresent">
                <div class="mb-1 flex items-center justify-between text-xs text-fg-muted">
                  <span>分析数据</span>
                  <span v-if="detail.analysisDataPreview.wasTruncated || detail.analysisDataPreview.wasRedacted" class="text-warn-soft-fg">
                    {{ detail.analysisDataPreview.wasRedacted ? '已脱敏 ' : '' }}{{ detail.analysisDataPreview.wasTruncated ? '已截断' : '' }}
                  </span>
                </div>
                <pre class="max-h-44 overflow-auto rounded border border-border bg-toolbar p-2 font-mono text-xs text-fg">{{ formatPreviewJson(detail.analysisDataPreview) }}</pre>
              </div>
              <p v-if="!detail?.outputDataPreview?.isPresent && !detail?.analysisDataPreview?.isPresent" class="text-xs text-fg-subtle">
                无持久化结构化输出预览
              </p>
            </template>

            <template v-else>
              <div v-if="stationRaw?.primaryOutputsPreview && Object.keys(stationRaw.primaryOutputsPreview).length" class="grid gap-1.5">
                <div
                  v-for="(val, key) in stationRaw.primaryOutputsPreview"
                  :key="key"
                  class="flex min-w-0 items-start justify-between gap-2 rounded bg-toolbar px-2.5 py-1.5 text-xs"
                >
                  <span class="shrink-0 font-mono text-fg-muted">{{ key }}</span>
                  <span class="min-w-0 break-all text-right font-mono text-fg">{{ val ?? '--' }}</span>
                </div>
              </div>
              <p v-else class="text-xs text-fg-subtle">
                工站安全视图未返回标量输出预览（非管理员或工站未上报主输出；工站记录不含本地图像与证据包）。
              </p>
            </template>
          </section>

          <!-- 工程源：证据清单与 ZIP 导出 -->
          <section v-if="isProject" class="min-w-0 rounded-lg border border-border bg-surface p-3" data-testid="detail-evidence-section">
            <div class="mb-2 flex flex-wrap items-center justify-between gap-2">
              <div class="flex min-w-0 items-center gap-1.5 text-xs font-semibold text-fg">
                <FileArchive class="size-3.5 shrink-0 text-brand" />
                <span class="truncate">证据清单与防篡改归档</span>
              </div>
              <div class="flex shrink-0 flex-wrap items-center gap-1.5">
                <UiButton
                  variant="secondary"
                  size="xs"
                  :disabled="loadingEvidence"
                  data-testid="btn-load-evidence-manifest"
                  @click="emit('loadEvidence')"
                >
                  <RefreshCw class="size-3" :class="{ 'animate-spin': loadingEvidence }" />
                  刷新清单
                </UiButton>
                <UiButton
                  variant="primary"
                  size="xs"
                  :disabled="exportingEvidence || !detail?.hasEvidenceManifest"
                  data-testid="btn-export-evidence-zip"
                  @click="emit('exportEvidence')"
                >
                  <Loader2 v-if="exportingEvidence" class="size-3 animate-spin" />
                  <Download v-else class="size-3" />
                  {{ exportingEvidence ? '打包中...' : '导出证据 ZIP' }}
                </UiButton>
              </div>
            </div>

            <div class="mb-2 text-xs text-fg-muted">
              状态：<strong class="text-fg">{{
                (detail?.evidenceStatus || evidenceManifest?.status || 'missing') === 'ready'
                  ? '已归档'
                  : (detail?.evidenceStatus || evidenceManifest?.status) === 'partial'
                    ? '部分可用'
                    : (detail?.evidenceStatus || evidenceManifest?.status) === 'expired'
                      ? '已过期'
                      : '暂无归档'
              }}</strong>
              <span v-if="detail?.evidenceTotalBytes != null"> · 总大小 {{ formatBytes(detail.evidenceTotalBytes) }}</span>
              <span v-if="detail?.retentionExpiresAtUtc"> · 保留至 {{ formatTime(detail.retentionExpiresAtUtc) }}</span>
            </div>

            <div
              v-if="evidenceError"
              class="mb-2 rounded border border-ng/30 bg-ng-soft px-2.5 py-1.5 text-xs text-ng-soft-fg"
            >
              {{ evidenceError }}
            </div>

            <div
              v-if="lastEvidenceExport"
              class="mb-2 rounded border border-ok/35 bg-ok-soft px-2.5 py-2 text-xs text-ok-soft-fg"
              data-testid="evidence-export-sha256"
            >
              <div class="flex min-w-0 items-center gap-1.5 font-semibold">
                <ShieldCheck class="size-3.5 shrink-0" />
                <span class="min-w-0 break-all">已触发下载：{{ lastEvidenceExport.fileName }}（{{ formatBytes(lastEvidenceExport.sizeBytes) }}）</span>
              </div>
              <div class="mt-1 break-all font-mono text-xs">
                SHA-256: {{ lastEvidenceExport.sha256 || '响应头未提供' }}
              </div>
            </div>

            <div v-if="evidenceItems.length > 0" class="grid gap-1.5">
              <div
                v-for="item in evidenceItems"
                :key="item.id"
                class="flex items-center justify-between gap-2 rounded border border-border/70 bg-toolbar/60 px-2.5 py-1.5 text-xs"
              >
                <div class="min-w-0">
                  <span class="font-medium text-fg">{{ item.role }}</span>
                  <span class="ml-1.5 text-fg-subtle">{{ item.contentType }}</span>
                  <span v-if="item.redacted" class="ml-1.5 rounded bg-warn-soft px-1 text-xs text-warn-soft-fg">已脱敏</span>
                </div>
                <span class="shrink-0 font-mono text-fg-muted tabular-nums">
                  {{ formatBytes(item.sizeBytes) }} · {{ item.available ? '可用' : (item.missingReason || '缺失') }}
                </span>
              </div>
            </div>
            <p v-else class="text-xs text-fg-subtle">
              {{ evidenceManifest?.message || detail?.evidenceMessage || '当前记录暂无可用证据清单' }}
            </p>
          </section>
    </template>
  </UiDrawer>
</template>
