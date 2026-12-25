import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { mount } from '@vue/test-utils';
import { nextTick } from 'vue';
import NodePreviewPanel from '@/components/workspace/NodePreviewPanel.vue';
import { resolvePreviewCameraSourceNodeId } from '@/lib/useWorkspacePreview';
import { useWorkspaceStore } from '@/stores/workspace';
import type { ProjectFlowData } from '@/types/studio';

const jsonResponse = (body: unknown, status = 200): Response =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function buildCameraFlow(sourceType = 'Camera', isEnabled = true): ProjectFlowData {
  return {
    operators: [
      {
        id: 'cam-1',
        name: '相机采图',
        type: 'ImageAcquisition',
        isEnabled,
        parameters: [
          { name: 'SourceType', value: sourceType },
          { name: 'CameraId', value: 'binding-cam-1' },
        ],
      },
      {
        id: 'th-1',
        name: '阈值分割',
        type: 'Thresholding',
        isEnabled: true,
        parameters: [{ name: 'Threshold', value: 128 }],
      },
      {
        id: 'blob-1',
        name: 'Blob分析',
        type: 'BlobAnalysis',
        isEnabled: true,
        parameters: [{ name: 'MinArea', value: 10 }],
      },
    ],
    connections: [
      { id: 'c1', sourceOperatorId: 'cam-1', targetOperatorId: 'th-1' },
      { id: 'c2', sourceOperatorId: 'th-1', targetOperatorId: 'blob-1' },
    ],
  };
}

describe('Preview camera source resolution & captured frame bridge', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'test-token');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('resolves unique enabled upstream camera root and ignores file/disabled/non-root/multi-camera sources', () => {
    const cameraFlow = buildCameraFlow('Camera', true);
    expect(resolvePreviewCameraSourceNodeId(cameraFlow, 'blob-1')).toBe('cam-1');
    expect(resolvePreviewCameraSourceNodeId(cameraFlow, 'cam-1')).toBe('cam-1');
    expect(resolvePreviewCameraSourceNodeId(buildCameraFlow('File', true), 'blob-1')).toBeNull();
    expect(resolvePreviewCameraSourceNodeId(buildCameraFlow('Camera', false), 'blob-1')).toBeNull();

    const nonRootFlow: ProjectFlowData = {
      operators: [{ id: 'pre-1', type: 'ImageResize', isEnabled: true, parameters: [] }, ...cameraFlow.operators],
      connections: [{ id: 'c0', sourceOperatorId: 'pre-1', targetOperatorId: 'cam-1' }, ...cameraFlow.connections],
    };
    expect(resolvePreviewCameraSourceNodeId(nonRootFlow, 'blob-1')).toBeNull();

    const dualCameraFlow: ProjectFlowData = {
      operators: [
        ...cameraFlow.operators,
        { id: 'cam-2', type: 'ImageAcquisition', isEnabled: true, parameters: [{ name: 'SourceType', value: 'Camera' }] },
      ],
      connections: [...cameraFlow.connections, { id: 'c3', sourceOperatorId: 'cam-2', targetOperatorId: 'blob-1' }],
    };
    expect(resolvePreviewCameraSourceNodeId(dualCameraFlow, 'blob-1')).toBeNull();
  });

  it('sends inputImageSourceNodeId + inputImageBase64 to /flows/preview-node when previewing downstream of camera', async () => {
    const cameraFlow = buildCameraFlow('Camera', true);
    const previewBodies: Array<Record<string, unknown>> = [];

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url.endsWith('/projects/proj-cam')) {
          return jsonResponse({ id: 'proj-cam', name: 'CamProj', persistenceRevision: 3, flow: cameraFlow });
        }
        if (url.endsWith('/flows/preview-node')) {
          const body = JSON.parse(String(init?.body)) as Record<string, unknown>;
          previewBodies.push(body);
          return jsonResponse({
            success: true,
            projectId: 'proj-cam',
            targetNodeId: body.targetNodeId,
            executionTimeMs: 18,
            outputImageBase64: 'OUT_B64',
          });
        }
        return jsonResponse({}, 404);
      })
    );

    const store = useWorkspaceStore();
    await store.openProject('proj-cam');
    store.setFlowSnapshotProvider(() => cameraFlow);
    store.setSelectedNode({ id: 'blob-1', type: 'BlobAnalysis', parameters: [{ name: 'MinArea', value: 10 }] });

    await store.previewNode('blob-1');
    expect(previewBodies).toHaveLength(1);
    expect(previewBodies[0]).not.toHaveProperty('inputImageSourceNodeId');
    expect(previewBodies[0]?.inputImageBase64).toBeUndefined();

    store.setPreviewInputImage('TEST_IMG_BASE64', 'sample.png');
    await vi.waitFor(() => expect(previewBodies).toHaveLength(2));
    expect(previewBodies[1]?.targetNodeId).toBe('blob-1');
    expect(previewBodies[1]?.inputImageSourceNodeId).toBe('cam-1');
    expect(previewBodies[1]?.inputImageBase64).toBe('TEST_IMG_BASE64');
  });

  it('shows camera guidance in NodePreviewPanel and captures a frame via /cameras/soft-trigger-capture', async () => {
    const cameraFlow = buildCameraFlow('Camera', true);
    const capturedBodies: Array<Record<string, unknown>> = [];

    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        if (String(input).endsWith('/cameras/soft-trigger-capture')) {
          capturedBodies.push(JSON.parse(String(init?.body)) as Record<string, unknown>);
          return new Response(new Uint8Array([137, 80, 78, 71]), {
            status: 200,
            headers: { 'Content-Type': 'image/png' },
          });
        }
        return jsonResponse({}, 404);
      })
    );

    const panel = mount(NodePreviewPanel, {
      props: {
        node: { id: 'blob-1', type: 'BlobAnalysis', title: 'Blob分析' },
        flow: cameraFlow,
        loading: false,
        pendingDebounce: false,
        stale: false,
        autoPreviewEnabled: true,
        costPolicy: { level: 'light', autoPreviewAllowed: true, reason: null, timeoutMs: 15000 },
        result: null,
        error: null,
        previewWarning: null,
        imageSourceKind: 'summary-only',
        lastUpdatedAt: null,
        inputImageBase64: null,
      },
    });
    await nextTick();

    expect(panel.find('[data-testid="preview-camera-source-notice"]').exists()).toBe(true);
    await panel.get('[data-testid="btn-capture-camera-preview"]').trigger('click');
    await vi.waitFor(() => expect(panel.emitted('select-input-image')).toHaveLength(1));

    expect(capturedBodies).toEqual([{ cameraBindingId: 'binding-cam-1' }]);
    const emitted = panel.emitted('select-input-image')![0]![0] as { base64: string; fileName: string };
    expect(emitted.base64).toBe('iVBORw==');
    expect(emitted.fileName).toContain('binding-cam-1');

    await panel.setProps({ inputImageBase64: emitted.base64 });
    expect(panel.find('[data-testid="preview-camera-source-notice"]').exists()).toBe(false);
    panel.unmount();
  });
});
