import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { mount, flushPromises } from '@vue/test-utils';
import { nextTick } from 'vue';
import PlanarCalibrationWizardDialog from '@/components/settings/PlanarCalibrationWizardDialog.vue';
import CameraPreviewPanel from '@/components/settings/CameraPreviewPanel.vue';
import { isPlanarHostAvailable, PlanarCalibrationBridgeError, solvePlanarCalibration } from '@/lib/planarCalibrationBridge';
import type { CameraBindingConfig, CameraFrameResult } from '@/types/camera';

const jsonRes = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const byId = <T extends HTMLElement = HTMLElement>(id: string) => document.body.querySelector(`[data-testid="${id}"]`) as T | null;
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

const makeSolveDraftRes = (artifactId: string | null) => ({
  success: true,
  lastSolveResult: {
    success: true,
    accepted: Boolean(artifactId),
    matrix: [[0.05, 0, 5], [0, 0.05, 15]],
    meanError: 0.02,
    maxError: 0.03,
  },
  artifacts: artifactId ? [{ artifactId, kind: 'planar2dSolveBundle', role: 'calibration-solve-provenance.v1', pathHint: '$', contentType: 'application/json', length: 64, sha256: 'abc', createdAtUtc: '', expiresAtUtc: '' }] : [],
});

async function addThreePoints(): Promise<void> {
  for (const [px, py, hx, hy] of [['100', '100', '10', '20'], ['300', '200', '20', '25'], ['500', '400', '30', '35']]) {
    await setInput('planar-input-px', px); await setInput('planar-input-py', py);
    await setInput('planar-input-hx', hx); await setInput('planar-input-hy', hy);
    await clickId('planar-btn-add-point');
  }
}

