import { beforeEach, describe, expect, it } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { mount } from '@vue/test-utils';
import { SelectRoot } from 'reka-ui';
import CameraParametersPanel from '@/components/settings/CameraParametersPanel.vue';
import PlcProfilesSection from '@/components/settings/PlcProfilesSection.vue';
import TcpProfileForm from '@/components/settings/TcpProfileForm.vue';
import ParameterFieldControl from '@/components/workspace/ParameterFieldControl.vue';
import {
  buildNormalizedParameters,
  buildPlcAddressSelectOptions,
  parseCommunicationProfileOptions,
} from '@/lib/parameterPanelModel';
import { useCommunicationProfilesStore } from '@/stores/communicationProfiles';
import { normalizeCameraBinding } from '@/types/camera';
import {
  isLoopbackHost,
  normalizeCommunicationProfiles,
  normalizeTcpProfile,
  TCP_OPERATIONS,
} from '@/types/communicationProfiles';
import type { FlowOperatorNode, OperatorMetadata } from '@/types/studio';

describe('Phase 1 device semantics, presets & PLC address dropdown', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
  });

  it('validates loopback hosts and normalizes legacy payloads with defaults', () => {
    expect(isLoopbackHost('127.0.0.1')).toBe(true);
    expect(isLoopbackHost('127.10.20.30')).toBe(true);
    expect(isLoopbackHost('LOCALHOST')).toBe(true);
    expect(isLoopbackHost('::1')).toBe(true);
    expect(isLoopbackHost('[::1]')).toBe(true);
    expect(isLoopbackHost('0.0.0.0')).toBe(false);
    expect(isLoopbackHost('::')).toBe(false);
    expect(isLoopbackHost('192.168.1.10')).toBe(false);
    expect(isLoopbackHost('127.0.0.256')).toBe(false);
    expect(isLoopbackHost('')).toBe(false);

    const payload = normalizeCommunicationProfiles({
      plcProfiles: [{ id: 'p1', protocol: 'MC', host: '192.168.1.10', port: 5002, bindings: [{ address: 'D100' }] }],
      tcpProfiles: [{ id: 't1', mode: 'Client', remoteHost: '127.0.0.1', remotePort: 9000, frameMode: 'delimiter' }],
    });
    expect(payload.plcProfiles[0]).toMatchObject({ description: '', allowSandboxLiveTest: false });
    expect(payload.plcProfiles[0]?.bindings[0]).toMatchObject({ address: 'D100', name: '', description: '' });
    expect(payload.tcpProfiles[0]).toMatchObject({
      frameMode: 'Delimiter',
      delimiter: '\\r\\n',
      stripDelimiter: true,
      allowedOperations: [],
      sampleResponse: '',
      allowSandboxLiveTest: false,
    });
    expect(normalizeCameraBinding({ id: 'c1', displayName: '顶视相机' }).description).toBe('');
    expect(normalizeCameraBinding({ id: 'c1', description: ' 工位1 ' }).description).toBe('工位1');
  });

  it('adds virtual lab presets once, guards loopback sandbox checkbox, and edits new UI fields', async () => {
    const store = useCommunicationProfilesStore();
    expect(store.addVirtualPlcPresets()).toBe(3);
    expect(store.addVirtualPlcPresets()).toBe(0);
    expect(store.draft.plcProfiles.map((p) => `${p.id}:${p.port}:${p.allowSandboxLiveTest}`)).toEqual([
      'lab-modbus:1502:true',
      'lab-mc:5002:true',
      'lab-fins:9600:true',
    ]);
    expect(store.draft.plcProfiles[0]?.bindings.map((b) => b.address)).toEqual(['0', '1', '10']);
    expect(store.dirty).toBe(true);

    const plcWrapper = mount(PlcProfilesSection, { props: { canEdit: true, canTest: true } });
    expect(plcWrapper.get('[data-testid="checkbox-plc-sandbox-0"]').attributes('disabled')).toBeUndefined();
    await plcWrapper.get('[data-testid="input-plc-host-0"]').setValue('192.168.1.20');
    expect(store.draft.plcProfiles[0]?.allowSandboxLiveTest).toBe(false);
    expect(plcWrapper.get('[data-testid="checkbox-plc-sandbox-0"]').attributes('disabled')).toBeDefined();
    expect(plcWrapper.get('[data-testid="input-plc-binding-name-0-2"]').element).toBeInstanceOf(HTMLInputElement);
    plcWrapper.unmount();

    const tcpPreset = store.addVirtualTcpPreset();
    expect(tcpPreset).toMatchObject({
      id: 'lab-tcp',
      mode: 'Client',
      remoteHost: '127.0.0.1',
      remotePort: 19000,
      frameMode: 'Line',
      lineEnding: 'CRLF',
      sampleResponse: 'ACK',
      allowSandboxLiveTest: true,
    });
    expect(store.addVirtualTcpPreset()).toBeNull();
    store.updateTcpProfile('lab-tcp', { remoteHost: '10.0.0.5' });
    expect(store.draft.tcpProfiles[0]?.allowSandboxLiveTest).toBe(false);

    const tcpProfile = normalizeTcpProfile({ id: 't-del', frameMode: 'Delimiter', remoteHost: '127.0.0.1' });
    const tcpWrapper = mount(TcpProfileForm, {
      props: { profile: tcpProfile, canUpdateProfiles: true, saving: false },
    });
    expect(tcpWrapper.get('[data-testid="input-tcp-delimiter"]').attributes('disabled')).toBeUndefined();
    expect(tcpWrapper.get('[data-testid="checkbox-tcp-strip-delimiter"]').attributes('disabled')).toBeUndefined();
    expect(tcpWrapper.get('[data-testid="tcp-allowed-ops-badge"]').text()).toContain('全部允许');
    await tcpWrapper.get(`[data-testid="checkbox-tcp-op-${TCP_OPERATIONS[1]}"]`).trigger('change');
    expect(tcpWrapper.emitted('update')?.[0]).toEqual([{ allowedOperations: ['SendOnly'] }]);
    tcpWrapper.unmount();

    const camBinding = normalizeCameraBinding({ id: 'cam-1', displayName: '主相机', description: '' });
    const camWrapper = mount(CameraParametersPanel, {
      props: {
        binding: camBinding,
        canEdit: true,
        canOperateTrigger: true,
        saving: false,
        learningEnter: false,
        loadingSerialPorts: false,
        testingSerial: false,
        serialPorts: [],
        serialPortsLoaded: false,
      },
    });
    await camWrapper.get('[data-testid="input-camera-description"]').setValue('工位1顶视外观检测相机');
    await camWrapper.get('[data-testid="btn-save-camera-config"]').trigger('click');
    expect(camWrapper.emitted('save')?.[0]?.[0]).toMatchObject({ description: '工位1顶视外观检测相机' });
    camWrapper.unmount();
  });

  it('renders semantic PLC address dropdown with fallback and writes integer for Modbus RegisterAddress', () => {
    const snapshot = parseCommunicationProfileOptions({
      plcProfiles: [
        {
          id: 'lab-mc',
          name: '虚拟MC',
          protocolOrMode: 'MC',
          endpointSummary: '127.0.0.1:5002',
          enabled: true,
          allowSandboxLiveTest: true,
          bindings: [
            { address: 'D100', name: '检测总结果', description: '1=OK, 2=NG', dataType: 'Word', canRead: true, canWrite: true, maxElementCount: 1, allowedFunctionCodes: [] },
          ],
        },
        {
          id: 'lab-modbus',
          name: '虚拟Modbus',
          protocolOrMode: 'MODBUS_TCP',
          endpointSummary: '127.0.0.1:1502',
          enabled: true,
          bindings: [
            { address: '10', name: '检测结果', description: '1=OK, 2=NG', dataType: 'Word', canRead: true, canWrite: true, maxElementCount: 1, allowedFunctionCodes: ['ReadHolding', 'WriteSingle'] },
          ],
        },
        { id: 'empty-mc', name: '无点位MC', protocolOrMode: 'MC', endpointSummary: '127.0.0.1:5002', enabled: true, bindings: [] },
      ],
    });

    const mcOpts = buildPlcAddressSelectOptions('MitsubishiMcCommunication', 'lab-mc', snapshot, 'D999');
    expect(mcOpts[0]).toEqual({ value: 'D999', label: 'D999（已保存，未在白名单中）' });
    expect(mcOpts[1]).toEqual({ value: 'D100', label: 'D100 · 检测总结果 [Word · 读/写] (1=OK, 2=NG)' });

    const modbusMeta: OperatorMetadata = {
      type: 'ModbusCommunication',
      displayName: 'Modbus 通信',
      category: '通讯',
      parameters: [
        { name: 'ProfileId', displayName: 'PLC Profile', dataType: 'string', defaultValue: '' },
        { name: 'RegisterAddress', displayName: '寄存器地址', dataType: 'int', defaultValue: 0, minValue: 0, maxValue: 65535 },
      ],
      parameterConstraints: [
        { parameter: 'ProfileId', requiredPolicy: 'required', resourceKind: 'plc_profile' },
        { parameter: 'RegisterAddress', requiredPolicy: 'required', resourceKind: 'plc_address' },
      ],
    };
    const modbusNode: FlowOperatorNode = {
      id: 'mb-1',
      type: 'ModbusCommunication',
      parameters: [{ name: 'ProfileId', value: 'lab-modbus' }, { name: 'RegisterAddress', value: 10 }],
    };
    const modbusParams = buildNormalizedParameters(modbusNode, modbusMeta);
    const regParam = modbusParams.find((p) => p.name === 'RegisterAddress')!;
    expect(regParam.kind).toBe('plcAddress');

    const mbControl = mount(ParameterFieldControl, {
      props: { node: modbusNode, param: regParam, allParams: modbusParams, communicationProfileOptions: snapshot },
    });
    expect(mbControl.find('[data-testid="param-select-RegisterAddress"]').exists()).toBe(true);
    mbControl.findComponent(SelectRoot).vm.$emit('update:modelValue', '10');
    expect(mbControl.emitted('update-parameters')).toEqual([[{ nodeId: 'mb-1', patch: { RegisterAddress: 10 } }]]);
    mbControl.unmount();

    // 未选 Profile 时 Modbus 退回数字输入框，MC 退回文本输入框
    const noProfileModbus: FlowOperatorNode = { id: 'mb-2', type: 'ModbusCommunication', parameters: [{ name: 'ProfileId', value: '' }, { name: 'RegisterAddress', value: 5 }] };
    const noProfileParams = buildNormalizedParameters(noProfileModbus, modbusMeta);
    const mbFallback = mount(ParameterFieldControl, {
      props: { node: noProfileModbus, param: noProfileParams[1]!, allParams: noProfileParams, communicationProfileOptions: snapshot },
    });
    expect(mbFallback.find('[data-testid="param-input-RegisterAddress"]').exists()).toBe(true);
    mbFallback.unmount();

    const mcMeta: OperatorMetadata = {
      type: 'MitsubishiMcCommunication',
      displayName: '三菱 MC',
      category: '通讯',
      parameters: [{ name: 'ProfileId', dataType: 'string' }, { name: 'Address', dataType: 'string' }],
      parameterConstraints: [{ parameter: 'Address', requiredPolicy: 'required', resourceKind: 'plc_address' }],
    };
    const emptyMcNode: FlowOperatorNode = { id: 'mc-2', type: 'MitsubishiMcCommunication', parameters: [{ name: 'ProfileId', value: 'empty-mc' }, { name: 'Address', value: 'D200' }] };
    const emptyMcParams = buildNormalizedParameters(emptyMcNode, mcMeta);
    const mcFallback = mount(ParameterFieldControl, {
      props: { node: emptyMcNode, param: emptyMcParams[1]!, allParams: emptyMcParams, communicationProfileOptions: snapshot },
    });
    expect(mcFallback.find('[data-testid="param-input-Address"]').exists()).toBe(true);
    mcFallback.unmount();
  });
});
