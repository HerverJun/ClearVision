import { defineStore } from 'pinia';
import { computed, ref } from 'vue';
import { apiClient, ApiError, isPersistenceConflictError, isStaleSessionError } from '@/lib/apiClient';
import {
  cloneCommunicationProfiles,
  createDefaultPlcBinding,
  createDefaultPlcProfile,
  createDefaultSerialProfile,
  createDefaultTcpProfile,
  isLoopbackHost,
  normalizeCommunicationProfiles,
  normalizeSerialPortDiscoveryList,
  type CommunicationProfilesPayload,
  type CommunicationProfilesResponse,
  type PlcConnectionTestResult,
  type PlcExecutionResourceProfile,
  type SerialExecutionResourceProfile,
  type SerialPortDiscoveryItem,
  type SerialPortTestResult,
  type TcpClearFramesResponse,
  type TcpCommunicationProfile,
  type TcpFrameLogEntry,
  type TcpFramesResponse,
  type TcpOperationResponse,
  type TcpProfileStatus,
  type TcpSendRequest,
  type TcpSendResponse,
} from '@/types/communicationProfiles';
import { createVirtualPlcLabPresets, createVirtualTcpLabPreset } from '@/lib/virtualLabPresets';

const enc = (id: string): string => encodeURIComponent(id);

function emptyPayload(): CommunicationProfilesPayload {
  return { plcProfiles: [], tcpProfiles: [], serialProfiles: [] };
}

function pickKeys<T>(record: Record<string, T>, validIds: Set<string>): Record<string, T> {
  const next: Record<string, T> = {};
  for (const id of validIds) {
    if (id in record) next[id] = record[id]!;
  }
  return next;
}

function extractErrorStatus(error: unknown): TcpProfileStatus | null {
  if (!(error instanceof ApiError) || !error.payload) return null;
  const candidate = error.payload.status;
  return candidate && typeof candidate === 'object' ? (candidate as TcpProfileStatus) : null;
}

function unwrapTcpStatus(raw: unknown): TcpProfileStatus | null {
  if (!raw || typeof raw !== 'object') return null;
  const obj = raw as Record<string, unknown>;
  if (obj.status && typeof obj.status === 'object') {
    return obj.status as TcpProfileStatus;
  }
  if ('profileId' in obj || 'isConnected' in obj || 'isListening' in obj) {
    return obj as unknown as TcpProfileStatus;
  }
  return null;
}

