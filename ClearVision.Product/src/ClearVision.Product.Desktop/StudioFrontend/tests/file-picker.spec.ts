import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { mount } from '@vue/test-utils';
import { nextTick } from 'vue';
import ParameterPanel from '@/components/workspace/ParameterPanel.vue';
import {
  ALL_FILES_FILTER,
  FILE_PICKED_EVENT,
  IMAGE_FILE_FILTER,
  JSON_CONFIG_FILTER,
  ONNX_MODEL_FILTER,
  PICK_FILE_COMMAND,
  PICK_FILE_COMMAND_RESULT,
  WEB_MESSAGE_REJECTED,
  isPathLikeParameter,
  resolveFilePickerFilter,
} from '@/lib/filePicker';
import type { FlowOperatorNode, OperatorMetadata } from '@/types/studio';

const { bridgeHandlers, mockBridge } = vi.hoisted(() => {
  const handlers = new Map<string, Set<(payload: Record<string, unknown>) => void>>();
  const bridge = {
    mockMode: false,
    sendMessage: vi.fn(async () => undefined),
    on: vi.fn((type: string, handler: (payload: Record<string, unknown>) => void) => {
      let set = handlers.get(type);
      if (!set) {
        set = new Set();
        handlers.set(type, set);
      }
      set.add(handler);
      return () => {
        set?.delete(handler);
      };
    }),
    off: vi.fn((type: string, handler?: ((payload: Record<string, unknown>) => void) | null) => {
      if (!handler) {
        handlers.delete(type);
        return;
      }
      handlers.get(type)?.delete(handler);
    }),
  };
  return { bridgeHandlers: handlers, mockBridge: bridge };
});

vi.mock('@/engine/core/messaging/webMessageBridge.js', () => ({
  default: mockBridge,
}));

function emitHostEvent(type: string, payload: Record<string, unknown>): void {
  const set = bridgeHandlers.get(type);
  if (!set) return;
  for (const handler of [...set]) {
    handler(payload);
  }
}

function setWebView2Available(available: boolean): void {
  const win = window as unknown as { chrome?: { webview?: Record<string, unknown> } };
  if (available) {
    win.chrome = { webview: { postMessage: vi.fn() } };
    mockBridge.mockMode = false;
  } else {
    delete win.chrome;
    mockBridge.mockMode = true;
  }
}

const IMAGE_ACQ_META: OperatorMetadata = {
  type: 'ImageAcquisition',
  displayName: '图像采集',
  category: '采集',
  parameters: [
    {
      name: 'SourceType',
      displayName: '采集源',
      dataType: 'enum',
      defaultValue: 'Camera',
      options: [
        { label: '文件', value: 'File' },
        { label: '相机', value: 'Camera' },
      ],
    },
    {
      name: 'FilePath',
      displayName: '文件路径',
      dataType: 'file',
      defaultValue: '',
    },
  ],
};

function makeImageAcqNode(id: string, sourceType: string, filePath: string): FlowOperatorNode {
  return {
    id,
    name: `图像采集_${id}`,
    type: 'ImageAcquisition',
    parameters: [
      { name: 'SourceType', dataType: 'enum', value: sourceType },
      { name: 'FilePath', dataType: 'file', value: filePath },
    ],
  };
}

