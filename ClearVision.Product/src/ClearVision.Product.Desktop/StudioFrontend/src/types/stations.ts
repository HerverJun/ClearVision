import type {
  CanonicalOutcomeCategory,
  NormalizedCanonicalStatistics,
} from '@/engine/features/inspection/canonicalOutcome.mjs';

export type StationOnlineState = 'Unknown' | 'Online' | 'Warning' | 'Degraded' | 'Critical' | 'Offline';
export type StationRuntimeState = 'Unknown' | 'Idle' | 'Running' | 'Paused' | 'LoadingPackage' | 'Faulted' | 'Stopping';
export type StationCommandType =
  | 'Ping' | 'StartRuntime' | 'StopRuntime' | 'ReloadPackage'
  | 'DeployPackage' | 'ApplySiteProfile' | 'CollectLogs' | 'RollbackPackage';
export type StationCommandStatus =
  | 'Created' | 'Delivered' | 'Accepted' | 'Rejected'
  | 'Running' | 'Succeeded' | 'Failed' | 'TimedOut' | 'Cancelled';
export type StationPackageKind = 'Production' | 'Test';
export type StationStreamStatus = 'idle' | 'connecting' | 'streaming' | 'reconnecting' | 'error';
export type StationFleetFilter = 'all' | 'online' | 'offline';
export type StationCardSeverity = 'offline' | 'critical' | 'warning' | 'running' | 'idle';
export type HighRiskStationActionKind = 'StopRuntime' | 'DeployProduction' | 'DeployTest' | 'CreateAndDeployTest' | 'RollbackPackage';

export interface StationSummary {
  totalStations: number; onlineStations: number; offlineStations: number;
  runningStations: number; faultedStations: number; alertCount: number;
  warningStations: number; criticalStations: number;
  totalOkCount: number; totalNgCount: number; totalErrorCount: number;
  outcomeStatistics: NormalizedCanonicalStatistics;
  averageExecutionTimeMs: number; offlineThresholdSeconds: number; updatedAtUtc: string | null;
}

export interface StationTelemetryExtras {
  spoolPendingCount?: number; spoolBytes?: number; cpuUsagePercent?: number | null;
  workingSetMb?: number; diskFreeMb?: number; diskTotalMb?: number;
  cameraStatusSummary?: string | null; plcStatusSummary?: string | null; currentPackageHealth?: string | null;
}

export interface StationStatus extends StationTelemetryExtras {
  stationId: string;
  stationName: string;
  lineName: string | null;
  onlineState: StationOnlineState | string;
  state: string;
  runtimeState: StationRuntimeState | string;
  isOnline: boolean;
  isEnabled: boolean;
  lastSeenAtUtc: string | null;
  sessionOutcomeStatistics: NormalizedCanonicalStatistics;
  lastOutcome: string | null;
  lastInspectionStatus: string | null;
  lastExecutionOutcome: string | null;
  lastDecisionOutcome: string | null;
  lastHasJudgmentSignal: boolean | null;
  lastResultAtUtc: string | null;
  averageExecutionTimeMs: number;
  recentResultCount: number;
  machineName?: string | null;
  clientVersion?: string | null;
  areaName?: string | null;
  workcellName?: string | null;
  stationRole?: string | null;
  owner?: string | null;
  remark?: string | null;
  packageId?: string | null;
  packageName?: string | null;
  flowHash?: string | null;
  currentRunId?: string | null;
  lastDiagnosticCode?: string | null;
  lastDiagnosticMessage?: string | null;
}

export interface StationHealthRecord extends StationTelemetryExtras {
  stationId: string;
  sequenceId: number;
  runtimeState: StationRuntimeState | string;
  healthState: StationOnlineState | string | null;
  createdAtUtc: string | null;
  processUptimeSeconds?: number;
  privateMemoryMb?: number;
  currentPackageId?: string | null;
  lastErrorCode?: string | null;
  lastErrorMessage?: string | null;
}

