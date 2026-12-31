import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { ApiError, describeApiError, syncApiSessionBinding } from '@/lib/apiClient';
import { useCameraStore } from '@/stores/camera';
import { createCameraBindingFromDevice } from '@/types/camera';

const jsonRes = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const pngRes = (headers: Record<string, string>) =>
  new Response(new Uint8Array([137, 80, 78, 71]), { status: 200, headers: { 'Content-Type': 'image/png', ...headers } });

describe('M2-B camera store contracts', () => {
  let blobSeq = 0;

  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-eng');
    syncApiSessionBinding('tok-eng');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    blobSeq = 0;
    URL.createObjectURL = vi.fn(() => `blob:frame-${++blobSeq}`);
    URL.revokeObjectURL = vi.fn();
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('discovers all/vendor cameras, binds and saves PUT /cameras/bindings payload', async () => {
    const putPayloads: Record<string, unknown>[] = [];
    const requestedUrls: string[] = [];

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        requestedUrls.push(`${method} ${url}`);
        if (method === 'GET' && url.endsWith('/cameras/bindings')) return jsonRes([]);
        if (method === 'GET' && url.endsWith('/settings')) return jsonRes({ revision: 7, activeCameraId: '' });
        if (method === 'GET' && url.endsWith('/cameras/discover')) {
          return jsonRes([{ cameraId: 'SN-ALL-1', name: 'Generic', ipAddress: '10.0.0.1', manufacturer: 'Gen', model: 'M1', connectionType: 'GigE', isConnected: false }]);
        }
        if (method === 'GET' && url.endsWith('/cameras/discover/huaray')) {
          return jsonRes({
            devices: [{ cameraId: 'SN-HR-1', name: 'HuarayCam', ipAddress: '10.0.0.2', manufacturer: 'Huaray', model: 'A5131', connectionType: 'GigE', isConnected: false }],
            diagnostics: { sdkLoaded: true, message: '华睿搜索成功，发现 1 台设备。' },
          });
        }
        if (method === 'GET' && url.endsWith('/cameras/discover/hikvision')) {
          return jsonRes([{ cameraId: 'SN-HK-1', name: 'HikCam', ipAddress: '10.0.0.3', manufacturer: 'Hikvision', model: 'MV-CS050', connectionType: 'USB3', isConnected: true }]);
        }
        if (method === 'PUT' && url.endsWith('/cameras/bindings')) {
          const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
          putPayloads.push(body);
          return jsonRes({ message: '相机配置已保存', revision: 8, noOp: false, bindings: body.bindings, activeCameraId: body.activeCameraId });
        }
        return jsonRes({}, 404);
      })
    );

    const store = useCameraStore();
    await store.loadBindings();
    expect(store.configRevision).toBe(7);

    const allRes = await store.discoverCameras('all');
    const hrRes = await store.discoverCameras('huaray');
    const hkRes = await store.discoverCameras('hikvision');
    expect(allRes.devices[0]?.cameraId).toBe('SN-ALL-1');
    expect(hrRes.diagnostics?.sdkLoaded).toBe(true);
    expect(hkRes.devices[0]?.manufacturer).toBe('Hikvision');
    expect(requestedUrls.some((u) => u.endsWith('/cameras/discover/huaray'))).toBe(true);
    expect(requestedUrls.some((u) => u.endsWith('/cameras/discover/hikvision'))).toBe(true);

    const newBinding = createCameraBindingFromDevice(hrRes.devices[0]!, '工位1主相机');
    const saved = await store.saveBindings({ bindings: [newBinding], activeCameraId: newBinding.id });
    expect(saved.revision).toBe(8);
    expect(store.configRevision).toBe(8);
    expect(store.bindings).toHaveLength(1);
    expect(putPayloads[0]).toMatchObject({
      activeCameraId: newBinding.id,
      expectedRevision: 7,
      bindings: [expect.objectContaining({ displayName: '工位1主相机', serialNumber: 'SN-HR-1', pixelFormat: 'Mono8' })],
    });
  });

  it('runs continuous preview poll + heartbeat and clears all timers on stop & reset', async () => {
    vi.useFakeTimers();
    let frameCalls = 0;
    let heartbeatCalls = 0;
    const stopCalls: string[] = [];

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (method === 'POST' && url.endsWith('/cameras/continuous-preview/start')) {
          return jsonRes({ sessionId: 'sess-01', cameraBindingId: 'cam-1', triggerMode: 'Continuous', targetFrameRateFps: 30, expiresAtUtc: '2026-12-05T12:10:00Z', heartbeatIntervalMs: 2000 });
        }
        if (method === 'GET' && url.includes('/cameras/continuous-preview/frame/sess-01')) {
          frameCalls += 1;
          return pngRes({ 'X-Camera-Id': 'cam-1', 'X-Image-Width': '1280', 'X-Image-Height': '1024', 'X-Frame-Sequence': String(frameCalls) });
        }
        if (method === 'POST' && url.endsWith('/cameras/continuous-preview/heartbeat')) {
          heartbeatCalls += 1;
          return jsonRes({ sessionId: 'sess-01', expiresAtUtc: '2026-12-05T12:15:00Z' });
        }
        if (method === 'POST' && url.endsWith('/cameras/continuous-preview/stop')) {
          stopCalls.push((JSON.parse(String(init?.body)) as { sessionId: string }).sessionId);
          return jsonRes({ message: 'Continuous preview session stopped.' });
        }
        return jsonRes({}, 404);
      })
    );

    const store = useCameraStore();
    await store.startContinuousPreview('cam-1', { pollIntervalMs: 100 });
    expect(store.previewRunning).toBe(true);
    expect(vi.getTimerCount()).toBeGreaterThan(0);

    await vi.advanceTimersByTimeAsync(150);
    expect(frameCalls).toBeGreaterThanOrEqual(1);
    expect(store.previewFrame).toMatchObject({ width: 1280, height: 1024, sequence: 1, imageUrl: 'blob:frame-1' });

    await vi.advanceTimersByTimeAsync(2000);
    expect(heartbeatCalls).toBeGreaterThanOrEqual(1);
    expect(store.previewSession?.expiresAtUtc).toBe('2026-12-05T12:15:00Z');

    await store.stopContinuousPreview();
    expect(store.previewRunning).toBe(false);
    expect(stopCalls).toEqual(['sess-01']);
    expect(vi.getTimerCount()).toBe(0);

    const frozen = { f: frameCalls, h: heartbeatCalls };
    await vi.advanceTimersByTimeAsync(10000);
    expect({ f: frameCalls, h: heartbeatCalls }).toEqual(frozen);

    await store.startContinuousPreview('cam-1', { pollIntervalMs: 100 });
    expect(vi.getTimerCount()).toBeGreaterThan(0);
    store.reset();
    expect(vi.getTimerCount()).toBe(0);
    expect(store.previewRunning).toBe(false);
    expect(store.previewSession).toBeNull();
    expect(store.previewFrame).toBeNull();
    expect(URL.revokeObjectURL).toHaveBeenCalled();
  });

  it('handles soft trigger capture, trigger-input APIs and propagates ApiError', async () => {
    let failNextCapture = false;
    const serialTestBodies: Record<string, unknown>[] = [];

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = init?.method ?? 'GET';
        if (method === 'POST' && url.endsWith('/cameras/soft-trigger-capture')) {
          if (failNextCapture) return jsonRes({ code: 'HardwareOperationPermissionRequired', error: 'Forbidden' }, 403);
          return pngRes({ 'X-Camera-Id': 'cam-1', 'X-Image-Width': '640', 'X-Image-Height': '480', 'X-Trigger-Mode': 'Software', 'X-Trigger-Source': 'Manual' });
        }
        if (method === 'POST' && url.endsWith('/trigger-input/learn-enter-device')) return jsonRes({ deviceId: 'HID\\VID_1234', timestampUtc: '2026-12-05T12:00:00Z' });
        if (method === 'GET' && url.endsWith('/trigger-input/serial-photoelectric-ports')) return jsonRes([{ portName: 'com3', displayName: 'USB-SERIAL CH340 (COM3)', isRecommended: true }]);
        if (method === 'POST' && url.endsWith('/trigger-input/test-serial-photoelectric')) {
          serialTestBodies.push(JSON.parse(String(init?.body)) as Record<string, unknown>);
          return jsonRes({ message: '串口光电测试成功', portName: 'COM3', source: 'SerialPhotoelectric' });
        }
        return jsonRes({}, 404);
      })
    );

    const store = useCameraStore();
    store.configRevision = 12;

    expect(await store.softTriggerCapture('cam-1')).toMatchObject({ cameraBindingId: 'cam-1', width: 640, height: 480, triggerSource: 'Manual' });
    expect((await store.learnEnterDevice(5000)).deviceId).toBe('HID\\VID_1234');
    expect(await store.loadSerialPorts()).toEqual([{ portName: 'COM3', displayName: 'USB-SERIAL CH340 (COM3)', isRecommended: true }]);
    expect((await store.testSerialPhotoelectric('cam-1')).portName).toBe('COM3');
    expect(serialTestBodies[0]).toEqual({ cameraBindingId: 'cam-1', expectedRevision: 12 });

    failNextCapture = true;
    await expect(store.softTriggerCapture('cam-1')).rejects.toThrow(ApiError);
    try {
      await store.softTriggerCapture('cam-1');
    } catch (err) {
      expect(describeApiError(err)).toBe('当前账号没有硬件设备操作权限（需要工程师或管理员权限）');
    }
  });
});