describe('ParameterPanel native file picker protocol & stale-callback guards', () => {
  beforeEach(() => {
    bridgeHandlers.clear();
    mockBridge.sendMessage.mockClear();
    mockBridge.on.mockClear();
    setWebView2Available(true);
  });

  afterEach(() => {
    setWebView2Available(false);
    vi.restoreAllMocks();
  });

  it('resolves path-like parameters and purpose-specific filters while always keeping All Files|*.*', () => {
    expect(isPathLikeParameter({ name: 'FilePath', dataType: 'file' })).toBe(true);
    expect(isPathLikeParameter({ name: 'ModelPath', dataType: 'string' })).toBe(true);
    expect(isPathLikeParameter({ name: 'OutputPath', dataType: 'string' })).toBe(true);
    expect(isPathLikeParameter({ name: 'SavePath', dataType: 'string' })).toBe(true);
    expect(isPathLikeParameter({ name: 'IpAddress', dataType: 'string' })).toBe(false);

    const imgFilter = resolveFilePickerFilter({ name: 'FilePath', dataType: 'file' }, 'ImageAcquisition');
    const onnxFilter = resolveFilePickerFilter({ name: 'ModelPath', dataType: 'string' }, 'DeepLearning');
    const jsonFilter = resolveFilePickerFilter({ name: 'CalibrationConfigPath', dataType: 'string' }, 'CameraCalibration');
    const genericFilter = resolveFilePickerFilter({ name: 'OutputPath', dataType: 'string' }, 'ResultOutput');

    expect(imgFilter).toBe(IMAGE_FILE_FILTER);
    expect(onnxFilter).toBe(ONNX_MODEL_FILTER);
    expect(jsonFilter).toBe(JSON_CONFIG_FILTER);
    expect(genericFilter).toBe(ALL_FILES_FILTER);

    for (const f of [imgFilter, onnxFilter, jsonFilter, genericFilter]) {
      expect(f).toContain('All Files|*.*');
    }
  });

  it('commits FilePath and SourceType=File in a single batch edit when ImageAcquisition picks an image', async () => {
    const nodeA = makeImageAcqNode('node-a', 'Camera', '');
    const wrapper = mount(ParameterPanel, {
      props: {
        projectId: 'proj-1',
        node: nodeA,
        metadata: IMAGE_ACQ_META,
      },
    });

    const pickBtn = wrapper.get('[data-testid="param-pick-file-FilePath"]');
    await pickBtn.trigger('click');

    // Duplicate click while waiting must not issue a second PickFileCommand
    await pickBtn.trigger('click');
    expect(mockBridge.sendMessage).toHaveBeenCalledTimes(1);
    expect(mockBridge.sendMessage).toHaveBeenCalledWith(PICK_FILE_COMMAND, {
      parameterName: 'FilePath',
      filter: IMAGE_FILE_FILTER,
    });
    expect(pickBtn.attributes('disabled')).toBeDefined();

    emitHostEvent(FILE_PICKED_EVENT, {
      ParameterName: 'FilePath',
      FilePath: 'D:\\samples\\board_01.png',
      IsCancelled: false,
    });
    await nextTick();

    const emitted = wrapper.emitted('update-parameters');
    expect(emitted).toHaveLength(1);
    expect(emitted![0]![0]).toEqual({
      nodeId: 'node-a',
      patch: {
        FilePath: 'D:\\samples\\board_01.png',
        SourceType: 'File',
      },
    });
    expect(pickBtn.attributes('disabled')).toBeUndefined();
    wrapper.unmount();
  });

  it('drops late FilePickedEvent from node A after switching to node B so node B FilePath stays intact', async () => {
    const nodeA = makeImageAcqNode('node-a', 'File', 'D:\\a_old.png');
    const nodeB = makeImageAcqNode('node-b', 'File', 'D:\\b_original.png');

    const wrapper = mount(ParameterPanel, {
      props: {
        projectId: 'proj-1',
        node: nodeA,
        metadata: IMAGE_ACQ_META,
      },
    });

    await wrapper.get('[data-testid="param-pick-file-FilePath"]').trigger('click');
    expect(mockBridge.sendMessage).toHaveBeenCalledTimes(1);

    // Switch to node B while A's dialog callback is still pending
    await wrapper.setProps({ node: nodeB });
    await nextTick();

    // Late callback from node A arrives
    emitHostEvent(FILE_PICKED_EVENT, {
      ParameterName: 'FilePath',
      FilePath: 'D:\\from_node_a.png',
      IsCancelled: false,
    });
    await nextTick();

    expect(wrapper.emitted('update-parameters')).toBeUndefined();
    expect((wrapper.get('[data-testid="param-input-FilePath"]').element as HTMLInputElement).value).toBe(
      'D:\\b_original.png'
    );
    wrapper.unmount();
  });

  it('keeps original value and clean state when user cancels file selection', async () => {
    const nodeA = makeImageAcqNode('node-a', 'File', 'D:\\existing.bmp');
    const wrapper = mount(ParameterPanel, {
      props: {
        projectId: 'proj-1',
        node: nodeA,
        metadata: IMAGE_ACQ_META,
      },
    });

    const pickBtn = wrapper.get('[data-testid="param-pick-file-FilePath"]');
    await pickBtn.trigger('click');
    expect(pickBtn.attributes('disabled')).toBeDefined();

    emitHostEvent(FILE_PICKED_EVENT, {
      ParameterName: 'FilePath',
      FilePath: null,
      IsCancelled: true,
    });
    await nextTick();

    expect(wrapper.emitted('update-parameters')).toBeUndefined();
    expect(pickBtn.attributes('disabled')).toBeUndefined();
    expect((wrapper.get('[data-testid="param-input-FilePath"]').element as HTMLInputElement).value).toBe(
      'D:\\existing.bmp'
    );
    wrapper.unmount();
  });

  it('ends waiting state on PickFileCommandResult failure and on PickFileCommand WebMessageRejected only', async () => {
    const nodeA = makeImageAcqNode('node-a', 'File', '');
    const wrapper = mount(ParameterPanel, {
      props: {
        projectId: 'proj-1',
        node: nodeA,
        metadata: IMAGE_ACQ_META,
      },
    });
    const pickBtn = wrapper.get('[data-testid="param-pick-file-FilePath"]');

    // Case 1: PickFileCommandResult failure
    await pickBtn.trigger('click');
    expect(pickBtn.attributes('disabled')).toBeDefined();
    emitHostEvent(PICK_FILE_COMMAND_RESULT, {
      success: false,
      errorMessage: 'File picker is temporarily unavailable.',
    });
    await nextTick();
    expect(pickBtn.attributes('disabled')).toBeUndefined();

    // Case 2: WebMessageRejected for unrelated messageType should NOT clear pending pick;
    // WebMessageRejected for PickFileCommand MUST clear pending pick.
    await pickBtn.trigger('click');
    expect(pickBtn.attributes('disabled')).toBeDefined();

    emitHostEvent(WEB_MESSAGE_REJECTED, {
      success: false,
      messageType: 'GenerateFlow',
      code: 'FORBIDDEN',
      errorMessage: 'unrelated',
    });
    await nextTick();
    expect(pickBtn.attributes('disabled')).toBeDefined();

    emitHostEvent(WEB_MESSAGE_REJECTED, {
      success: false,
      messageType: PICK_FILE_COMMAND,
      code: 'FORBIDDEN',
      errorMessage: '需要编辑工程权限',
    });
    await nextTick();
    expect(pickBtn.attributes('disabled')).toBeUndefined();
    expect(wrapper.emitted('update-parameters')).toBeUndefined();
    wrapper.unmount();
  });

  it('allows manual path entry for OutputPath/SavePath and in non-WebView2 environments without hanging', async () => {
    setWebView2Available(false);
    const saveNode: FlowOperatorNode = {
      id: 'node-save',
      name: '图像保存',
      type: 'ImageSave',
      parameters: [{ name: 'SavePath', dataType: 'string', value: '' }],
    };

    const wrapper = mount(ParameterPanel, {
      props: {
        projectId: 'proj-1',
        node: saveNode,
        metadata: {
          type: 'ImageSave',
          displayName: '图像保存',
          category: '输出',
          parameters: [{ name: 'SavePath', displayName: '保存路径', dataType: 'string', defaultValue: '' }],
        },
      },
    });

    const pickBtn = wrapper.get('[data-testid="param-pick-file-SavePath"]');
    await pickBtn.trigger('click');
    expect(mockBridge.sendMessage).not.toHaveBeenCalled();
    expect(pickBtn.attributes('disabled')).toBeUndefined();

    const input = wrapper.get('[data-testid="param-input-SavePath"]');
    await input.setValue('D:\\exports\\new_output_2026.png');

    const emitted = wrapper.emitted('update-parameters');
    expect(emitted).toHaveLength(1);
    expect(emitted![0]![0]).toEqual({
      nodeId: 'node-save',
      patch: { SavePath: 'D:\\exports\\new_output_2026.png' },
    });

    // Leaving workbench unsubscribes all bridge listeners cleanly
    wrapper.unmount();
    expect(bridgeHandlers.get(FILE_PICKED_EVENT)?.size ?? 0).toBe(0);
    expect(bridgeHandlers.get(PICK_FILE_COMMAND_RESULT)?.size ?? 0).toBe(0);
    expect(bridgeHandlers.get(WEB_MESSAGE_REJECTED)?.size ?? 0).toBe(0);
  });
});
