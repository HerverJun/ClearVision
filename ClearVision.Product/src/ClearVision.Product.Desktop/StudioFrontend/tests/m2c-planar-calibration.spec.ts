import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { mount, flushPromises } from '@vue/test-utils';
import { nextTick } from 'vue';
import PlanarCalibrationWizardDialog from '@/components/settings/PlanarCalibrationWizardDialog.vue';
import CameraPreviewPanel from '@/components/settings/CameraPreviewPanel.vue';
import { NON_WEBVIEW2_PLANAR_MESSAGE, PlanarCalibrationBridgeError, savePlanarCalibration, solvePlanarCalibration } from '@/lib/planarCalibrationBridge';
import type { CameraBindingConfig, CameraFrameResult } from '@/types/camera';

const { bridgeHandlers, mockBridge } = vi.hoisted(() => {
  const handlers = new Map<string, Set<(payload: Record<string, unknown>) => void>>();
  const bridge = {
    mockMode: false,
    sendMessage: vi.fn(async () => undefined),
    on: vi.fn((type: string, handler: (payload: Record<string, unknown>) => void) => {
      const set = handlers.get(type) ?? new Set();
      set.add(handler);
      handlers.set(type, set);
      return () => { set.delete(handler); };
    }),
    off: vi.fn((type: string, handler?: ((payload: Record<string, unknown>) => void) | null) => {
      if (!handler) handlers.delete(type);
      else handlers.get(type)?.delete(handler);
    }),
  };
  return { bridgeHandlers: handlers, mockBridge: bridge };
});

vi.mock('@/engine/core/messaging/webMessageBridge.js', () => ({ default: mockBridge }));

const byId = <T extends HTMLElement = HTMLElement>(id: string) => document.body.querySelector(`[data-testid="${id}"]`) as T | null;
const emitHost = (type: string, payload: Record<string, unknown>) => { for (const fn of [...(bridgeHandlers.get(type) ?? [])]) fn(payload); };
const setHost = (ok: boolean) => {
  const win = window as unknown as { chrome?: { webview?: Record<string, unknown> } };
  if (ok) { win.chrome = { webview: { postMessage: vi.fn() } }; mockBridge.mockMode = false; }
  else { delete win.chrome; mockBridge.mockMode = true; }
};
async function setInput(id: string, value: string): Promise<void> {
  const el = byId<HTMLInputElement>(id)!;
  el.value = value;
  el.dispatchEvent(new Event('input', { bubbles: true }));
  await nextTick();
}
const clickId = async (id: string) => { byId<HTMLButtonElement>(id)!.click(); await nextTick(); };

const BINDING = { id: 'cam-1', displayName: '工位1主相机', triggerMode: 'Software' } as CameraBindingConfig;
const FRAME = { imageUrl: 'blob:cam-1', cameraBindingId: 'cam-1', width: 1000, height: 800, sequence: 1 } as CameraFrameResult;
const PROJ_ID = '11111111-1111-1111-1111-111111111111';
const makeSolveOk = (artifactId: string | null) => ({
  success: true, accepted: true, message: 'ok', originX: 5, originY: 15, scaleX: 0.05, scaleY: 0.05,
  meanErrorX: 0.02, meanErrorY: 0.01, rmse: 0.03, pointCount: 3, canFormalSave: Boolean(artifactId),
  solveArtifact: artifactId ? { artifactId, kind: 'planar2dSolveBundle', role: 'calibration-solve-provenance.v1', pathHint: '$', contentType: 'application/json', length: 64, sha256: 'abc', createdAtUtc: '', expiresAtUtc: '' } : null,
});
async function addThreePoints(): Promise<void> {
  for (const [px, py, hx, hy] of [['100', '100', '10', '20'], ['300', '200', '20', '25'], ['500', '400', '30', '35']]) {
    await setInput('planar-input-px', px); await setInput('planar-input-py', py);
    await setInput('planar-input-hx', hx); await setInput('planar-input-hy', hy);
    await clickId('planar-btn-add-point');
  }
}

