import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { SelectRoot } from 'reka-ui';
import ParameterPanel from '@/components/workspace/ParameterPanel.vue';
import { apiClient } from '@/lib/apiClient';
import { isPathLikeParameter } from '@/lib/filePicker';
import {
  buildCommunicationProfileSelectOptions,
  buildNormalizedParameters,
  getOutputAvailabilityStates,
  withSavedCameraBindingFallback,
} from '@/lib/parameterPanelModel';
import type { FlowOperatorNode, OperatorMetadata } from '@/types/studio';

const IMAGE_ACQ_META: OperatorMetadata = {
  type: 'ImageAcquisition',
  displayName: '图像采集',
  category: '采集',
  parameters: [
    { name: 'SourceType', displayName: '采集源', dataType: 'enum', defaultValue: 'File', options: [{ label: '文件', value: 'File' }, { label: '相机', value: 'Camera' }] },
    { name: 'FilePath', displayName: '文件路径', dataType: 'file', defaultValue: '' },
    { name: 'CameraId', displayName: '相机', dataType: 'cameraBinding', defaultValue: '' },
    { name: 'ExposureTime', displayName: '曝光时间', dataType: 'double', defaultValue: 5000, minValue: 1 },
  ],
  parameterConstraints: [
    { parameter: 'FilePath', requiredPolicy: 'optional', requiredWhen: { all: [{ parameter: 'SourceType', comparison: 'equals', value: 'File' }] }, disabledWhen: { all: [{ parameter: 'SourceType', comparison: 'equals', value: 'Camera' }] }, hiddenWhen: { all: [{ parameter: 'SourceType', comparison: 'equals', value: 'Camera' }] }, reasonCode: 'IMAGE_FILE_REQUIRED_FOR_FILE_SOURCE' },
    { parameter: 'CameraId', requiredPolicy: 'optional', requiredWhen: { all: [{ parameter: 'SourceType', comparison: 'equals', value: 'Camera' }] }, disabledWhen: { all: [{ parameter: 'SourceType', comparison: 'equals', value: 'File' }] }, hiddenWhen: { all: [{ parameter: 'SourceType', comparison: 'equals', value: 'File' }] }, resourceKind: 'CameraBinding', reasonCode: 'IMAGE_CAMERA_REQUIRED_FOR_CAMERA_SOURCE' },
    { parameter: 'ExposureTime', requiredPolicy: 'metadata', disabledWhen: { all: [{ parameter: 'SourceType', comparison: 'equals', value: 'File' }] }, hiddenWhen: { all: [{ parameter: 'SourceType', comparison: 'equals', value: 'File' }] }, reasonCode: 'IMAGE_CAMERA_SETTING_DISABLED_FOR_FILE_SOURCE' },
  ],
};

const TEMPLATE_MATCH_META: OperatorMetadata = {
  type: 'TemplateMatching',
  displayName: '模板匹配',
  category: '匹配定位',
  parameters: [
    { name: 'UseRoi', displayName: '启用 ROI', dataType: 'bool', defaultValue: false },
    { name: 'RoiX', displayName: 'ROI X', dataType: 'int', defaultValue: 0 },
    { name: 'RoiWidth', displayName: 'ROI 宽', dataType: 'int', defaultValue: 100 },
  ],
  parameterConstraints: [
    { parameter: 'RoiX', requiredPolicy: 'metadata', disabledWhen: { all: [{ parameter: 'UseRoi', comparison: 'equals', value: false }] }, hiddenWhen: { all: [{ parameter: 'UseRoi', comparison: 'equals', value: false }] }, reasonCode: 'TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED' },
    { parameter: 'RoiWidth', requiredPolicy: 'optional', requiredWhen: { all: [{ parameter: 'UseRoi', comparison: 'equals', value: true }] }, disabledWhen: { all: [{ parameter: 'UseRoi', comparison: 'equals', value: false }] }, hiddenWhen: { all: [{ parameter: 'UseRoi', comparison: 'equals', value: false }] }, reasonCode: 'TEMPLATE_MATCHING_ROI_ONLY_WHEN_ENABLED' },
  ],
};

