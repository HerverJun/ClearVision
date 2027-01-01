import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { flushPromises, mount } from '@vue/test-utils';
import ExportRuntimePackageDialog from '@/components/projects/ExportRuntimePackageDialog.vue';
import StationSiteProfileForm from '@/components/stations/StationSiteProfileForm.vue';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { buildPlcAddressSelectOptions } from '@/lib/parameterPanelModel';
import { parseAndValidateProjectImportJson } from '@/lib/projectTransfer';
import { useCommunicationProfilesStore } from '@/stores/communicationProfiles';
import { useProjectsStore } from '@/stores/projects';
import { useStationCommunicationStore } from '@/stores/stationCommunication';
import { useStationsStore } from '@/stores/stations';
import { useStorageSettingsStore } from '@/stores/storageSettings';
import { useWorkspaceStore } from '@/stores/workspace';

const jsonRes = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('M5 Industrial Delivery & Hardware/Station Contracts', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.clear();
    syncApiSessionBinding('tok-eng');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('clones project via POST /projects/{id}/clone and preserves assets/stationUiProfile on import', async () => {
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (init?.method === 'POST' && url.endsWith('/projects/p1/clone')) {
        return jsonRes({ id: 'p2', name: '产线副本', persistenceRevision: 1, operatorCount: 3 }, 201);
      }
      return jsonRes({}, 404);
    });
    vi.stubGlobal('fetch', fetchMock);

    const projects = useProjectsStore();
    const cloned = await projects.cloneProject('p1', { name: '产线副本', description: '复制' });
    expect(cloned.id).toBe('p2');
    expect(projects.projects[0]?.name).toBe('产线副本');

    const envelope = JSON.stringify({
      format: 'clearvision-project',
      schemaVersion: 1,
      project: {
        name: '导入工程',
        flow: { operators: [], connections: [] },
        assets: { schemaVersion: 1, calibrationAssets: [{ assetId: 'c1' }] },
        stationUiProfile: { preset: 'Operator', cards: {}, toolbar: { allowHardwareSettings: true }, highlightedOutputs: [] },
      },
    });
    const parsed = parseAndValidateProjectImportJson(envelope);
    expect(parsed.hasAssets).toBe(true);
    expect(parsed.hasStationUiProfile).toBe(true);
    expect(parsed.assets?.calibrationAssets).toHaveLength(1);
    expect(parsed.stationUiProfile?.preset).toBe('Operator');
  });

  it('blocks runtime package export when workspace has unsaved changes and allows saving first', async () => {
    const workspace = useWorkspaceStore();
    workspace.currentProject = { id: 'p1', name: '焊点工程', persistenceRevision: 3, flow: { operators: [], connections: [] } };
    workspace.persistenceRevision = 3;
    workspace.dirty = true;

    const wrapper = mount(ExportRuntimePackageDialog, {
      attachTo: document.body,
      props: { open: true, projectId: 'p1', projectName: '焊点工程' },
    });
    await flushPromises();

    const submitBtn = document.body.querySelector<HTMLButtonElement>('[data-testid="runtime-export-submit-btn"]')!;
    const saveFirstBtn = document.body.querySelector<HTMLButtonElement>('[data-testid="runtime-export-save-first-btn"]');
    expect(submitBtn.disabled).toBe(true);
    expect(saveFirstBtn).not.toBeNull();
    wrapper.unmount();
  });

  it('disambiguates Modbus Coil vs HoldingRegister bindings at the same address', () => {
    const snapshot = {
      plcProfiles: [
        {
          id: 'plc-1',
          name: 'ModbusPLC',
          protocolOrMode: 'MODBUS_TCP',
          enabled: true,
          endpointSummary: '127.0.0.1:502',
          bindings: [
            { address: '0', name: 'Coil信号', description: '', dataType: 'Bool', canRead: true, canWrite: false, maxElementCount: 1, allowedFunctionCodes: ['ReadCoils'] },
            { address: '0', name: 'HR寄存器', description: '', dataType: 'Int16', canRead: true, canWrite: false, maxElementCount: 1, allowedFunctionCodes: ['ReadHolding'] },
          ],
        },
      ],
      tcpProfiles: [],
      serialProfiles: [],
    };
    const coilOpts = buildPlcAddressSelectOptions('ModbusCommunication', 'plc-1', snapshot, undefined, 'ReadCoils');
    const hrOpts = buildPlcAddressSelectOptions('ModbusCommunication', 'plc-1', snapshot, undefined, 'ReadHolding');
    expect(coilOpts).toHaveLength(1);
    expect(coilOpts[0]?.label).toContain('Coil信号');
    expect(hrOpts).toHaveLength(1);
    expect(hrOpts[0]?.label).toContain('HR寄存器');
  });

  it('tests stateless PLC/serial drafts and enumerates serial ports', async () => {
    const calls: string[] = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      calls.push(`${init?.method ?? 'GET'} ${url}`);
      if (url.endsWith('/communication/plc/test-draft')) {
        return jsonRes({ success: true, verifiedProtocol: false, latencyMs: 12, message: 'TCP连通但协议握手未验证' });
      }
      if (url.endsWith('/communication/serial/ports')) {
        return jsonRes({ ports: [{ portName: 'COM3', displayName: 'USB-SERIAL CH340 (COM3)', isRecommended: true }] });
      }
      if (url.endsWith('/communication/serial/test-draft')) return jsonRes({ success: true, message: '串口试开成功' });
      return jsonRes({});
    }));

    const store = useCommunicationProfilesStore();
    store.addPlcProfile();
    const plcRes = await store.testPlcConnection(store.draft.plcProfiles[0]!.id);
    expect(plcRes.verifiedProtocol).toBe(false);
    expect(calls[0]).toContain('POST http://localhost:5000/api/communication/plc/test-draft');

    expect(await store.fetchSerialPorts()).toEqual([{ portName: 'COM3', displayName: 'USB-SERIAL CH340 (COM3)', isRecommended: true }]);
    store.addSerialProfile();
    const serialRes = await store.testSerialDraft(store.draft.serialProfiles[0]!);
    expect(serialRes.success).toBe(true);
    expect(calls.some((c) => c.endsWith('/communication/serial/test-draft'))).toBe(true);
  });

  it('handles station rollback, alarm ack, and result-gap ack endpoints', async () => {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (init?.method === 'POST' && url.endsWith('/stations/stn-1/rollback')) {
        return jsonRes({ commandId: 'cmd-rb', stationId: 'stn-1', commandType: 'RollbackPackage', status: 'Created' });
      }
      if (init?.method === 'POST' && url.endsWith('/stations/stn-1/alarms/a-1/ack')) {
        return jsonRes({ stationId: 'stn-1', alarmId: 'a-1', severity: 'Warning', code: 'W1', message: 'warn', isActive: false, acknowledgedBy: 'admin' });
      }
      if (init?.method === 'POST' && url.endsWith('/stations/stn-1/result-gaps/g-1/ack')) {
        return jsonRes({ stationId: 'stn-1', gapId: 'g-1', droppedFromSequenceId: 10, droppedThroughSequenceId: 15, isAcknowledged: true, acknowledgedBy: 'admin' });
      }
      return jsonRes([]);
    }));

    const stations = useStationsStore();
    stations.selectedAlarms = [{ stationId: 'stn-1', alarmId: 'a-1', severity: 'Warning', code: 'W1', message: 'warn', isActive: true, createdAtUtc: null, updatedAtUtc: null }];
    stations.selectedResultGaps = [{ stationId: 'stn-1', gapId: 'g-1', droppedFromSequenceId: 10, droppedThroughSequenceId: 15, reason: 'spool-trim', createdAtUtc: null, isAcknowledged: false }];

    const rb = await stations.rollbackStation('stn-1');
    expect(rb.commandType).toBe('RollbackPackage');
    const ackedAlarm = await stations.ackAlarm('stn-1', 'a-1');
    expect(ackedAlarm.isActive).toBe(false);
    const ackedGap = await stations.ackResultGap('stn-1', 'g-1');
    expect(ackedGap.isAcknowledged).toBe(true);
  });

  it('imports only enabled numeric operator params using node.<opId>.<paramName> in StationSiteProfileForm, tracks minFreeSpaceGb dirty, and maps details.errors', async () => {
    const opId = '11111111-2222-3333-4444-555555555555';
    const disabledOpId = '99999999-2222-3333-4444-555555555555';
    const workspace = useWorkspaceStore();
    workspace.currentProject = {
      id: 'p1', name: 'Demo', persistenceRevision: 1,
      globalVariables: { variables: [{ name: 'NgLimit', valueType: 'Int64', initialValue: 12 }] },
      flow: {
        operators: [
          {
            id: opId,
            name: '阈值分割',
            type: 'Thresholding',
            isEnabled: true,
            parameters: [
              { name: 'Threshold', displayName: '阈值', dataType: 'Double', value: 128 },
              { name: 'CustomRange', displayName: '有界数值', dataType: 'Int32', value: 10, minValue: 1, maxValue: 50 },
              { name: 'UnboundedCount', displayName: '无界数值', dataType: 'Int32', value: 5 },
              { name: 'NumericEnum', displayName: '数字枚举', dataType: 'Enum', value: 2 },
              { name: 'Mode', displayName: '模式', dataType: 'String', value: 'Binary' },
              { name: 'Invert', displayName: '反相', dataType: 'Bool', value: false },
            ],
          },
          {
            id: disabledOpId,
            name: '禁用节点',
            type: 'Thresholding',
            isEnabled: false,
            parameters: [{ name: 'Threshold', dataType: 'Double', value: 64 }],
          },
        ],
        connections: [],
      },
    };
    const formW = mount(StationSiteProfileForm, { props: { station: { stationId: 's1', packageId: 'pkg-1' } as never } });
    await formW.get('[data-testid="btn-import-workspace-params"]').trigger('click');
    await formW.get('[data-testid="btn-apply-site-profile"]').trigger('click');
    const appliedJson = formW.emitted('apply')?.[0]?.[0] as string;
    expect(JSON.parse(appliedJson)).toMatchObject({
      overrides: [
        { parameterId: `node.${opId}.Threshold`, value: 128 },
        { parameterId: `node.${opId}.CustomRange`, value: 10 },
      ],
    });
    expect(JSON.parse(appliedJson).overrides).toHaveLength(2);
    formW.unmount();

    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/api/settings')) return jsonRes({ revision: 2, storage: { imageSavePath: 'D:\\Img', savePolicy: 'NgOnly', retentionDays: 30, minFreeSpaceGb: 5 } });
      if (init?.method === 'PUT' && url.endsWith('/station-communication/settings')) {
        return jsonRes({ code: 'INVALID', message: '校验失败', details: { errors: [{ field: 'port', message: '端口超出范围' }] } }, 400);
      }
      return jsonRes({});
    }));
    const storage = useStorageSettingsStore();
    await storage.loadSettings();
    storage.updateDraft({ minFreeSpaceGb: 15 });
    expect(storage.dirty).toBe(true);

    const sc = useStationCommunicationStore();
    await expect(sc.saveSettings()).rejects.toThrow();
    expect(sc.getFieldErrors('port')).toEqual(['端口超出范围']);
  });
});