export const useCommunicationProfilesStore = defineStore('communicationProfiles', () => {
  const draft = ref<CommunicationProfilesPayload>(emptyPayload());
  const saved = ref<CommunicationProfilesPayload>(emptyPayload());
  const revision = ref<number | null>(null);
  const loaded = ref(false);
  const loading = ref(false);
  const saving = ref(false);
  const dirty = ref(false);
  const conflictRevision = ref<number | null>(null);

  const testingPlcId = ref<string | null>(null);
  const plcTestResultById = ref<Record<string, PlcConnectionTestResult>>({});
  const availableSerialPorts = ref<SerialPortDiscoveryItem[]>([]);
  const loadingSerialPorts = ref(false);
  const testingSerialId = ref<string | null>(null);
  const serialTestResultById = ref<Record<string, SerialPortTestResult>>({});

  const selectedTcpId = ref<string | null>(null);
  const tcpOperating = ref(false);
  const tcpSending = ref(false);
  const tcpStatusById = ref<Record<string, TcpProfileStatus | null>>({});
  const tcpFramesById = ref<Record<string, TcpFrameLogEntry[]>>({});
  const tcpLastResponseById = ref<Record<string, string>>({});
  const tcpPolling = ref(false);
  const tcpPollingIntervalMs = ref(2000);

  let pollTimer: ReturnType<typeof setInterval> | null = null;
  let pollingTcpId: string | null = null;
  let pollInFlight = false;

  const selectedTcpProfile = computed<TcpCommunicationProfile | null>(() => {
    const list = draft.value.tcpProfiles;
    if (!list.length) return null;
    if (selectedTcpId.value !== null) {
      const matched = list.find((item) => item.id === selectedTcpId.value);
      if (matched) return matched;
    }
    return list[0] ?? null;
  });

  function hasTcpProfile(id: string): boolean {
    return draft.value.tcpProfiles.some((item) => item.id === id);
  }

  function syncDirty(): void {
    dirty.value = JSON.stringify(draft.value) !== JSON.stringify(saved.value);
  }

  function stopTcpPolling(): void {
    if (pollTimer !== null) {
      clearInterval(pollTimer);
      pollTimer = null;
    }
    pollingTcpId = null;
    tcpPolling.value = false;
    pollInFlight = false;
  }

  function pruneTcpRuntimeEntries(): void {
    const validIds = new Set(draft.value.tcpProfiles.map((item) => item.id));
    tcpStatusById.value = pickKeys(tcpStatusById.value, validIds);
    tcpFramesById.value = pickKeys(tcpFramesById.value, validIds);
    tcpLastResponseById.value = pickKeys(tcpLastResponseById.value, validIds);
    if (pollingTcpId && !validIds.has(pollingTcpId)) {
      stopTcpPolling();
    }
  }

  function applySaved(payload: CommunicationProfilesPayload, nextRevision: number | null): void {
    draft.value = cloneCommunicationProfiles(payload);
    saved.value = cloneCommunicationProfiles(payload);
    revision.value = nextRevision;
    loaded.value = true;
    dirty.value = false;
    conflictRevision.value = null;

    const tcpIds = new Set(draft.value.tcpProfiles.map((item) => item.id));
    if (!selectedTcpId.value || !tcpIds.has(selectedTcpId.value)) {
      stopTcpPolling();
      selectedTcpId.value = draft.value.tcpProfiles[0]?.id ?? null;
    }
    pruneTcpRuntimeEntries();
    const plcIds = new Set(draft.value.plcProfiles.map((item) => item.id));
    plcTestResultById.value = pickKeys(plcTestResultById.value, plcIds);
  }

  function isPlcProfileSavedUnchanged(profile: PlcExecutionResourceProfile): boolean {
    if (!profile.id) return false;
    const savedProfile = saved.value.plcProfiles.find((item) => item.id === profile.id);
    return Boolean(savedProfile && JSON.stringify(savedProfile) === JSON.stringify(profile));
  }

  function isTcpProfileSavedUnchanged(profile: TcpCommunicationProfile): boolean {
    if (!profile.id) return false;
    const savedProfile = saved.value.tcpProfiles.find((item) => item.id === profile.id);
    return Boolean(savedProfile && JSON.stringify(savedProfile) === JSON.stringify(profile));
  }

  async function load(): Promise<CommunicationProfilesPayload> {
    loading.value = true;
    try {
      const response = await apiClient.get<CommunicationProfilesResponse>('/communication/profiles');
      const normalized = normalizeCommunicationProfiles(response);
      const nextRev = typeof response?.revision === 'number' ? response.revision : null;
      applySaved(normalized, nextRev);
      return normalized;
    } finally {
      loading.value = false;
    }
  }

  async function save(): Promise<{ message: string; noOp: boolean; revision: number | null }> {
    if (revision.value === null) {
      throw new ApiError('尚未获取当前配置版本号，请先刷新配置。', {
        status: 422,
        code: 'APP_CONFIG_EXPECTED_REVISION_REQUIRED',
      });
    }

    saving.value = true;
    try {
      const response = await apiClient.put<CommunicationProfilesResponse>('/communication/profiles', {
        expectedRevision: revision.value,
        plcProfiles: draft.value.plcProfiles,
        tcpProfiles: draft.value.tcpProfiles,
        serialProfiles: draft.value.serialProfiles,
      });
      const normalized = normalizeCommunicationProfiles({
        plcProfiles: response?.plcProfiles ?? draft.value.plcProfiles,
        tcpProfiles: response?.tcpProfiles ?? draft.value.tcpProfiles,
        serialProfiles: response?.serialProfiles ?? draft.value.serialProfiles,
      });
      const nextRev = typeof response?.revision === 'number' ? response.revision : revision.value;
      applySaved(normalized, nextRev);
      return {
        message: response?.message || '设备通讯配置已保存。',
        noOp: Boolean(response?.noOp),
        revision: nextRev,
      };
    } catch (err) {
      if (err instanceof ApiError && isPersistenceConflictError(err)) {
        const actualRev = err.payload?.actualRevision;
        conflictRevision.value = typeof actualRev === 'number' ? actualRev : null;
      }
      throw err;
    } finally {
      saving.value = false;
    }
  }

  async function testPlcConnection(
    profileId: string,
    draftProfile?: PlcExecutionResourceProfile
  ): Promise<PlcConnectionTestResult> {
    const key = profileId || draftProfile?.id || '__draft__';
    testingPlcId.value = key;
    try {
      const targetProfile =
        draftProfile ?? draft.value.plcProfiles.find((item) => item.id === profileId);
      const useStatelessDraft =
        !profileId || !saved.value.plcProfiles.some((item) => item.id === profileId) || (targetProfile && !isPlcProfileSavedUnchanged(targetProfile));

      const result = useStatelessDraft && targetProfile
        ? await apiClient.post<PlcConnectionTestResult>('/communication/plc/test-draft', targetProfile)
        : await apiClient.post<PlcConnectionTestResult>(
            `/communication/plc/${enc(profileId)}/test`,
            targetProfile ?? {}
          );
      plcTestResultById.value = { ...plcTestResultById.value, [key]: result };
      return result;
    } finally {
      if (testingPlcId.value === key) {
        testingPlcId.value = null;
      }
    }
  }

  async function fetchSerialPorts(): Promise<SerialPortDiscoveryItem[]> {
    loadingSerialPorts.value = true;
    try {
      const res = await apiClient.get<{ ports?: unknown }>('/communication/serial/ports');
      availableSerialPorts.value = normalizeSerialPortDiscoveryList(res?.ports);
      return availableSerialPorts.value;
    } catch (err) {
      if (isStaleSessionError(err)) throw err;
      return availableSerialPorts.value;
    } finally {
      loadingSerialPorts.value = false;
    }
  }

  async function testSerialDraft(profile: SerialExecutionResourceProfile): Promise<SerialPortTestResult> {
    const key = profile.id || profile.portName || '__serial_draft__';
    testingSerialId.value = key;
    try {
      const result = await apiClient.post<SerialPortTestResult>('/communication/serial/test-draft', profile);
      serialTestResultById.value = { ...serialTestResultById.value, [key]: result };
      return result;
    } finally {
      if (testingSerialId.value === key) {
        testingSerialId.value = null;
      }
    }
  }

  // ─── PLC CRUD ──────────────────────────────────────────────────
  function addPlcProfile(): void {
    draft.value.plcProfiles.push(createDefaultPlcProfile(draft.value.plcProfiles.length));
    syncDirty();
  }

  function addVirtualPlcPresets(): number {
    const existingIds = new Set(draft.value.plcProfiles.map((p) => p.id.trim().toLowerCase()));
    const toAdd = createVirtualPlcLabPresets().filter((preset) => !existingIds.has(preset.id.toLowerCase()));
    if (toAdd.length === 0) return 0;
    draft.value.plcProfiles.push(...toAdd);
    syncDirty();
    return toAdd.length;
  }

  function removePlcProfile(index: number): void {
    const removed = draft.value.plcProfiles[index];
    draft.value.plcProfiles.splice(index, 1);
    if (removed?.id && removed.id in plcTestResultById.value) {
      const next = { ...plcTestResultById.value };
      delete next[removed.id];
      plcTestResultById.value = next;
    }
    syncDirty();
  }

  function addPlcBinding(profileIndex: number): void {
    const profile = draft.value.plcProfiles[profileIndex];
    if (!profile) return;
    profile.bindings.push(createDefaultPlcBinding(profile.protocol));
    syncDirty();
  }

  function removePlcBinding(profileIndex: number, bindingIndex: number): void {
    const profile = draft.value.plcProfiles[profileIndex];
    if (!profile) return;
    profile.bindings.splice(bindingIndex, 1);
    syncDirty();
  }

  // ─── TCP CRUD ──────────────────────────────────────────────────
  function selectTcpProfile(id: string | null): void {
    if (selectedTcpId.value !== id) stopTcpPolling();
    selectedTcpId.value = id;
  }

  function addTcpProfile(): TcpCommunicationProfile {
    const next = createDefaultTcpProfile(draft.value.tcpProfiles.length);
    draft.value.tcpProfiles = [...draft.value.tcpProfiles, next];
    stopTcpPolling();
    selectedTcpId.value = next.id;
    syncDirty();
    return next;
  }

  function addVirtualTcpPreset(): TcpCommunicationProfile | null {
    const preset = createVirtualTcpLabPreset();
    const exists = draft.value.tcpProfiles.some((item) => item.id.trim().toLowerCase() === preset.id.toLowerCase());
    if (exists) return null;
    draft.value.tcpProfiles = [...draft.value.tcpProfiles, preset];
    stopTcpPolling();
    selectedTcpId.value = preset.id;
    syncDirty();
    return preset;
  }

  function updateTcpProfile(id: string, patch: Partial<TcpCommunicationProfile>): void {
    const idx = draft.value.tcpProfiles.findIndex((item) => item.id === id);
    if (idx < 0) return;
    const prev = draft.value.tcpProfiles[idx]!;
    const updated = { ...prev, ...patch };
    const effectiveHost = updated.mode === 'Server' ? updated.localHost : updated.remoteHost;
    if (updated.allowSandboxLiveTest && !isLoopbackHost(effectiveHost)) {
      updated.allowSandboxLiveTest = false;
    }
    const nextList = [...draft.value.tcpProfiles];
    nextList[idx] = updated;
    draft.value.tcpProfiles = nextList;
    if (patch.id !== undefined && patch.id !== id) {
      if (selectedTcpId.value === id) selectedTcpId.value = patch.id;
      if (pollingTcpId === id) stopTcpPolling();
      pruneTcpRuntimeEntries();
    }
    syncDirty();
  }

  function removeTcpProfile(id: string): void {
    const nextList = draft.value.tcpProfiles.filter((item) => item.id !== id);
    if (nextList.length === draft.value.tcpProfiles.length) return;
    if (pollingTcpId === id || selectedTcpId.value === id) stopTcpPolling();
    draft.value.tcpProfiles = nextList;
    pruneTcpRuntimeEntries();
    if (selectedTcpId.value === id) {
      selectedTcpId.value = nextList[0]?.id ?? null;
    }
    syncDirty();
  }

  // ─── Serial CRUD ───────────────────────────────────────────────
  function addSerialProfile(): void {
    draft.value.serialProfiles.push(createDefaultSerialProfile(draft.value.serialProfiles.length));
    syncDirty();
  }

  function removeSerialProfile(index: number): void {
    draft.value.serialProfiles.splice(index, 1);
    syncDirty();
  }

  // ─── TCP Online Runtime Operations ─────────────────────────────
  async function fetchTcpStatus(id: string): Promise<TcpProfileStatus | null> {
    const res = await apiClient.get<unknown>(`/communication/tcp/${enc(id)}/status`);
    const nextStatus = unwrapTcpStatus(res);
    if (!hasTcpProfile(id)) return null;
    tcpStatusById.value = { ...tcpStatusById.value, [id]: nextStatus };
    return nextStatus;
  }

  async function fetchTcpFrames(id: string): Promise<TcpFrameLogEntry[]> {
    const res = await apiClient.get<TcpFramesResponse>(`/communication/tcp/${enc(id)}/frames`);
    const nextFrames = Array.isArray(res?.frames) ? res.frames : [];
    if (!hasTcpProfile(id)) return [];
    tcpFramesById.value = { ...tcpFramesById.value, [id]: nextFrames };
    return nextFrames;
  }

  async function refreshTcpRuntime(id: string): Promise<void> {
    if (!hasTcpProfile(id)) return;
    await Promise.all([fetchTcpStatus(id), fetchTcpFrames(id)]);
  }

  async function runTcpAction(
    id: string,
    suffix: 'connect' | 'disconnect' | 'server/start' | 'server/stop'
  ): Promise<TcpOperationResponse> {
    tcpOperating.value = true;
    try {
      const res = await apiClient.post<TcpOperationResponse>(`/communication/tcp/${enc(id)}/${suffix}`, {});
      if (hasTcpProfile(id) && res?.status !== undefined) {
        tcpStatusById.value = { ...tcpStatusById.value, [id]: res.status };
      }
      return res;
    } catch (error) {
      const errStatus = extractErrorStatus(error);
      if (hasTcpProfile(id) && errStatus) {
        tcpStatusById.value = { ...tcpStatusById.value, [id]: errStatus };
      }
      throw error;
    } finally {
      tcpOperating.value = false;
    }
  }

  const connectTcp = (id: string) => runTcpAction(id, 'connect');
  const disconnectTcp = (id: string) => runTcpAction(id, 'disconnect');
  const startTcpServer = (id: string) => runTcpAction(id, 'server/start');
  const stopTcpServer = (id: string) => runTcpAction(id, 'server/stop');

  async function sendTcp(id: string, request: TcpSendRequest): Promise<TcpSendResponse> {
    tcpSending.value = true;
    try {
      const body: TcpSendRequest = {
        payload: request.payload,
        isHex: Boolean(request.isHex),
        waitResponse: request.waitResponse !== false,
      };
      const res = await apiClient.post<TcpSendResponse>(`/communication/tcp/${enc(id)}/send`, body);
      if (hasTcpProfile(id)) {
        if (res?.status !== undefined) {
          tcpStatusById.value = { ...tcpStatusById.value, [id]: res.status };
        }
        tcpLastResponseById.value = { ...tcpLastResponseById.value, [id]: res?.response ?? '' };
      }
      return res;
    } catch (error) {
      const errStatus = extractErrorStatus(error);
      if (hasTcpProfile(id) && errStatus) {
        tcpStatusById.value = { ...tcpStatusById.value, [id]: errStatus };
      }
      throw error;
    } finally {
      tcpSending.value = false;
    }
  }

  async function clearTcpFrames(id: string): Promise<TcpClearFramesResponse> {
    const res = await apiClient.post<TcpClearFramesResponse>(`/communication/tcp/${enc(id)}/frames/clear`, {});
    if (hasTcpProfile(id)) {
      tcpFramesById.value = { ...tcpFramesById.value, [id]: [] };
    }
    return res;
  }

  function startTcpPolling(id: string, intervalMs = 2000): void {
    stopTcpPolling();
    if (!id || !hasTcpProfile(id)) return;
    const safeInterval = Math.max(200, Math.floor(intervalMs));
    pollingTcpId = id;
    tcpPollingIntervalMs.value = safeInterval;
    tcpPolling.value = true;

    pollTimer = setInterval(() => {
      if (pollInFlight || pollingTcpId !== id || !hasTcpProfile(id)) {
        if (!hasTcpProfile(id)) stopTcpPolling();
        return;
      }
      pollInFlight = true;
      void refreshTcpRuntime(id)
        .catch((error) => {
          if (
            isStaleSessionError(error) ||
            (error instanceof ApiError && (error.status === 401 || error.status === 403))
          ) {
            stopTcpPolling();
          }
        })
        .finally(() => {
          pollInFlight = false;
        });
    }, safeInterval);
  }

  function markChanged(): void {
    syncDirty();
  }

  function discardChanges(): void {
    draft.value = cloneCommunicationProfiles(saved.value);
    dirty.value = false;
    conflictRevision.value = null;
    if (!selectedTcpId.value || !hasTcpProfile(selectedTcpId.value)) {
      stopTcpPolling();
      selectedTcpId.value = draft.value.tcpProfiles[0]?.id ?? null;
    }
    pruneTcpRuntimeEntries();
  }

  function reset(): void {
    stopTcpPolling();
    draft.value = emptyPayload();
    saved.value = emptyPayload();
    revision.value = null;
    loaded.value = false;
    loading.value = false;
    saving.value = false;
    dirty.value = false;
    conflictRevision.value = null;
    testingPlcId.value = null;
    plcTestResultById.value = {};
    availableSerialPorts.value = [];
    loadingSerialPorts.value = false;
    testingSerialId.value = null;
    serialTestResultById.value = {};
    selectedTcpId.value = null;
    tcpOperating.value = false;
    tcpSending.value = false;
    tcpStatusById.value = {};
    tcpFramesById.value = {};
    tcpLastResponseById.value = {};
  }

  return {
    draft,
    saved,
    revision,
    loaded,
    loading,
    saving,
    dirty,
    conflictRevision,
    testingPlcId,
    plcTestResultById,
    availableSerialPorts,
    loadingSerialPorts,
    testingSerialId,
    serialTestResultById,
    selectedTcpId,
    selectedTcpProfile,
    tcpOperating,
    tcpSending,
    tcpStatusById,
    tcpFramesById,
    tcpLastResponseById,
    tcpPolling,
    tcpPollingIntervalMs,
    load,
    save,
    testPlcConnection,
    fetchSerialPorts,
    testSerialDraft,
    isPlcProfileSavedUnchanged,
    isTcpProfileSavedUnchanged,
    addPlcProfile,
    addVirtualPlcPresets,
    removePlcProfile,
    addPlcBinding,
    removePlcBinding,
    selectTcpProfile,
    addTcpProfile,
    addVirtualTcpPreset,
    updateTcpProfile,
    removeTcpProfile,
    addSerialProfile,
    removeSerialProfile,
    fetchTcpStatus,
    fetchTcpFrames,
    refreshTcpRuntime,
    connectTcp,
    disconnectTcp,
    startTcpServer,
    stopTcpServer,
    sendTcp,
    clearTcpFrames,
    startTcpPolling,
    stopTcpPolling,
    markChanged,
    discardChanges,
    reset,
  };
});