describe('M2C-B: 平面比例偏移标定向导与 WebMessage 契约', () => {
  beforeEach(() => { bridgeHandlers.clear(); mockBridge.sendMessage.mockClear(); mockBridge.on.mockClear(); setHost(true); });
  afterEach(() => { setHost(false); vi.restoreAllMocks(); document.body.innerHTML = ''; });

  it('rejects non-WebView2 without fake mock data and replaces placeholder button in CameraPreviewPanel', async () => {
    setHost(false);
    await expect(solvePlanarCalibration({ points: [], projectId: PROJ_ID, sessionId: 's1', assetId: 'planar-scale-offset', cameraBindingId: 'cam-1' })).rejects.toThrow(NON_WEBVIEW2_PLANAR_MESSAGE);
    await expect(savePlanarCalibration({ solveArtifactId: 'a1', projectId: PROJ_ID, expectedPersistenceRevision: 1, assetId: 'planar-scale-offset', sessionId: 's1', cameraBindingId: 'cam-1' })).rejects.toThrow(NON_WEBVIEW2_PLANAR_MESSAGE);
    expect(mockBridge.sendMessage).not.toHaveBeenCalled();

    const wrapper = mount(PlanarCalibrationWizardDialog, {
      props: { open: true, binding: BINDING, previewFrame: FRAME, capturing: false, canCapture: true, projectId: PROJ_ID, projectName: '工程A', persistenceRevision: 3, canEditProject: true },
    });
    await nextTick();
    expect(byId('planar-host-unavailable-banner')?.textContent).toContain(NON_WEBVIEW2_PLANAR_MESSAGE);
    await addThreePoints();
    await clickId('planar-btn-next');
    expect(byId<HTMLButtonElement>('planar-btn-solve')!.disabled).toBe(true);
    wrapper.unmount();

    const preview = mount(CameraPreviewPanel, {
      props: { binding: BINDING, previewRunning: false, previewSession: null, previewFrame: FRAME, previewError: '', actualFps: null, capturing: false, canPreview: true, canCapture: true },
    });
    expect(preview.find('[data-testid="btn-calibration-placeholder"]').exists()).toBe(false);
    await preview.get('[data-testid="btn-open-planar-calibration"]').trigger('click');
    expect(preview.emitted('openPlanarCalibration')).toHaveLength(1);
    preview.unmount();
  });

  it('collects 3 points, runs planar2d:solve, displays metrics & saves via planar2d:save', async () => {
    const wrapper = mount(PlanarCalibrationWizardDialog, {
      props: { open: true, binding: BINDING, previewFrame: FRAME, capturing: false, canCapture: true, projectId: PROJ_ID, projectName: '视觉工程A', persistenceRevision: 5, canEditProject: true },
    });
    await nextTick();
    const img = byId<HTMLImageElement>('planar-preview-image')!;
    vi.spyOn(img, 'getBoundingClientRect').mockReturnValue({ left: 0, top: 0, width: 500, height: 400, right: 500, bottom: 400, x: 0, y: 0, toJSON: () => ({}) });
    img.dispatchEvent(new MouseEvent('click', { clientX: 250, clientY: 200, bubbles: true }));
    await nextTick();
    expect([byId<HTMLInputElement>('planar-input-px')!.value, byId<HTMLInputElement>('planar-input-py')!.value]).toEqual(['500.0', '400.0']);

    await addThreePoints();
    await clickId('planar-btn-next');
    await clickId('planar-btn-solve');
    expect(mockBridge.sendMessage).toHaveBeenCalledWith('planar2d:solve', {
      payload: expect.objectContaining({ projectId: PROJ_ID, assetId: 'planar-scale-offset', cameraBindingId: 'cam-1', points: expect.any(Array) }),
    });
    const solvePayload = (mockBridge.sendMessage.mock.calls[0] as unknown as [string, { payload: Record<string, unknown> }])[1].payload;
    emitHost('planar2d:solve:result', makeSolveOk('art-123'));
    await flushPromises();
    expect(byId('planar-acceptance-badge')?.textContent).toContain('达标通过');
    expect(byId('planar-metric-rmse')?.textContent).toContain('0.0300 mm');
    expect(byId('planar-metric-mean-count')?.textContent).toContain('3点');

    await clickId('planar-btn-next');
    await clickId('planar-btn-save');
    expect(mockBridge.sendMessage).toHaveBeenLastCalledWith('planar2d:save', {
      payload: { solveArtifactId: 'art-123', projectId: PROJ_ID, expectedPersistenceRevision: 5, assetId: 'planar-scale-offset', sessionId: solvePayload.sessionId, cameraBindingId: 'cam-1' },
    });
    emitHost('planar2d:save:result', {
      success: true, message: 'ok', projectId: PROJ_ID, persistenceRevision: 6,
      asset: { assetId: 'planar-scale-offset', kind: 'CalibrationBundleV2', version: '2.0', producer: 'PlanarScaleOffsetCalibrationService', sourceDraftSessionId: '', imageIdentity: 'cam-1', contentHash: 'h', projectRevision: 6, createdAtUtc: '', updatedAtUtc: '', status: 'authority', payload: {} },
    });
    await flushPromises();
    expect(wrapper.emitted('saved')?.[0]?.[0]).toMatchObject({ projectId: PROJ_ID, persistenceRevision: 6, asset: { assetId: 'planar-scale-offset' } });
    expect((bridgeHandlers.get('planar2d:solve:result')?.size ?? 0) + (bridgeHandlers.get('planar2d:save:result')?.size ?? 0)).toBe(0);
    wrapper.unmount();
  });

  it('handles WebMessageRejected, no-project preview, Step 3 re-solve error+retry, and PSV011 conflict', async () => {
    const rejected = solvePlanarCalibration({ points: [], projectId: PROJ_ID, sessionId: 's2', assetId: 'planar-scale-offset', cameraBindingId: 'cam-1' });
    emitHost('WebMessageRejected', { messageType: 'PickFileCommand', code: 'forbidden', errorMessage: 'unrelated' });
    emitHost('WebMessageRejected', { messageType: 'planar2d:solve', code: 'forbidden', errorMessage: '缺少权限' });
    await expect(rejected).rejects.toThrow(PlanarCalibrationBridgeError);
    expect(bridgeHandlers.get('WebMessageRejected')?.size ?? 0).toBe(0);

    const wrapper = mount(PlanarCalibrationWizardDialog, {
      props: { open: true, binding: BINDING, previewFrame: FRAME, capturing: false, canCapture: true, projectId: null, projectName: null, persistenceRevision: null, canEditProject: true },
    });
    await nextTick();
    await addThreePoints();
    await clickId('planar-btn-next');
    await clickId('planar-btn-solve');
    emitHost('planar2d:solve:result', makeSolveOk(null));
    await flushPromises();
    await clickId('planar-btn-next');
    expect(byId('planar-save-context-hint')?.textContent).toContain('当前未打开工程，仅支持求解预览');
    expect(byId<HTMLButtonElement>('planar-btn-save')!.disabled).toBe(true);

    await wrapper.setProps({ projectId: PROJ_ID, projectName: '工程A', persistenceRevision: 2 });
    await clickId('planar-btn-prev');
    await clickId('planar-btn-solve');
    emitHost('planar2d:solve:result', makeSolveOk('art-old'));
    await flushPromises();
    await clickId('planar-btn-next');

    // Step 3 修改资产 ID -> 重求解失败时仍展示真实错误并允许原地重试
    await setInput('planar-input-asset-id', 'station-1-planar');
    await clickId('planar-btn-resolve-for-asset');
    emitHost('WebMessageRejected', { messageType: 'planar2d:solve', code: 'auth-required', errorMessage: 'expired' });
    await flushPromises();
    expect(byId('planar-solve-error')?.textContent).toContain('登录状态已失效');
    expect(byId<HTMLButtonElement>('planar-btn-resolve-for-asset')!.disabled).toBe(false);

    await clickId('planar-btn-resolve-for-asset');
    emitHost('planar2d:solve:result', makeSolveOk('art-new'));
    await flushPromises();
    expect(byId('planar-solve-error')).toBeNull();
    expect(byId<HTMLButtonElement>('planar-btn-save')!.disabled).toBe(false);

    await clickId('planar-btn-save');
    emitHost('planar2d:save:result', { success: false, code: 'conflict', message: 'PSV011: Project revision conflict.' });
    await flushPromises();
    expect(byId('planar-save-error')?.textContent).toContain('PSV011');
    expect(wrapper.emitted('saved')).toBeUndefined();
    expect(wrapper.emitted('update:open')).toBeUndefined();
    wrapper.unmount();
  });
});