describe('M2C-B / M5: 平面比例偏移标定向导与 HTTP CalibrationDraft 契约', () => {
  beforeEach(() => {
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('works over HTTP without WebView2 host and opens planar dialog from CameraPreviewPanel', async () => {
    expect(isPlanarHostAvailable()).toBe(true);

    const wrapper = mount(PlanarCalibrationWizardDialog, {
      props: { open: true, binding: BINDING, previewFrame: FRAME, capturing: false, canCapture: true, projectId: PROJ_ID, projectName: '工程A', persistenceRevision: 3, canEditProject: true },
    });
    await nextTick();
    expect(byId('planar-host-unavailable-banner')).toBeNull();
    await addThreePoints();
    await clickId('planar-btn-next');
    expect(byId<HTMLButtonElement>('planar-btn-solve')!.disabled).toBe(false);
    wrapper.unmount();

    const preview = mount(CameraPreviewPanel, {
      props: { binding: BINDING, previewRunning: false, previewSession: null, previewFrame: FRAME, previewError: '', actualFps: null, capturing: false, canPreview: true, canCapture: true },
    });
    expect(preview.find('[data-testid="btn-calibration-placeholder"]').exists()).toBe(false);
    await preview.get('[data-testid="btn-open-planar-calibration"]').trigger('click');
    expect(preview.emitted('openPlanarCalibration')).toHaveLength(1);
    preview.unmount();
  });

  it('collects 3 points, solves via HTTP draft endpoint, displays metrics & saves asset', async () => {
    const requests: Array<{ url: string; body: Record<string, unknown> }> = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const body = init?.body ? (JSON.parse(String(init.body)) as Record<string, unknown>) : {};
      requests.push({ url, body });
      if (url.endsWith('/calibration/npoint-draft/solve')) return jsonRes(makeSolveDraftRes('art-123'));
      if (url.endsWith(`/projects/${PROJ_ID}/calibration-assets/from-draft`)) {
        return jsonRes({
          success: true, message: 'ok', projectId: PROJ_ID, persistenceRevision: 6,
          asset: { assetId: 'planar-scale-offset', kind: 'CalibrationBundleV2', version: '2.0', producer: 'PlanarScaleOffsetCalibrationService', sourceDraftSessionId: '', imageIdentity: 'cam-1', contentHash: 'h', projectRevision: 6, createdAtUtc: '', updatedAtUtc: '', status: 'authority', payload: {} },
        });
      }
      return jsonRes({}, 404);
    }));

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
    await flushPromises();
    expect(requests[0]!.url).toContain('/calibration/npoint-draft/solve');
    expect(requests[0]!.body).toMatchObject({ projectId: PROJ_ID, imageIdentity: 'cam-1' });
    expect(byId('planar-acceptance-badge')?.textContent).toContain('达标通过');
    expect(byId('planar-metric-rmse')?.textContent).toContain('0.0200 mm');
    expect(byId('planar-metric-mean-count')?.textContent).toContain('3点');

    await clickId('planar-btn-next');
    await clickId('planar-btn-save');
    await flushPromises();
    expect(requests[1]!.url).toContain(`/projects/${PROJ_ID}/calibration-assets/from-draft`);
    expect(requests[1]!.body).toMatchObject({ solveArtifactId: 'art-123', expectedPersistenceRevision: 5, assetId: 'planar-scale-offset', imageIdentity: 'cam-1' });
    expect(wrapper.emitted('saved')?.[0]?.[0]).toMatchObject({ projectId: PROJ_ID, persistenceRevision: 6, asset: { assetId: 'planar-scale-offset' } });
    wrapper.unmount();
  });

  it('handles HTTP error, no-project preview, Step 3 re-solve error+retry, and 409 conflict', async () => {
    let solveFail: number | null = null;
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/calibration/npoint-draft/solve')) {
        if (solveFail === 403) return jsonRes({ message: '缺少权限' }, 403);
        if (solveFail === 401) return jsonRes({ message: '登录状态已失效' }, 401);
        return jsonRes(makeSolveDraftRes('art-new'));
      }
      if (url.endsWith(`/projects/${PROJ_ID}/calibration-assets/from-draft`)) {
        return jsonRes({ message: 'Project revision conflict.' }, 409);
      }
      return jsonRes({}, 404);
    }));

    solveFail = 403;
    await expect(solvePlanarCalibration({ points: [], projectId: PROJ_ID, sessionId: 's2', assetId: 'planar-scale-offset', cameraBindingId: 'cam-1' })).rejects.toThrow(PlanarCalibrationBridgeError);

    solveFail = null;
    const wrapper = mount(PlanarCalibrationWizardDialog, {
      props: { open: true, binding: BINDING, previewFrame: FRAME, capturing: false, canCapture: true, projectId: null, projectName: null, persistenceRevision: null, canEditProject: true },
    });
    await nextTick();
    await addThreePoints();
    await clickId('planar-btn-next');
    await clickId('planar-btn-solve');
    await flushPromises();
    await clickId('planar-btn-next');
    expect(byId('planar-save-context-hint')?.textContent).toContain('当前未打开工程，仅支持求解预览');
    expect(byId<HTMLButtonElement>('planar-btn-save')!.disabled).toBe(true);

    await wrapper.setProps({ projectId: PROJ_ID, projectName: '工程A', persistenceRevision: 2 });
    await clickId('planar-btn-prev');
    await clickId('planar-btn-solve');
    await flushPromises();
    await clickId('planar-btn-next');

    solveFail = 401;
    await setInput('planar-input-asset-id', 'station-1-planar');
    await clickId('planar-btn-resolve-for-asset');
    await flushPromises();
    expect(byId('planar-solve-error')?.textContent).toContain('登录状态已失效');
    expect(byId<HTMLButtonElement>('planar-btn-resolve-for-asset')!.disabled).toBe(false);

    solveFail = null;
    await clickId('planar-btn-resolve-for-asset');
    await flushPromises();
    expect(byId('planar-solve-error')).toBeNull();
    expect(byId<HTMLButtonElement>('planar-btn-save')!.disabled).toBe(false);

    await clickId('planar-btn-save');
    await flushPromises();
    expect(byId('planar-save-error')?.textContent).toContain('版本冲突');
    expect(wrapper.emitted('saved')).toBeUndefined();
    expect(wrapper.emitted('update:open')).toBeUndefined();
    wrapper.unmount();
  });
});
