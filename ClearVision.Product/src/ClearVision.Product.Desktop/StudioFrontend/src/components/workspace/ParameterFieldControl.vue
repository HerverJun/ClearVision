<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import {
  NumberFieldRoot, NumberFieldInput, NumberFieldIncrement, NumberFieldDecrement,
  SliderRoot, SliderTrack, SliderRange, SliderThumb, SwitchRoot, SwitchThumb,
  SelectRoot, SelectTrigger, SelectValue, SelectPortal, SelectContent, SelectViewport,
  SelectItem, SelectItemText, SelectItemIndicator,
} from 'reka-ui';
import { Minus, Plus, ChevronDown, Check, Loader2, Link2, HelpCircle, X } from 'lucide-vue-next';
import webMessageBridge from '@/engine/core/messaging/webMessageBridge.js';
import UiTooltip from '@/components/ui/UiTooltip.vue';
import ParameterGlobalVarPopover, {
  type ParameterBindGlobalVariablePayload,
  type ParameterCreateAndBindGlobalVariablePayload,
  type ParameterUnbindGlobalVariablePayload,
} from '@/components/workspace/ParameterGlobalVarPopover.vue';
import { getGlobalVariableTypeMeta } from '@/types/globalVariables';
import { apiClient, describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import {
  FILE_PICKED_EVENT, PICK_FILE_COMMAND, PICK_FILE_COMMAND_RESULT, WEB_MESSAGE_REJECTED,
  buildFilePickedParameterPatch, isPickFileRejectedMessage, isWebView2HostAvailable,
  resolveFilePickerFilter, unwrapBridgePayload, type PendingFilePickRequest,
} from '@/lib/filePicker';
import {
  buildCommunicationProfileSelectOptions, buildPlcAddressSelectOptions, filterCommunicationProfileOptions,
  getNodePlcProfileId, hasSliderRange, isCommunicationProfileKind, isIntegerDataType,
  parseCameraBindings, parseCommunicationProfileOptions, toBooleanValue, toNumericValue,
  withSavedCameraBindingFallback, type CameraBindingOption, type NormalizedParameter,
} from '@/lib/parameterPanelModel';
import type { CommunicationProfileOptionsSnapshot } from '@/types/communicationProfiles';
import type { FlowOperatorNode } from '@/types/studio';

const EMPTY_PROFILE_OPTIONS: CommunicationProfileOptionsSnapshot = {
  plcProfiles: [],
  tcpProfiles: [],
  serialProfiles: [],
};

const props = withDefaults(
  defineProps<{
    projectId?: string;
    node: FlowOperatorNode;
    param: NormalizedParameter;
    allParams?: NormalizedParameter[];
    readOnly?: boolean;
    cameraBindings?: CameraBindingOption[];
    communicationProfileOptions?: CommunicationProfileOptionsSnapshot;
    globalVariables?: Record<string, unknown> | null;
  }>(),
  {
    projectId: '',
    allParams: undefined,
    readOnly: false,
    cameraBindings: undefined,
    communicationProfileOptions: undefined,
    globalVariables: null,
  }
);

const emit = defineEmits<{
  'update-parameters': [payload: { nodeId: string; patch: Record<string, unknown> }];
  'bind-global-variable': [payload: ParameterBindGlobalVariablePayload];
  'unbind-global-variable': [payload: ParameterUnbindGlobalVariablePayload];
  'create-bind-global-variable': [payload: ParameterCreateAndBindGlobalVariablePayload];
  'open-global-variables': [variableId: string];
}>();

const pendingPick = ref<PendingFilePickRequest | null>(null);
const localCameraBindings = ref<CameraBindingOption[]>([]);
const cameraLoading = ref(false);
const cameraError = ref('');
const localProfileOptions = ref<CommunicationProfileOptionsSnapshot>(EMPTY_PROFILE_OPTIONS);
const profileLoading = ref(false);
const profileError = ref('');
let pickSeq = 0;
let cameraLoadSeq = 0;
let profileLoadSeq = 0;

const isGlobalBound = computed(() => Boolean(props.param.globalVariableBinding));
const isControlDisabled = computed(() => props.readOnly || props.param.dependency.disabled || isGlobalBound.value);
const stringValue = computed(() => String(props.param.value ?? ''));
const boolValue = computed(() => toBooleanValue(props.param.value));
const isCameraBinding = computed(() => props.param.kind === 'cameraBinding');
const isCommunicationProfile = computed(() => isCommunicationProfileKind(props.param.kind));
const isPlcAddress = computed(() => props.param.kind === 'plcAddress');
const isNumericPlcAddress = computed(() => isPlcAddress.value && isIntegerDataType(props.param.dataType));
const needsProfileOptions = computed(() => isCommunicationProfile.value || isPlcAddress.value);
const usesExternalCamera = computed(() => props.cameraBindings !== undefined);
const usesExternalProfileOptions = computed(() => props.communicationProfileOptions !== undefined);
const rawCameraList = computed(() => (usesExternalCamera.value ? props.cameraBindings! : localCameraBindings.value));
const rawProfileSnapshot = computed(() =>
  usesExternalProfileOptions.value ? props.communicationProfileOptions! : localProfileOptions.value
);
const filteredProfileList = computed(() =>
  isCommunicationProfileKind(props.param.kind)
    ? filterCommunicationProfileOptions(props.param.kind, props.node.type, rawProfileSnapshot.value)
    : []
);
const selectedPlcProfileId = computed(() =>
  isPlcAddress.value ? getNodePlcProfileId(props.node, props.allParams) : ''
);
const selectedPlcFunctionCode = computed(() => {
  if (!isPlcAddress.value) return '';
  const paramMatch = props.allParams?.find((p) => p.name.trim().toLowerCase() === 'functioncode');
  return paramMatch ? String(paramMatch.value ?? '') : '';
});
const plcAddressOptions = computed(() =>
  isPlcAddress.value
    ? buildPlcAddressSelectOptions(
        props.node.type,
        selectedPlcProfileId.value,
        rawProfileSnapshot.value,
        props.param.value,
        selectedPlcFunctionCode.value
      )
    : []
);
const usePlcAddressSelect = computed(() => isPlcAddress.value && plcAddressOptions.value.length > 0);

const selectOptions = computed(() => {
  if (isCameraBinding.value) {
    return withSavedCameraBindingFallback(rawCameraList.value, props.param.value).map((b) => ({
      value: b.id,
      label: b.label,
    }));
  }
  if (isCommunicationProfileKind(props.param.kind)) {
    return buildCommunicationProfileSelectOptions(
      props.param.kind,
      props.node.type,
      rawProfileSnapshot.value,
      props.param.value
    );
  }
  if (usePlcAddressSelect.value) return plcAddressOptions.value;
  return props.param.options;
});
const selectedOptionLabel = computed(() => {
  const matched = selectOptions.value.find((opt) => opt.value === stringValue.value);
  return matched
    ? matched.label
    : isCameraBinding.value || isCommunicationProfile.value || usePlcAddressSelect.value
      ? ''
      : stringValue.value;
});
const selectPlaceholder = computed(() => {
  if (isCameraBinding.value) return cameraLoading.value ? '正在加载已绑定相机...' : '请选择已绑定相机...';
  if (isCommunicationProfile.value) return profileLoading.value ? '正在加载设备连接...' : '请选择设备连接...';
  if (usePlcAddressSelect.value) return '请选择 PLC 点位...';
  return '请选择...';
});
const showNoCameraHint = computed(
  () => isCameraBinding.value && !cameraLoading.value && !cameraError.value && rawCameraList.value.length === 0
);
const showNoProfileHint = computed(
  () => isCommunicationProfile.value && !profileLoading.value && !profileError.value && filteredProfileList.value.length === 0
);
const isPicking = computed(() => {
  const a = pendingPick.value;
  return Boolean(a && a.projectId === props.projectId && a.nodeId === props.node.id && a.parameterName.toLowerCase() === props.param.name.toLowerCase());
});

function emitPatch(patch: Record<string, unknown>): void {
  if (!isControlDisabled.value) emit('update-parameters', { nodeId: props.node.id, patch });
}
const emitSingle = (value: unknown): void => emitPatch({ [props.param.name]: value });
function handleSelectUpdate(value: unknown): void {
  if (isNumericPlcAddress.value) {
    const parsed = Number.parseInt(String(value ?? ''), 10);
    emitSingle(Number.isFinite(parsed) ? parsed : value);
    return;
  }
  emitSingle(value);
}
function invalidatePendingPick(): void { pickSeq += 1; pendingPick.value = null; }

function handlePickFile(): void {
  if (isControlDisabled.value || pendingPick.value) return;
  if (!isWebView2HostAvailable(webMessageBridge.mockMode)) {
    pushToast('当前为非桌面浏览器模式，无法拉起系统文件管理器，请直接输入路径', 'warning');
    return;
  }
  pendingPick.value = { requestSeq: ++pickSeq, projectId: props.projectId, nodeId: props.node.id, nodeType: props.node.type, parameterName: props.param.name };
  try {
    void webMessageBridge.sendMessage(PICK_FILE_COMMAND, {
      parameterName: props.param.name,
      filter: props.param.fileFilter || resolveFilePickerFilter({ name: props.param.name }, props.node.type),
    });
  } catch (err) {
    pendingPick.value = null;
    pushToast(err instanceof Error ? err.message : '打开文件选择器失败', 'error');
  }
}

function handleFilePickedEvent(event: Record<string, unknown>): void {
  if (isControlDisabled.value) { pendingPick.value = null; return; }
  const active = pendingPick.value;
  if (!active) return;
  const payload = unwrapBridgePayload(event);
  const parameterName = String(payload.ParameterName ?? payload.parameterName ?? '').trim();
  const filePathRaw = payload.FilePath ?? payload.filePath;
  if (
    active.projectId !== props.projectId ||
    active.nodeId !== props.node.id ||
    (parameterName && active.parameterName.toLowerCase() !== parameterName.toLowerCase())
  ) return;
  pendingPick.value = null;
  if (Boolean(payload.IsCancelled ?? payload.isCancelled)) return;
  emitPatch(buildFilePickedParameterPatch({
    node: props.node,
    parameterName: active.parameterName,
    filePath: filePathRaw == null ? '' : String(filePathRaw),
    parameterDefinitions: props.allParams,
  }));
}

function handlePickFileCommandResult(event: Record<string, unknown>): void {
  if (!pendingPick.value) return;
  const payload = unwrapBridgePayload(event);
  if ((payload.success ?? payload.Success) === false) {
    pendingPick.value = null;
    pushToast(String(payload.errorMessage ?? payload.ErrorMessage ?? payload.error ?? '文件选择器调用失败'), 'error');
  }
}

function handleWebMessageRejected(event: Record<string, unknown>): void {
  if (!pendingPick.value || !isPickFileRejectedMessage(event)) return;
  pendingPick.value = null;
  const payload = unwrapBridgePayload(event);
  pushToast(String(payload.errorMessage ?? payload.ErrorMessage ?? payload.error ?? '无权限打开文件选择器'), 'error');
}

async function loadCameraBindings(): Promise<void> {
  const seq = ++cameraLoadSeq;
  cameraLoading.value = true;
  cameraError.value = '';
  try {
    const raw = await apiClient.get<Record<string, unknown>[]>('/cameras/bindings');
    if (seq !== cameraLoadSeq) return;
    localCameraBindings.value = parseCameraBindings(raw);
  } catch (err) {
    if (seq !== cameraLoadSeq || isStaleSessionError(err)) return;
    localCameraBindings.value = [];
    cameraError.value = describeApiError(err, '加载相机绑定失败');
  } finally {
    if (seq === cameraLoadSeq) cameraLoading.value = false;
  }
}

async function loadCommunicationProfileOptions(): Promise<void> {
  const seq = ++profileLoadSeq;
  profileLoading.value = true;
  profileError.value = '';
  try {
    const raw = await apiClient.get<Record<string, unknown>>('/communication/profiles/options');
    if (seq !== profileLoadSeq) return;
    localProfileOptions.value = parseCommunicationProfileOptions(raw);
  } catch (err) {
    if (seq !== profileLoadSeq || isStaleSessionError(err)) return;
    localProfileOptions.value = EMPTY_PROFILE_OPTIONS;
    profileError.value = describeApiError(err, '加载通讯 Profile 列表失败');
  } finally {
    if (seq === profileLoadSeq) profileLoading.value = false;
  }
}

watch(() => [props.projectId, props.node.id, props.param.name], ([p1, n1, k1], [p0, n0, k0]) => {
  if (p1 !== p0 || n1 !== n0 || k1 !== k0) invalidatePendingPick();
});

watch(
  () => props.param.kind === 'file',
  (isFile, _, onCleanup) => {
    if (!isFile) return;
    const u1 = webMessageBridge.on(FILE_PICKED_EVENT, handleFilePickedEvent);
    const u2 = webMessageBridge.on(PICK_FILE_COMMAND_RESULT, handlePickFileCommandResult);
    const u3 = webMessageBridge.on(WEB_MESSAGE_REJECTED, handleWebMessageRejected);
    onCleanup(() => { invalidatePendingPick(); u1(); u2(); u3(); });
  },
  { immediate: true }
);

watch(
  () => [isCameraBinding.value, props.param.dependency.visible, usesExternalCamera.value, props.node.id] as const,
  ([isCam, visible, external]) => {
    if (isCam && visible && !external) void loadCameraBindings();
    else if (!isCam || !visible) { cameraLoadSeq += 1; cameraLoading.value = false; cameraError.value = ''; }
  },
  { immediate: true }
);

watch(
  () => [needsProfileOptions.value, props.param.dependency.visible, usesExternalProfileOptions.value, props.node.id] as const,
  ([needsOpts, visible, external]) => {
    if (needsOpts && visible && !external) void loadCommunicationProfileOptions();
    else if (!needsOpts || !visible) { profileLoadSeq += 1; profileLoading.value = false; profileError.value = ''; }
  },
  { immediate: true }
);
</script>

<template>
  <div
    v-if="param.dependency.visible"
    class="space-y-1.5 min-w-0"
    :class="param.dependency.disabled && 'opacity-75'"
    :data-param-name="param.name"
    :data-param-kind="param.kind"
    :data-effective-disabled="String(param.dependency.disabled)"
    :data-effective-required="String(param.dependency.required)"
  >
    <div class="flex items-center justify-between gap-1.5 min-w-0">
      <div class="flex items-center gap-1 min-w-0">
        <label
          class="min-w-0 truncate text-[13px] font-medium text-fg-muted"
          :title="`${param.displayName} (${param.name})`"
        >
          <span>{{ param.displayName }}</span>
          <span v-if="param.dependency.required" class="ml-0.5 text-action" :data-testid="`param-required-${param.name}`">*</span>
        </label>
        <UiTooltip v-if="param.description" :content="param.description" side="top">
          <button
            type="button"
            tabindex="-1"
            :aria-label="`${param.displayName} 说明`"
            class="inline-flex size-4 shrink-0 items-center justify-center rounded-full text-fg-subtle hover:text-action cursor-help"
          >
            <HelpCircle class="size-3.5" />
          </button>
        </UiTooltip>
      </div>
      <ParameterGlobalVarPopover
        :node="node"
        :param="param"
        :global-variables="globalVariables"
        :read-only="readOnly"
        @bind-global-variable="(p) => emit('bind-global-variable', p)"
        @unbind-global-variable="(p) => emit('unbind-global-variable', p)"
        @create-bind-global-variable="(p) => emit('create-bind-global-variable', p)"
        @open-global-variables="(id) => emit('open-global-variables', id)"
      />
    </div>

    <div
      v-if="param.globalVariableBinding"
      :data-testid="`param-gv-badge-${param.name}`"
      class="flex items-center justify-between gap-1.5 rounded-lg border px-2 py-1 text-xs font-medium"
      :class="
        param.globalVariableBinding.missing
          ? 'border-ng/35 bg-ng-soft text-ng-soft-fg'
          : 'border-action/30 bg-action-soft/75 text-action-soft-fg'
      "
      :title="`已绑定全局变量 ${param.globalVariableBinding.displayName}，运行时由全局变量提供`"
    >
      <button
        type="button"
        class="flex min-w-0 flex-1 items-center gap-1.5 text-left cursor-pointer"
        @click="emit('open-global-variables', param.globalVariableBinding.variableId)"
      >
        <span
          class="size-1.5 shrink-0 rounded-full"
          :style="{ backgroundColor: param.globalVariableBinding.missing ? 'var(--cv-ng)' : getGlobalVariableTypeMeta(param.globalVariableBinding.valueType).color }"
        />
        <Link2 class="size-3 shrink-0 opacity-75" />
        <span class="truncate">{{ param.globalVariableBinding.displayName }}{{ param.globalVariableBinding.missing ? '（变量缺失）' : '' }}</span>
        <span
          v-if="!param.globalVariableBinding.missing && param.globalVariableBinding.variableName && param.globalVariableBinding.variableName !== param.globalVariableBinding.displayName"
          class="hidden sm:inline truncate font-mono text-[11px] font-normal opacity-75"
        >
          {{ param.globalVariableBinding.variableName }}
        </span>
        <span
          v-if="param.globalVariableBinding.conversionMode !== 'Exact'"
          class="shrink-0 rounded bg-surface/80 px-1 py-0.25 font-mono text-[10px] text-fg-muted"
        >
          {{ param.globalVariableBinding.conversionMode }}
        </span>
      </button>
      <button
        v-if="!readOnly"
        type="button"
        aria-label="解除全局变量绑定"
        title="解除绑定"
        :data-testid="`param-gv-quick-unbind-${param.name}`"
        class="inline-flex size-4 shrink-0 items-center justify-center rounded hover:bg-surface/80 hover:text-ng cursor-pointer transition-colors"
        @click="
          emit('unbind-global-variable', {
            nodeId: node.id,
            parameterId: param.id,
            parameterName: param.name,
            bindingId: param.globalVariableBinding.bindingId,
          })
        "
      >
        <X class="size-3" />
      </button>
    </div>

    <!-- Bool -->
    <div v-if="param.kind === 'bool'" class="flex items-center justify-between pt-0.5">
      <SwitchRoot
        :model-value="boolValue"
        :disabled="isControlDisabled"
        :data-testid="`param-input-${param.name}`"
        class="relative inline-flex h-5 w-9 shrink-0 cursor-pointer items-center rounded-full border border-border transition-colors duration-100 data-[state=checked]:border-action data-[state=checked]:bg-action data-[state=unchecked]:bg-surface-2 disabled:opacity-55 disabled:cursor-not-allowed focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/25"
        @update:model-value="(val) => emitSingle(Boolean(val))"
      >
        <SwitchThumb class="block size-3.5 translate-x-0.5 rounded-full bg-white shadow-xs transition-transform duration-100 data-[state=checked]:translate-x-4" />
      </SwitchRoot>
      <span class="text-xs" :class="boolValue ? 'text-action font-medium' : 'text-fg-subtle'">{{ boolValue ? '是' : '否' }}</span>
    </div>

    <!-- Enum, CameraBinding, Communication Profile & PLC Address -->
    <div
      v-else-if="param.kind === 'enum' || param.kind === 'cameraBinding' || isCommunicationProfile || usePlcAddressSelect"
      class="space-y-1"
    >
      <SelectRoot :model-value="stringValue || undefined" :disabled="isControlDisabled" @update:model-value="handleSelectUpdate">
        <SelectTrigger
          :disabled="isControlDisabled"
          :data-testid="`param-select-${param.name}`"
          class="group flex h-8 w-full min-w-0 items-center justify-between rounded-[10px] border border-transparent bg-toolbar px-2.5 text-[13px] text-fg hover:bg-surface-2/80 disabled:opacity-60 disabled:cursor-not-allowed focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/18 data-[state=open]:border-action data-[state=open]:bg-surface data-[state=open]:ring-2 data-[state=open]:ring-action/18 cursor-pointer transition-colors"
        >
          <SelectValue :placeholder="selectPlaceholder" class="truncate">
            <template v-if="selectedOptionLabel">{{ selectedOptionLabel }}</template>
          </SelectValue>
          <Loader2
            v-if="(isCameraBinding && cameraLoading) || (isCommunicationProfile && profileLoading)"
            class="size-4 shrink-0 animate-spin text-fg-subtle"
          />
          <ChevronDown v-else class="size-4 shrink-0 text-fg-subtle transition-transform duration-150 group-data-[state=open]:rotate-180 motion-reduce:transition-none" />
        </SelectTrigger>
        <SelectPortal>
          <SelectContent position="popper" :side-offset="4" class="cv-popover-anim cv-glass-popover z-[var(--cv-z-modal-popover)] max-h-64 min-w-[var(--reka-select-trigger-width)] overflow-hidden rounded-xl border border-border-strong/75">
            <SelectViewport class="p-1.5">
              <div v-if="selectOptions.length === 0" class="px-2.5 py-2 text-xs text-fg-subtle">
                {{
                  isCameraBinding
                    ? cameraLoading
                      ? '正在加载相机绑定...'
                      : '暂无可用相机绑定'
                    : isCommunicationProfile
                      ? profileLoading
                        ? '正在加载设备连接...'
                        : '暂无可用设备连接'
                      : '暂无可选项'
                }}
              </div>
              <SelectItem
                v-for="(opt, idx) in selectOptions"
                :key="`${opt.value}-${idx}`"
                :value="opt.value"
                class="relative flex h-8 cursor-pointer select-none items-center rounded-lg px-2.5 pr-8 text-[13px] text-fg outline-none data-[highlighted]:bg-action-soft data-[highlighted]:text-action-soft-fg"
              >
                <SelectItemText>{{ opt.label }}</SelectItemText>
                <SelectItemIndicator class="absolute right-2 inline-flex items-center"><Check class="size-4 text-action" /></SelectItemIndicator>
              </SelectItem>
            </SelectViewport>
          </SelectContent>
        </SelectPortal>
      </SelectRoot>
      <p v-if="isCameraBinding && cameraError" :data-testid="`param-camera-error-${param.name}`" class="text-xs leading-snug text-ng">{{ cameraError }}</p>
      <p v-else-if="showNoCameraHint" :data-testid="`param-camera-empty-hint-${param.name}`" class="text-xs leading-snug text-warn">
        暂无已绑定相机，请前往系统设置页完成相机绑定。
      </p>
      <p v-if="isCommunicationProfile && profileError" :data-testid="`param-profile-error-${param.name}`" class="text-xs leading-snug text-ng">{{ profileError }}</p>
      <p v-else-if="showNoProfileHint" :data-testid="`param-profile-empty-hint-${param.name}`" class="text-xs leading-snug text-warn">
        暂无可用设备连接，请前往「系统设置 → 设备通讯」配置。
      </p>
    </div>

    <!-- Int / Double (or numeric PLC Address fallback) -->
    <div v-else-if="param.kind === 'int' || param.kind === 'double' || isNumericPlcAddress" class="space-y-1.5">
      <NumberFieldRoot
        :model-value="toNumericValue(param)"
        :min="param.min" :max="param.max" :step="param.step" :disabled="isControlDisabled"
        class="flex h-8 w-full items-center overflow-hidden rounded-[10px] border border-transparent bg-toolbar hover:bg-surface-2/80 data-[disabled]:opacity-60 focus-within:border-action focus-within:bg-surface focus-within:ring-2 focus-within:ring-action/18 transition-colors"
        @update:model-value="(val) => { if (typeof val === 'number' && Number.isFinite(val)) emitSingle(param.kind === 'int' || isNumericPlcAddress ? Math.round(val) : val); }"
      >
        <NumberFieldDecrement class="m-0.5 flex h-7 w-7 shrink-0 items-center justify-center rounded-[7px] text-fg-muted hover:bg-surface hover:text-fg disabled:opacity-40 cursor-pointer transition-colors">
          <Minus class="size-3.5" />
        </NumberFieldDecrement>
        <NumberFieldInput :data-testid="`param-input-${param.name}`" class="h-full w-full min-w-0 bg-transparent px-2 text-center font-mono text-[13px] font-medium tabular-nums text-fg focus:outline-none" />
        <NumberFieldIncrement class="m-0.5 flex h-7 w-7 shrink-0 items-center justify-center rounded-[7px] text-fg-muted hover:bg-surface hover:text-fg disabled:opacity-40 cursor-pointer transition-colors">
          <Plus class="size-3.5" />
        </NumberFieldIncrement>
      </NumberFieldRoot>
      <div v-if="hasSliderRange(param)" class="space-y-0.5">
        <SliderRoot
          :model-value="[toNumericValue(param)]"
          :min="param.min" :max="param.max" :step="param.step" :disabled="isControlDisabled"
          class="relative flex h-4.5 w-full touch-none select-none items-center data-[disabled]:opacity-50"
          @update:model-value="(vals) => { if (vals && typeof vals[0] === 'number') emitSingle(param.kind === 'int' ? Math.round(vals[0]) : vals[0]); }"
        >
          <SliderTrack class="relative h-1 grow rounded-full bg-surface-2"><SliderRange class="absolute h-full rounded-full bg-action" /></SliderTrack>
          <SliderThumb class="block size-3.5 rounded-full border-0 bg-white shadow-[0_1px_3px_rgba(0,0,0,0.28),0_0_0_0.5px_rgba(0,0,0,0.08)] focus:outline-none focus:ring-2 focus:ring-action/25 cursor-pointer" />
        </SliderRoot>
        <div class="flex items-center justify-between font-mono text-[10.5px] tabular-nums text-fg-subtle"><span>{{ param.min }}</span><span>{{ param.max }}</span></div>
      </div>
    </div>

    <!-- File -->
    <div v-else-if="param.kind === 'file'" class="flex items-center gap-1.5 min-w-0">
      <input
        type="text" :value="stringValue" :title="stringValue" :disabled="isControlDisabled"
        placeholder="输入文件路径或点击右侧浏览..." :data-testid="`param-input-${param.name}`"
        class="h-8 flex-1 min-w-0 rounded-[10px] border border-transparent bg-toolbar px-2.5 font-mono text-[13px] text-fg placeholder:font-sans placeholder:text-fg-subtle hover:bg-surface-2/80 disabled:opacity-60 disabled:cursor-not-allowed focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/18 transition-colors"
        @change="(e) => emitSingle((e.target as HTMLInputElement).value)"
      />
      <button
        type="button" :disabled="isControlDisabled || Boolean(pendingPick)" :aria-busy="isPicking"
        :title="isControlDisabled ? '当前参数不可编辑' : isPicking ? '等待文件选择...' : '浏览选择文件'"
        :data-testid="`param-pick-file-${param.name}`"
        class="inline-flex h-8 w-8 shrink-0 items-center justify-center rounded-[10px] border border-transparent bg-toolbar text-[13px] font-semibold text-fg-muted hover:bg-surface-2 hover:text-fg disabled:cursor-not-allowed disabled:opacity-55 cursor-pointer transition-colors"
        @click="handlePickFile"
      >
        <Loader2 v-if="isPicking" class="size-4 animate-spin text-action" /><span v-else class="leading-none tracking-wider">...</span>
      </button>
    </div>

    <!-- String -->
    <input
      v-else type="text" :value="stringValue" :disabled="isControlDisabled" :data-testid="`param-input-${param.name}`"
      class="h-8 w-full min-w-0 rounded-[10px] border border-transparent bg-toolbar px-2.5 text-[13px] text-fg hover:bg-surface-2/80 disabled:opacity-60 disabled:cursor-not-allowed focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/18 transition-colors"
      @change="(e) => emitSingle((e.target as HTMLInputElement).value)"
    />

    <p v-if="param.dependency.disabled && param.dependency.hint" :data-testid="`param-dependency-hint-${param.name}`" class="text-xs leading-snug text-warn">{{ param.dependency.hint }}</p>
  </div>
</template>
