import { afterEach, describe, expect, it, vi } from 'vitest';
import {
  arePortTypesCompatible,
  buildPortTooltipModel,
  findIncompatibleFlowEdges,
  getPortTypeColor,
  getPortTypeMismatchMessage,
} from '@/engine/core/canvas/portTypeCompatibility.mjs';
import {
  deserializeFlowToGraph,
  validateAndBuildEdge,
  type StudioFlowNode,
} from '@/lib/flowGraphBridge';
import { formatCsvField, formatCsvRow, sanitizeCsvText } from '@/engine/shared/csvSanitizer.js';
import { getOperatorPreviewCostPolicy } from '@/lib/previewCostPolicy';
import type { ProjectFlowData } from '@/types/studio';

describe('Shared @legacy底座: WebMessage auth, port compatibility, CSV sanitizer & preview cost', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    vi.resetModules();
    delete (window as unknown as Record<string, unknown>).chrome;
    delete (globalThis as unknown as Record<string, unknown>).CV_DEBUG_WEBMESSAGE;
    window.sessionStorage.clear();
    window.localStorage.clear();
  });

  it('attaches session token centrally on WebMessageBridge, rotates binding on logout, and redacts debug logs', async () => {
    const postedMessages: Array<Record<string, unknown>> = [];
    (window as unknown as Record<string, unknown>).chrome = {
      webview: {
        addEventListener: vi.fn(),
        removeEventListener: vi.fn(),
        postMessage: (msg: Record<string, unknown>) => postedMessages.push(structuredClone(msg)),
      },
    };

    const authStorage = await import('@/engine/features/auth/authStorage.js');
    const { default: bridge } = await import('@/engine/core/messaging/webMessageBridge.js');

    const debugLines: string[] = [];
    vi.spyOn(console, 'debug').mockImplementation((...args: unknown[]) => {
      debugLines.push(args.map((v) => (typeof v === 'string' ? v : JSON.stringify(v))).join(' '));
    });
    (globalThis as unknown as Record<string, unknown>).CV_DEBUG_WEBMESSAGE = true;

    try {
      authStorage.storeAuthSession('secret-owner-a-token', { userId: 'owner-a' });
      await bridge.sendMessage('PickFileCommand', { payload: { purpose: 'calibration-image' } });

      const command = [...postedMessages].reverse().find((m) => m.messageType === 'PickFileCommand');
      expect(command).toBeDefined();
      const bridgeMeta = command!.bridge as Record<string, unknown>;
      expect(bridgeMeta.token).toBe('secret-owner-a-token');
      expect(String(bridgeMeta.bindingId ?? '').trim().length).toBeGreaterThan(0);
      expect(Object.hasOwn(command!, 'token')).toBe(false);
      expect(Object.hasOwn(command!.payload as object, 'token')).toBe(false);
      const prevBinding = bridgeMeta.bindingId;

      const pending = bridge.sendMessage('PickFileCommand', { payload: {} }, true);
      authStorage.clearAuthSession();
      const err = await pending.then(() => null, (e: Error) => e);
      expect(err?.message ?? '').toMatch(/Authentication binding changed/);
      expect(bridge.bindingId).not.toBe(prevBinding);
      expect(authStorage.getStoredToken()).toBeNull();

      const logoutEvt = [...postedMessages].reverse().find((m) => m.messageType === 'BridgeBindingChanged');
      expect((logoutEvt?.bridge as Record<string, unknown>)?.token).toBe('');

      authStorage.storeAuthSession('secret-debug-token', { userId: 'owner-b' });
      debugLines.length = 0;
      bridge.mockMode = true;
      await bridge.sendMessage('DebugRedactionProbe', { payload: { value: 1 } });
      expect(debugLines.join('\n')).not.toContain('secret-debug-token');
      expect(debugLines.join('\n')).toContain('DebugRedactionProbe');
    } finally {
      bridge.clearPendingRequests?.(new Error('cleanup'));
      authStorage.clearAuthSession();
    }
  });

  it('keeps Region port compatibility strict and reports actionable mismatch messages & tooltips', () => {
    expect(arePortTypesCompatible('Contour', 'Region')).toBe(false);
    expect(arePortTypesCompatible('Image', 'Region')).toBe(false);
    expect(arePortTypesCompatible('BlobList', 'Region')).toBe(false);
    expect(arePortTypesCompatible('Region', 'Region')).toBe(true);
    expect(arePortTypesCompatible('Any', 'Region')).toBe(true);
    expect(getPortTypeColor('Contour')).not.toBe(getPortTypeColor('Region'));

    const contourMsg = getPortTypeMismatchMessage('Contour', 'Region');
    expect(contourMsg).toMatch(/Contour\/轮廓/);
    expect(contourMsg).toMatch(/BinaryImageToRegion/);

    const tooltip = buildPortTooltipModel(
      { name: 'Region', displayName: '输入区域', dataType: 'Region', isRequired: true, description: '区域形态学主输入。' },
      { direction: 'input' }
    );
    expect(tooltip.text).toMatch(/输入区域（Region）/);
    expect(tooltip.text).toMatch(/必填：是/);
  });

  it('diagnoses incompatible legacy edges on load without throwing while allowing Any wildcard edges', () => {
    const legacyFlow: ProjectFlowData = {
      operators: [
        {
          id: 'op-src',
          name: '上游输出',
          type: 'Thresholding',
          x: 40,
          y: 80,
          isEnabled: true,
          inputPorts: [],
          outputPorts: [
            { id: 'out-img', name: 'Image', dataType: 'Image' },
            { id: 'out-any', name: 'Value', dataType: 'Any' },
          ],
          parameters: [],
        },
        {
          id: 'op-dst',
          name: '区域闭运算',
          type: 'RegionClosing',
          x: 320,
          y: 80,
          isEnabled: true,
          inputPorts: [
            { id: 'in-reg-bad', name: 'Region', dataType: 'Region', isRequired: true },
            { id: 'in-reg-any', name: 'FallbackRegion', dataType: 'Region', isRequired: false },
          ],
          outputPorts: [],
          parameters: [],
        },
      ],
      connections: [
        {
          id: 'conn-bad',
          sourceOperatorId: 'op-src',
          sourcePortId: 'out-img',
          targetOperatorId: 'op-dst',
          targetPortId: 'in-reg-bad',
        },
        {
          id: 'conn-any',
          sourceOperatorId: 'op-src',
          sourcePortId: 'out-any',
          targetOperatorId: 'op-dst',
          targetPortId: 'in-reg-any',
        },
      ],
    };

    const { nodes, edges } = deserializeFlowToGraph(legacyFlow);
    expect(edges).toHaveLength(2);

    const badEdge = edges.find((e) => e.id === 'conn-bad')!;
    expect(badEdge.data?.isCompatible).toBe(false);
    expect(badEdge.data?.incompatibilityMessage).toMatch(/BinaryImageToRegion/);

    const anyEdge = edges.find((e) => e.id === 'conn-any')!;
    expect(anyEdge.data?.isCompatible).toBe(true);
    expect(anyEdge.data?.incompatibilityMessage).toBeUndefined();

    const diagnostics = findIncompatibleFlowEdges(nodes, edges);
    expect(diagnostics).toHaveLength(1);
    expect(diagnostics[0]?.edgeId).toBe('conn-bad');
    expect(diagnostics[0]?.sourceType).toBe('Image');
    expect(diagnostics[0]?.targetType).toBe('Region');
  });

  it('keeps canonicalization consistent across deserialize coloring, diagnostics, and interactive edge gate', () => {
    const rawNodes: StudioFlowNode[] = [
      {
        id: 'n-blob',
        type: 'operator',
        position: { x: 0, y: 0 },
        data: {
          title: 'Blob',
          operatorType: 'BlobAnalysis',
          category: '',
          color: '#000',
          disabled: false,
          inputs: [],
          outputs: [{ id: 'p-blobs', name: 'Blobs', displayName: 'Blobs', description: '', type: 'Any', dataType: 'Any', isRequired: false }],
          parameters: [],
        },
      },
      {
        id: 'n-reg',
        type: 'operator',
        position: { x: 200, y: 0 },
        data: {
          title: 'RegionMorph',
          operatorType: 'RegionErosion',
          category: '',
          color: '#000',
          disabled: false,
          inputs: [{ id: 'p-reg', name: 'Region', displayName: 'Region', description: '', type: '13', dataType: '13', isRequired: true }],
          outputs: [],
          parameters: [],
        },
      },
    ];

    const gate = validateAndBuildEdge(
      { source: 'n-blob', target: 'n-reg', sourceHandle: 'p-blobs', targetHandle: 'p-reg' },
      rawNodes,
      []
    );
    expect(gate.ok).toBe(false);
    if (!gate.ok) expect(gate.message).toMatch(/BinaryImageToRegion/);

    const diagnostics = findIncompatibleFlowEdges(rawNodes, [
      { id: 'e-legacy', source: 'n-blob', target: 'n-reg', sourceHandle: 'p-blobs', targetHandle: 'p-reg' },
    ]);
    expect(diagnostics).toHaveLength(1);
    expect(diagnostics[0]?.sourceType).toBe('BlobList');
    expect(diagnostics[0]?.targetType).toBe('Region');
  });

  it('sanitizes spreadsheet formula injection prefixes and escapes CSV quotes/newlines', () => {
    for (const dangerous of ['=SUM(A1:A2)', '+1+2', '-cmd|calc', '@A1', '  =1+1', '\t+2']) {
      expect(sanitizeCsvText(dangerous)).toBe(`'${dangerous}`);
    }
    expect(sanitizeCsvText('normal_text')).toBe('normal_text');
    expect(sanitizeCsvText(null)).toBe('');
    expect(formatCsvField('a,"b"\nc')).toBe('"a,""b""\nc"');
    expect(formatCsvRow(['OK', '=1+1', 'x,y'])).toBe('OK,\'=1+1,"x,y"');
  });

  it('classifies high-cost vs light operators for node preview cost policy', () => {
    const heavy = getOperatorPreviewCostPolicy({ type: 'DeepLearning' });
    expect(heavy.level).toBe('high');
    expect(heavy.autoPreviewAllowed).toBe(false);
    expect(heavy.timeoutMs).toBeGreaterThanOrEqual(30000);

    const light = getOperatorPreviewCostPolicy({ type: 'Thresholding' });
    expect(light.level).toBe('light');
    expect(light.autoPreviewAllowed).toBe(true);
  });
});
