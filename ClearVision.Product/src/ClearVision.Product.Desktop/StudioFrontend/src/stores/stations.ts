import { defineStore } from 'pinia';
import { computed, ref } from 'vue';
import { normalizeCanonicalOutcome, normalizeCanonicalStatistics } from '@/engine/features/inspection/canonicalOutcome.mjs';
import { apiClient, ApiError, captureApiSessionSnapshot, describeApiError, isStaleSessionError, type RequestOptions } from '@/lib/apiClient';
import { createSseClient, type SseClientHandle } from '@/lib/sseClient';
import type {
  StationAlarmRecord, StationAuditRecord, StationCommandRecord, StationCommandType, StationDetail,
  StationHealthRecord, StationLogRecord, StationPackageManifest,
  StationResultGapRecord, StationResultRecord, StationStatus, StationStreamStatus, StationSummary,
} from '@/types/stations';
import {
  buildTestPackageCommandPayload, computeStationOnline, normalizePackageKind, shouldReplaceCommand,
} from '@/types/stations';

type RawObj = Record<string, unknown>;
const DEFAULT_OFFLINE_THRESHOLD_SECONDS = 15;
const REFRESH_TICK_MS = 5000;
const MAX_BUFFER_ITEMS = 100;

function toCamel(raw: unknown): RawObj {
  if (!raw || typeof raw !== 'object' || Array.isArray(raw)) return {};
  const out: RawObj = {};
  for (const [key, value] of Object.entries(raw as RawObj)) {
    const camel = key ? key[0]!.toLowerCase() + key.slice(1) : key;
    if (!(camel in out) || key === camel) out[camel] = value;
  }
  return out;
}

const asNum = (v: unknown, fallback = 0): number => (Number.isFinite(Number(v)) ? Number(v) : fallback);
const asStr = (v: unknown, fallback = ''): string => (v === null || v === undefined ? fallback : String(v));
const asOptStr = (v: unknown): string | null => (v === null || v === undefined || v === '' ? null : String(v));

function normalizeSummary(raw: unknown): StationSummary | null {
  if (!raw || typeof raw !== 'object') return null;
  const c = toCamel(raw);
  const threshold = asNum(c.offlineThresholdSeconds, DEFAULT_OFFLINE_THRESHOLD_SECONDS);
  return {
    totalStations: asNum(c.totalStations), onlineStations: asNum(c.onlineStations),
    offlineStations: asNum(c.offlineStations), runningStations: asNum(c.runningStations),
    faultedStations: asNum(c.faultedStations), alertCount: asNum(c.alertCount),
    warningStations: asNum(c.warningStations), criticalStations: asNum(c.criticalStations),
    totalOkCount: asNum(c.totalOkCount), totalNgCount: asNum(c.totalNgCount), totalErrorCount: asNum(c.totalErrorCount),
    outcomeStatistics: normalizeCanonicalStatistics((c.outcomeStatistics as RawObj | undefined) ?? {
      totalCount: c.totalAttemptCount, okCount: c.totalOkCount, ngCount: c.totalNgCount, errorCount: c.totalErrorCount,
    }),
    averageExecutionTimeMs: asNum(c.averageExecutionTimeMs),
    offlineThresholdSeconds: threshold > 0 ? threshold : DEFAULT_OFFLINE_THRESHOLD_SECONDS,
    updatedAtUtc: asOptStr(c.updatedAtUtc),
  };
}

const normalizeHealth = (raw: unknown): StationHealthRecord => {
  const c = toCamel(raw);
  return {
    ...(c as Partial<StationHealthRecord>),
    stationId: asStr(c.stationId), sequenceId: asNum(c.sequenceId),
    runtimeState: asStr(c.runtimeState, 'Unknown'), healthState: asOptStr(c.healthState),
    createdAtUtc: asOptStr(c.createdAtUtc),
  };
};

