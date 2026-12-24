import { mount } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { nextTick } from 'vue';
import StationFleetGrid from '@/components/stations/StationFleetGrid.vue';
import StationInspectorDrawer from '@/components/stations/StationInspectorDrawer.vue';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { useStationsStore } from '@/stores/stations';
import {
  computeStationOnline,
  getStationAlertHint,
  getStationCardSeverity,
  isStationAlert,
  type StationStatus,
} from '@/types/stations';

const baseStats = {
  total: 100,
  executionSucceeded: 98,
  validDecisions: 98,
  ok: 92,
  ng: 6,
  undetermined: 0,
  notApplicable: 0,
  invalid: 0,
  failed: 2,
  cancelled: 0,
  timedOut: 0,
  skipped: 0,
  executionFailures: 2,
  yieldRate: 92 / 98,
  decisionCoverageRate: 1,
  avgTime: 20,
};

function makeStation(overrides: Partial<StationStatus> = {}): StationStatus {
  return {
    stationId: 'STN-A',
    stationName: '工位 A',
    lineName: '产线 1',
    onlineState: 'Online',
    state: 'Running',
    runtimeState: 'Running',
    isOnline: true,
    isEnabled: true,
    lastSeenAtUtc: new Date(Date.now() - 3_000).toISOString(),
    sessionOutcomeStatistics: baseStats,
    lastOutcome: null,
    lastInspectionStatus: null,
    lastExecutionOutcome: null,
    lastDecisionOutcome: null,
    lastHasJudgmentSignal: null,
    lastResultAtUtc: null,
    averageExecutionTimeMs: 20,
    recentResultCount: 10,
    ...overrides,
  };
}

describe('Batch 4 stations fixes', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.clear();
    syncApiSessionBinding('token-admin');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });
  afterEach(() => {
    useStationsStore().reset();
    vi.restoreAllMocks();
  });

  it('respects explicit backend isOnline=false and classifies alerts and severities', () => {
    const now = Date.now();
    const disconnected = makeStation({
      isOnline: false,
      onlineState: 'Offline',
      lastSeenAtUtc: new Date(now - 2_000).toISOString(),
    });
    expect(computeStationOnline(disconnected, now, 30)).toBe(false);
    expect(isStationAlert(disconnected, false)).toBe(true);
    expect(getStationCardSeverity(disconnected, false)).toBe('offline');

    const warning = makeStation({ onlineState: 'Warning', diskFreeMb: 500, diskTotalMb: 10000 });
    expect(isStationAlert(warning, true)).toBe(true);
    expect(getStationCardSeverity(warning, true)).toBe('warning');
    expect(getStationAlertHint(warning, true)).toContain('磁盘');

    const faulted = makeStation({ runtimeState: 'Faulted', onlineState: 'Critical' });
    expect(isStationAlert(faulted, true)).toBe(true);
    expect(getStationCardSeverity(faulted, true)).toBe('critical');
  });

  it('renders faulted card with error dot, warning card with hint, and disconnected card as offline', () => {
    const now = Date.now();
    const wrapper = mount(StationFleetGrid, {
      props: {
        stations: [
          makeStation({ stationId: 'S-FAULT', runtimeState: 'Faulted', onlineState: 'Critical' }),
          makeStation({ stationId: 'S-WARN', onlineState: 'Warning', spoolPendingCount: 1500 }),
          makeStation({ stationId: 'S-OFF', isOnline: false, onlineState: 'Offline', lastSeenAtUtc: new Date(now - 2_000).toISOString() }),
        ],
        selectedStationId: null,
        offlineThresholdSeconds: 30,
        nowMs: now,
      },
    });

    const faultCard = wrapper.get('[data-testid="station-card-S-FAULT"]');
    expect(faultCard.find('.bg-ok').exists()).toBe(false);
    expect(faultCard.get('[data-testid="station-state-S-FAULT"]').text()).toBe('故障');
    expect(wrapper.get('[data-testid="station-alert-S-WARN"]').text()).toContain('1,500');
    expect(wrapper.get('[data-testid="station-state-S-OFF"]').text()).toBe('离线');
  });

  it('resets drawer tab and site profile draft when switching stations and keeps detail on partial API failure', async () => {
    const wrapper = mount(StationInspectorDrawer, {
      attachTo: document.body,
      props: {
        open: true,
        station: makeStation({ stationId: 'STN-1' }),
        isOnline: true,
        health: [],
        results: [],
        logs: [],
        commands: [],
        audits: [],
        productionPackages: [],
        testPackages: [],
        loadingDetail: false,
        loadingPackages: false,
        commandBusy: false,
        nowMs: Date.now(),
        canReadSensitive: true,
        canReadPackages: true,
        canCreateCommands: true,
        canDeployPackages: true,
        canCreateTestPackages: true,
      },
    });

    try {
      await nextTick();
      expect(document.body.textContent).not.toContain('POST /stations/');
      (document.body.querySelector('[data-testid="drawer-tab-logs"]') as HTMLElement).click();
      await nextTick();
      expect(document.body.querySelector('[data-testid="station-logs-audit-panel"]')).not.toBeNull();

      await wrapper.setProps({ station: makeStation({ stationId: 'STN-2' }) });
      await nextTick();
      expect(document.body.querySelector('[data-testid="station-logs-audit-panel"]')).toBeNull();
      expect(document.body.querySelector('[data-testid="cmd-ping"]')).not.toBeNull();

      vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
        const url = String(input);
        if (url.includes('/stations/audit')) return new Response(JSON.stringify({ message: 'boom' }), { status: 500 });
        if (url.endsWith('/stations/STN-2')) return new Response(JSON.stringify(makeStation({ stationId: 'STN-2' })), { status: 200 });
        return new Response(JSON.stringify([]), { status: 200 });
      }));
      const store = useStationsStore();
      await store.selectStation('STN-2', { canReadSensitive: true });
      expect(store.selectedStation?.stationId).toBe('STN-2');
      expect(store.detailError).toContain('操作审计');
    } finally {
      wrapper.unmount();
    }
  });
});