const DEEP_LEARNING_META: OperatorMetadata = {
  type: 'DeepLearning',
  displayName: '深度学习',
  category: 'AI 推理',
  parameters: [
    { name: 'TaskType', displayName: '任务类型', dataType: 'enum', defaultValue: 'ObjectDetection', options: [{ label: '检测', value: 'ObjectDetection' }, { label: '分类', value: 'ImageClassification' }] },
    { name: 'ModelPath', displayName: '模型路径', dataType: 'file', defaultValue: '' },
    { name: 'ModelId', displayName: '模型 ID', dataType: 'string', defaultValue: '' },
    { name: 'Confidence', displayName: '置信度', dataType: 'double', defaultValue: 0.5 },
  ],
  parameterConstraints: [
    { parameter: 'ModelPath', requiredPolicy: 'required', atLeastOneGroup: 'dl-src', mutuallyExclusiveGroup: 'dl-src', reasonCode: 'DEEP_LEARNING_MODEL_SOURCE_REQUIRED' },
    { parameter: 'ModelId', requiredPolicy: 'required', atLeastOneGroup: 'dl-src', mutuallyExclusiveGroup: 'dl-src', reasonCode: 'DEEP_LEARNING_MODEL_SOURCE_REQUIRED' },
    { parameter: 'Confidence', requiredPolicy: 'metadata', disabledWhen: { any: [{ parameter: 'TaskType', comparison: 'equals', value: 'ImageClassification' }] }, hiddenWhen: { any: [{ parameter: 'TaskType', comparison: 'equals', value: 'ImageClassification' }] }, reasonCode: 'DEEP_LEARNING_CONFIDENCE_ONLY_FOR_DETECTION' },
  ],
  outputPorts: [{ name: 'DetectionList' }, { name: 'TopClassLabel' }],
  outputAvailabilityRules: [
    { output: 'DetectionList', availableWhen: { all: [{ parameter: 'TaskType', comparison: 'equals', value: 'ObjectDetection' }] }, reasonCode: 'DEEP_LEARNING_DETECTION_OUTPUT' },
    { output: 'TopClassLabel', availableWhen: { all: [{ parameter: 'TaskType', comparison: 'equals', value: 'ImageClassification' }] }, reasonCode: 'DEEP_LEARNING_CLASSIFICATION_OUTPUT' },
  ],
};

const RESULT_OUTPUT_META: OperatorMetadata = {
  type: 'ResultOutput',
  displayName: '结果输出',
  category: '输出',
  parameters: [
    { name: 'SaveToFile', displayName: '保存到文件', dataType: 'bool', defaultValue: false },
    { name: 'OutputPath', displayName: '输出路径', dataType: 'file', defaultValue: '' },
  ],
  parameterConstraints: [
    { parameter: 'SaveToFile', requiredPolicy: 'metadata', reasonCode: 'RESULT_OUTPUT_OPTIONAL_INTERNAL_FILE_WRITE' },
    { parameter: 'OutputPath', requiredPolicy: 'optional', requiredWhen: { all: [{ parameter: 'SaveToFile', comparison: 'equals', value: true }] }, disabledWhen: { all: [{ parameter: 'SaveToFile', comparison: 'equals', value: false }] }, reasonCode: 'RESULT_OUTPUT_FILE_PATH_ONLY_WHEN_SAVE' },
  ],
};