const normalizeResult = (raw: unknown): StationResultRecord => {
  const c = toCamel(raw);
  const outcome = asStr(c.outcome, 'Error');
  const canonical = normalizeCanonicalOutcome({ ...c, outcome });
  return {
    ...(c as Partial<StationResultRecord>),
    stationId: asStr(c.stationId), lineName: asOptStr(c.lineName), sequenceId: asNum(c.sequenceId),
    messageId: asStr(c.messageId), outcome, inspectionStatus: asOptStr(c.inspectionStatus),
    executionOutcome: asOptStr(c.executionOutcome), decisionOutcome: asOptStr(c.decisionOutcome),
    hasJudgmentSignal: (c.hasJudgmentSignal as boolean | null | undefined) ?? null,
    reasonCode: asOptStr(c.reasonCode), executionTimeMs: asNum(c.executionTimeMs),
    diagnosticCode: asStr(c.diagnosticCode), startedAtUtc: asOptStr(c.startedAtUtc),
    completedAtUtc: asOptStr(c.completedAtUtc), createdAtUtc: asOptStr(c.createdAtUtc),
    statusLabel: canonical.label, outcomeCategory: canonical.category,
  };
};

const normalizeLog = (raw: unknown): StationLogRecord => {
  const c = toCamel(raw);
  return {
    ...(c as Partial<StationLogRecord>),
    stationId: asStr(c.stationId), sequenceId: asNum(c.sequenceId), messageId: asStr(c.messageId),
    timestampUtc: asOptStr(c.timestampUtc), level: asStr(c.level), source: asStr(c.source), renderedMessage: asStr(c.renderedMessage),
  };
};

const normalizeCommand = (raw: unknown, fallbackStationId = ''): StationCommandRecord => {
  const c = toCamel(raw);
  return {
    ...(c as Partial<StationCommandRecord>),
    commandId: asStr(c.commandId), stationId: asStr(c.stationId, fallbackStationId), commandType: asStr(c.commandType),
    payloadJson: asStr(c.payloadJson, '{}'), status: asStr(c.status, 'Created'), progressPercent: asNum(c.progressPercent),
    createdAtUtc: asOptStr(c.createdAtUtc), resultMessage: asOptStr(c.resultMessage ?? c.message), errorCode: asOptStr(c.errorCode),
  };
};

const normalizeAudit = (raw: unknown): StationAuditRecord => {
  const c = toCamel(raw);
  return { ...(c as Partial<StationAuditRecord>), auditId: asStr(c.auditId), action: asStr(c.action), createdAtUtc: asOptStr(c.createdAtUtc) };
};

const normalizePackage = (raw: unknown): StationPackageManifest => {
  const c = toCamel(raw);
  return {
    packageId: asStr(c.packageId), packageName: asStr(c.packageName), packageVersion: asStr(c.packageVersion),
    packageKind: normalizePackageKind(c.packageKind ?? c.kind), flowHash: asStr(c.flowHash),
    createdBy: asStr(c.createdBy, 'Studio'), minStationVersion: asStr(c.minStationVersion, '0.1.0'),
    sizeBytes: asNum(c.sizeBytes), sha256: asStr(c.sha256), createdAtUtc: asOptStr(c.createdAtUtc),
  };
};

const normalizeAlarm = (raw: unknown): StationAlarmRecord => {
  const c = toCamel(raw);
  return {
    stationId: asStr(c.stationId),
    alarmId: asStr(c.alarmId),
    severity: asStr(c.severity, 'Warning'),
    code: asStr(c.code),
    message: asStr(c.message),
    isActive: c.isActive !== false,
    createdAtUtc: asOptStr(c.createdAtUtc),
    updatedAtUtc: asOptStr(c.updatedAtUtc),
    source: asOptStr(c.source),
    recoveryAction: asOptStr(c.recoveryAction),
    acknowledgedAtUtc: asOptStr(c.acknowledgedAtUtc),
    acknowledgedBy: asOptStr(c.acknowledgedBy),
  };
};

