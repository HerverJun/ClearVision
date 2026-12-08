import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { createApp, nextTick } from 'vue';
import { createPinia, setActivePinia } from 'pinia';
import { createMemoryHistory, createRouter } from 'vue-router';
import {
  ImagePixelProbe,
  PIXEL_PROBE_OUTSIDE_MESSAGE,
} from '@/engine/features/flow-editor/imagePixelProbe.mjs';
import { screenClientPointToWorld } from '@/lib/canvasCoords';
import AppShell from '@/components/shell/AppShell.vue';
import NodePreviewPanel from '@/components/workspace/NodePreviewPanel.vue';
import WorkspaceView from '@/views/WorkspaceView.vue';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

function installCanvas2DStub(): () => void {
  const original = HTMLCanvasElement.prototype.getContext;
  const ctxStub: Record<string, unknown> = {
    setTransform: vi.fn(),
    scale: vi.fn(),
    clearRect: vi.fn(),
    fillRect: vi.fn(),
    strokeRect: vi.fn(),
    beginPath: vi.fn(),
    moveTo: vi.fn(),
    lineTo: vi.fn(),
    bezierCurveTo: vi.fn(),
    arc: vi.fn(),
    roundRect: vi.fn(),
    closePath: vi.fn(),
    fill: vi.fn(),
    stroke: vi.fn(),
    save: vi.fn(),
    restore: vi.fn(),
    translate: vi.fn(),
    fillText: vi.fn(),
    measureText: vi.fn(() => ({ width: 48 })),
    createLinearGradient: vi.fn(() => ({ addColorStop: vi.fn() })),
    setLineDash: vi.fn(),
    drawImage: vi.fn(),
    clip: vi.fn(),
    rect: vi.fn(),
  };
  HTMLCanvasElement.prototype.getContext = vi.fn(
    () => ctxStub as unknown as CanvasRenderingContext2D
  ) as unknown as typeof HTMLCanvasElement.prototype.getContext;
  return () => {
    HTMLCanvasElement.prototype.getContext = original;
  };
}

