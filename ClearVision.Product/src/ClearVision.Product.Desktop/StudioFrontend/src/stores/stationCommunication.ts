import { defineStore } from 'pinia';
import { computed, ref } from 'vue';
import { apiClient, ApiError } from '@/lib/apiClient';
import {
  createDefaultStationCommunicationSettings,
  normalizeStationCommunicationMode,
  normalizeStationCommunicationSettings,
  normalizeStationCommunicationToken,
  normalizeStationCommunicationValidationErrors,
  normalizeStationIngressAuthMode,
  toStationCommunicationDraft,
  type StationCommunicationMode,
  type StationCommunicationSettingsView,
  type StationCommunicationTokenOperation,
  type StationCommunicationTokenRequest,
  type StationCommunicationTokenResponse,
  type StationCommunicationUpdateRequest,
  type StationCommunicationValidationError,
  type StationIngressAuthMode,
} from '@/types/stationCommunication';

export const STATION_TOKEN_AUTO_HIDE_MS = 60_000;

export const useStationCommunicationStore = defineStore('stationCommunication', () => {
  const settings = ref<StationCommunicationSettingsView>(createDefaultStationCommunicationSettings());
  const draft = ref<StationCommunicationUpdateRequest>(toStationCommunicationDraft(settings.value));
  const loaded = ref(false);
  const loading = ref(false);
  const saving = ref(false);
  const tokenLoading = ref(false);
  const validationErrors = ref<StationCommunicationValidationError[]>([]);
  const revealedToken = ref<string | null>(null);

  let tokenHideTimer: ReturnType<typeof setTimeout> | null = null;

  const hasRevealedToken = computed(() => Boolean(revealedToken.value));

  const dirty = computed(() => {
    if (!loaded.value) return false;
    const saved = toStationCommunicationDraft(settings.value);
    const currentSync = draft.value.mode === 'Disabled' ? false : draft.value.localStationSyncEnabled;
    return (
      draft.value.mode !== saved.mode ||
      draft.value.authMode !== saved.authMode ||
      draft.value.port !== saved.port ||
      draft.value.lanHost.trim() !== saved.lanHost.trim() ||
      currentSync !== saved.localStationSyncEnabled ||
      Boolean(draft.value.sharedToken?.trim())
    );
  });

  function clearTokenHideTimer(): void {
    if (tokenHideTimer !== null) {
      clearTimeout(tokenHideTimer);
      tokenHideTimer = null;
    }
  }

  function hideRevealedToken(): void {
    clearTokenHideTimer();
    revealedToken.value = null;
  }

  function scheduleTokenAutoHide(): void {
    clearTokenHideTimer();
    tokenHideTimer = setTimeout(() => {
      tokenHideTimer = null;
      revealedToken.value = null;
    }, STATION_TOKEN_AUTO_HIDE_MS);
  }

  function getFieldErrors(field: string): string[] {
    const target = field.trim().toLowerCase();
    return validationErrors.value
      .filter((item) => item.field.trim().toLowerCase() === target)
      .map((item) => item.message);
  }

  function setMode(mode: StationCommunicationMode): void {
    const nextMode = normalizeStationCommunicationMode(mode);
    const prevMode = draft.value.mode;
    draft.value = {
      ...draft.value,
      mode: nextMode,
      localStationSyncEnabled:
        nextMode === 'Disabled'
          ? false
          : prevMode === 'Disabled'
            ? true
            : draft.value.localStationSyncEnabled,
    };
    validationErrors.value = [];
  }

  function setAuthMode(authMode: StationIngressAuthMode): void {
    const nextAuthMode = normalizeStationIngressAuthMode(authMode);
    draft.value = {
      ...draft.value,
      authMode: nextAuthMode,
      sharedToken: nextAuthMode === 'TrustedLan' ? undefined : draft.value.sharedToken,
    };
    validationErrors.value = [];
  }

  function updateDraft(patch: Partial<StationCommunicationUpdateRequest>): void {
    const nextMode =
      patch.mode !== undefined ? normalizeStationCommunicationMode(patch.mode) : draft.value.mode;
    const nextAuthMode =
      patch.authMode !== undefined ? normalizeStationIngressAuthMode(patch.authMode) : draft.value.authMode;
    const nextSync =
      nextMode === 'Disabled'
        ? false
        : patch.localStationSyncEnabled !== undefined
          ? Boolean(patch.localStationSyncEnabled)
          : draft.value.localStationSyncEnabled;

    draft.value = {
      mode: nextMode,
      authMode: nextAuthMode,
      port: patch.port !== undefined ? patch.port : draft.value.port,
      lanHost: patch.lanHost !== undefined ? patch.lanHost : draft.value.lanHost,
      localStationSyncEnabled: nextSync,
      ...(patch.sharedToken !== undefined
        ? (patch.sharedToken ? { sharedToken: patch.sharedToken } : {})
        : draft.value.sharedToken
          ? { sharedToken: draft.value.sharedToken }
          : {}),
    };
    validationErrors.value = [];
  }

  function discardDraft(): void {
    draft.value = toStationCommunicationDraft(settings.value);
    validationErrors.value = [];
  }

  async function loadSettings(): Promise<StationCommunicationSettingsView> {
    loading.value = true;
    validationErrors.value = [];
    try {
      const raw = await apiClient.get<StationCommunicationSettingsView>(
        '/station-communication/settings'
      );
      const normalized = normalizeStationCommunicationSettings(raw);
      settings.value = normalized;
      draft.value = toStationCommunicationDraft(normalized);
      loaded.value = true;
      return normalized;
    } finally {
      loading.value = false;
    }
  }

  async function saveSettings(
    override?: Partial<StationCommunicationUpdateRequest>
  ): Promise<StationCommunicationSettingsView> {
    const source = override ? { ...draft.value, ...override } : draft.value;
    const mode = normalizeStationCommunicationMode(source.mode);
    const authMode = normalizeStationIngressAuthMode(source.authMode);
    const parsedPort = Number(source.port);
    const customToken = authMode === 'SharedToken' ? String(source.sharedToken ?? '').trim() : '';
    const payload: StationCommunicationUpdateRequest = {
      mode,
      authMode,
      port: Number.isFinite(parsedPort) ? parsedPort : 0,
      lanHost: String(source.lanHost ?? '').trim(),
      localStationSyncEnabled: mode === 'Disabled' ? false : Boolean(source.localStationSyncEnabled),
      ...(customToken ? { sharedToken: customToken } : {}),
    };

    saving.value = true;
    validationErrors.value = [];
    try {
      const raw = await apiClient.put<StationCommunicationSettingsView>(
        '/station-communication/settings',
        payload
      );
      const normalized = normalizeStationCommunicationSettings(raw);
      settings.value = normalized;
      draft.value = toStationCommunicationDraft(normalized);
      loaded.value = true;
      hideRevealedToken();
      return normalized;
    } catch (error) {
      if (error instanceof ApiError && error.status === 400) {
        validationErrors.value = normalizeStationCommunicationValidationErrors(error.payload?.errors);
      }
      throw error;
    } finally {
      saving.value = false;
    }
  }

  async function requestToken(operation: StationCommunicationTokenOperation): Promise<string> {
    tokenLoading.value = true;
    try {
      const requestBody: StationCommunicationTokenRequest = { operation };
      const response = await apiClient.post<StationCommunicationTokenResponse>(
        '/station-communication/token',
        requestBody
      );
      const wasDirty = dirty.value;
      if (response?.settings) {
        const normalized = normalizeStationCommunicationSettings(response.settings);
        settings.value = normalized;
        if (!loaded.value || !wasDirty) {
          draft.value = toStationCommunicationDraft(normalized);
        }
        loaded.value = true;
      } else if (response?.tokenInfo) {
        settings.value = {
          ...settings.value,
          token: normalizeStationCommunicationToken(response.tokenInfo),
        };
      }

      const plainToken = String(response?.token ?? '');
      if (plainToken) {
        revealedToken.value = plainToken;
        scheduleTokenAutoHide();
      } else {
        hideRevealedToken();
      }
      return plainToken;
    } finally {
      tokenLoading.value = false;
    }
  }

  function revealToken(): Promise<string> {
    return requestToken('reveal');
  }

  function regenerateToken(): Promise<string> {
    return requestToken('regenerate');
  }

  function reset(): void {
    hideRevealedToken();
    const defaults = createDefaultStationCommunicationSettings();
    settings.value = defaults;
    draft.value = toStationCommunicationDraft(defaults);
    loaded.value = false;
    loading.value = false;
    saving.value = false;
    tokenLoading.value = false;
    validationErrors.value = [];
  }

  return {
    settings,
    draft,
    loaded,
    loading,
    saving,
    tokenLoading,
    validationErrors,
    revealedToken,
    hasRevealedToken,
    dirty,
    getFieldErrors,
    setMode,
    setAuthMode,
    updateDraft,
    discardDraft,
    hideRevealedToken,
    loadSettings,
    saveSettings,
    revealToken,
    regenerateToken,
    reset,
  };
});
