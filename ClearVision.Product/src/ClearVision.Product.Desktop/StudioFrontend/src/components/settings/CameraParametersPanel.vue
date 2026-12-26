<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { Radio, RefreshCw, RotateCcw, Save, SlidersHorizontal, Usb, Zap } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import UiSelect from '@/components/ui/UiSelect.vue';
import { pushToast } from '@/lib/toast';
import {
  CAMERA_HARDWARE_TRIGGER_SOURCES,
  CAMERA_PIXEL_FORMATS,
  CAMERA_SOFTWARE_TRIGGER_SOURCES,
  CAMERA_TRIGGER_MODES,
  validateCameraParameterDraft,
  type CameraBindingConfig,
  type CameraSoftwareTriggerSource,
  type SerialPhotoelectricPortInfo,
} from '@/types/camera';

const props = defineProps<{
  binding: CameraBindingConfig | null;
  canEdit: boolean;
  canOperateTrigger: boolean;
  saving: boolean;
  learningEnter: boolean;
  loadingSerialPorts: boolean;
  testingSerial: boolean;
  serialPorts: SerialPhotoelectricPortInfo[];
  serialPortsLoaded: boolean;
}>();

const emit = defineEmits<{
  save: [draft: CameraBindingConfig];
  learnEnter: [];
  refreshSerialPorts: [];
  testSerial: [bindingId: string];
}>();

const draft = ref<CameraBindingConfig | null>(null);

function syncFromProps(): void {
  draft.value = props.binding ? { ...props.binding } : null;
}

watch(() => props.binding, syncFromProps, { immediate: true, deep: true });

const isFrameDriven = computed(
  () => draft.value?.triggerMode === 'Continuous' || draft.value?.triggerMode === 'External'
);
const isSoftwareTrigger = computed(() => draft.value?.triggerMode === 'Software');
const isEnterTrigger = computed(
  () => isSoftwareTrigger.value && draft.value?.softwareTriggerSource === 'EnterPhotoelectric'
);
const isSerialTrigger = computed(
  () => isSoftwareTrigger.value && draft.value?.softwareTriggerSource === 'SerialPhotoelectric'
);

const hardwareTriggerOptions = CAMERA_HARDWARE_TRIGGER_SOURCES.map((line) => ({ value: line, label: line }));
const serialPortOptions = computed(() => [
  { value: '', label: '选择已识别串口...' },
  ...props.serialPorts.map((port) => ({
    value: port.portName,
    label: `${port.displayName}${port.isRecommended ? ' (推荐)' : ''}`,
  })),
]);

const isDirty = computed(() => {
  if (!props.binding || !draft.value) return false;
  return JSON.stringify(props.binding) !== JSON.stringify(draft.value);
});

const serialPortHint = computed(() => {
  if (!props.serialPortsLoaded) return '点击“识别”自动枚举本机 USB 串口。';
  if (props.serialPorts.length === 0) return '未发现可用串口设备；插入传感器后可重新识别。';
  const rec = props.serialPorts.find((p) => p.isRecommended) ?? props.serialPorts[0];
  return rec ? `推荐串口：${rec.displayName}` : `已发现 ${props.serialPorts.length} 个串口`;
});

function handleSoftwareSourceChange(): void {
  if (isSerialTrigger.value && props.canOperateTrigger && !props.serialPortsLoaded) {
    emit('refreshSerialPorts');
  }
}

function handleSave(): void {
  if (!draft.value) return;
  const check = validateCameraParameterDraft(draft.value);
  if (!check.ok) {
    pushToast(check.message ?? '相机参数校验失败', 'warning');
    return;
  }
  emit('save', { ...draft.value });
}

function applyLearnedDeviceId(deviceId: string): void {
  if (draft.value && deviceId.trim()) {
    draft.value.enterPhotoelectricDeviceId = deviceId.trim();
  }
}

function applyRecommendedPort(portName: string): void {
  if (draft.value && portName.trim() && !draft.value.serialPhotoelectricPortName.trim()) {
    draft.value.serialPhotoelectricPortName = portName.trim().toUpperCase();
  }
}

defineExpose({ applyLearnedDeviceId, applyRecommendedPort });
</script>

