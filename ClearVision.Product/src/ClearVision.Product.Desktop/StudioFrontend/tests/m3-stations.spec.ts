import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { ApiError, syncApiSessionBinding } from '@/lib/apiClient';
import { useStationsStore } from '@/stores/stations';
import type { StationCommandType } from '@/types/stations';

const encoder = new TextEncoder();
const jsonRes = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function sseRes(frames: string[], keepOpen = true): Response {
  const body = new ReadableStream<Uint8Array>({
    start(ctrl) {
      for (const frame of frames) ctrl.enqueue(encoder.encode(frame));
      if (!keepOpen) ctrl.close();
    },
  });
  return new Response(body, { status: 200, headers: { 'Content-Type': 'text/event-stream' } });
}

async function flush(rounds = 24): Promise<void> {
  for (let i = 0; i < rounds; i += 1) await Promise.resolve();
}

describe('M3-1 stations store contract', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.clear();
    syncApiSessionBinding('token-admin');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });
  afterEach(() => { useStationsStore().reset(); vi.useRealTimers(); vi.restoreAllMocks(); });

  it('loads fleet, applies SSE updates with command rank guard, ticks 5s offline threshold, and cleans up on stopStream/reset', async () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date('2026-12-05T10:00:00Z'));
    const stn = { stationId: 'stn-1', stationName: 'A1', runtimeState: 'Idle', isOnline: true, lastSeenAtUtc: '2026-12-05T10:00:00Z' };
    const runningStn = { ...stn, runtimeState: 'Running' };
    const sseSignals: AbortSignal[] = [];
    const sseFrames = [
      `id: 1\nevent: initialState\ndata: ${JSON.stringify({ summary: { totalStations: 1, onlineStations: 1, offlineThresholdSeconds: 15 }, stations: [stn] })}\n\n`,
      `id: 2\nevent: stationUpserted\ndata: ${JSON.stringify(runningStn)}\n\n`,
      `id: 3\nevent: stationResultAdded\ndata: ${JSON.stringify({ stationId: 'stn-1', result: { stationId: 'stn-1', sequenceId: 11, messageId: 'm1', outcome: 'Ok', executionTimeMs: 22, diagnosticCode: 'OK' }, station: runningStn })}\n\n`,
      `id: 4\nevent: stationHealthUpdated\ndata: ${JSON.stringify({ stationId: 'stn-1', health: { stationId: 'stn-1', sequenceId: 5, runtimeState: 'Running', healthState: 'Online', workingSetMb: 256 }, station: runningStn })}\n\n`,
      `id: 5\nevent: summaryUpdated\ndata: ${JSON.stringify({ totalStations: 1, onlineStations: 1, offlineThresholdSeconds: 15, averageExecutionTimeMs: 22 })}\n\n`,
      `id: 6\nevent: stationLogAdded\ndata: ${JSON.stringify({ stationId: 'stn-1', log: { stationId: 'stn-1', sequenceId: 3, messageId: 'l1', level: 'WARN', source: 'Cam', renderedMessage: 'Frame retry' } })}\n\n`,
      `id: 7\nevent: stationCommandUpdated\ndata: ${JSON.stringify({ commandId: 'cmd-1', stationId: 'stn-1', commandType: 'ReloadPackage', status: 'Running', progressPercent: 50, startedAtUtc: '2026-12-05T10:00:02Z' })}\n\n`,
      `id: 8\nevent: stationCommandUpdated\ndata: ${JSON.stringify({ commandId: 'cmd-1', stationId: 'stn-1', commandType: 'ReloadPackage', status: 'Delivered', progressPercent: 0, deliveredAtUtc: '2026-12-05T10:00:01Z' })}\n\n`,
      `id: 9\nevent: stationCommandUpdated\ndata: ${JSON.stringify({ commandId: 'cmd-1', stationId: 'stn-1', commandType: 'ReloadPackage', status: 'Running', progressPercent: 30, startedAtUtc: '2026-12-05T10:00:01Z' })}\n\n`,
      `id: 10\nevent: stationCommandUpdated\ndata: ${JSON.stringify({ commandId: 'cmd-1', stationId: 'stn-1', commandType: 'ReloadPackage', status: 'Succeeded', progressPercent: 100, completedAtUtc: '2026-12-05T10:00:03Z' })}\n\n`,
      `id: 11\nevent: stationCommandUpdated\ndata: ${JSON.stringify({ commandId: 'cmd-1', stationId: 'stn-1', commandType: 'ReloadPackage', status: 'Running', progressPercent: 80, startedAtUtc: '2026-12-05T10:00:04Z' })}\n\n`,
    ];

    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.includes('/stations/events')) { if (init?.signal) sseSignals.push(init.signal); return sseRes(sseFrames, true); }
      if (url.endsWith('/stations')) return jsonRes([stn]);
      if (url.endsWith('/stations/summary')) return jsonRes({ totalStations: 1, onlineStations: 1, offlineThresholdSeconds: 15 });
      if (url.endsWith('/stations/stn-1')) return jsonRes(stn);
      return jsonRes([]);
    }));

    const store = useStationsStore();
    await store.loadFleet();
    expect(store.stations).toHaveLength(1);
    expect(store.onlineCount).toBe(1);

    await store.selectStation('stn-1', { canReadSensitive: true });
    store.connectEvents({ canReadSensitive: true });
    await flush();

    expect(store.streamStatus).toBe('streaming');
    expect(store.stations[0]!.runtimeState).toBe('Running');
    expect(store.selectedResults[0]!.sequenceId).toBe(11);
    expect(store.selectedHealth[0]!.sequenceId).toBe(5);
    expect(store.selectedLogs[0]!.renderedMessage).toBe('Frame retry');
    expect(store.summary?.averageExecutionTimeMs).toBe(22);
    expect(store.selectedCommands).toHaveLength(1);
    expect(store.selectedCommands[0]!.status).toBe('Succeeded');
    expect(store.selectedCommands[0]!.progressPercent).toBe(100);

    await vi.advanceTimersByTimeAsync(20_000);
    expect(store.isStationOnline(store.stations[0])).toBe(false);
    expect(store.offlineCount).toBe(1);

    store.stopStream();
    expect(store.streamStatus).toBe('idle');
    expect(sseSignals[0]!.aborted).toBe(true);
    const frozenNow = store.nowMs;
    await vi.advanceTimersByTimeAsync(15_000);
    expect(store.nowMs).toBe(frozenNow);

    store.connectEvents({ canReadSensitive: true });
    await flush();
    expect(sseSignals).toHaveLength(2);
    store.reset();
    expect(sseSignals[1]!.aborted).toBe(true);
    expect(store.stations).toHaveLength(0);
    expect(store.selectedStationId).toBeNull();
    const afterResetNow = store.nowMs;
    await vi.advanceTimersByTimeAsync(10_000);
    expect(store.nowMs).toBe(afterResetNow);
  });

  it('routes Production packages to /deploy-package, blocks Test packages from /deploy-package, and sends Test/control commands via /commands', async () => {
    const requests: Array<{ method: string; url: string; body: Record<string, unknown> | null }> = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null;
      requests.push({ method: init?.method ?? 'GET', url, body });
      if (url.endsWith('/station-packages')) {
        return jsonRes([
          { packageId: 'prod-1', packageName: 'ProdPkg', packageVersion: '1.0.0', packageKind: 'Production', sha256: 'aaa' },
          { packageId: 'test-1', packageName: 'TestPkg', packageVersion: '0.1.0', packageKind: 1, sha256: 'bbb' },
        ]);
      }
      if (url.endsWith('/station-packages/test')) {
        return jsonRes({ packageId: 'test-new', packageName: 'Smoke', packageVersion: '0.1.0', packageKind: 'Test', sha256: 'ccc' });
      }
      return jsonRes({ commandId: `cmd-${requests.length}`, stationId: 'stn-1', commandType: body?.commandType ?? 'DeployPackage', status: 'Created' });
    }));

    const store = useStationsStore();
    await store.loadPackages();
    expect(store.productionPackages.map((p) => p.packageId)).toEqual(['prod-1']);
    expect(store.testPackages.map((p) => p.packageId)).toEqual(['test-1']);

    await store.deployProductionPackage('stn-1', store.productionPackages[0]!);
    expect(requests.at(-1)).toMatchObject({ method: 'POST', url: 'http://localhost:5000/api/stations/stn-1/deploy-package', body: { packageId: 'prod-1' } });

    const beforeBlocked = requests.length;
    await expect(store.deployProductionPackage('stn-1', store.testPackages[0]!)).rejects.toMatchObject({ name: 'ApiError', status: 400, code: 'ProductionPackageRequired' });
    await expect(store.deployProductionPackage('stn-1', 'test-1')).rejects.toBeInstanceOf(ApiError);
    expect(requests.length).toBe(beforeBlocked);

    await store.deployTestPackage('stn-1', store.testPackages[0]!);
    const testReq = requests.at(-1)!;
    expect(testReq.url).toBe('http://localhost:5000/api/stations/stn-1/commands');
    expect(testReq.body?.commandType).toBe('DeployPackage');
    expect(JSON.parse(String(testReq.body?.payloadJson))).toEqual({
      packageId: 'test-1', packageName: 'TestPkg', packageVersion: '0.1.0', sha256: 'bbb',
      downloadUrl: '/api/station-packages/test-1/download',
    });

    await store.createAndDeployTestPackage('stn-1');
    expect(requests.at(-2)?.url).toBe('http://localhost:5000/api/station-packages/test');
    expect(requests.at(-1)?.url).toBe('http://localhost:5000/api/stations/stn-1/commands');
    expect(requests.filter((r) => r.url.endsWith('/deploy-package'))).toHaveLength(1);

    const cmds: StationCommandType[] = ['Ping', 'StartRuntime', 'StopRuntime', 'ReloadPackage', 'ApplySiteProfile', 'CollectLogs'];
    for (const type of cmds) await store.sendCommand('stn-1', type, {});
    expect(requests.slice(-cmds.length).map((r) => r.body?.commandType)).toEqual(cmds);
    expect(requests.slice(-cmds.length).every((r) => r.url.endsWith('/stations/stn-1/commands'))).toBe(true);
  });

  it('never requests /logs, /commands, or /audit without sensitive permission and ignores sensitive SSE frames', async () => {
    const urls: string[] = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      urls.push(url);
      if (url.includes('/stations/events')) {
        return sseRes([
          'id: 1\nevent: stationLogAdded\ndata: {"stationId":"stn-1","log":{"stationId":"stn-1","sequenceId":1,"renderedMessage":"secret"}}\n\n',
          'id: 2\nevent: stationCommandUpdated\ndata: {"commandId":"cmd-s","stationId":"stn-1","commandType":"Ping","status":"Created"}\n\n',
        ]);
      }
      return jsonRes(url.endsWith('/stations/stn-1') ? { stationId: 'stn-1', stationName: 'Safe' } : []);
    }));

    const store = useStationsStore();
    await store.selectStation('stn-1', { canReadSensitive: false });
    expect(urls.some((u) => /\/(logs|commands|audit|result-gaps)(\?|$)/.test(u))).toBe(false);
    expect(urls.filter((u) => u.includes('/stations/stn-1'))).toHaveLength(4);
    expect(urls.some((u) => u.includes('/stations/stn-1/alarms'))).toBe(true);

    store.connectEvents({ canReadSensitive: false });
    await flush();
    expect(store.selectedLogs).toHaveLength(0);
    expect(store.selectedCommands).toHaveLength(0);

    await store.selectStation('stn-1', { canReadSensitive: true });
    expect(urls.some((u) => u.includes('/stations/stn-1/logs'))).toBe(true);
    expect(urls.some((u) => u.includes('/stations/stn-1/commands'))).toBe(true);
    expect(urls.some((u) => u.includes('/stations/audit?stationId=stn-1'))).toBe(true);
  });
});