export interface StationResultRecord {
  stationId: string;
  lineName: string | null;
  sequenceId: number;
  messageId: string;
  outcome: string;
  inspectionStatus: string | null;
  executionOutcome: string | null;
  decisionOutcome: string | null;
  hasJudgmentSignal: boolean | null;
  reasonCode: string | null;
  executionTimeMs: number;
  diagnosticCode: string;
  startedAtUtc: string | null;
  completedAtUtc: string | null;
  createdAtUtc: string | null;
  statusLabel: string;
  outcomeCategory: CanonicalOutcomeCategory;
  runId?: string | null;
  imageId?: string | null;
  packageId?: string | null;
  packageName?: string | null;
  packageVersion?: string | null;
  decisionSource?: string | null;
  diagnosticMessage?: string | null;
}

export interface StationLogRecord {
  stationId: string;
  sequenceId: number;
  messageId: string;
  timestampUtc: string | null;
  level: string;
  source: string;
  renderedMessage: string;
  exceptionType?: string | null;
  exceptionMessage?: string | null;
  correlationId?: string | null;
  runId?: string | null;
  packageId?: string | null;
  createdAtUtc?: string | null;
}

export interface StationCommandRecord {
  commandId: string;
  stationId: string;
  commandType: StationCommandType | string;
  payloadJson: string;
  status: StationCommandStatus | string;
  progressPercent: number;
  issuedBy?: string;
  correlationId?: string;
  createdAtUtc: string | null;
  expiresAtUtc?: string | null;
  deliveredAtUtc?: string | null;
  acceptedAtUtc?: string | null;
  startedAtUtc?: string | null;
  completedAtUtc?: string | null;
  resultMessage?: string | null;
  errorCode?: string | null;
}

export interface StationAuditRecord {
  auditId: string;
  userName?: string | null;
  action: string;
  targetStationId?: string | null;
  commandId?: string | null;
  payloadSummary?: string | null;
  createdAtUtc: string | null;
  result?: string | null;
  clientIp?: string | null;
}

export interface StationPackageManifest {
  packageId: string;
  packageName: string;
  packageVersion: string;
  packageKind: StationPackageKind;
  flowHash: string;
  createdBy: string;
  minStationVersion: string;
  sizeBytes: number;
  sha256: string;
  createdAtUtc: string | null;
}

export interface StationAlarmRecord {
  stationId: string;
  alarmId: string;
  severity: StationOnlineState | string;
  code: string;
  message: string;
  isActive: boolean;
  createdAtUtc: string | null;
  updatedAtUtc: string | null;
  source?: string | null;
  recoveryAction?: string | null;
  acknowledgedAtUtc?: string | null;
  acknowledgedBy?: string | null;
}

export interface StationResultGapRecord {
  stationId: string;
  gapId: string;
  droppedFromSequenceId: number;
  droppedThroughSequenceId: number;
  reason: string;
  createdAtUtc: string | null;
  isAcknowledged: boolean;
  acknowledgedAtUtc?: string | null;
  acknowledgedBy?: string | null;
}

export interface StationDetail extends StationStatus {
  recentResults: StationResultRecord[]; recentHealth: StationHealthRecord[];
  recentLogs: StationLogRecord[]; recentCommands: StationCommandRecord[];
}

export interface StationConfirmActionRequest {
  kind: HighRiskStationActionKind; station: StationStatus; isOnline: boolean; targetPackage?: StationPackageManifest | null;
}

const COMMAND_STATUS_RANKS: Readonly<Record<string, number>> = {
  created: 10, '0': 10, delivered: 20, '1': 20, accepted: 30, '2': 30, running: 40, '4': 40,
  rejected: 100, '3': 100, succeeded: 100, '5': 100, failed: 100, '6': 100,
  timedout: 100, '7': 100, cancelled: 100, canceled: 100, '8': 100,
};

export const normalizePackageKind = (raw: unknown): StationPackageKind =>
  typeof raw === 'number'
    ? (raw === 1 ? 'Test' : 'Production')
    : (String(raw ?? '').trim().toLowerCase() === 'test' ? 'Test' : 'Production');

export const getCommandStatusRank = (status: string | number | null | undefined): number =>
  COMMAND_STATUS_RANKS[String(status ?? '').trim().toLowerCase()] ?? 0;

