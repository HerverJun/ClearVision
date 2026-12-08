import type {
  CanonicalOutcomeCategory,
  NormalizedCanonicalStatistics,
} from '@/engine/features/inspection/canonicalOutcome.mjs';

export type StationOnlineState = 'Unknown' | 'Online' | 'Warning' | 'Degraded' | 'Critical' | 'Offline';
export type StationRuntimeState = 'Unknown' | 'Idle' | 'Running' | 'Paused' | 'LoadingPackage' | 'Faulted' | 'Stopping';
export type StationCommandType =
  | 'Ping' | 'StartRuntime' | 'StopRuntime' | 'ReloadPackage'
  | 'DeployPackage' | 'ApplySiteProfile' | 'CollectLogs';
export type StationCommandStatus =
  | 'Created' | 'Delivered' | 'Accepted' | 'Rejected'
  | 'Running' | 'Succeeded' | 'Failed' | 'TimedOut' | 'Cancelled';
export type StationPackageKind = 'Production' | 'Test';
export type StationStreamStatus = 'idle' | 'connecting' | 'streaming' | 'reconnecting' | 'error';
export type StationFleetFilter = 'all' | 'online' | 'offline';
export type HighRiskStationActionKind = 'StopRuntime' | 'DeployProduction' | 'DeployTest' | 'CreateAndDeployTest';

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
  if (!station || station.isEnabled === false) return false;
  const lastSeen = station.lastSeenAtUtc ? Date.parse(station.lastSeenAtUtc) : Number.NaN;
  return Number.isFinite(lastSeen) ? nowMs - lastSeen <= Math.max(1, offlineThresholdSeconds) * 1000 : Boolean(station.isOnline);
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
