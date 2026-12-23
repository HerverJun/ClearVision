import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { createPinia, setActivePinia } from 'pinia';
import UiConfirmDialog from '@/components/ui/UiConfirmDialog.vue';
import CameraSettingsTab from '@/components/settings/CameraSettingsTab.vue';
import { useAuthStore } from '@/stores/auth';
import { useCameraStore } from '@/stores/camera';
import { Capabilities } from '@/lib/permissions';
import { normalizeCameraBinding } from '@/types/camera';

const DIALOG_STUBS = { DialogPortal: { template: '<div><slot /></div>' } };

describe('UiConfirmDialog & CameraSettingsTab delete confirmation', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('emits confirm/cancel and locks interactions while loading', async () => {
    const wrapper = mount(UiConfirmDialog, {
      props: {
        open: true,
        title: '删除确认',
        message: '确定执行删除操作？',
        detail: '此操作不可撤销。',
        tone: 'danger',
        confirmLabel: '删除',
      },
      global: { stubs: DIALOG_STUBS },
    });

    expect(wrapper.get('[data-testid="ui-confirm-dialog"]').text()).toContain('删除确认');
    expect(wrapper.get('[data-testid="ui-confirm-dialog"]').text()).toContain('此操作不可撤销。');

    await wrapper.get('[data-testid="btn-confirm-proceed"]').trigger('click');
    expect(wrapper.emitted('confirm')).toHaveLength(1);

    await wrapper.get('[data-testid="btn-confirm-cancel"]').trigger('click');
    expect(wrapper.emitted('cancel')).toHaveLength(1);
    expect(wrapper.emitted('update:open')?.[0]).toEqual([false]);

    await wrapper.setProps({ loading: true });
    await wrapper.get('[data-testid="btn-confirm-proceed"]').trigger('click');
    await wrapper.get('[data-testid="btn-confirm-cancel"]').trigger('click');
    expect(wrapper.emitted('confirm')).toHaveLength(1);
    expect(wrapper.emitted('cancel')).toHaveLength(1);
    wrapper.unmount();
  });

  it('opens UiConfirmDialog instead of window.confirm when removing a camera binding', async () => {
    const auth = useAuthStore();
    auth.token = 'tok-cam';
    auth.user = {
      id: 'u1',
      username: 'admin',
      displayName: '管理员',
      role: 'Admin',
      capabilities: [Capabilities.SETTINGS_UPDATE, Capabilities.CAMERA_BINDINGS_UPDATE],
    };

    const cameraStore = useCameraStore();
    vi.spyOn(cameraStore, 'loadBindings').mockResolvedValue([]);
    vi.spyOn(cameraStore, 'loadSerialPorts').mockResolvedValue([]);
    const saveSpy = vi.spyOn(cameraStore, 'saveBindings').mockResolvedValue({
      message: 'ok',
      bindings: [],
      activeCameraId: '',
    });
    const nativeConfirmSpy = vi.spyOn(window, 'confirm');

    cameraStore.bindings = [
      normalizeCameraBinding({
        id: 'cam-1',
        displayName: '工位主相机',
        serialNumber: 'SN-1001',
        manufacturer: 'Hikrobot',
        modelName: 'MV-CA050',
        ipAddress: '192.168.1.20',
      }),
    ];

    const wrapper = mount(CameraSettingsTab, {
      global: {
        stubs: {
          ...DIALOG_STUBS,
          CameraDiscoveryPanel: true,
          CameraParametersPanel: true,
          CameraPreviewPanel: true,
          PlanarCalibrationWizardDialog: true,
        },
      },
    });
    await flushPromises();

    await wrapper.get('button[title="删除相机绑定"]').trigger('click');
    await flushPromises();
    expect(nativeConfirmSpy).not.toHaveBeenCalled();
    expect(wrapper.get('[data-testid="camera-delete-confirm-dialog"]').text()).toContain('工位主相机');

    await wrapper.get('[data-testid="btn-camera-delete-cancel"]').trigger('click');
    await flushPromises();
    expect(saveSpy).not.toHaveBeenCalled();

    await wrapper.get('button[title="删除相机绑定"]').trigger('click');
    await flushPromises();
    await wrapper.get('[data-testid="btn-camera-delete-confirm"]').trigger('click');
    await flushPromises();
    expect(saveSpy).toHaveBeenCalledWith({ bindings: [], activeCameraId: '' });
    wrapper.unmount();
  });
});
