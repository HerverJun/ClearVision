export type VisionDatabaseState =
  | 'Healthy'
  | 'Missing'
  | 'PendingMigration'
  | 'NeedsRepair'
  | 'Corrupt'
  | 'Error';

export type DatabaseStateTone = 'ok' | 'warn' | 'ng';

export interface DatabaseStateMeta {
  readonly label: string;
  readonly tone: DatabaseStateTone;
}

export const DATABASE_STATE_META: Readonly<Record<VisionDatabaseState, DatabaseStateMeta>> =
  Object.freeze({
    Healthy: { label: '健康', tone: 'ok' },
    Missing: { label: '缺失', tone: 'ng' },
    PendingMigration: { label: '待迁移', tone: 'warn' },
    NeedsRepair: { label: '需修复', tone: 'warn' },
    Corrupt: { label: '已损坏', tone: 'ng' },
    Error: { label: '异常', tone: 'ng' },
  });

export interface DatabaseTableMeta {
  readonly key: string;
  readonly label: string;
}

/** 对照 VisionDatabaseMaintenance.KnownHistoryAndAuditTables 的 12 张核心表 */
export const KNOWN_DATABASE_TABLES: readonly DatabaseTableMeta[] = Object.freeze([
  { key: 'Projects', label: '工程' },
  { key: 'InspectionResults', label: '检测结果' },
  { key: 'Defects', label: '缺陷记录' },
  { key: 'StationNodes', label: '工站节点' },
  { key: 'StationPackageRecords', label: '运行包记录' },
  { key: 'StationResultSummaries', label: '工站结果摘要' },
  { key: 'StationHealthSnapshots', label: '健康采样' },
  { key: 'StationLogSummaries', label: '日志摘要' },
  { key: 'StationConnectionEvents', label: '连接事件' },
  { key: 'StationCommandRecords', label: '命令记录' },
  { key: 'StationAuditRecords', label: '审计记录' },
  { key: 'StationSyncCursors', label: '同步游标' },
]);

export const MIN_CLEANUP_RETENTION_DAYS = 1;
export const MAX_CLEANUP_RETENTION_DAYS = 3650;
export const FALLBACK_CLEANUP_RETENTION_DAYS = 30;

export interface VisionDatabaseStatus {
  databasePath: string;
  exists: boolean;
  state: VisionDatabaseState | string;
  schemaVersion: number;
  currentSchemaVersion: number;
  appliedMigrations: string[];
  pendingMigrations: string[];
  missingSchemaItems: string[];
  integrityCheck: string;
  foreignKeyViolationCount: number;
  rowCounts: Record<string, number>;
  issues: string[];
  databaseSizeBytes: number;
  walSizeBytes: number;
  backupRootDirectory: string;
  packageRootDirectory: string;
  packageFileCount: number;
  defaultCleanupRetentionDays?: number;
}

export interface VisionDatabaseBackupResult {
  backupPath: string;
  createdAtUtc: string;
  sizeBytes: number;
  databaseSizeBytes: number;
  packageFileCount: number;
  packageBytes: number;
}

export interface VisionDatabaseRestoreResult {
  restoredDatabasePath: string;
  backupPath: string;
  safetyBackupPath: string;
  restoredPackageFileCount: number;
  status: VisionDatabaseStatus | null;
}

export interface VisionDatabaseCleanupResult {
  retentionDays: number;
  cutoffUtc: string;
  deletedRows: Record<string, number>;
}

export interface VisionDatabaseBackupCatalogItem {
  fileName: string;
  fullPath: string;
  sizeBytes: number;
  createdAtUtc: string;
  format: string;
}

export interface VisionDatabaseBackupCatalog {
  backupRootDirectory: string;
  backups: VisionDatabaseBackupCatalogItem[];
}

export interface VisionDatabaseRestoreRequest {
  backupPath: string;
}

export interface VisionDatabaseCleanupRequest {
  retentionDays?: number;
}

export function getDatabaseStateMeta(state?: string | null): DatabaseStateMeta {
  if (state && state in DATABASE_STATE_META) {
    return DATABASE_STATE_META[state as VisionDatabaseState];
  }
  return { label: state || '未知', tone: 'ng' };
}

export function formatDatabaseBytes(bytes: number | null | undefined): string {
  const value = Number(bytes ?? 0);
  if (!Number.isFinite(value) || value <= 0) return '0 B';
  if (value < 1024) return `${Math.round(value)} B`;
  if (value < 1024 * 1024) return `${(value / 1024).toFixed(1)} KB`;
  if (value < 1024 * 1024 * 1024) return `${(value / 1024 / 1024).toFixed(1)} MB`;
  return `${(value / 1024 / 1024 / 1024).toFixed(2)} GB`;
}

export function getCleanupDeletedTotal(
  result: VisionDatabaseCleanupResult | null | undefined
): number {
  if (!result?.deletedRows) return 0;
  return Object.values(result.deletedRows).reduce((sum, count) => {
    const n = Number(count);
    return Number.isFinite(n) ? sum + n : sum;
  }, 0);
}
