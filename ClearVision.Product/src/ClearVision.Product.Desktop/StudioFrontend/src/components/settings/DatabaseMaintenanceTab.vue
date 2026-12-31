<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import { DialogContent, DialogDescription, DialogOverlay, DialogPortal, DialogRoot, DialogTitle } from 'reka-ui';
import {
  AlertTriangle, Archive, ArrowDownToLine, CheckCircle2, Copy, Database,
  Loader2, RefreshCw, RotateCcw, ShieldAlert, Trash2, Wrench, X,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useDatabaseMaintenanceStore } from '@/stores/databaseMaintenance';
import { ApiError, describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import UiSelect, { type UiSelectOption } from '@/components/ui/UiSelect.vue';
import SystemResetCard from '@/components/settings/SystemResetCard.vue';
import {
  FALLBACK_CLEANUP_RETENTION_DAYS,
  formatDatabaseBytes, getCleanupDeletedTotal, getDatabaseStateMeta,
  KNOWN_DATABASE_TABLES, MAX_CLEANUP_RETENTION_DAYS, MIN_CLEANUP_RETENTION_DAYS,
} from '@/types/databaseMaintenance';

const INPUT_CLS =
  'h-9 rounded-md border border-border bg-surface px-3 text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60';

const auth = useAuthStore();
const dbStore = useDatabaseMaintenanceStore();

const errorBanner = ref('');
const restorePath = ref('');
const retentionDaysInput = ref('');
const retentionDaysError = ref('');
const confirmMode = ref<'restore' | 'cleanup' | null>(null);
const pendingRetentionDays = ref<number | undefined>(undefined);
const pendingRetentionUsesDefault = ref(false);

const canReadStatus = computed(() => auth.hasCapability(Capabilities.DATABASE_STATUS_READ));
const canBackup = computed(() => auth.hasCapability(Capabilities.DATABASE_BACKUP));
const canRepair = computed(() => auth.hasCapability(Capabilities.DATABASE_REPAIR));
const canRestore = computed(() => auth.hasCapability(Capabilities.DATABASE_RESTORE));
const canCleanup = computed(() => auth.hasCapability(Capabilities.DATABASE_CLEANUP));

const stateBadge = computed(() => {
  const rawState = dbStore.status?.state;
  if (!rawState) return { text: '未加载', classes: 'bg-toolbar text-fg-muted', dot: 'bg-fg-subtle' };
  const meta = getDatabaseStateMeta(rawState);
  const text = meta.label;
  if (meta.tone === 'ok') return { text, classes: 'bg-ok-soft text-ok-soft-fg', dot: 'bg-ok' };
  if (meta.tone === 'warn') return { text, classes: 'bg-warn-soft text-warn-soft-fg', dot: 'bg-warn' };
  return { text, classes: 'bg-ng-soft text-ng-soft-fg', dot: 'bg-ng' };
});

const backupSelectOptions = computed<UiSelectOption[]>(() => [
  { value: '', label: '手动输入路径或从下方列表选择...' },
  ...dbStore.backups.map((b) => ({
    value: b.fullPath,
    label: `${b.fileName} (${formatDatabaseBytes(b.sizeBytes)})`,
  })),
]);

const selectedBackupOption = computed(() =>
  dbStore.backups.some((b) => b.fullPath === restorePath.value) ? restorePath.value : ''
);

const issuesToneClasses = computed(() =>
  getDatabaseStateMeta(dbStore.status?.state).tone === 'ng'
    ? 'bg-ng-soft text-ng-soft-fg'
    : 'bg-warn-soft text-warn-soft-fg'
);

const cleanupTotalDeleted = computed(() => getCleanupDeletedTotal(dbStore.lastCleanupResult));
const cleanupNonZeroEntries = computed(() =>
  Object.entries(dbStore.lastCleanupResult?.deletedRows ?? {}).filter(([, count]) => count > 0)
);
const confirmBusy = computed(() => dbStore.restoring || dbStore.cleaning);
const effectiveDefaultCleanupDays = computed(() => {
  const days = dbStore.status?.defaultCleanupRetentionDays;
  return typeof days === 'number' && Number.isInteger(days) && days >= MIN_CLEANUP_RETENTION_DAYS
    ? days
    : FALLBACK_CLEANUP_RETENTION_DAYS;
});
const statusRefreshNotice = computed(() => {
  if (!dbStore.statusRefreshError) return '';
  const reason = describeApiError(dbStore.statusRefreshError, '状态接口请求失败');
  return `操作已完成，但刷新数据库状态失败（${reason}），请点击「刷新状态」重试。`;
});

function reportError(err: unknown, fallback: string): void {
  if (isStaleSessionError(err)) return;
  const message = describeApiError(err, fallback);
  errorBanner.value = message;
  pushToast(message, 'error');
}

async function handleLoadStatus(): Promise<void> {
  errorBanner.value = '';
  try {
    await dbStore.loadStatus();
    if (canRestore.value) {
      void dbStore.loadBackups().catch(() => {});
    }
  } catch (err) {
    reportError(err, '加载数据库状态失败');
  }
}

async function handleBackup(): Promise<void> {
  errorBanner.value = '';
  try {
    const result = await dbStore.backup();
    pushToast(`数据库备份已创建：${formatDatabaseBytes(result.sizeBytes)}`, 'success');
  } catch (err) {
    reportError(err, '创建数据库备份失败');
  }
}

async function handleRepair(): Promise<void> {
  errorBanner.value = '';
  try {
    const next = await dbStore.repair();
    pushToast(`数据库校验与修复已完成，当前状态：${next.state}`, 'success');
  } catch (err) {
    reportError(err, '数据库校验与修复失败');
  }
}

function handleFillRestorePath(): void {
  const path = dbStore.lastBackupResult?.backupPath;
  if (!path) return;
  restorePath.value = path;
  pushToast('已将最新备份路径填入恢复输入框', 'info');
}

async function handleCopyBackupPath(): Promise<void> {
  const path = dbStore.lastBackupResult?.backupPath;
  if (!path) return;
  try {
    if (!navigator.clipboard?.writeText) {
      pushToast('当前环境不支持剪贴板写入，请手动复制路径', 'warning');
      return;
    }
    await navigator.clipboard.writeText(path);
    pushToast('备份路径已复制到剪贴板', 'success');
  } catch {
    pushToast('复制路径失败，请手动选中复制', 'warning');
  }
}

function openRestoreConfirm(): void {
  if (!restorePath.value.trim()) return;
  errorBanner.value = '';
  confirmMode.value = 'restore';
}

function openCleanupConfirm(): void {
  retentionDaysError.value = '';
  const raw = retentionDaysInput.value.trim();
  if (!raw) {
    pendingRetentionDays.value = effectiveDefaultCleanupDays.value;
    pendingRetentionUsesDefault.value = true;
    errorBanner.value = '';
    confirmMode.value = 'cleanup';
    return;
  }
  const parsed = /^\d+$/.test(raw) ? Number.parseInt(raw, 10) : Number.NaN;
  if (!Number.isInteger(parsed) || parsed < MIN_CLEANUP_RETENTION_DAYS || parsed > MAX_CLEANUP_RETENTION_DAYS) {
    retentionDaysError.value = `保留天数需为 ${MIN_CLEANUP_RETENTION_DAYS}–${MAX_CLEANUP_RETENTION_DAYS} 的整数`;
    return;
  }
  pendingRetentionDays.value = parsed;
  pendingRetentionUsesDefault.value = false;
  errorBanner.value = '';
  confirmMode.value = 'cleanup';
}

function handleResetCommitted(): void {
  if (canReadStatus.value) {
    void handleLoadStatus();
  }
}

function handleDialogOpenChange(nextOpen: boolean): void {
  if (confirmBusy.value && !nextOpen) return;
  if (!nextOpen) confirmMode.value = null;
}

async function handleConfirmSubmit(): Promise<void> {
  const mode = confirmMode.value;
  if (!mode) return;
  errorBanner.value = '';
  try {
    if (mode === 'restore') {
      const result = await dbStore.restore(restorePath.value.trim());
      confirmMode.value = null;
      pushToast(`数据库备份已恢复，安全备份：${result.safetyBackupPath || '已生成'}`, 'success');
      return;
    }
    const result = await dbStore.cleanup(pendingRetentionDays.value);
    confirmMode.value = null;
    pushToast(`历史数据清理完成，共清理 ${getCleanupDeletedTotal(result)} 行`, 'success');
  } catch (err) {
    confirmMode.value = null;
    if (isStaleSessionError(err)) return;
    if (mode === 'restore' && err instanceof ApiError && err.status === 404) {
      const message = '找不到指定的备份文件，请检查备份路径是否存在。';
      errorBanner.value = message;
      pushToast(message, 'error');
      return;
    }
    reportError(err, mode === 'restore' ? '恢复数据库备份失败' : '清理历史数据失败');
  }
}

onMounted(() => {
  if (canReadStatus.value) void handleLoadStatus();
});
</script>

<template>
  <div class="flex flex-1 flex-col gap-4" data-testid="database-maintenance-tab">
    <!-- 数据库健康概览卡 -->
    <section class="rounded-lg border border-border bg-surface p-5 cv-shadow-card" data-testid="db-overview-card">
      <div class="flex flex-wrap items-start justify-between gap-3">
        <div class="min-w-0 space-y-1">
          <div class="flex flex-wrap items-center gap-2">
            <Database class="size-4 shrink-0 text-action" />
            <h2 class="text-[16px] font-semibold tracking-[-0.015em] text-fg">系统维护</h2>
            <span class="inline-flex items-center gap-1.5 rounded-full border border-transparent px-2.5 py-0.5 text-[11.5px] font-medium" :class="stateBadge.classes" data-testid="db-state-badge">
              <span class="size-1.5 rounded-full" :class="stateBadge.dot" />
              <span>{{ stateBadge.text }}</span>
            </span>
          </div>
          <p class="text-xs text-fg-muted">SQLite 数据库健康检查、手动备份恢复、历史记录清理与系统恢复默认设置。</p>
        </div>

        <div class="flex flex-wrap items-center gap-2">
          <UiButton variant="secondary" size="sm" :disabled="!canReadStatus || dbStore.busy" data-testid="btn-db-refresh" @click="handleLoadStatus">
            <RefreshCw class="size-3.5" :class="dbStore.loading && 'animate-spin'" />
            <span>刷新状态</span>
          </UiButton>
          <UiButton variant="secondary" size="sm" :disabled="!canRepair || dbStore.busy" data-testid="btn-db-repair" @click="handleRepair">
            <Loader2 v-if="dbStore.repairing" class="size-3.5 animate-spin" />
            <Wrench v-else class="size-3.5" />
            <span>{{ dbStore.repairing ? '校验修复中...' : '校验与修复' }}</span>
          </UiButton>
          <UiButton variant="primary" size="sm" :disabled="!canBackup || dbStore.busy" data-testid="btn-db-backup" @click="handleBackup">
            <Loader2 v-if="dbStore.backingUp" class="size-3.5 animate-spin" />
            <Archive v-else class="size-3.5" />
            <span>{{ dbStore.backingUp ? '备份中...' : '立即备份' }}</span>
          </UiButton>
        </div>
      </div>

      <div v-if="!canReadStatus" class="mt-3.5 flex items-start gap-2 rounded-xl border border-transparent bg-warn-soft/80 px-3.5 py-2.5 text-xs text-warn-soft-fg" role="status" data-testid="db-permission-banner">
        <ShieldAlert class="mt-0.5 size-4 shrink-0 text-warn" />
        <span>当前账号缺少数据库状态查看权限（database.status.read），仅管理员可执行数据库运维操作。</span>
      </div>

      <template v-if="dbStore.status">
        <!-- 5 项 KPI 合并为无硬框统计条 -->
        <div class="mt-4 grid grid-cols-2 divide-y divide-[var(--cv-hairline)] overflow-hidden rounded-xl bg-toolbar/55 sm:grid-cols-3 lg:grid-cols-5 lg:divide-x lg:divide-y-0" data-testid="db-metrics-grid">
          <div class="px-4 py-3">
            <div class="text-xs text-fg-subtle">Schema 版本</div>
            <div class="mt-1 whitespace-nowrap font-mono text-[13px] font-semibold tabular-nums text-fg" data-testid="db-schema-version">
              {{ dbStore.status.schemaVersion }} / {{ dbStore.status.currentSchemaVersion }}
            </div>
            <div v-if="dbStore.status.pendingMigrations.length" class="mt-0.5 text-[11px] text-warn-soft-fg">待迁移 {{ dbStore.status.pendingMigrations.length }} 项</div>
          </div>
          <div class="px-4 py-3">
            <div class="text-xs text-fg-subtle">主库 + WAL 大小</div>
            <div class="mt-1" data-testid="db-size-summary">
              <span class="block whitespace-nowrap font-mono text-[13px] font-semibold tabular-nums text-fg">{{ formatDatabaseBytes(dbStore.status.databaseSizeBytes) }}<span class="sr-only"> / </span></span><span class="mt-0.5 block whitespace-nowrap font-mono text-[11px] tabular-nums text-fg-subtle">WAL {{ formatDatabaseBytes(dbStore.status.walSizeBytes) }}</span>
            </div>
          </div>
          <div class="px-4 py-3">
            <div class="text-xs text-fg-subtle">完整性检查</div>
            <div class="mt-1 truncate font-mono text-[13px] font-semibold text-fg" :title="dbStore.status.integrityCheck" data-testid="db-integrity-check">
              {{ dbStore.status.integrityCheck || 'not-run' }}
            </div>
          </div>
          <div class="px-4 py-3">
            <div class="text-xs text-fg-subtle">外键违规数</div>
            <div class="mt-1 whitespace-nowrap font-mono text-[13px] font-semibold tabular-nums" :class="dbStore.status.foreignKeyViolationCount > 0 ? 'text-ng-soft-fg' : 'text-ok-soft-fg'" data-testid="db-fk-violations">
              {{ dbStore.status.foreignKeyViolationCount }}
            </div>
          </div>
          <div class="px-4 py-3">
            <div class="text-xs text-fg-subtle">包文件数</div>
            <div class="mt-1 whitespace-nowrap font-mono text-[13px] font-semibold tabular-nums text-fg" data-testid="db-package-count">{{ dbStore.status.packageFileCount }}</div>
          </div>
        </div>

        <!-- 两行干净路径键值列表 -->
        <dl class="mt-4 space-y-2 border-t border-[var(--cv-hairline)] pt-3.5 text-xs">
          <div class="flex items-baseline justify-between gap-4">
            <dt class="shrink-0 text-fg-subtle">数据库路径</dt>
            <dd class="min-w-0 truncate font-mono text-fg" :title="dbStore.status.databasePath" data-testid="db-path">{{ dbStore.status.databasePath || '--' }}</dd>
          </div>
          <div class="flex items-baseline justify-between gap-4">
            <dt class="shrink-0 text-fg-subtle">备份目录</dt>
            <dd class="min-w-0 truncate font-mono text-fg" :title="dbStore.status.backupRootDirectory" data-testid="db-backup-root">{{ dbStore.status.backupRootDirectory || '--' }}</dd>
          </div>
        </dl>

        <div v-if="dbStore.status.issues.length > 0" class="mt-3.5 rounded-xl border border-transparent px-3.5 py-2.5 text-xs" :class="issuesToneClasses" role="alert" data-testid="db-issues-list">
          <div class="flex items-center gap-1.5 font-semibold">
            <AlertTriangle class="size-3.5 shrink-0" />
            <span>发现 {{ dbStore.status.issues.length }} 项健康告警</span>
          </div>
          <ul class="mt-1.5 list-disc space-y-0.5 pl-4 text-xs">
            <li v-for="(issue, idx) in dbStore.status.issues" :key="idx">{{ issue }}</li>
          </ul>
        </div>

        <!-- 12 张核心表合并为无框网格面板 -->
        <div class="mt-4">
          <div class="mb-2 text-xs font-medium text-fg-muted">数据表记录统计（12 张核心表）</div>
          <div class="grid grid-cols-2 gap-x-5 gap-y-2.5 rounded-xl bg-toolbar/45 p-3.5 sm:grid-cols-3 lg:grid-cols-4 xl:grid-cols-6" data-testid="db-row-counts-grid">
            <div v-for="table in KNOWN_DATABASE_TABLES" :key="table.key" class="min-w-0" :title="table.key" :data-testid="`db-table-count-${table.key}`">
              <div class="truncate text-[11.5px] text-fg-subtle">{{ table.label }}</div>
              <div class="mt-0.5 font-mono text-[13px] font-semibold tabular-nums text-fg">{{ dbStore.status.rowCounts[table.key] ?? 0 }}</div>
            </div>
          </div>
        </div>
      </template>
      <p v-else-if="dbStore.loading" class="mt-3 text-xs text-fg-subtle">正在加载数据库健康状态...</p>
    </section>

    <div v-if="errorBanner" class="flex items-start gap-2 rounded-xl border border-transparent bg-ng-soft px-4 py-3 text-xs text-ng-soft-fg" role="alert" data-testid="db-error-banner">
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
      <span>{{ errorBanner }}</span>
    </div>

    <div v-if="statusRefreshNotice" class="flex items-start gap-2 rounded-xl border border-transparent bg-warn-soft px-4 py-3 text-xs text-warn-soft-fg" role="status" data-testid="db-status-refresh-warning">
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
      <span>{{ statusRefreshNotice }}</span>
    </div>

    <section v-if="dbStore.lastBackupResult" class="rounded-lg border border-ok/30 bg-ok-soft/60 p-4 text-xs" data-testid="db-backup-result">
      <div class="flex flex-wrap items-center justify-between gap-2">
        <div class="flex items-center gap-1.5 font-semibold text-ok-soft-fg">
          <CheckCircle2 class="size-4 shrink-0 text-ok" />
          <span>备份已创建</span>
        </div>
        <div class="flex flex-wrap items-center gap-1.5">
          <UiButton variant="secondary" size="xs" data-testid="btn-db-fill-restore-path" @click="handleFillRestorePath">
            <ArrowDownToLine class="size-3" /><span>填入下方恢复路径</span>
          </UiButton>
          <UiButton variant="ghost" size="xs" data-testid="btn-db-copy-backup-path" @click="handleCopyBackupPath">
            <Copy class="size-3" /><span>复制路径</span>
          </UiButton>
        </div>
      </div>
      <div class="mt-2 break-all font-mono text-xs text-fg" data-testid="db-backup-result-path">{{ dbStore.lastBackupResult.backupPath }}</div>
      <div class="mt-1.5 flex flex-wrap gap-x-4 gap-y-1 text-xs text-fg-muted" data-testid="db-backup-result-meta">
        <span>归档大小：{{ formatDatabaseBytes(dbStore.lastBackupResult.sizeBytes) }}</span>
        <span>主库大小：{{ formatDatabaseBytes(dbStore.lastBackupResult.databaseSizeBytes) }}</span>
        <span>运行包数量：{{ dbStore.lastBackupResult.packageFileCount }}（{{ formatDatabaseBytes(dbStore.lastBackupResult.packageBytes) }}）</span>
      </div>
    </section>

    <!-- 恢复备份 & 清理历史数据 -->
    <div class="grid grid-cols-1 gap-5 lg:grid-cols-2">
      <section class="flex flex-col justify-between gap-4 rounded-lg border border-border bg-surface p-5 cv-shadow-card" data-testid="db-restore-card">
        <div class="space-y-3">
          <div class="flex items-center gap-2"><RotateCcw class="size-4 shrink-0 text-action" /><h3 class="text-[14px] font-semibold text-fg">恢复备份</h3></div>
          <p class="text-xs leading-relaxed text-fg-muted">可从历史备份目录直接选择归档，或手动输入完整路径。恢复前系统将自动保留当前库的安全快照。</p>
          <div v-if="dbStore.backups.length > 0" class="grid gap-1.5">
            <label class="text-xs font-medium text-fg-muted">从已有备份中选择</label>
            <UiSelect
              :model-value="selectedBackupOption"
              :options="backupSelectOptions"
              :disabled="!canRestore || dbStore.busy"
              size="sm"
              aria-label="选择历史备份归档"
              test-id="db-restore-backup-select"
              @update:model-value="(val) => { if (val) restorePath = val; }"
            />
          </div>
          <div class="grid gap-1.5">
            <label for="db-restore-path-input" class="text-xs font-medium text-fg-muted">备份文件路径</label>
            <input
              id="db-restore-path-input"
              v-model="restorePath"
              type="text"
              :disabled="!canRestore || dbStore.busy"
              :placeholder="dbStore.status?.backupRootDirectory || '例如 C:\\...\\database-backups\\clearvision-manual.zip'"
              data-testid="db-restore-path-input"
              :class="[INPUT_CLS, 'w-full font-mono placeholder:font-sans placeholder:text-fg-subtle']"
            />
          </div>
          <div v-if="dbStore.lastRestoreResult" class="rounded-xl bg-ok-soft/60 px-3.5 py-2.5 text-xs text-fg" data-testid="db-restore-result">
            <div class="font-semibold text-ok-soft-fg">最近恢复完成（恢复运行包 {{ dbStore.lastRestoreResult.restoredPackageFileCount }} 个）</div>
            <div class="mt-0.5 break-all font-mono text-fg-muted">安全备份：{{ dbStore.lastRestoreResult.safetyBackupPath || '--' }}</div>
          </div>
        </div>
        <div class="flex justify-end">
          <UiButton variant="danger" size="sm" :disabled="!canRestore || dbStore.busy || !restorePath.trim()" data-testid="btn-db-restore" @click="openRestoreConfirm">
            <RotateCcw class="size-3.5" /><span>恢复备份</span>
          </UiButton>
        </div>
      </section>

      <section class="flex flex-col justify-between gap-4 rounded-lg border border-border bg-surface p-5 cv-shadow-card" data-testid="db-cleanup-card">
        <div class="space-y-3">
          <div class="flex items-center gap-2"><Trash2 class="size-4 shrink-0 text-action" /><h3 class="text-[14px] font-semibold text-fg">清理历史数据</h3></div>
          <p class="text-xs leading-relaxed text-fg-muted">按保留天数清理历史检测与工站采样记录，工程、运行包、命令与审计记录始终保留。</p>
          <div class="grid gap-1.5">
            <label for="db-cleanup-days-input" class="text-xs font-medium text-fg-muted">保留天数（可选，{{ MIN_CLEANUP_RETENTION_DAYS }}–{{ MAX_CLEANUP_RETENTION_DAYS }}）</label>
            <div class="flex items-center gap-2">
              <input
                id="db-cleanup-days-input"
                :value="retentionDaysInput"
                type="number"
                :min="MIN_CLEANUP_RETENTION_DAYS"
                :max="MAX_CLEANUP_RETENTION_DAYS"
                :disabled="!canCleanup || dbStore.busy"
                :placeholder="`留空默认保留 ${effectiveDefaultCleanupDays} 天`"
                data-testid="db-cleanup-days-input"
                :class="[INPUT_CLS, 'w-56 font-mono tabular-nums placeholder:font-sans placeholder:text-fg-subtle', retentionDaysError && 'border-ng']"
                @input="retentionDaysInput = ($event.target as HTMLInputElement).value; retentionDaysError = ''"
              />
              <span class="text-xs text-fg-muted">天</span>
            </div>
            <p v-if="retentionDaysError" class="text-xs text-ng-soft-fg" data-testid="db-cleanup-days-error">{{ retentionDaysError }}</p>
          </div>
          <div v-if="dbStore.lastCleanupResult" class="rounded-xl bg-ok-soft/60 px-3.5 py-2.5 text-xs text-fg" data-testid="db-cleanup-result">
            <div class="font-semibold text-ok-soft-fg">最近清理完成（保留 {{ dbStore.lastCleanupResult.retentionDays }} 天，共删除 {{ cleanupTotalDeleted }} 行）</div>
            <div v-if="cleanupNonZeroEntries.length" class="mt-0.5 font-mono text-fg-muted">{{ cleanupNonZeroEntries.map(([t, c]) => `${t}: ${c}`).join(' · ') }}</div>
            <div v-else class="mt-0.5 text-fg-muted">无过期记录被删除。</div>
          </div>
        </div>
        <div class="flex justify-end">
          <UiButton variant="danger" size="sm" :disabled="!canCleanup || dbStore.busy" data-testid="btn-db-cleanup" @click="openCleanupConfirm">
            <Trash2 class="size-3.5" /><span>清理历史数据</span>
          </UiButton>
        </div>
      </section>
    </div>

    <!-- 全局危险操作区：恢复默认设置 -->
    <SystemResetCard @reset-committed="handleResetCommitted" />

    <!-- Reka Dialog 二次确认框 -->
    <DialogRoot :open="confirmMode !== null" @update:open="handleDialogOpenChange">
      <DialogPortal>
        <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
        <DialogContent class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] w-[min(460px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-xl border p-5 focus:outline-none" data-testid="db-confirm-dialog">
          <div class="flex items-start justify-between gap-3">
            <div class="flex items-center gap-2.5">
              <div class="grid size-8 place-items-center rounded-full bg-ng-soft text-ng">
                <RotateCcw v-if="confirmMode === 'restore'" class="size-4" />
                <Trash2 v-else class="size-4" />
              </div>
              <div>
                <DialogTitle class="text-sm font-semibold text-fg">{{ confirmMode === 'restore' ? '确认恢复数据库备份' : '确认清理历史数据' }}</DialogTitle>
                <DialogDescription class="text-xs text-fg-subtle">{{ confirmMode === 'restore' ? '高风险恢复操作，请核对目标备份路径' : '删除后不可撤回，请确认保留天数与清理范围' }}</DialogDescription>
              </div>
            </div>
            <button type="button" aria-label="关闭" :disabled="confirmBusy" class="cv-modal-close-btn grid size-7 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg transition-colors cursor-pointer disabled:opacity-40" @click="handleDialogOpenChange(false)">
              <X class="size-4" />
            </button>
          </div>

          <div class="mt-4 grid gap-3 text-xs">
            <template v-if="confirmMode === 'restore'">
              <div class="rounded-xl bg-toolbar/60 px-3.5 py-2.5">
                <div class="text-xs text-fg-subtle">目标备份路径</div>
                <div class="mt-1 break-all font-mono text-fg" data-testid="db-confirm-restore-path">{{ restorePath.trim() }}</div>
              </div>
              <div class="flex items-start gap-2 rounded-xl bg-warn-soft/85 px-3.5 py-2.5 text-warn-soft-fg">
                <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
                <span>服务端将先自动生成一份 <strong class="font-mono">pre-restore</strong> 安全备份，随后替换当前 SQLite 数据库文件与运行包文件。</span>
              </div>
            </template>
            <template v-else-if="confirmMode === 'cleanup'">
              <div class="rounded-xl bg-toolbar/60 px-3.5 py-2.5">
                <div class="text-xs text-fg-subtle">保留策略</div>
                <div class="mt-1 font-semibold text-fg" data-testid="db-confirm-cleanup-retention">
                  {{
                    pendingRetentionUsesDefault
                      ? `按系统默认保留最近 ${pendingRetentionDays} 天数据`
                      : `保留最近 ${pendingRetentionDays} 天数据`
                  }}
                </div>
              </div>
              <div class="flex items-start gap-2 rounded-xl bg-warn-soft/85 px-3.5 py-2.5 text-warn-soft-fg">
                <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
                <span>将清理过期的历史检测记录、缺陷记录及工站结果/健康/日志/连接采样记录；工程、运行包、命令记录与审计数据将完整保留。</span>
              </div>
            </template>

            <div class="mt-1 flex items-center justify-end gap-2">
              <UiButton variant="secondary" size="sm" :disabled="confirmBusy" data-testid="btn-db-confirm-cancel" @click="handleDialogOpenChange(false)">取消</UiButton>
              <UiButton variant="danger" size="sm" :disabled="confirmBusy" data-testid="btn-db-confirm-submit" @click="handleConfirmSubmit">
                <Loader2 v-if="confirmBusy" class="size-3.5 animate-spin" />
                <span>{{ confirmMode === 'restore' ? (dbStore.restoring ? '恢复中...' : '确认恢复') : (dbStore.cleaning ? '清理中...' : '确认清理') }}</span>
              </UiButton>
            </div>
          </div>
        </DialogContent>
      </DialogPortal>
    </DialogRoot>
  </div>
</template>
