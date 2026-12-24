import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { flushPromises, mount } from '@vue/test-utils';
import CommunicationSettingsTab from '@/components/settings/CommunicationSettingsTab.vue';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { useAuthStore } from '@/stores/auth';
import { useCommunicationProfilesStore } from '@/stores/communicationProfiles';
import {
  MODBUS_FUNCTION_CODES,
  PLC_DATA_TYPES,
  TCP_FRAME_MODES,
  type TcpProfileStatus,
} from '@/types/communicationProfiles';

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('communicationProfiles unified store & settings UI', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-comm');
    syncApiSessionBinding('tok-comm');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    const auth = useAuthStore();
    auth.token = 'tok-comm';
    auth.initialized = true;
    auth.user = {
      id: 'u1',
      username: 'admin',
      displayName: 'Admin',
      role: 'Admin',
      capabilities: [
        Capabilities.SETTINGS_UPDATE,
        Capabilities.PLC_CONNECTION_TEST,
        Capabilities.TCP_CONNECTIONS_OPERATE,
      ],
    };
  });

  afterEach(() => {
    useCommunicationProfilesStore().reset();
    vi.restoreAllMocks();
  });

  it('loads, edits and saves unified profiles via /communication/profiles, keeping draft on 409', async () => {
    let conflictMode = false;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (method === 'GET' && url.endsWith('/communication/profiles')) {
        return json({
          success: true,
          revision: 4,
          plcProfiles: [
            {
              id: 's7-main',
              name: '主线S7',
              enabled: true,
              protocol: 'S7',
              host: '192.168.1.10',
              port: 102,
              cpuType: 'S71500',
              rack: 0,
              slot: 0,
              unitId: 1,
              byteOrder: 'ABCD',
              heartbeatAddress: 'DB1.DBW0',
              heartbeatIntervalMs: 1000,
              bindings: [{ address: 'DB1.DBW0', dataType: 'Word', canRead: true, canWrite: false, maxElementCount: 1, allowedFunctionCodes: [] }],
            },
          ],
          tcpProfiles: [],
          serialProfiles: [],
        });
      }
      if (method === 'PUT' && url.endsWith('/communication/profiles')) {
        const body = JSON.parse(String(init?.body ?? '{}'));
        if (conflictMode) {
          return json({ success: false, errorCode: 'APP_CONFIG_REVISION_CONFLICT', message: '版本冲突', actualRevision: 9 }, 409);
        }
        expect(body.expectedRevision).toBe(4);
        expect(body.plcProfiles[0].slot).toBe(0);
        expect(body.tcpProfiles).toHaveLength(1);
        expect(body.serialProfiles).toHaveLength(1);
        return json({
          success: true,
          revision: 5,
          message: '通讯 Profile 已保存并同步运行态。',
          plcProfiles: body.plcProfiles,
          tcpProfiles: body.tcpProfiles,
          serialProfiles: body.serialProfiles,
        });
      }
      return json({});
    });
    vi.stubGlobal('fetch', fetchMock);

    const store = useCommunicationProfilesStore();
    await store.load();
    expect(store.revision).toBe(4);
    expect(store.draft.plcProfiles[0]?.slot).toBe(0);

    store.addTcpProfile();
    store.addSerialProfile();
    expect(store.dirty).toBe(true);

    const saved = await store.save();
    expect(saved.revision).toBe(5);
    expect(store.dirty).toBe(false);

    conflictMode = true;
    store.draft.plcProfiles[0]!.host = '192.168.1.99';
    store.markChanged();
    await expect(store.save()).rejects.toThrow();
    expect(store.conflictRevision).toBe(9);
    expect(store.draft.plcProfiles[0]?.host).toBe('192.168.1.99');
  });

  it('tests PLC/Modbus connection and runs TCP debug without leaking draft timeout or deleted runtime state', async () => {
    let resolveDelayedStatus: ((res: Response) => void) | null = null;
    let sendBodyCapture: Record<string, unknown> | null = null;

    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        const method = (init?.method ?? 'GET').toUpperCase();
        if (method === 'GET' && url.endsWith('/communication/profiles')) {
          return Promise.resolve(
            json({
              success: true,
              revision: 2,
              plcProfiles: [{ id: 'modbus-1', name: '仪表Modbus', enabled: true, protocol: 'MODBUS_TCP', host: '127.0.0.1', port: 502, unitId: 1, bindings: [{ address: '0', dataType: 'Word', canRead: true, canWrite: false, maxElementCount: 4, allowedFunctionCodes: ['ReadHolding'] }] }],
              tcpProfiles: [{ id: 'tcp-1', name: '扫码TCP', enabled: true, mode: 'Client', remoteHost: '127.0.0.1', remotePort: 9000, encoding: 'UTF8', frameMode: 'Raw', timeoutMs: 3000 }],
              serialProfiles: [],
            })
          );
        }
        if (method === 'POST' && url.endsWith('/communication/plc/modbus-1/test')) {
          return Promise.resolve(json({ success: true, profileId: 'modbus-1', protocol: 'MODBUS_TCP', message: 'Modbus TCP 连接正常', durationMs: 12 }));
        }
        if (method === 'GET' && url.endsWith('/communication/tcp/tcp-1/status')) {
          if (!resolveDelayedStatus) {
            const status: TcpProfileStatus = { profileId: 'tcp-1', mode: 'Client', isConnected: true, isListening: false, localEndpoint: '127.0.0.1:50001', remoteEndpoint: '127.0.0.1:9000', connectedClients: 0, lastError: '', lastConnectedAtUtc: null, lastReceivedAtUtc: null, lastSentAtUtc: null };
            return Promise.resolve(json(status));
          }
          return new Promise<Response>((resolve) => { resolveDelayedStatus = resolve; });
        }
        if (method === 'POST' && url.endsWith('/communication/tcp/tcp-1/send')) {
          sendBodyCapture = JSON.parse(String(init?.body ?? '{}'));
          return Promise.resolve(json({ success: true, message: 'ok', response: 'PONG', bytesReceived: 4, status: null }));
        }
        return Promise.resolve(json({ frames: [] }));
      })
    );

    const store = useCommunicationProfilesStore();
    await store.load();

    const probe = await store.testPlcConnection('modbus-1');
    expect(probe.success).toBe(true);
    expect(store.plcTestResultById['modbus-1']?.durationMs).toBe(12);

    const status = await store.fetchTcpStatus('tcp-1');
    expect(status?.isConnected).toBe(true);

    store.updateTcpProfile('tcp-1', { timeoutMs: 99999 });
    await store.sendTcp('tcp-1', { payload: 'PING', isHex: false, waitResponse: true });
    expect(sendBodyCapture).toEqual({ payload: 'PING', isHex: false, waitResponse: true });
    expect(sendBodyCapture).not.toHaveProperty('responseTimeoutMs');

    // Deleting a profile clears runtime cache and ignores delayed in-flight status response
    resolveDelayedStatus = () => {};
    const inflight = store.fetchTcpStatus('tcp-1');
    store.removeTcpProfile('tcp-1');
    expect(store.tcpStatusById['tcp-1']).toBeUndefined();
    resolveDelayedStatus(json({ profileId: 'tcp-1', mode: 'Client', isConnected: true, isListening: false, localEndpoint: null, remoteEndpoint: null, connectedClients: 0, lastError: '', lastConnectedAtUtc: null, lastReceivedAtUtc: null, lastSentAtUtc: null }));
    await inflight;
    expect(store.tcpStatusById['tcp-1']).toBeUndefined();
  });

  it('renders unified subtabs, standard PLC data types + 6 Modbus codes, removes Hex frameMode, and guards Server send', async () => {
    expect(TCP_FRAME_MODES).toEqual(['Raw', 'Line', 'FixedLength']);
    expect(MODBUS_FUNCTION_CODES).toHaveLength(6);
    expect(PLC_DATA_TYPES).toContain('Float');

    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url.endsWith('/communication/profiles')) {
          return Promise.resolve(
            json({
              success: true,
              revision: 1,
              plcProfiles: [{ id: 'mb-1', name: 'Modbus1', enabled: true, protocol: 'MODBUS_TCP', host: '127.0.0.1', port: 502, unitId: 1, bindings: [{ address: '0', dataType: 'Word', canRead: true, canWrite: false, maxElementCount: 1, allowedFunctionCodes: ['ReadHolding'] }] }],
              tcpProfiles: [{ id: 'srv-1', name: '服务端', enabled: true, mode: 'Server', localHost: '127.0.0.1', localPort: 9100, encoding: 'HEX', frameMode: 'Raw', timeoutMs: 5000 }],
              serialProfiles: [{ id: 'ser-1', name: '光源串口', enabled: true, portName: 'COM1', baudRate: 9600, dataBits: 8, stopBits: 'One', parity: 'None' }],
            })
          );
        }
        if (url.endsWith('/communication/tcp/srv-1/status')) {
          return Promise.resolve(json({ profileId: 'srv-1', mode: 'Server', isConnected: false, isListening: true, localEndpoint: '127.0.0.1:9100', remoteEndpoint: null, connectedClients: 0, lastError: '', lastConnectedAtUtc: null, lastReceivedAtUtc: null, lastSentAtUtc: null }));
        }
        return Promise.resolve(json({ frames: [] }));
      })
    );

    const wrapper = mount(CommunicationSettingsTab);
    await flushPromises();
    expect(wrapper.findAll('[data-testid="select-plc-datatype-0-0"] option')).toHaveLength(PLC_DATA_TYPES.length);
    expect(wrapper.findAll('[data-testid="modbus-fc-group-0-0"] input[type="checkbox"]')).toHaveLength(6);

    await wrapper.get('[data-testid="comm-subtab-tcp"]').trigger('click');
    await flushPromises();
    expect(wrapper.find('[data-testid="tcp-hex-encoding-hint"]').exists()).toBe(true);
    expect(wrapper.get('[data-testid="btn-tcp-send"]').attributes('disabled')).toBeDefined();
    expect(wrapper.get('[data-testid="btn-tcp-server-start"]').attributes('disabled')).toBeDefined();

    await wrapper.get('[data-testid="comm-subtab-serial"]').trigger('click');
    expect(wrapper.find('[data-testid="serial-profile-card-0"]').exists()).toBe(true);
    wrapper.unmount();
  });

  it('keeps selecting the second TCP profile when clearing its id temporarily during rename', () => {
    const store = useCommunicationProfilesStore();
    store.draft.tcpProfiles = [
      { id: 'tcp_1', name: 'A', enabled: true, mode: 'Client', remoteHost: '127.0.0.1', remotePort: 9001, localHost: '0.0.0.0', localPort: 9001, encoding: 'UTF8', frameMode: 'Line', fixedLength: 0, lineEnding: 'LF', timeoutMs: 5000, keepAlive: true, reconnect: true, connectOnStartup: false, description: '' },
      { id: 'tcp_2', name: 'B', enabled: true, mode: 'Client', remoteHost: '127.0.0.1', remotePort: 9002, localHost: '0.0.0.0', localPort: 9002, encoding: 'UTF8', frameMode: 'Line', fixedLength: 0, lineEnding: 'LF', timeoutMs: 5000, keepAlive: true, reconnect: true, connectOnStartup: false, description: '' },
    ];
    store.selectTcpProfile('tcp_2');

    store.updateTcpProfile('tcp_2', { id: '' });
    expect(store.selectedTcpId).toBe('');
    expect(store.selectedTcpProfile?.name).toBe('B');

    store.updateTcpProfile('', { id: 'tcp_renamed' });
    expect(store.draft.tcpProfiles[0]?.id).toBe('tcp_1');
    expect(store.draft.tcpProfiles[1]?.id).toBe('tcp_renamed');
    expect(store.selectedTcpProfile?.id).toBe('tcp_renamed');
  });
});