export function shouldReplaceCommand(existing: StationCommandRecord, candidate: StationCommandRecord): boolean {
  const existingRank = getCommandStatusRank(existing.status);
  const candidateRank = getCommandStatusRank(candidate.status);
  if (candidateRank !== existingRank) return candidateRank > existingRank;
  const pickTs = (c: StationCommandRecord) =>
    Date.parse(c.completedAtUtc ?? c.startedAtUtc ?? c.acceptedAtUtc ?? c.deliveredAtUtc ?? c.createdAtUtc ?? '');
  const existingTs = pickTs(existing);
  const candidateTs = pickTs(candidate);
  if (Number.isFinite(existingTs) && Number.isFinite(candidateTs) && candidateTs < existingTs) return false;
  return Number(candidate.progressPercent || 0) >= Number(existing.progressPercent || 0)
    || !Number.isFinite(existingTs) || !Number.isFinite(candidateTs) || candidateTs > existingTs;
}

export function computeStationOnline(
  station: Pick<StationStatus, 'isEnabled' | 'isOnline' | 'lastSeenAtUtc'> | null | undefined,
  nowMs: number,
  offlineThresholdSeconds: number
): boolean {
  if (!station || station.isEnabled === false || station.isOnline === false) return false;
  const lastSeen = station.lastSeenAtUtc ? Date.parse(station.lastSeenAtUtc) : Number.NaN;
  return Number.isFinite(lastSeen) ? nowMs - lastSeen <= Math.max(1, offlineThresholdSeconds) * 1000 : Boolean(station.isOnline);
}

const RUNTIME_STATE_LABELS: Readonly<Record<string, string>> = {
  running: '运行中',
  idle: '空闲',
  paused: '已暂停',
  loadingpackage: '加载包中',
  faulted: '故障',
  stopping: '停止中',
  unknown: '未知',
};

const ONLINE_STATE_LABELS: Readonly<Record<string, string>> = {
  online: '正常',
  warning: '告警',
  degraded: '降级',
  critical: '严重异常',
  offline: '离线',
  unknown: '未知',
};

const COMMAND_TYPE_LABELS: Readonly<Record<string, string>> = {
  ping: '探测连接',
  startruntime: '启动运行',
  stopruntime: '停止运行',
  reloadpackage: '重载运行包',
  deploypackage: '部署运行包',
  rollbackpackage: '回滚运行包',
  applysiteprofile: '下发站点配置',
  collectlogs: '采集诊断日志',
};

const COMMAND_STATUS_LABELS: Readonly<Record<string, string>> = {
  created: '待拉取',
  delivered: '已送达',
  accepted: '已受理',
  rejected: '已拒绝',
  running: '执行中',
  succeeded: '已成功',
  failed: '执行失败',
  timedout: '已超时',
  cancelled: '已取消',
  canceled: '已取消',
};

const AUDIT_ACTION_LABELS: Readonly<Record<string, string>> = {
  ...COMMAND_TYPE_LABELS,
  commandcompleted: '指令执行完成',
  commandtransitionrejected: '指令状态冲突',
  updateidentity: '更新工位信息',
};

export function getStationRuntimeStateLabel(runtimeState: string | null | undefined): string {
  const raw = String(runtimeState ?? '').trim();
  return RUNTIME_STATE_LABELS[raw.toLowerCase()] ?? (raw || '未知');
}

export function getStationOnlineStateLabel(onlineState: string | null | undefined): string {
  const raw = String(onlineState ?? '').trim();
  return ONLINE_STATE_LABELS[raw.toLowerCase()] ?? (raw || '未知');
}

export function getStationCommandTypeLabel(commandType: string | null | undefined): string {
  const raw = String(commandType ?? '').trim();
  return COMMAND_TYPE_LABELS[raw.toLowerCase()] ?? (raw || '未知指令');
}

export function getStationCommandStatusLabel(status: string | null | undefined): string {
  const raw = String(status ?? '').trim();
  return COMMAND_STATUS_LABELS[raw.toLowerCase()] ?? (raw || '未知');
}

export function getStationAuditActionLabel(action: string | null | undefined): string {
  const raw = String(action ?? '').trim();
  return AUDIT_ACTION_LABELS[raw.toLowerCase()] ?? (raw || '操作记录');
}

export function isStationAlert(
  station: Pick<StationStatus, 'runtimeState' | 'onlineState'>,
  isOnline: boolean
): boolean {
  if (!isOnline) return true;
  const runtime = String(station.runtimeState ?? '').trim().toLowerCase();
  const onlineState = String(station.onlineState ?? '').trim().toLowerCase();
  return runtime === 'faulted' || onlineState === 'warning' || onlineState === 'degraded' || onlineState === 'critical';
}

