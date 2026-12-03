import { describe, it, expect, vi } from 'vitest';
import { createApp, nextTick, reactive } from 'vue';
import { createHostedFlowCanvasAdapter } from '@legacy/core/canvas/flowCanvasAdapter.js';
import FlowCanvasHost from '@/components/workspace/FlowCanvasHost.vue';

function createMockCanvasElement(id: string): HTMLCanvasElement {
  const parent = document.createElement('div');
  Object.defineProperty(parent, 'clientWidth', { value: 960, configurable: true });
  Object.defineProperty(parent, 'clientHeight', { value: 600, configurable: true });

  const canvas = document.createElement('canvas');
  canvas.id = id;
  canvas.getBoundingClientRect = () =>
    ({ left: 0, top: 0, width: 960, height: 600, right: 960, bottom: 600, x: 0, y: 0, toJSON: () => ({}) } as DOMRect);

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

  canvas.getContext = vi.fn(() => ctxStub as unknown as CanvasRenderingContext2D) as unknown as typeof canvas.getContext;
  parent.appendChild(canvas);
  document.body.appendChild(parent);
  return canvas;
}

describe('FlowCanvas adapter enter -> leave -> re-enter lifecycle', () => {
  it('cleans up keydown listener and context menu cleanly so re-mount runs shortcuts once', () => {
    const canvasId = 'lifecycle-test-canvas';
    const canvas = createMockCanvasElement(canvasId);
    let runCount = 0;

    try {
      // First mount
      const first = createHostedFlowCanvasAdapter(canvasId, {
        canvasOptions: {
          onRunNode: () => {
            runCount += 1;
          },
        },
      });
      const firstNode = first.addNode('Thresholding', 120, 120, { title: '二值化' });
      first.selectNode(String(firstNode.id));
      const firstDeleteSpy = vi.fn(() => true);
      (first.raw as unknown as { onSelectionDeleteRequested: () => boolean }).onSelectionDeleteRequested = firstDeleteSpy;

      // Open context menu then dispose immediately (leave workspace)
      (first.raw as unknown as { showNodeContextMenu: (x: number, y: number, id: string) => void }).showNodeContextMenu(
        100,
        100,
        String(firstNode.id)
      );
      expect(document.querySelectorAll('.flow-context-menu').length).toBe(1);

      first.dispose();
      expect(document.querySelectorAll('.flow-context-menu').length).toBe(0);

      // Re-mount into workspace
      const second = createHostedFlowCanvasAdapter(canvasId, {
        canvasOptions: {
          onRunNode: () => {
            runCount += 1;
          },
        },
      });
      const secondNode = second.addNode('BlobAnalysis', 160, 160, { title: 'Blob分析' });
      second.selectNode(String(secondNode.id));
      const secondDeleteSpy = vi.fn(() => true);
      (second.raw as unknown as { onSelectionDeleteRequested: () => boolean }).onSelectionDeleteRequested = secondDeleteSpy;

      // Dispatch Delete shortcut once: only second instance should respond
      window.dispatchEvent(new KeyboardEvent('keydown', { key: 'Delete', bubbles: true }));
      expect(firstDeleteSpy).toHaveBeenCalledTimes(0);
      expect(secondDeleteSpy).toHaveBeenCalledTimes(1);

      // Context menu & injected onRunNode still work cleanly on re-entered instance
      (second.raw as unknown as { showNodeContextMenu: (x: number, y: number, id: string) => void }).showNodeContextMenu(
        120,
        120,
        String(secondNode.id)
      );
      expect(document.querySelectorAll('.flow-context-menu').length).toBe(1);
      (second.raw as unknown as { runNode: (id: string) => void }).runNode(String(secondNode.id));
      expect(runCount).toBe(1);

      second.dispose();
      expect(document.querySelectorAll('.flow-context-menu').length).toBe(0);
    } finally {
      canvas.parentElement?.remove();
    }
  });

  it('mounts FlowCanvasHost with a Vue reactive Proxy flow without structuredClone DataCloneError', async () => {
    const container = document.createElement('div');
    Object.defineProperty(container, 'clientWidth', { value: 960, configurable: true });
    Object.defineProperty(container, 'clientHeight', { value: 600, configurable: true });
    document.body.appendChild(container);

    const originalGetContext = HTMLCanvasElement.prototype.getContext;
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
    HTMLCanvasElement.prototype.getContext = vi.fn(() => ctxStub as unknown as CanvasRenderingContext2D) as unknown as typeof HTMLCanvasElement.prototype.getContext;

    const reactiveFlow = reactive({
      operators: [
        {
          id: 'op-1',
          name: '全局阈值处理',
          type: 'Thresholding',
          x: 200,
          y: 160,
          isEnabled: true,
          parameters: [{ name: 'Threshold', dataType: 'double', value: 128 }],
        },
      ],
      connections: [],
    });

    const app = createApp(FlowCanvasHost, {
      flow: reactiveFlow,
      operatorMap: new Map(),
    });

    try {
      const vm = app.mount(container) as unknown as {
        serializeFlow: () => { operators: Array<{ id: string; parameters?: Array<{ name: string; value: unknown }> }> } | null;
      };
      await nextTick();
      const serialized = vm.serializeFlow();
      expect(serialized?.operators).toHaveLength(1);
      expect(serialized?.operators[0].id).toBe('op-1');
    } finally {
      app.unmount();
      container.remove();
      HTMLCanvasElement.prototype.getContext = originalGetContext;
    }
  });
});