describe('Workbench v2.1 upgrades (V4 Teleport/Ctrl+S, V5 drop coords, V6 pixel probe & degradation)', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'test-token');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('V4: teleports workspace actions cleanly on workspace -> projects -> workspace cycle and fires Ctrl+S once', async () => {
    const restoreCanvas = installCanvas2DStub();
    let putProjectCalls = 0;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url.endsWith('/operators/library')) {
        return jsonResponse([]);
      }
      if (method === 'GET' && url.endsWith('/projects/proj-t')) {
        return jsonResponse({
          id: 'proj-t',
          name: 'TeleportCheck',
          persistenceRevision: 1,
          flow: { operators: [], connections: [] },
        });
      }
      if (method === 'PUT' && url.endsWith('/projects/proj-t')) {
        putProjectCalls += 1;
        return jsonResponse({ id: 'proj-t', name: 'TeleportCheck', persistenceRevision: 2 });
      }
      if (method === 'PUT' && url.endsWith('/projects/proj-t/flow')) {
        return jsonResponse({ projectId: 'proj-t', persistenceRevision: 2, flow: { operators: [], connections: [] } });
      }
      return jsonResponse({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    const DummyProjects = { template: '<div data-testid="dummy-projects">projects</div>' };
    const router = createRouter({
      history: createMemoryHistory(),
      routes: [
        { path: '/projects', name: 'projects', component: DummyProjects },
        { path: '/projects/:id/workspace', name: 'workspace', component: WorkspaceView },
      ],
    });
    await router.push('/projects/proj-t/workspace');
    await router.isReady();

    const Host = {
      components: { AppShell },
      template: '<AppShell><router-view /></AppShell>',
    };

    const container = document.createElement('div');
    document.body.appendChild(container);
    const pinia = createPinia();
    const app = createApp(Host);
    app.use(pinia);
    app.use(router);

    try {
      app.mount(container);
      await nextTick();
      await nextTick();

      const slot = container.querySelector('#studio-topbar-actions');
      expect(slot?.querySelectorAll('[data-testid="btn-save-project"]').length).toBe(1);

      // Leave workspace -> projects: teleported actions must be cleared
      await router.push('/projects');
      await nextTick();
      await nextTick();
      expect(slot?.querySelectorAll('[data-testid="btn-save-project"]').length).toBe(0);

      // Re-enter workspace: exactly 1 set of buttons, and single Ctrl+S triggers 1 save
      await router.push('/projects/proj-t/workspace');
      await nextTick();
      await nextTick();
      expect(slot?.querySelectorAll('[data-testid="btn-save-project"]').length).toBe(1);

      putProjectCalls = 0;
      window.dispatchEvent(new KeyboardEvent('keydown', { key: 's', ctrlKey: true, bubbles: true }));
      await new Promise((r) => setTimeout(r, 40));
      expect(putProjectCalls).toBe(1);
    } finally {
      app.unmount();
      container.remove();
      restoreCanvas();
    }
  });

  it('V5: maps drop client point accurately into world coordinates under non-unit scale and non-zero pan offset', () => {
    const canvasRect = { left: 320, top: 60 };
    const offset = { x: 140, y: -80 };
    const scale = 1.6;
    const clientX = 320 + 400; // 400px inside canvas -> 250 world units
    const clientY = 60 + 240;  // 240px inside canvas -> 150 world units

    const world = screenClientPointToWorld(clientX, clientY, canvasRect, offset, scale, {
      width: 70,
      height: 36,
    });

    // Expected: (140 + 400/1.6 - 70) = 320, (-80 + 240/1.6 - 36) = 34
    expect(world).toEqual({ x: 320, y: 34 });
  });

  it('V6: samples exact pixel RGB on known color-block image in fit and 1:1 scrolled modes, clears on letterbox, and labels output/input/omitted sources', async () => {
    // 1. Verify ImagePixelProbe on a known 4x2 color-block synthetic image:
    // Left half (x=0..1): pure red (220, 30, 40); Right half (x=2..3): pure green (20, 180, 90)
    const pixelMap = (x: number) => (x < 2 ? [220, 30, 40, 255] : [20, 180, 90, 255]);
    const probe = new ImagePixelProbe({
      createCanvas: () =>
        ({
          width: 4,
          height: 2,
          getContext: () => ({
            drawImage: vi.fn(),
            getImageData: (x: number) => ({ data: new Uint8ClampedArray(pixelMap(x)) }),
          }),
        }) as unknown as HTMLCanvasElement,
    });

    // Fit mode inside 400x400 square stage (aspect 2:1 image => rendered 400x200 centered vertically at top=100..300)
    const fitImg = {
      src: 'data:image/png;base64,KNOWN_BLOCKS',
      naturalWidth: 4,
      naturalHeight: 2,
      complete: true,
      getBoundingClientRect: () => ({ left: 0, top: 0, width: 400, height: 400, right: 400, bottom: 400 }),
    } as unknown as HTMLImageElement;

    // Inside red block (clientX=50 -> x=0, clientY=150 -> y=0)
    const fitRed = probe.probePoint({ clientX: 50, clientY: 150 }, fitImg);
    expect(fitRed.kind).toBe('pixel');
    expect(fitRed.mapped?.x).toBe(0);
    expect(fitRed.mapped?.y).toBe(0);
    expect(fitRed.message).toContain('RGB: 220,30,40');

    // Inside green block (clientX=350 -> x=3, clientY=250 -> y=1)
    const fitGreen = probe.probePoint({ clientX: 350, clientY: 250 }, fitImg);
    expect(fitGreen.kind).toBe('pixel');
    expect(fitGreen.mapped?.x).toBe(3);
    expect(fitGreen.mapped?.y).toBe(1);
    expect(fitGreen.message).toContain('RGB: 20,180,90');

    // Inside top black letterbox bar (clientY=30 < top 100) -> outside
    const fitLetterbox = probe.probePoint({ clientX: 200, clientY: 30 }, fitImg);
    expect(fitLetterbox.kind).toBe('outside');
    expect(fitLetterbox.message).toBe(PIXEL_PROBE_OUTSIDE_MESSAGE);

    // 1:1 mode after scrolling left by 1px (elementRect.left shifted by -1)
    const actualImg = {
      src: 'data:image/png;base64,KNOWN_BLOCKS',
      naturalWidth: 4,
      naturalHeight: 2,
      complete: true,
      getBoundingClientRect: () => ({ left: -1, top: 0, width: 4, height: 2, right: 3, bottom: 2 }),
    } as unknown as HTMLImageElement;

    // clientX=1.5 -> localX = 1.5 - (-1) = 2.5 -> pixel x=2 (green half)
    const actualGreen = probe.probePoint({ clientX: 1.5, clientY: 0.5 }, actualImg);
    expect(actualGreen.kind).toBe('pixel');
    expect(actualGreen.mapped?.x).toBe(2);
    expect(actualGreen.mapped?.y).toBe(0);
    expect(actualGreen.message).toContain('RGB: 20,180,90');

    // 2. Verify NodePreviewPanel renders distinct source badges for output / input-fallback / 8MiB omitted summary-only
    const cases = [
      {
        imageSourceKind: 'output' as const,
        result: { success: true, projectId: 'p', targetNodeId: 'n', outputImageBase64: 'AAA=' },
        previewWarning: null,
        expectedLabel: '输出图',
      },
      {
        imageSourceKind: 'input-fallback' as const,
        result: { success: true, projectId: 'p', targetNodeId: 'n', inputImageBase64: 'BBB=' },
        previewWarning: null,
        expectedLabel: '输入图（回退）',
      },
      {
        imageSourceKind: 'summary-only' as const,
        result: {
          success: true,
          projectId: 'p',
          targetNodeId: 'n',
          outputData: { _previewWarning: '输出图像过大，已省略图像载荷，仅保留结构化摘要。' },
        },
        previewWarning: '输出图像过大，已省略图像载荷，仅保留结构化摘要。',
        expectedLabel: '仅结果摘要',
      },
    ];

    for (const c of cases) {
      const el = document.createElement('div');
      document.body.appendChild(el);
      const app = createApp(NodePreviewPanel, {
        node: { id: 'n', type: 'Thresholding', title: '全局阈值处理' },
        loading: false,
        pendingDebounce: false,
        stale: false,
        autoPreviewEnabled: true,
        costPolicy: { level: 'light', autoPreviewAllowed: true, reason: null, timeoutMs: 15000 },
        result: c.result,
        error: null,
        previewWarning: c.previewWarning,
        imageSourceKind: c.imageSourceKind,
        lastUpdatedAt: '20:00:00',
      });
      app.mount(el);
      await nextTick();
      expect(el.querySelector('[data-testid="preview-source-badge"]')?.textContent?.trim()).toBe(c.expectedLabel);
      if (c.previewWarning) {
        expect(el.querySelector('[data-testid="preview-omitted-warning"]')?.textContent).toContain('已省略图像载荷');
      }
      app.unmount();
      el.remove();
    }
  });
});