export function getStationCardSeverity(
  station: Pick<StationStatus, 'runtimeState' | 'onlineState'>,
  isOnline: boolean
): StationCardSeverity {
  if (!isOnline) return 'offline';
  const runtime = String(station.runtimeState ?? '').trim().toLowerCase();
  const onlineState = String(station.onlineState ?? '').trim().toLowerCase();
  if (runtime === 'faulted' || onlineState === 'critical') return 'critical';
  if (onlineState === 'warning' || onlineState === 'degraded' || runtime === 'paused' || runtime === 'loadingpackage' || runtime === 'stopping') {
    return 'warning';
  }
  return runtime === 'running' ? 'running' : 'idle';
}

export function getStationAlertHint(
  station: Pick<StationStatus, 'runtimeState' | 'onlineState' | 'diskFreeMb' | 'diskTotalMb' | 'spoolPendingCount' | 'lastDiagnosticCode'>,
  isOnline: boolean
): string | null {
  if (!isOnline) return null;
  const runtime = String(station.runtimeState ?? '').trim().toLowerCase();
  const onlineState = String(station.onlineState ?? '').trim().toLowerCase();
  if (runtime === 'faulted') return station.lastDiagnosticCode ? `运行故障 · ${station.lastDiagnosticCode}` : '运行态故障';
  if (station.diskTotalMb && station.diskTotalMb > 0) {
    const ratio = (station.diskFreeMb ?? 0) / station.diskTotalMb;
    if (ratio < 0.05) return '磁盘空间严重不足（< 5%）';
    if (ratio < 0.1) return '磁盘剩余不足 10%';
  }
  if ((station.spoolPendingCount ?? 0) > 1000) {
    return `待传队列积压 ${station.spoolPendingCount!.toLocaleString()} 条`;
  }
  if (onlineState === 'critical') return station.lastDiagnosticCode ? `严重异常 · ${station.lastDiagnosticCode}` : '健康状态严重异常';
  if (onlineState === 'warning' || onlineState === 'degraded') return station.lastDiagnosticCode ? `状态告警 · ${station.lastDiagnosticCode}` : '健康状态告警';
  return null;
}

export function formatRelativeTime(iso: string | null | undefined, nowMs: number): string {
  const ts = iso ? Date.parse(iso) : Number.NaN;
  if (!Number.isFinite(ts)) return '--';
  const sec = Math.max(0, Math.floor((nowMs - ts) / 1000));
  if (sec < 5) return '刚刚';
  if (sec < 60) return `${sec} 秒前`;
  const min = Math.floor(sec / 60);
  if (min < 60) return `${min} 分钟前`;
  const hour = Math.floor(min / 60);
  return hour < 24 ? `${hour} 小时前` : `${Math.floor(hour / 24)} 天前`;
}

export const buildTestPackageCommandPayload = (
  pkg: Pick<StationPackageManifest, 'packageId' | 'packageName' | 'packageVersion' | 'sha256'>
): string => JSON.stringify({
  packageId: pkg.packageId,
  packageName: pkg.packageName,
  packageVersion: pkg.packageVersion,
  sha256: pkg.sha256,
  downloadUrl: `/api/station-packages/${encodeURIComponent(pkg.packageId)}/download`,
});

export interface StationDiagnosticsDownloadInfo {
  apiPath: string;
  fileName: string;
}

export function extractStationDiagnosticsDownload(
  resultMessage: string | null | undefined
): StationDiagnosticsDownloadInfo | null {
  if (!resultMessage) return null;
  const match = resultMessage.match(/studioDownloadUrl=(\/api\/stations\/[^\s,;]+?\.zip)(?=[\s.,;]|$)/i);
  if (!match?.[1]) return null;
  const fullPath = match[1];
  if (!fullPath.includes('/diagnostics/logs/') || fullPath.includes('..')) return null;
  const apiPath = fullPath.replace(/^\/api/i, '');
  const rawName = fullPath.slice(fullPath.lastIndexOf('/') + 1);
  let fileName = rawName;
  try {
    fileName = decodeURIComponent(rawName);
  } catch {
    fileName = rawName;
  }
  return fileName ? { apiPath, fileName } : null;
}
