import { defineStore } from 'pinia';
import { computed, ref } from 'vue';
import { apiClient, ApiError, isStaleSessionError } from '@/lib/apiClient';
import {
  createDefaultTcpProfile,
  normalizeTcpProfile,
  type TcpClearFramesResponse,
  type TcpCommunicationProfile,
  type TcpFrameLogEntry,
  type TcpFramesResponse,
  type TcpOperationResponse,
  type TcpProfilesResponse,
  type TcpProfilesSaveResponse,
  type TcpProfileStatus,
  type TcpSendRequest,
  type TcpSendResponse,
  type TcpStatusResponse,
} from '@/types/tcp';

function extractErrorStatus(error: unknown): TcpProfileStatus | null {
  if (!(error instanceof ApiError) || !error.payload) return null;
  const candidate = error.payload.status;
  return candidate && typeof candidate === 'object' ? (candidate as TcpProfileStatus) : null;
}

const enc = (id: string): string => encodeURIComponent(id);

function pickKeys<T>(record: Record<string, T>, validIds: Set<string>): Record<string, T> {
  const next: Record<string, T> = {};
  for (const id of validIds) {
    if (id in record) next[id] = record[id]!;
  }
  return next;
}

export const useTcpStore = defineStore('tcp', () => {
  const profiles = ref<TcpCommunicationProfile[]>([]);
  const revision = ref<number | null>(null);
  const selectedProfileId = ref<string | null>(null);
  const loaded = ref(false);
  const loading = ref(false);
  const saving = ref(false);
  const dirty = ref(false);
  const operating = ref(false);
  const sending = ref(false);
  const statusById = ref<Record<string, TcpProfileStatus | null>>({});
  const framesById = ref<Record<string, TcpFrameLogEntry[]>>({});
  const lastResponseById = ref<Record<string, string>>({});
  const polling = ref(false);
  const pollingIntervalMs = ref(2000);

  let pollTimer: ReturnType<typeof setInterval> | null = null;
  let pollingProfileId: string | null = null;
  let pollInFlight = false;

  const selectedProfile = computed<TcpCommunicationProfile | null>(() => {
    if (!profiles.value.length) return null;
    if (selectedProfileId.value) {
      const matched = profiles.value.find((item) => item.id === selectedProfileId.value);
      if (matched) return matched;
    }
    return profiles.value[0] ?? null;
  });

  const selectedStatus = computed<TcpProfileStatus | null>(() => {
    const id = selectedProfile.value?.id;
    return id ? (statusById.value[id] ?? null) : null;
  });

  const selectedFrames = computed<TcpFrameLogEntry[]>(() => {
    const id = selectedProfile.value?.id;
    return id ? (framesById.value[id] ?? []) : [];
  });

  const selectedLastResponse = computed<string>(() => {
    const id = selectedProfile.value?.id;
    return id ? (lastResponseById.value[id] ?? '') : '';
  });

  function stopPolling(): void {
    if (pollTimer !== null) {
      clearInterval(pollTimer);
      pollTimer = null;
    }
    pollingProfileId = null;
    polling.value = false;
    pollInFlight = false;
  }

  function pruneRuntimeEntries(validIds: Set<string>): void {
    statusById.value = pickKeys(statusById.value, validIds);
    framesById.value = pickKeys(framesById.value, validIds);
    lastResponseById.value = pickKeys(lastResponseById.value, validIds);
  }

  function applyProfilesSnapshot(
    rawProfiles: TcpCommunicationProfile[],
    nextRevision?: number
  ): TcpCommunicationProfile[] {
    const nextList = rawProfiles.map((item) => normalizeTcpProfile(item));
    profiles.value = nextList;
    if (typeof nextRevision === 'number' && Number.isFinite(nextRevision)) {
      revision.value = nextRevision;
    }
    if (!selectedProfileId.value || !nextList.some((item) => item.id === selectedProfileId.value)) {
      stopPolling();
      selectedProfileId.value = nextList[0]?.id ?? null;
    }
    pruneRuntimeEntries(new Set(nextList.map((item) => item.id)));
    loaded.value = true;
    dirty.value = false;
    return nextList;
  }

  function selectProfile(id: string | null): void {
    if (selectedProfileId.value !== id) stopPolling();
    selectedProfileId.value = id;
  }

  function addProfile(): TcpCommunicationProfile {
    const next = createDefaultTcpProfile(profiles.value.length);
    profiles.value = [...profiles.value, next];
    stopPolling();
    selectedProfileId.value = next.id;
    dirty.value = true;
    return next;
  }

  function updateProfile(id: string, patch: Partial<TcpCommunicationProfile>): void {
    const idx = profiles.value.findIndex((item) => item.id === id);
    if (idx < 0) return;
    const nextList = [...profiles.value];
    nextList[idx] = { ...nextList[idx]!, ...patch };
    profiles.value = nextList;
    dirty.value = true;
  }

  function removeProfile(id: string): void {
    const nextList = profiles.value.filter((item) => item.id !== id);
    if (nextList.length === profiles.value.length) return;
    if (pollingProfileId === id || selectedProfileId.value === id) stopPolling();
    profiles.value = nextList;
    pruneRuntimeEntries(new Set(nextList.map((item) => item.id)));
    if (selectedProfileId.value === id) {
      selectedProfileId.value = nextList[0]?.id ?? null;
    }
    dirty.value = true;
  }

  async function loadProfiles(): Promise<TcpCommunicationProfile[]> {
    loading.value = true;
    try {
      const res = await apiClient.get<TcpProfilesResponse>('/tcp/profiles');
      return applyProfilesSnapshot(Array.isArray(res?.profiles) ? res.profiles : [], res?.revision);
    } finally {
      loading.value = false;
    }
  }

  async function saveProfiles(): Promise<TcpProfilesSaveResponse> {
    saving.value = true;
    try {
      const res = await apiClient.put<TcpProfilesSaveResponse>('/tcp/profiles', {
        expectedRevision: revision.value,
        profiles: profiles.value.map((item) => ({ ...item })),
      });
      applyProfilesSnapshot(Array.isArray(res?.profiles) ? res.profiles : profiles.value, res?.revision);
      return res;
    } finally {
      saving.value = false;
    }
  }

  async function fetchStatus(id: string): Promise<TcpProfileStatus | null> {
    const res = await apiClient.get<TcpStatusResponse>(`/tcp/profiles/${enc(id)}/status`);
    const nextStatus = res?.status ?? null;
    statusById.value = { ...statusById.value, [id]: nextStatus };
    return nextStatus;
  }

  async function fetchFrames(id: string): Promise<TcpFrameLogEntry[]> {
    const res = await apiClient.get<TcpFramesResponse>(`/tcp/profiles/${enc(id)}/frames`);
    const nextFrames = Array.isArray(res?.frames) ? res.frames : [];
    framesById.value = { ...framesById.value, [id]: nextFrames };
    return nextFrames;
  }

  async function refreshRuntime(id: string): Promise<void> {
    await Promise.all([fetchStatus(id), fetchFrames(id)]);
  }

  async function runConnectionAction(
    id: string,
    suffix: 'connect' | 'disconnect' | 'server/start' | 'server/stop'
  ): Promise<TcpOperationResponse> {
    operating.value = true;
    try {
      const res = await apiClient.post<TcpOperationResponse>(`/tcp/profiles/${enc(id)}/${suffix}`, {});
      if (res?.status !== undefined) {
        statusById.value = { ...statusById.value, [id]: res.status };
      }
      return res;
    } catch (error) {
      const errStatus = extractErrorStatus(error);
      if (errStatus) statusById.value = { ...statusById.value, [id]: errStatus };
      throw error;
    } finally {
      operating.value = false;
    }
  }

  const connect = (id: string) => runConnectionAction(id, 'connect');
  const disconnect = (id: string) => runConnectionAction(id, 'disconnect');
  const startServer = (id: string) => runConnectionAction(id, 'server/start');
  const stopServer = (id: string) => runConnectionAction(id, 'server/stop');

  async function send(id: string, payload: TcpSendRequest): Promise<TcpSendResponse> {
    sending.value = true;
    try {
      const res = await apiClient.post<TcpSendResponse>(`/tcp/profiles/${enc(id)}/send`, payload);
      if (res?.status !== undefined) {
        statusById.value = { ...statusById.value, [id]: res.status };
      }
      lastResponseById.value = { ...lastResponseById.value, [id]: res?.response ?? '' };
      return res;
    } catch (error) {
      const errStatus = extractErrorStatus(error);
      if (errStatus) statusById.value = { ...statusById.value, [id]: errStatus };
      throw error;
    } finally {
      sending.value = false;
    }
  }

  async function clearFrames(id: string): Promise<TcpClearFramesResponse> {
    const res = await apiClient.post<TcpClearFramesResponse>(`/tcp/profiles/${enc(id)}/frames/clear`, {});
    framesById.value = { ...framesById.value, [id]: [] };
    return res;
  }

  function startPolling(id: string, intervalMs = 2000): void {
    stopPolling();
    if (!id) return;
    const safeInterval = Math.max(200, Math.floor(intervalMs));
    pollingProfileId = id;
    pollingIntervalMs.value = safeInterval;
    polling.value = true;

    pollTimer = setInterval(() => {
      if (pollInFlight || pollingProfileId !== id) return;
      pollInFlight = true;
      void refreshRuntime(id)
        .catch((error) => {
          if (
            isStaleSessionError(error) ||
            (error instanceof ApiError && (error.status === 401 || error.status === 403))
          ) {
            stopPolling();
          }
        })
        .finally(() => {
          pollInFlight = false;
        });
    }, safeInterval);
  }

  function reset(): void {
    stopPolling();
    profiles.value = [];
    revision.value = null;
    selectedProfileId.value = null;
    loaded.value = false;
    loading.value = false;
    saving.value = false;
    dirty.value = false;
    operating.value = false;
    sending.value = false;
    statusById.value = {};
    framesById.value = {};
    lastResponseById.value = {};
  }

  return {
    profiles,
    revision,
    selectedProfileId,
    loaded,
    loading,
    saving,
    dirty,
    operating,
    sending,
    statusById,
    framesById,
    lastResponseById,
    polling,
    pollingIntervalMs,
    selectedProfile,
    selectedStatus,
    selectedFrames,
    selectedLastResponse,
    selectProfile,
    addProfile,
    updateProfile,
    removeProfile,
    loadProfiles,
    saveProfiles,
    fetchStatus,
    fetchFrames,
    refreshRuntime,
    connect,
    disconnect,
    startServer,
    stopServer,
    send,
    clearFrames,
    startPolling,
    stopPolling,
    reset,
  };
});