const normalizeResultGap = (raw: unknown): StationResultGapRecord => {
  const c = toCamel(raw);
  return {
    stationId: asStr(c.stationId),
    gapId: asStr(c.gapId),
    droppedFromSequenceId: asNum(c.droppedFromSequenceId),
    droppedThroughSequenceId: asNum(c.droppedThroughSequenceId),
    reason: asStr(c.reason, 'spool-trim'),
    createdAtUtc: asOptStr(c.createdAtUtc),
    isAcknowledged: Boolean(c.isAcknowledged),
    acknowledgedAtUtc: asOptStr(c.acknowledgedAtUtc),
    acknowledgedBy: asOptStr(c.acknowledgedBy),
  };
};

const normalizeStation = (raw: unknown): StationStatus => {
  const c = toCamel(raw);
  return {
    ...(c as Partial<StationStatus>),
    stationId: asStr(c.stationId), stationName: asStr(c.stationName), lineName: asOptStr(c.lineName),
    onlineState: asStr(c.onlineState, 'Unknown'), state: asStr(c.state, 'Idle'),
    runtimeState: asStr(c.runtimeState, 'Unknown'), isOnline: Boolean(c.isOnline),
    isEnabled: c.isEnabled !== false, lastSeenAtUtc: asOptStr(c.lastSeenAtUtc),
    sessionOutcomeStatistics: normalizeCanonicalStatistics((c.sessionOutcomeStatistics as RawObj | undefined) ?? {
      okCount: asNum(c.sessionOkCount), ngCount: asNum(c.sessionNgCount), errorCount: asNum(c.sessionErrorCount),
    }),
    lastOutcome: asOptStr(c.lastOutcome), lastInspectionStatus: asOptStr(c.lastInspectionStatus),
    lastExecutionOutcome: asOptStr(c.lastExecutionOutcome), lastDecisionOutcome: asOptStr(c.lastDecisionOutcome),
    lastHasJudgmentSignal: (c.lastHasJudgmentSignal as boolean | null | undefined) ?? null,
    lastResultAtUtc: asOptStr(c.lastResultAtUtc), averageExecutionTimeMs: asNum(c.averageExecutionTimeMs),
    recentResultCount: asNum(c.recentResultCount),
  };
};

const normalizeDetail = (raw: unknown): StationDetail => {
  const c = toCamel(raw);
  return {
    ...normalizeStation(c),
    recentResults: Array.isArray(c.recentResults) ? c.recentResults.map(normalizeResult) : [],
    recentHealth: Array.isArray(c.recentHealth) ? c.recentHealth.map(normalizeHealth) : [],
    recentLogs: Array.isArray(c.recentLogs) ? c.recentLogs.map(normalizeLog) : [],
    recentCommands: Array.isArray(c.recentCommands) ? c.recentCommands.map((item) => normalizeCommand(item)) : [],
  };
};

function dedupeByKey<T>(items: T[], getKey: (item: T) => string): T[] {
  const seen = new Set<string>();
  const out: T[] = [];
  for (const item of items) {
    const key = getKey(item);
    if (!seen.has(key)) { seen.add(key); out.push(item); }
  }
  return out.slice(0, MAX_BUFFER_ITEMS);
}