<template>
  <section
    class="flex flex-col rounded-lg border border-border bg-surface cv-shadow-card"
    data-testid="camera-parameters-panel"
  >
    <div class="flex min-h-[52px] items-center justify-between gap-2 border-b border-[var(--cv-hairline)] px-5 py-3.5">
      <div class="flex min-w-0 items-center gap-2">
        <SlidersHorizontal class="size-4 shrink-0 text-action" />
        <h3 class="truncate text-[14px] font-semibold text-fg">
          参数配置：{{ draft ? draft.displayName : '未选择相机' }}
        </h3>
        <span
          v-if="isDirty"
          class="rounded-full border border-transparent bg-warn-soft px-2.5 py-0.5 text-[11.5px] font-medium text-warn-soft-fg"
        >
          有未保存修改
        </span>
      </div>
      <span v-if="draft" class="shrink-0 font-mono text-xs text-fg-subtle">{{ draft.serialNumber || draft.id }}</span>
    </div>

    <div v-if="!draft" class="flex flex-1 flex-col items-center justify-center px-6 py-12 text-center">
      <span class="mb-2.5 grid size-11 place-items-center rounded-full bg-toolbar text-fg-subtle">
        <SlidersHorizontal class="size-5" />
      </span>
      <p class="text-[13px] font-medium text-fg">尚未选择相机</p>
      <p class="mt-1 max-w-sm text-xs leading-relaxed text-fg-subtle">
        请先在上方已绑定相机列表中选择一台相机，再配置曝光、增益与触发输入参数。
      </p>
    </div>

    <div v-else class="flex flex-col gap-4 p-5">
      <div class="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <label class="flex flex-col gap-1">
          <span class="text-xs font-medium text-fg-muted">逻辑名称</span>
          <input
            v-model="draft.displayName"
            type="text"
            :disabled="!canEdit"
            class="h-9 rounded-md border border-border bg-toolbar px-2.5 text-[13px] text-fg focus:border-action focus:bg-surface focus:outline-none disabled:opacity-50"
          />
        </label>
        <div class="flex items-end pb-1.5">
          <label class="inline-flex cursor-pointer items-center gap-2 text-xs text-fg select-none">
            <input v-model="draft.isEnabled" type="checkbox" :disabled="!canEdit" class="cv-mac-switch cv-mac-switch-sm accent-action cursor-pointer" />
            <span>启用该相机绑定</span>
          </label>
        </div>
        <label class="flex flex-col gap-1 sm:col-span-2">
          <span class="text-xs font-medium text-fg-muted">用途 / 工位说明</span>
          <input
            v-model="draft.description"
            type="text"
            placeholder="如：工位1顶视外观检测相机"
            :disabled="!canEdit"
            data-testid="input-camera-description"
            class="h-9 rounded-md border border-border bg-toolbar px-2.5 text-[13px] text-fg focus:border-action focus:bg-surface focus:outline-none disabled:opacity-50"
          />
        </label>
      </div>

      <div class="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <label class="flex flex-col gap-1">
          <span class="text-xs font-medium text-fg-muted">曝光时间 (10 - 1000000 µs)</span>
          <input
            v-model.number="draft.exposureTimeUs"
            type="number"
            min="10"
            max="1000000"
            :disabled="!canEdit"
            class="h-9 rounded-md border border-border bg-toolbar px-2.5 font-mono text-[13px] tabular-nums text-fg focus:border-action focus:bg-surface focus:outline-none disabled:opacity-50"
          />
        </label>

        <label class="flex flex-col gap-1">
          <span class="text-xs font-medium text-fg-muted">增益 (0.0 - 24.0 dB)</span>
          <input
            v-model.number="draft.gainDb"
            type="number"
            step="0.1"
            min="0"
            max="24"
            :disabled="!canEdit"
            class="h-9 rounded-md border border-border bg-toolbar px-2.5 font-mono text-[13px] tabular-nums text-fg focus:border-action focus:bg-surface focus:outline-none disabled:opacity-50"
          />
        </label>

        <div class="flex flex-col gap-1">
          <span class="text-xs font-medium text-fg-muted">像素格式</span>
          <UiSelect
            v-model="draft.pixelFormat"
            :options="CAMERA_PIXEL_FORMATS"
            :disabled="!canEdit"
            aria-label="像素格式"
          />
        </div>

        <div class="flex flex-col gap-1">
          <span class="text-xs font-medium text-fg-muted">触发模式</span>
          <UiSelect
            v-model="draft.triggerMode"
            :options="CAMERA_TRIGGER_MODES"
            :disabled="!canEdit"
            aria-label="触发模式"
          />
        </div>

        <label class="flex flex-col gap-1">
          <span class="text-xs font-medium text-fg-muted">目标采集帧率 (1 - 120 fps)</span>
          <input
            v-model.number="draft.targetFrameRateFps"
            type="number"
            min="1"
            max="120"
            :disabled="!canEdit || !isFrameDriven"
            class="h-9 rounded-md border border-border bg-toolbar px-2.5 font-mono text-[13px] tabular-nums text-fg focus:border-action focus:bg-surface focus:outline-none disabled:opacity-45"
          />
          <span class="text-xs text-fg-subtle">
            {{ isFrameDriven ? '帧驱动模式下按目标 fps 在应用侧节流。' : '仅 Continuous / External 模式下可编辑。' }}
          </span>
        </label>

        <div v-if="draft.triggerMode === 'External'" class="flex flex-col gap-1">
          <span class="text-xs font-medium text-fg-muted">外触发输入线</span>
          <UiSelect
            v-model="draft.hardwareTriggerSource"
            :options="hardwareTriggerOptions"
            :disabled="!canEdit"
            aria-label="外触发输入线"
          />
        </div>

        <div v-if="isSoftwareTrigger" class="flex flex-col gap-1">
          <span class="text-xs font-medium text-fg-muted">软件触发来源</span>
          <UiSelect
            :model-value="draft.softwareTriggerSource"
            :options="CAMERA_SOFTWARE_TRIGGER_SOURCES"
            :disabled="!canEdit"
            aria-label="软件触发来源"
            @update:model-value="(val) => { if (draft) { draft.softwareTriggerSource = val as CameraSoftwareTriggerSource; handleSoftwareSourceChange(); } }"
          />
        </div>
      </div>

      <!-- 回车光电触发子区 -->
      <div v-if="isEnterTrigger" class="flex flex-col gap-3 rounded-xl bg-toolbar/45 p-4">
        <div class="flex items-center gap-1.5 text-xs font-semibold text-fg">
          <Usb class="size-3.5 text-info" />
          <span>USB 回车光电触发配置</span>
        </div>
        <div class="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <label class="flex flex-col gap-1 sm:col-span-2">
            <span class="text-xs text-fg-muted">回车设备过滤（留空接受任意键盘类回车设备）</span>
            <div class="flex items-center gap-2">
              <input
                v-model="draft.enterPhotoelectricDeviceId"
                type="text"
                :disabled="!canEdit"
                placeholder="例如 HID\\VID_..."
                class="h-9 flex-1 rounded-md border border-border bg-surface px-2.5 font-mono text-[13px] text-fg focus:border-action focus:outline-none disabled:opacity-50"
              />
              <UiButton
                variant="secondary"
                size="sm"
                class="h-9 shrink-0"
                :disabled="!canOperateTrigger || learningEnter"
                :title="canOperateTrigger ? '等待传感器发送一次回车以学习设备标识' : '当前账号没有触发输入操作权限'"
                data-testid="btn-learn-enter-device"
                @click="emit('learnEnter')"
              >
                <Zap class="size-3.5" />
                <span>{{ learningEnter ? '等待回车...' : '学习 USB 设备' }}</span>
              </UiButton>
            </div>
          </label>
          <label class="flex flex-col gap-1">
            <span class="text-xs text-fg-muted">防抖时间 (0 - 5000 ms)</span>
            <input
              v-model.number="draft.enterPhotoelectricDebounceMs"
              type="number"
              min="0"
              max="5000"
              :disabled="!canEdit"
              class="h-9 rounded-md border border-border bg-surface px-2.5 font-mono text-[13px] tabular-nums text-fg focus:border-action focus:outline-none disabled:opacity-50"
            />
          </label>
          <label class="flex flex-col gap-1">
            <span class="text-xs text-fg-muted">等待超时 (100 - 600000 ms)</span>
            <input
              v-model.number="draft.enterPhotoelectricTimeoutMs"
              type="number"
              min="100"
              max="600000"
              :disabled="!canEdit"
              class="h-9 rounded-md border border-border bg-surface px-2.5 font-mono text-[13px] tabular-nums text-fg focus:border-action focus:outline-none disabled:opacity-50"
            />
          </label>
        </div>
        <label class="inline-flex cursor-pointer items-center gap-2 text-xs text-fg select-none">
          <input v-model="draft.ignoreEnterTriggerWhileBusy" type="checkbox" :disabled="!canEdit" class="cv-mac-switch cv-mac-switch-sm accent-action cursor-pointer" />
          <span>忙碌时忽略新触发（防重复拍照）</span>
        </label>
      </div>

      <!-- 串口光电触发子区 -->
      <div v-if="isSerialTrigger" class="flex flex-col gap-3 rounded-xl bg-toolbar/45 p-4">
        <div class="flex items-center gap-1.5 text-xs font-semibold text-fg">
          <Radio class="size-3.5 text-info" />
          <span>串口光电触发配置（遮挡帧 01 11）</span>
        </div>
        <div class="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <div class="flex flex-col gap-1 sm:col-span-2">
            <span class="text-xs text-fg-muted">串口号（如 COM3）</span>
            <div class="flex flex-wrap items-center gap-2">
              <input
                v-model="draft.serialPhotoelectricPortName"
                type="text"
                :disabled="!canEdit"
                placeholder="COM3"
                class="h-9 w-28 rounded-md border border-border bg-surface px-2.5 font-mono text-[13px] uppercase text-fg focus:border-action focus:outline-none disabled:opacity-50"
              />
              <UiSelect
                v-if="serialPorts.length > 0"
                :model-value="draft.serialPhotoelectricPortName"
                :options="serialPortOptions"
                :disabled="!canEdit"
                size="sm"
                aria-label="选择已识别串口"
                trigger-class="flex-1 min-w-[140px] h-9"
                @update:model-value="(val) => { if (draft) draft.serialPhotoelectricPortName = val; }"
              />
              <UiButton
                variant="secondary"
                size="sm"
                class="h-9"
                :disabled="!canOperateTrigger || loadingSerialPorts"
                data-testid="btn-refresh-serial-ports"
                @click="emit('refreshSerialPorts')"
              >
                <RefreshCw class="size-3.5" :class="loadingSerialPorts && 'animate-spin'" />
                <span>识别</span>
              </UiButton>
              <UiButton
                variant="secondary"
                size="sm"
                class="h-9"
                :disabled="!canOperateTrigger || testingSerial || isDirty"
                :title="isDirty ? '请先保存相机配置后再测试串口光电' : '等待传感器发送遮挡帧 01 11'"
                data-testid="btn-test-serial-photoelectric"
                @click="emit('testSerial', draft.id)"
              >
                <span>{{ testingSerial ? '等待遮挡...' : '测试触发' }}</span>
              </UiButton>
            </div>
            <span class="text-xs text-fg-subtle">{{ serialPortHint }}</span>
          </div>

          <label class="flex flex-col gap-1">
            <span class="text-xs text-fg-muted">波特率</span>
            <input
              v-model.number="draft.serialPhotoelectricBaudRate"
              type="number"
              min="1"
              :disabled="!canEdit"
              class="h-9 rounded-md border border-border bg-surface px-2.5 font-mono text-[13px] tabular-nums text-fg focus:border-action focus:outline-none disabled:opacity-50"
            />
          </label>
          <label class="flex flex-col gap-1">
            <span class="text-xs text-fg-muted">防抖时间 (0 - 5000 ms)</span>
            <input
              v-model.number="draft.serialPhotoelectricDebounceMs"
              type="number"
              min="0"
              max="5000"
              :disabled="!canEdit"
              class="h-9 rounded-md border border-border bg-surface px-2.5 font-mono text-[13px] tabular-nums text-fg focus:border-action focus:outline-none disabled:opacity-50"
            />
          </label>
          <label class="flex flex-col gap-1">
            <span class="text-xs text-fg-muted">等待超时 (100 - 600000 ms)</span>
            <input
              v-model.number="draft.serialPhotoelectricTimeoutMs"
              type="number"
              min="100"
              max="600000"
              :disabled="!canEdit"
              class="h-9 rounded-md border border-border bg-surface px-2.5 font-mono text-[13px] tabular-nums text-fg focus:border-action focus:outline-none disabled:opacity-50"
            />
          </label>
          <div class="flex items-end pb-1.5">
            <label class="inline-flex cursor-pointer items-center gap-2 text-xs text-fg select-none">
              <input
                v-model="draft.ignoreSerialPhotoelectricTriggerWhileBusy"
                type="checkbox"
                :disabled="!canEdit"
                class="cv-mac-switch cv-mac-switch-sm accent-action cursor-pointer"
              />
              <span>串口忙碌时忽略新触发</span>
            </label>
          </div>
        </div>
      </div>

      <div class="flex items-center justify-end gap-2 border-t border-[var(--cv-hairline)] pt-3.5">
        <UiButton variant="secondary" size="sm" :disabled="!isDirty || saving" @click="syncFromProps">
          <RotateCcw class="size-3.5" />
          <span>重置当前值</span>
        </UiButton>
        <UiButton
          variant="primary"
          size="sm"
          :disabled="!canEdit || saving"
          :title="canEdit ? '保存当前相机配置到服务端' : '当前账号没有修改相机配置的权限'"
          data-testid="btn-save-camera-config"
          @click="handleSave"
        >
          <Save class="size-3.5" />
          <span>{{ saving ? '保存中...' : '保存相机配置' }}</span>
        </UiButton>
      </div>
    </div>
  </section>
</template>