describe('M2-A ParameterPanel dependency rules, cameraBinding & filePicker fixes', () => {
  beforeEach(() => { vi.restoreAllMocks(); });
  afterEach(() => { vi.restoreAllMocks(); });

  it('toggles ImageAcquisition File/Camera dependencies and loads cameraBinding options with saved-id echo', async () => {
    const getSpy = vi.spyOn(apiClient, 'get').mockResolvedValue([
      { id: 'cam_01', displayName: '一号工位相机', serialNumber: 'SN-1001', isEnabled: true },
    ]);

    const fileNode: FlowOperatorNode = { id: 'acq-1', type: 'ImageAcquisition', parameters: [{ name: 'SourceType', value: 'File' }, { name: 'FilePath', value: '' }, { name: 'CameraId', dataType: 'string', value: 'cam_legacy' }] };
    const wrapper = mount(ParameterPanel, { props: { projectId: 'p1', node: fileNode, metadata: IMAGE_ACQ_META } });
    expect(wrapper.find('[data-param-name="FilePath"]').exists()).toBe(true);
    expect(wrapper.find('[data-param-name="CameraId"]').exists()).toBe(false);
    expect(getSpy).not.toHaveBeenCalled();

    const camNode: FlowOperatorNode = { id: 'acq-1', type: 'ImageAcquisition', parameters: [{ name: 'SourceType', value: 'Camera' }, { name: 'FilePath', value: '' }, { name: 'CameraId', dataType: 'string', value: 'cam_legacy' }] };
    await wrapper.setProps({ node: camNode });
    await flushPromises();

    expect(getSpy).toHaveBeenCalledWith('/cameras/bindings');
    expect(wrapper.find('[data-param-name="FilePath"]').exists()).toBe(false);
    expect(wrapper.find('[data-param-name="CameraId"]').attributes('data-param-kind')).toBe('cameraBinding');
    expect(wrapper.get('[data-testid="param-select-CameraId"]').text()).toContain('cam_legacy');
    const savedCamNode: FlowOperatorNode = { id: 'acq-2', type: 'ImageAcquisition', parameters: [{ name: 'SourceType', value: 'Camera' }, { name: 'CameraId', value: 'cam_01' }] };
    await wrapper.setProps({ node: savedCamNode });
    await flushPromises();
    expect(wrapper.get('[data-testid="param-select-CameraId"]').text()).toContain('一号工位相机 (SN-1001)');

    const cameraSelect = wrapper.findAllComponents(SelectRoot).at(1)!;
    cameraSelect.vm.$emit('update:modelValue', 'cam_01');
    await flushPromises();
    expect(wrapper.emitted('update-parameters')).toEqual([[{ nodeId: 'acq-2', patch: { CameraId: 'cam_01' } }]]);
    expect(wrapper.emitted('update-parameter')).toBeUndefined();
    wrapper.unmount();

    // 无已绑定相机时提示前往设置页绑定，同时仍保留已保存 ID 回显
    vi.spyOn(apiClient, 'get').mockResolvedValue([]);
    const emptyWrapper = mount(ParameterPanel, { props: { projectId: 'p1', node: camNode, metadata: IMAGE_ACQ_META } });
    await flushPromises();
    expect(emptyWrapper.get('[data-testid="param-camera-empty-hint-CameraId"]').text()).toContain('系统设置');
    expect(withSavedCameraBindingFallback([], 'cam_legacy')[0]?.id).toBe('cam_legacy');
    emptyWrapper.unmount();
  });

  it('merges { ...metadata, ...node } to evaluate parameterConstraints for DeepLearning, TemplateMatching & ResultOutput', () => {
    const dlNode: FlowOperatorNode = { id: 'dl-1', type: 'DeepLearning', parameters: [{ name: 'TaskType', value: 'ImageClassification' }, { name: 'ModelPath', value: '' }, { name: 'ModelId', value: 'cls-resnet' }] };
    const dlParams = Object.fromEntries(buildNormalizedParameters(dlNode, DEEP_LEARNING_META).map((p) => [p.name, p]));
    expect(dlParams.Confidence!.dependency.visible).toBe(false);
    expect(dlParams.ModelPath!.dependency.disabled).toBe(true);
    expect(dlParams.ModelPath!.dependency.hint).toContain('ModelId');
    expect(getOutputAvailabilityStates(dlNode, DEEP_LEARNING_META).get('detectionlist')?.isAvailable).toBe(false);
    expect(getOutputAvailabilityStates(dlNode, DEEP_LEARNING_META).get('topclasslabel')?.isAvailable).toBe(true);

    const tmOff: FlowOperatorNode = { id: 'tm-1', type: 'TemplateMatching', parameters: [{ name: 'UseRoi', value: false }] };
    const tmOffMap = Object.fromEntries(buildNormalizedParameters(tmOff, TEMPLATE_MATCH_META).map((p) => [p.name, p]));
    expect(tmOffMap.RoiX!.dependency.visible).toBe(false);
    expect(tmOffMap.RoiWidth!.dependency.disabled).toBe(true);

    const tmOn: FlowOperatorNode = { id: 'tm-1', type: 'TemplateMatching', parameters: [{ name: 'UseRoi', value: true }] };
    const tmOnMap = Object.fromEntries(buildNormalizedParameters(tmOn, TEMPLATE_MATCH_META).map((p) => [p.name, p]));
    expect(tmOnMap.RoiX!.dependency.visible).toBe(true);
    expect(tmOnMap.RoiWidth!.dependency.required).toBe(true);

    const roOff: FlowOperatorNode = { id: 'ro-1', type: 'ResultOutput', parameters: [{ name: 'SaveToFile', value: false }] };
    const roOn: FlowOperatorNode = { id: 'ro-1', type: 'ResultOutput', parameters: [{ name: 'SaveToFile', value: true }] };
    const roOffOut = buildNormalizedParameters(roOff, RESULT_OUTPUT_META).find((p) => p.name === 'OutputPath')!;
    const roOnOut = buildNormalizedParameters(roOn, RESULT_OUTPUT_META).find((p) => p.name === 'OutputPath')!;
    expect(roOffOut.dependency.disabled).toBe(true);
    expect(roOnOut.dependency.disabled).toBe(false);
    expect(roOnOut.dependency.required).toBe(true);
  });

  it('does not misclassify JsonExtractor.JsonPath as file while keeping CalibrationLoader.FilePath as file', () => {
    expect(isPathLikeParameter({ name: 'JsonPath', dataType: 'string' })).toBe(false);
    expect(isPathLikeParameter({ name: 'FilePath', dataType: 'file' })).toBe(true);
    expect(isPathLikeParameter({ name: 'FilePath', dataType: 'string' })).toBe(true);

    const jsonNode: FlowOperatorNode = { id: 'json-1', type: 'JsonExtractor', parameters: [{ name: 'JsonPath', dataType: 'string', value: '$.data' }] };
    const calibNode: FlowOperatorNode = { id: 'cal-1', type: 'CalibrationLoader', parameters: [{ name: 'FilePath', dataType: 'file', value: 'C:\\calib.json' }] };
    expect(buildNormalizedParameters(jsonNode)[0]?.kind).toBe('string');
    expect(buildNormalizedParameters(calibNode)[0]?.kind).toBe('file');
  });

  it('renders read-only global variable badge and exposes roi-editor slot props', () => {
    const node: FlowOperatorNode = { id: 'op-9', type: 'TemplateMatching', parameters: [{ id: 'p-roi-w', name: 'RoiWidth', dataType: 'int', value: 120 }, { name: 'UseRoi', dataType: 'bool', value: true }] };
    const globalVariables = {
      variables: [{ id: 'gv-1', name: 'TargetWidth', displayName: '目标宽度' }],
      targetBindings: [{ operatorId: 'op-9', parameterId: 'p-roi-w', parameterName: 'RoiWidth', variableId: 'gv-1' }],
    };
    const wrapper = mount(ParameterPanel, {
      props: { projectId: 'p1', node, metadata: TEMPLATE_MATCH_META, readOnly: false, globalVariables },
      slots: { 'roi-editor': '<div data-testid="roi-slot">{{ params.node.id }}-{{ params.readOnly }}</div>' },
    });
    expect(wrapper.get('[data-testid="param-gv-badge-RoiWidth"]').text()).toContain('目标宽度');
    expect(wrapper.get('[data-testid="param-input-RoiWidth"]').attributes('disabled')).toBeDefined();
    expect(wrapper.get('[data-testid="roi-slot"]').text()).toBe('op-9-false');
    wrapper.unmount();
  });

  it('resolves plc_profile/tcp_profile/serial_profile dropdowns, filters by operator protocol, and keeps fallback/empty hints', async () => {
    const optionsPayload = {
      plcProfiles: [
        { id: 's7-1', name: '主线S7', protocolOrMode: 'S7', endpointSummary: '192.168.1.10:102', enabled: true },
        { id: 'mb-1', name: '从站仪表', protocolOrMode: 'MODBUS_TCP', endpointSummary: '192.168.1.20:502', enabled: false },
      ],
      tcpProfiles: [
        { id: 'tcp-1', name: '机器人通道', protocolOrMode: 'Client', endpointSummary: '127.0.0.1:9000', enabled: true },
      ],
      serialProfiles: [
        { id: 'ser-1', name: '光源串口', protocolOrMode: 'Serial', endpointSummary: 'COM3 (9600)', enabled: true },
      ],
    };

    const s7Meta: OperatorMetadata = {
      type: 'SiemensS7Communication',
      displayName: '西门子 S7 通信',
      category: '通讯',
      parameters: [{ name: 'ProfileId', displayName: 'PLC Profile', dataType: 'string', defaultValue: '' }],
      parameterConstraints: [{ parameter: 'ProfileId', requiredPolicy: 'required', resourceKind: 'plc_profile' }],
    };
    const tcpMeta: OperatorMetadata = {
      type: 'TcpCommunication',
      displayName: 'TCP 通信',
      category: '通讯',
      parameters: [{ name: 'ProfileId', displayName: 'TCP Profile', dataType: 'string', defaultValue: '' }],
      parameterConstraints: [{ parameter: 'ProfileId', requiredPolicy: 'required', resourceKind: 'tcp_profile' }],
    };
    const serialMeta: OperatorMetadata = {
      type: 'SerialCommunication',
      displayName: '串口通信',
      category: '通讯',
      parameters: [{ name: 'ProfileId', displayName: '串口 Profile', dataType: 'string', defaultValue: '' }],
      parameterConstraints: [{ parameter: 'ProfileId', requiredPolicy: 'required', resourceKind: 'serial_profile' }],
    };

    const s7Opts = buildCommunicationProfileSelectOptions('plcProfile', 'SiemensS7Communication', optionsPayload, '');
    expect(s7Opts).toEqual([{ value: 's7-1', label: '主线S7 (s7-1) · 192.168.1.10:102' }]);
    const mbOpts = buildCommunicationProfileSelectOptions('plcProfile', 'ModbusCommunication', optionsPayload, 'legacy-mb');
    expect(mbOpts[0]?.label).toContain('legacy-mb');
    expect(mbOpts[1]?.label).toContain('从站仪表 (mb-1) · 192.168.1.20:502（已禁用）');
    expect(buildCommunicationProfileSelectOptions('tcpProfile', 'TcpCommunication', optionsPayload, '')[0]?.value).toBe('tcp-1');
    expect(buildCommunicationProfileSelectOptions('serialProfile', 'SerialCommunication', optionsPayload, '')[0]?.value).toBe('ser-1');

    const getSpy = vi.spyOn(apiClient, 'get').mockResolvedValue(optionsPayload);
    const s7Node: FlowOperatorNode = { id: 's7-n1', type: 'SiemensS7Communication', parameters: [{ name: 'ProfileId', value: 's7-1' }] };
    const wrapper = mount(ParameterPanel, { props: { projectId: 'p1', node: s7Node, metadata: s7Meta } });
    await flushPromises();
    expect(getSpy).toHaveBeenCalledWith('/communication/profiles/options');
    expect(wrapper.find('[data-param-name="ProfileId"]').attributes('data-param-kind')).toBe('plcProfile');
    expect(wrapper.get('[data-testid="param-select-ProfileId"]').text()).toContain('主线S7 (s7-1) · 192.168.1.10:102');
    wrapper.unmount();

    expect(buildNormalizedParameters({ id: 't1', type: 'TcpCommunication', parameters: [] }, tcpMeta)[0]?.kind).toBe('tcpProfile');
    expect(buildNormalizedParameters({ id: 'c1', type: 'SerialCommunication', parameters: [] }, serialMeta)[0]?.kind).toBe('serialProfile');

    vi.spyOn(apiClient, 'get').mockResolvedValue({ plcProfiles: [], tcpProfiles: [], serialProfiles: [] });
    const emptyWrapper = mount(ParameterPanel, { props: { projectId: 'p1', node: { id: 's7-n2', type: 'SiemensS7Communication', parameters: [{ name: 'ProfileId', value: '' }] }, metadata: s7Meta } });
    await flushPromises();
    expect(emptyWrapper.get('[data-testid="param-profile-empty-hint-ProfileId"]').text()).toContain('系统设置 → 设备通讯');
    emptyWrapper.unmount();
  });
});