export const useStationsStore = defineStore('stations', () => {
  const stations = ref<StationStatus[]>([]);
  const summary = ref<StationSummary | null>(null);
  const offlineThresholdSeconds = ref(DEFAULT_OFFLINE_THRESHOLD_SECONDS);
  const nowMs = ref(Date.now());
  const selectedStationId = ref<string | null>(null);
  const selectedDetail = ref<StationDetail | null>(null);
  const selectedHealth = ref<StationHealthRecord[]>([]);
  const selectedResults = ref<StationResultRecord[]>([]);
  const selectedLogs = ref<StationLogRecord[]>([]);
  const selectedCommands = ref<StationCommandRecord[]>([]);
  const selectedAudits = ref<StationAuditRecord[]>([]);
  const selectedAlarms = ref<StationAlarmRecord[]>([]);
  const selectedResultGaps = ref<StationResultGapRecord[]>([]);
  const fleetAlarms = ref<StationAlarmRecord[]>([]);
  const packages = ref<StationPackageManifest[]>([]);
  const loadingFleet = ref(false), loadingDetail = ref(false), loadingPackages = ref(false), commandBusy = ref(false), alarmBusy = ref(false);
  const detailError = ref<string | null>(null);
  const streamStatus = ref<StationStreamStatus>('idle');
  const lastStreamError = ref<string | null>(null), lastEventId = ref<string | null>(null);
  const sensitiveReadEnabled = ref(false);
  let sseClient: SseClientHandle | null = null;
  let refreshTimer: ReturnType<typeof setInterval> | null = null;

  const productionPackages = computed(() => packages.value.filter((pkg) => pkg.packageKind === 'Production'));
  const testPackages = computed(() => packages.value.filter((pkg) => pkg.packageKind === 'Test'));
  const selectedStation = computed<StationStatus | null>(() =>
    selectedStationId.value ? selectedDetail.value ?? stations.value.find((s) => s.stationId === selectedStationId.value) ?? null : null
  );
  const isStationOnline = (station: StationStatus | null | undefined): boolean =>
    computeStationOnline(station, nowMs.value, offlineThresholdSeconds.value);
  const onlineCount = computed(() => stations.value.filter((s) => isStationOnline(s)).length);
  const offlineCount = computed(() => stations.value.length - onlineCount.value);

  function upsertStationStatus(next: StationStatus): void {
    if (!next.stationId) return;
    const idx = stations.value.findIndex((s) => s.stationId === next.stationId);
    if (idx >= 0) stations.value[idx] = next;
    else stations.value.push(next);
    if (selectedDetail.value?.stationId === next.stationId) selectedDetail.value = { ...selectedDetail.value, ...next };
  }

  function mergeSelectedCommand(candidate: StationCommandRecord): void {
    if (!candidate.commandId || candidate.stationId !== selectedStationId.value) return;
    const list = [...selectedCommands.value];
    const idx = list.findIndex((item) => item.commandId === candidate.commandId);
    if (idx >= 0) {
      if (!shouldReplaceCommand(list[idx]!, candidate)) return;
      list[idx] = candidate;
    } else {
      list.unshift(candidate);
    }
    selectedCommands.value = list.slice(0, MAX_BUFFER_ITEMS);
  }

  function applySseEvent(eventName: string, payload: unknown): void {
    const c = toCamel(payload);
    if (eventName === 'initialState') {
      const nextSummary = normalizeSummary(c.summary);
      if (nextSummary) { summary.value = nextSummary; offlineThresholdSeconds.value = nextSummary.offlineThresholdSeconds; }
      if (Array.isArray(c.stations)) stations.value = c.stations.map(normalizeStation).filter((s) => Boolean(s.stationId));
      if (sensitiveReadEnabled.value && Array.isArray(c.recentCommands)) {
        for (const item of c.recentCommands) {
          const w = toCamel(item);
          mergeSelectedCommand(normalizeCommand(w.command ?? w, asStr(w.stationId)));
        }
      }
      nowMs.value = Date.now();
      return;
    }
    if (eventName === 'stationUpserted') { upsertStationStatus(normalizeStation(c)); return; }
    if (eventName === 'summaryUpdated') {
      const nextSummary = normalizeSummary(c);
      if (nextSummary) { summary.value = nextSummary; offlineThresholdSeconds.value = nextSummary.offlineThresholdSeconds; }
      return;
    }
    // 服务端心跳以 SSE 注释行 (:keepalive) 下发；本地 5s 定时器负责推进相对时间。
    if (eventName === 'stationCommandUpdated') {
      if (sensitiveReadEnabled.value) mergeSelectedCommand(normalizeCommand(c.command ?? c, asStr(c.stationId)));
      return;
    }
    if (eventName === 'stationAlarm') {
      const rec = normalizeAlarm(c.alarm ?? c);
      if (rec.alarmId) {
        if (rec.isActive) {
          fleetAlarms.value = dedupeByKey([rec, ...fleetAlarms.value], (a) => `${a.stationId}:${a.alarmId}`);
        } else {
          fleetAlarms.value = fleetAlarms.value.filter((a) => !(a.stationId === rec.stationId && a.alarmId === rec.alarmId));
        }
        if (rec.stationId === selectedStationId.value) {
          selectedAlarms.value = dedupeByKey([rec, ...selectedAlarms.value], (a) => `${a.stationId}:${a.alarmId}`);
        }
      }
      return;
    }
    if (eventName === 'stationLogAdded' && !sensitiveReadEnabled.value) return;
    if (c.station) upsertStationStatus(normalizeStation(c.station));
    if (eventName === 'stationResultAdded' && c.result) {
      const rec = normalizeResult(c.result);
      if (rec.stationId === selectedStationId.value) {
        selectedResults.value = dedupeByKey([rec, ...selectedResults.value], (r) => `${r.stationId}:${r.sequenceId}:${r.messageId}`);
      }
    } else if (eventName === 'stationHealthUpdated' && c.health) {
      const rec = normalizeHealth(c.health);
      if (rec.stationId === selectedStationId.value) {
        selectedHealth.value = dedupeByKey([rec, ...selectedHealth.value], (h) => `${h.stationId}:${h.sequenceId}:${h.createdAtUtc ?? ''}`);
      }
    } else if (eventName === 'stationLogAdded' && c.log) {
      const rec = normalizeLog(c.log);
      if (rec.stationId === selectedStationId.value) {
        selectedLogs.value = dedupeByKey([rec, ...selectedLogs.value], (l) => `${l.stationId}:${l.sequenceId}:${l.messageId}`);
      }
    }
  }

  async function loadFleet(): Promise<void> {
    loadingFleet.value = true;
    try {
      const [stationRows, summaryRaw, alarmsRes] = await Promise.all([
        apiClient.get<RawObj[]>('/stations'),
        apiClient.get<RawObj>('/stations/summary'),
        apiClient.get<RawObj[]>('/stations/alarms?activeOnly=true&take=100').catch(() => []),
      ]);
      stations.value = Array.isArray(stationRows) ? stationRows.map(normalizeStation).filter((s) => Boolean(s.stationId)) : [];
      const nextSummary = normalizeSummary(summaryRaw);
      summary.value = nextSummary;
      if (nextSummary) offlineThresholdSeconds.value = nextSummary.offlineThresholdSeconds;
      fleetAlarms.value = Array.isArray(alarmsRes) ? alarmsRes.map(normalizeAlarm).filter((a) => Boolean(a.alarmId)) : [];
      nowMs.value = Date.now();
    } finally {
      loadingFleet.value = false;
    }
  }

  function clearSelectedBuffers(includeCore: boolean): void {
    detailError.value = null;
    if (includeCore) { selectedDetail.value = null; selectedHealth.value = []; selectedResults.value = []; selectedAlarms.value = []; }
    selectedLogs.value = []; selectedCommands.value = []; selectedAudits.value = []; selectedResultGaps.value = [];
  }

  async function selectStation(stationId: string | null, options: { canReadSensitive?: boolean } = {}): Promise<void> {
    if (!stationId) {
      selectedStationId.value = null;
      clearSelectedBuffers(true);
      loadingDetail.value = false;
      return;
    }
    const switching = selectedStationId.value !== stationId;
    const canReadSensitive = Boolean(options.canReadSensitive);
    selectedStationId.value = stationId;
    sensitiveReadEnabled.value = canReadSensitive;
    if (switching) clearSelectedBuffers(true);
    else if (!canReadSensitive) clearSelectedBuffers(false);

    const encoded = encodeURIComponent(stationId);
    loadingDetail.value = true;
    detailError.value = null;
    try {
      const [detailRes, healthRes, resultsRes, logsRes, commandsRes, auditsRes, alarmsRes, gapsRes] = await Promise.allSettled([
        apiClient.get<RawObj>(`/stations/${encoded}`),
        apiClient.get<RawObj[]>(`/stations/${encoded}/health?take=50`),
        apiClient.get<RawObj[]>(`/stations/${encoded}/results?take=50`),
        canReadSensitive ? apiClient.get<RawObj[]>(`/stations/${encoded}/logs?take=50`) : Promise.resolve(null),
        canReadSensitive ? apiClient.get<RawObj[]>(`/stations/${encoded}/commands?take=50`) : Promise.resolve(null),
        canReadSensitive ? apiClient.get<RawObj[]>(`/stations/audit?stationId=${encoded}&take=50`) : Promise.resolve(null),
        apiClient.get<RawObj[]>(`/stations/${encoded}/alarms?take=50`),
        canReadSensitive ? apiClient.get<RawObj[]>(`/stations/${encoded}/result-gaps?take=50`) : Promise.resolve(null),
      ]);
      if (selectedStationId.value !== stationId) return;
      const settled = [detailRes, healthRes, resultsRes, logsRes, commandsRes, auditsRes, alarmsRes, gapsRes];
      if (settled.some((res) => res.status === 'rejected' && isStaleSessionError(res.reason))) return;

      const failedLabels: string[] = [];
      let detail: StationDetail | null = null;
      if (detailRes.status === 'fulfilled') {
        detail = normalizeDetail(detailRes.value);
        selectedDetail.value = detail;
        upsertStationStatus(detail);
      } else {
        failedLabels.push('基础详情');
      }

      if (healthRes.status === 'fulfilled') {
        selectedHealth.value = Array.isArray(healthRes.value) && healthRes.value.length > 0
          ? healthRes.value.map(normalizeHealth)
          : (detail?.recentHealth ?? selectedHealth.value);
      } else {
        if (detail && selectedHealth.value.length === 0) selectedHealth.value = detail.recentHealth;
        failedLabels.push('健康采样');
      }

      if (resultsRes.status === 'fulfilled') {
        selectedResults.value = Array.isArray(resultsRes.value) && resultsRes.value.length > 0
          ? resultsRes.value.map(normalizeResult)
          : (detail?.recentResults ?? selectedResults.value);
      } else {
        if (detail && selectedResults.value.length === 0) selectedResults.value = detail.recentResults;
        failedLabels.push('检测结果');
      }

      if (alarmsRes.status === 'fulfilled') {
        selectedAlarms.value = Array.isArray(alarmsRes.value) ? alarmsRes.value.map(normalizeAlarm) : [];
      }

      if (canReadSensitive) {
        if (logsRes.status === 'fulfilled') {
          selectedLogs.value = Array.isArray(logsRes.value) ? logsRes.value.map(normalizeLog) : (detail?.recentLogs ?? []);
        } else {
          if (detail && selectedLogs.value.length === 0) selectedLogs.value = detail.recentLogs;
          failedLabels.push('告警日志');
        }
        if (commandsRes.status === 'fulfilled') {
          const incomingCmds = Array.isArray(commandsRes.value)
            ? commandsRes.value.map((item) => normalizeCommand(item, stationId))
            : (detail?.recentCommands ?? []);
          for (const cmd of [...incomingCmds].reverse()) mergeSelectedCommand(cmd);
        } else {
          failedLabels.push('指令回执');
        }
        if (auditsRes.status === 'fulfilled') {
          selectedAudits.value = Array.isArray(auditsRes.value) ? auditsRes.value.map(normalizeAudit) : [];
        } else {
          failedLabels.push('操作审计');
        }
        if (gapsRes.status === 'fulfilled') {
          selectedResultGaps.value = Array.isArray(gapsRes.value) ? gapsRes.value.map(normalizeResultGap) : [];
        }
      }

      if (failedLabels.length > 0) {
        detailError.value = `部分数据暂未加载成功：${failedLabels.join('、')}`;
        if (!detail && detailRes.status === 'rejected') {
          throw detailRes.reason;
        }
      }
    } finally {
      if (selectedStationId.value === stationId) loadingDetail.value = false;
    }
  }

  function stopStream(): void {
    if (sseClient) { sseClient.stop(); sseClient = null; }
    if (refreshTimer !== null) { clearInterval(refreshTimer); refreshTimer = null; }
    streamStatus.value = 'idle';
  }

  function connectEvents(options: { canReadSensitive?: boolean } = {}): void {
    if (options.canReadSensitive !== undefined) sensitiveReadEnabled.value = options.canReadSensitive;
    if (refreshTimer === null) refreshTimer = setInterval(() => { nowMs.value = Date.now(); }, REFRESH_TICK_MS);
    if (sseClient?.isActive()) return;
    sseClient?.stop();
    streamStatus.value = 'connecting';
    lastStreamError.value = null;
    sseClient = createSseClient({
      url: '/stations/events',
      onOpen: () => { streamStatus.value = 'streaming'; lastStreamError.value = null; },
      onEvent: (frame) => { if (frame.eventId) lastEventId.value = frame.eventId; applySseEvent(frame.eventName, frame.payload); },
      onReconnectScheduled: (info) => { streamStatus.value = 'reconnecting'; lastEventId.value = info.lastEventId; },
      onError: (err) => { lastStreamError.value = describeApiError(err, '实时事件流连接异常'); },
      onAuthError: (err) => { streamStatus.value = 'error'; lastStreamError.value = describeApiError(err, '实时事件流鉴权失败'); },
    });
    sseClient.start();
  }

  async function loadPackages(): Promise<StationPackageManifest[]> {
    loadingPackages.value = true;
    try {
      const rows = await apiClient.get<RawObj[]>('/station-packages');
      packages.value = Array.isArray(rows) ? rows.map(normalizePackage).filter((pkg) => Boolean(pkg.packageId)) : [];
      return packages.value;
    } finally {
      loadingPackages.value = false;
    }
  }

  async function createTestPackage(requestOptions?: RequestOptions): Promise<StationPackageManifest> {
    const created = normalizePackage(await apiClient.post<RawObj>('/station-packages/test', {}, requestOptions));
    packages.value = [created, ...packages.value.filter((p) => p.packageId !== created.packageId)];
    return created;
  }

  async function sendCommand(
    stationId: string, commandType: StationCommandType, payload: string | Record<string, unknown> = {},
    expiresInSeconds?: number, requestOptions?: RequestOptions
  ): Promise<StationCommandRecord> {
    commandBusy.value = true;
    try {
      const body: Record<string, unknown> = { commandType, payloadJson: typeof payload === 'string' ? payload : JSON.stringify(payload ?? {}) };
      if (expiresInSeconds !== undefined) body.expiresInSeconds = expiresInSeconds;
      const command = normalizeCommand(await apiClient.post<RawObj>(`/stations/${encodeURIComponent(stationId)}/commands`, body, requestOptions), stationId);
      mergeSelectedCommand(command);
      return command;
    } finally { commandBusy.value = false; }
  }

  async function deployProductionPackage(stationId: string, pkgOrId: StationPackageManifest | string): Promise<StationCommandRecord> {
    const packageId = typeof pkgOrId === 'string' ? pkgOrId.trim() : pkgOrId.packageId.trim();
    const matched = typeof pkgOrId === 'string' ? packages.value.find((p) => p.packageId === packageId) : pkgOrId;
    if (matched && matched.packageKind !== 'Production') {
      throw new ApiError('测试包不能通过正式部署入口下发，请使用“下发测试包”。', { status: 400, code: 'ProductionPackageRequired' });
    }
    commandBusy.value = true;
    try {
      const command = normalizeCommand(await apiClient.post<RawObj>(`/stations/${encodeURIComponent(stationId)}/deploy-package`, { packageId }), stationId);
      mergeSelectedCommand(command);
      return command;
    } finally { commandBusy.value = false; }
  }

  const deployTestPackage = (stationId: string, pkg: StationPackageManifest, requestOptions?: RequestOptions) =>
    sendCommand(stationId, 'DeployPackage', buildTestPackageCommandPayload(pkg), 1800, requestOptions);

  async function createAndDeployTestPackage(stationId: string): Promise<{ pkg: StationPackageManifest; command: StationCommandRecord }> {
    const stepOpts = captureApiSessionSnapshot();
    commandBusy.value = true;
    try {
      const pkg = await createTestPackage(stepOpts);
      const command = await deployTestPackage(stationId, pkg, stepOpts);
      return { pkg, command };
    } finally { commandBusy.value = false; }
  }

  async function rollbackStation(stationId: string): Promise<StationCommandRecord> {
    commandBusy.value = true;
    try {
      const command = normalizeCommand(
        await apiClient.post<RawObj>(`/stations/${encodeURIComponent(stationId)}/rollback`, {}),
        stationId
      );
      mergeSelectedCommand(command);
      return command;
    } finally { commandBusy.value = false; }
  }

  async function ackAlarm(stationId: string, alarmId: string, note?: string): Promise<StationAlarmRecord> {
    alarmBusy.value = true;
    try {
      const updated = normalizeAlarm(
        await apiClient.post<RawObj>(`/stations/${encodeURIComponent(stationId)}/alarms/${encodeURIComponent(alarmId)}/ack`, { note: note ?? null })
      );
      selectedAlarms.value = selectedAlarms.value.map((a) => (a.alarmId === alarmId && a.stationId === stationId ? updated : a));
      fleetAlarms.value = fleetAlarms.value.filter((a) => !(a.alarmId === alarmId && a.stationId === stationId && !updated.isActive));
      return updated;
    } finally { alarmBusy.value = false; }
  }

  async function ackResultGap(stationId: string, gapId: string, note?: string): Promise<StationResultGapRecord> {
    alarmBusy.value = true;
    try {
      const updated = normalizeResultGap(
        await apiClient.post<RawObj>(`/stations/${encodeURIComponent(stationId)}/result-gaps/${encodeURIComponent(gapId)}/ack`, { note: note ?? null })
      );
      selectedResultGaps.value = selectedResultGaps.value.map((g) => (g.gapId === gapId && g.stationId === stationId ? updated : g));
      return updated;
    } finally { alarmBusy.value = false; }
  }

  function reset(): void {
    stopStream();
    stations.value = []; summary.value = null; offlineThresholdSeconds.value = DEFAULT_OFFLINE_THRESHOLD_SECONDS;
    nowMs.value = Date.now(); selectedStationId.value = null; clearSelectedBuffers(true); fleetAlarms.value = []; packages.value = [];
    loadingFleet.value = false; loadingDetail.value = false; loadingPackages.value = false;
    commandBusy.value = false; alarmBusy.value = false; lastStreamError.value = null; lastEventId.value = null; sensitiveReadEnabled.value = false;
  }

  return {
    stations, summary, offlineThresholdSeconds, nowMs,
    selectedStationId, selectedDetail, selectedHealth, selectedResults, selectedLogs, selectedCommands, selectedAudits,
    selectedAlarms, selectedResultGaps, fleetAlarms,
    packages, productionPackages, testPackages, selectedStation, onlineCount, offlineCount,
    loadingFleet, loadingDetail, loadingPackages, commandBusy, alarmBusy, detailError, streamStatus, lastStreamError, lastEventId, sensitiveReadEnabled,
    isStationOnline, loadFleet, selectStation, connectEvents, stopStream,
    loadPackages, createTestPackage, sendCommand, deployProductionPackage, deployTestPackage, createAndDeployTestPackage,
    rollbackStation, ackAlarm, ackResultGap, reset,
  };
});
