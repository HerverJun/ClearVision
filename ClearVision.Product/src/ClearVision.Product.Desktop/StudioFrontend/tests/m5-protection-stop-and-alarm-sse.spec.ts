import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { flushPromises, mount } from '@vue/test-utils';
import RunControlBar from '@/components/inspection/RunControlBar.vue';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { useStationsStore } from '@/stores/stations';

describe('Protection Stop Four-State Output & Station Alarm SSE', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.clear();
    syncApiSessionBinding('tok-eng');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('updates fleetAlarms and selectedAlarms in real time on stationAlarm SSE events', async () => {
    const encoder = new TextEncoder();
    const activeEvent =
      'id: 1\nevent: stationAlarm\ndata: {"stationId":"stn-1","alarmId":"alm-1","severity":"Critical","code":"PROTECTION_STOP_PLC_OUTPUT_FAILED","message":"仅软件已停机，PLC输出失败","isActive":true}\n\n';
    const ackedEvent =
      'id: 2\nevent: stationAlarm\ndata: {"stationId":"stn-1","alarmId":"alm-1","severity":"Critical","code":"PROTECTION_STOP_PLC_OUTPUT_FAILED","message":"仅软件已停机，PLC输出失败","isActive":false,"acknowledgedBy":"ops"}\n\n';

    let streamController: ReadableStreamDefaultController<Uint8Array> | null = null;
    const stream = new ReadableStream<Uint8Array>({
      start(controller) {
        streamController = controller;
        controller.enqueue(encoder.encode(activeEvent));
      },
    });
    vi.stubGlobal('fetch', vi.fn(async () => new Response(stream, { status: 200, headers: { 'Content-Type': 'text/event-stream' } })));

    const stations = useStationsStore();
    stations.selectedStationId = 'stn-1';
    stations.connectEvents();
    await flushPromises();
    await new Promise((r) => setTimeout(r, 20));

    expect(stations.fleetAlarms.some((a) => a.alarmId === 'alm-1' && a.isActive)).toBe(true);
    expect(stations.selectedAlarms.some((a) => a.alarmId === 'alm-1' && a.code === 'PROTECTION_STOP_PLC_OUTPUT_FAILED')).toBe(true);

    streamController!.enqueue(encoder.encode(ackedEvent));
    await new Promise((r) => setTimeout(r, 20));

    expect(stations.fleetAlarms.some((a) => a.alarmId === 'alm-1')).toBe(false);
    expect(stations.selectedAlarms.find((a) => a.alarmId === 'alm-1')?.isActive).toBe(false);
    stations.stopStream();
  });

  it('distinguishes NotConfigured, Succeeded, Failed, and Unknown PLC protection stop output in RunControlBar', () => {
    const mountBar = (status: string, message: string) =>
      mount(RunControlBar, {
        props: {
          projects: [{ id: 'p1', name: '产线1' } as never],
          selectedProjectId: 'p1',
          runMode: 'camera',
          selectedCameraId: '',
          runtimeState: {
            projectId: 'p1',
            status: 'Stopped',
            isBusy: false,
            sessionId: 's1',
            startedAt: null,
            stoppedAt: null,
            errorMessage: null,
            stopReasonCode: 'ProtectionConsecutiveNg',
            stopReasonMessage: '连续 NG 达到阈值（2/2），已触发保护停机。',
            recoveryAction: '请人工确认',
            protectionStopOutputStatus: status,
            protectionStopOutputMessage: message,
          },
          streamState: 'connected',
          executingSingle: false,
          startingRealtime: false,
          stoppingRealtime: false,
        },
      });

    const failedBar = mountBar('Failed', '仅软件已停机，PLC点位不可写');
    expect(failedBar.get('[data-testid="banner-runtime-raw-event"]').classes()).toContain('bg-ng-soft');
    expect(failedBar.get('[data-testid="protection-stop-output-badge"]').text()).toContain('PLC停机输出失败');
    expect(failedBar.get('[data-testid="protection-stop-output-message"]').text()).toContain('PLC点位不可写');
    failedBar.unmount();

    const unknownBar = mountBar('Unknown', 'PLC写入超时，设备状态未知');
    expect(unknownBar.get('[data-testid="banner-runtime-raw-event"]').classes()).toContain('bg-ng-soft');
    expect(unknownBar.get('[data-testid="protection-stop-output-badge"]').text()).toContain('实际设备停机状态未知');
    expect(unknownBar.get('[data-testid="protection-stop-output-message"]').text()).toContain('PLC写入超时');
    unknownBar.unmount();

    const okBar = mountBar('Succeeded', '已向 PLC 发送停机请求');
    expect(okBar.get('[data-testid="banner-runtime-raw-event"]').classes()).toContain('bg-warn-soft');
    expect(okBar.get('[data-testid="protection-stop-output-badge"]').text()).toContain('已发送PLC停机请求');
    okBar.unmount();

    const softOnlyBar = mountBar('NotConfigured', '仅软件已停机');
    expect(softOnlyBar.get('[data-testid="banner-runtime-raw-event"]').classes()).toContain('bg-warn-soft');
    expect(softOnlyBar.get('[data-testid="protection-stop-output-badge"]').text()).toContain('仅软件停机');
    softOnlyBar.unmount();

    // P2-3 回归：重启进入 Running 状态后，即便 latestStatusEvent 仍保留旧停机记录，也绝不显示旧停机横幅
    const runningBar = mount(RunControlBar, {
      props: {
        projects: [{ id: 'p1', name: '产线1' } as never],
        selectedProjectId: 'p1',
        runMode: 'camera',
        selectedCameraId: '',
        runtimeState: {
          projectId: 'p1',
          status: 'Running',
          isBusy: true,
          sessionId: 's2',
          startedAt: null,
          stoppedAt: null,
          errorMessage: null,
        },
        latestStatusEvent: {
          id: 'evt-old',
          eventType: 'stateChanged',
          projectId: 'p1',
          sessionId: 's1',
          oldState: 'Running',
          newState: 'Stopped',
          errorMessage: null,
          timestamp: new Date().toISOString(),
          isSnapshot: false,
          stopReasonCode: 'ProtectionConsecutiveNg',
          stopReasonMessage: '旧停机原因',
          protectionStopOutputStatus: 'Failed',
          protectionStopOutputMessage: '旧PLC输出失败',
        },
        streamState: 'connected',
        executingSingle: false,
        startingRealtime: false,
        stoppingRealtime: false,
      },
    });
    expect(runningBar.find('[data-testid="banner-runtime-raw-event"]').exists()).toBe(false);
    runningBar.unmount();
  });
});
