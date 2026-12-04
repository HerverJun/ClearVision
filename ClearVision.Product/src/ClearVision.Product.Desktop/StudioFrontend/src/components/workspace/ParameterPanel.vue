<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue';
import {
  NumberFieldRoot,
  NumberFieldInput,
  NumberFieldIncrement,
  NumberFieldDecrement,
  SliderRoot,
  SliderTrack,
  SliderRange,
  SliderThumb,
  SwitchRoot,
  SwitchThumb,
  SelectRoot,
  SelectTrigger,
  SelectValue,
  SelectPortal,
  SelectContent,
  SelectViewport,
  SelectItem,
  SelectItemText,
  SelectItemIndicator,
} from 'reka-ui';
import { Minus, Plus, ChevronDown, Check, Loader2 } from 'lucide-vue-next';
import { getOperatorTypeDisplayName } from '@legacy/shared/operatorDisplayNames.js';
import webMessageBridge from '@legacy/core/messaging/webMessageBridge.js';
import OperatorIcon from '@/components/ui/OperatorIcon.vue';
import { pushToast } from '@/lib/toast';
import {
  FILE_PICKED_EVENT,
  PICK_FILE_COMMAND,
  PICK_FILE_COMMAND_RESULT,
  WEB_MESSAGE_REJECTED,
  buildFilePickedParameterPatch,
  isPathLikeParameter,
  isPickFileRejectedMessage,
  isWebView2HostAvailable,
  resolveFilePickerFilter,
  unwrapBridgePayload,
  type PendingFilePickRequest,
} from '@/lib/filePicker';
import type { FlowOperatorNode, OperatorMetadata, OperatorParameter, OperatorParameterOption } from '@/types/studio';

const props = withDefaults(
  defineProps<{
    projectId?: string;
    node: FlowOperatorNode | null;
    metadata: OperatorMetadata | undefined;
    readOnly?: boolean;
  }>(),
  {
    projectId: '',
    readOnly: false,
  }
);

const emit = defineEmits<{
  'update-parameter': [payload: { nodeId: string; name: string; value: unknown }];
  'update-parameters': [payload: { nodeId: string; patch: Record<string, unknown> }];
}>();

interface NormalizedParam {
  name: string;
  displayName: string;
  description: string;
  isRequired: boolean;
  kind: 'int' | 'float' | 'bool' | 'enum' | 'file' | 'text';
  value: unknown;
  min?: number;
  max?: number;
  step: number;
  options: OperatorParameterOption[];
  fileFilter?: string;
}

const pendingPick = ref<PendingFilePickRequest | null>(null);
let pickSequence = 0;
let unsubFilePicked: (() => void) | null = null;
let unsubPickResult: (() => void) | null = null;
let unsubRejected: (() => void) | null = null;

function readNum(raw: unknown): number | undefined {
  if (raw === null || raw === undefined || raw === '') return undefined;
  const n = Number(raw);
  return Number.isFinite(n) ? n : undefined;
}

function normalizeOptions(raw: unknown): OperatorParameterOption[] {
  if (!Array.isArray(raw)) return [];
  return raw
    .map((item) => {
      if (typeof item === 'string' || typeof item === 'number') {
        const s = String(item);
        return { label: s, value: s };
      }
      if (item && typeof item === 'object') {
        const obj = item as Record<string, unknown>;
        const value = String(obj.value ?? obj.Value ?? obj.label ?? obj.Label ?? '');
        const label = String(obj.label ?? obj.Label ?? value);
        return value ? { label, value } : null;
      }
      return null;
    })
    .filter((item): item is OperatorParameterOption => item !== null);
}

const normalizedParams = computed<NormalizedParam[]>(() => {
  if (!props.node) return [];
  const metaParams = Array.isArray(props.metadata?.parameters) ? props.metadata!.parameters! : [];
  const nodeParams = Array.isArray(props.node.parameters) ? props.node.parameters : [];

  const metaByName = new Map<string, OperatorParameter>();
  for (const mp of metaParams) {
    const key = String(mp.name ?? (mp as Record<string, unknown>).Name ?? '').toLowerCase();
    if (key) metaByName.set(key, mp);
  }

  const merged: OperatorParameter[] = [];
  const seen = new Set<string>();

  for (const np of nodeParams) {
    const key = String(np.name ?? (np as Record<string, unknown>).Name ?? '');
    if (!key) continue;
    const lower = key.toLowerCase();
    seen.add(lower);
    const meta = metaByName.get(lower);
    merged.push({
      ...(meta ?? {}),
      ...np,
      name: key,
    });
  }

  for (const mp of metaParams) {
    const key = String(mp.name ?? (mp as Record<string, unknown>).Name ?? '');
    if (!key) continue;
    const lower = key.toLowerCase();
    if (!seen.has(lower)) {
      merged.push({ ...mp, name: key, value: mp.defaultValue });
    }
  }

  return merged.map((param) => {
    const record = param as Record<string, unknown>;
    const rawType = String(record.dataType ?? record.DataType ?? 'string').toLowerCase();
    const options = normalizeOptions(record.options ?? record.Options);
    const value = record.value ?? record.Value ?? record.defaultValue ?? record.DefaultValue ?? '';
    const min = readNum(record.minValue ?? record.MinValue);
    const max = readNum(record.maxValue ?? record.MaxValue);

    let kind: NormalizedParam['kind'] = 'text';
    if (options.length > 0 || rawType === 'enum' || rawType === 'select') {
      kind = 'enum';
    } else if (rawType === 'bool' || rawType === 'boolean' || typeof value === 'boolean') {
      kind = 'bool';
    } else if (rawType === 'int' || rawType === 'int32' || rawType === 'int64' || rawType === 'integer') {
      kind = 'int';
    } else if (
      rawType === 'double' ||
      rawType === 'float' ||
      rawType === 'single' ||
      rawType === 'decimal' ||
      rawType === 'number'
    ) {
      kind = 'float';
    } else if (isPathLikeParameter(record)) {
      kind = 'file';
    }

    const step = kind === 'int' ? 1 : max !== undefined && min !== undefined && max - min <= 2 ? 0.05 : 0.1;

    return {
      name: param.name,
      displayName: String(record.displayName ?? record.DisplayName ?? param.name),
      description: String(record.description ?? record.Description ?? ''),
      isRequired: Boolean(record.isRequired ?? record.IsRequired ?? false),
      kind,
      value,
      min,
      max,
      step,
      options,
      fileFilter: kind === 'file' ? resolveFilePickerFilter(record, props.node?.type) : undefined,
    };
  });
});

const nodeDisplayName = computed(() => {
  if (!props.node) return '';
  return props.node.title || props.node.name || getOperatorTypeDisplayName(props.node.type, props.node.type);
});

const typeDisplayLabel = computed(() => {
  if (!props.node) return '';
  const zh = getOperatorTypeDisplayName(props.node.type, props.node.type);
  return zh && zh !== props.node.type ? `${zh} (${props.node.type})` : props.node.type;
});

function hasSliderRange(param: NormalizedParam): boolean {
  return (
    (param.kind === 'int' || param.kind === 'float') &&
    param.min !== undefined &&
    param.max !== undefined &&
    param.max > param.min &&
    param.max - param.min <= 10000
  );
}

function numericValue(param: NormalizedParam): number {
  const n = Number(param.value);
  if (Number.isFinite(n)) return n;
  return param.min ?? 0;
}

function emitUpdate(name: string, value: unknown): void {
  if (!props.node || props.readOnly) return;
  emit('update-parameter', { nodeId: props.node.id, name, value });
  emit('update-parameters', { nodeId: props.node.id, patch: { [name]: value } });
}

function emitBatchUpdate(patch: Record<string, unknown>): void {
  if (!props.node || props.readOnly) return;
  emit('update-parameters', { nodeId: props.node.id, patch });
}

function invalidatePendingPick(): void {
  pickSequence += 1;
  pendingPick.value = null;
}

function isPickingParam(paramName: string): boolean {
  const current = pendingPick.value;
  if (!current || !props.node) return false;
  return (
    current.projectId === props.projectId &&
    current.nodeId === props.node.id &&
    current.parameterName.toLowerCase() === paramName.toLowerCase()
  );
}

function handlePickFile(param: NormalizedParam): void {
  if (!props.node || props.readOnly) return;
  if (pendingPick.value) {
    return;
  }

  if (!isWebView2HostAvailable(webMessageBridge.mockMode)) {
    pushToast('当前为非桌面浏览器模式，无法拉起系统文件管理器，请直接输入路径', 'warning');
    return;
  }

  const nextSeq = ++pickSequence;
  pendingPick.value = {
    requestSeq: nextSeq,
    projectId: props.projectId,
    nodeId: props.node.id,
    nodeType: props.node.type,
    parameterName: param.name,
  };

  try {
    void webMessageBridge.sendMessage(PICK_FILE_COMMAND, {
      parameterName: param.name,
      filter: param.fileFilter || resolveFilePickerFilter({ name: param.name }, props.node.type),
    });
  } catch (err) {
    pendingPick.value = null;
    pushToast(err instanceof Error ? err.message : '打开文件选择器失败', 'error');
  }
}

function handleFilePickedEvent(event: Record<string, unknown>): void {
  if (props.readOnly) {
    pendingPick.value = null;
    return;
  }
  const active = pendingPick.value;
  if (!active) {
    // 切换节点、切换工程或离开工作台后的迟到回调一律丢弃
    return;
  }

  const payload = unwrapBridgePayload(event);
  const parameterName = String(payload.ParameterName ?? payload.parameterName ?? '').trim();
  const isCancelled = Boolean(payload.IsCancelled ?? payload.isCancelled);
  const filePathRaw = payload.FilePath ?? payload.filePath;
  const filePath = filePathRaw == null ? '' : String(filePathRaw);

  if (
    !props.node ||
    active.projectId !== props.projectId ||
    active.nodeId !== props.node.id ||
    (parameterName && active.parameterName.toLowerCase() !== parameterName.toLowerCase())
  ) {
    // 非当前绑定节点或参数，丢弃，防止迟到结果串写到其他节点
    return;
  }

  // 匹配本次选择：立即结束等待态
  pendingPick.value = null;

  if (isCancelled) {
    return;
  }

  const targetParamName = active.parameterName;
  const patch = buildFilePickedParameterPatch({
    node: props.node,
    parameterName: targetParamName,
    filePath,
    parameterDefinitions: normalizedParams.value,
  });

  emitBatchUpdate(patch);
}

function handlePickFileCommandResult(event: Record<string, unknown>): void {
  if (!pendingPick.value) return;
  const payload = unwrapBridgePayload(event);
  const success = payload.success ?? payload.Success;
  if (success === false) {
    pendingPick.value = null;
    const message = String(
      payload.errorMessage ?? payload.ErrorMessage ?? payload.error ?? '文件选择器调用失败'
    );
    pushToast(message, 'error');
  }
}

function handleWebMessageRejected(event: Record<string, unknown>): void {
  if (!pendingPick.value) return;
  if (!isPickFileRejectedMessage(event)) {
    return;
  }
  pendingPick.value = null;
  const payload = unwrapBridgePayload(event);
  const message = String(
    payload.errorMessage ?? payload.ErrorMessage ?? payload.error ?? '无权限打开文件选择器'
  );
  pushToast(message, 'error');
}

watch(
  () => [props.projectId, props.node?.id ?? ''],
  ([nextProj, nextNode], [prevProj, prevNode]) => {
    if (nextProj !== prevProj || nextNode !== prevNode) {
      invalidatePendingPick();
    }
  }
);

onMounted(() => {
  unsubFilePicked = webMessageBridge.on(FILE_PICKED_EVENT, handleFilePickedEvent);
  unsubPickResult = webMessageBridge.on(PICK_FILE_COMMAND_RESULT, handlePickFileCommandResult);
  unsubRejected = webMessageBridge.on(WEB_MESSAGE_REJECTED, handleWebMessageRejected);
});

onUnmounted(() => {
  invalidatePendingPick();
  unsubFilePicked?.();
  unsubFilePicked = null;
  unsubPickResult?.();
  unsubPickResult = null;
  unsubRejected?.();
  unsubRejected = null;
});
</script>

<template>
  <section
    class="flex h-full min-w-0 flex-col overflow-hidden rounded-lg border border-border bg-surface"
    data-testid="property-inspector-panel"
  >
    <!-- Panel Header -->
    <div class="flex h-10 shrink-0 items-center justify-between gap-2 border-b border-border px-3.5">
      <div class="flex items-center gap-1.5 min-w-0">
        <span class="text-xs font-semibold text-fg">属性检查器</span>
        <span
          v-if="readOnly"
          class="rounded border border-info/30 bg-info-soft px-1.5 py-0.25 text-[10px] font-medium text-info-soft-fg"
          data-testid="property-readonly-badge"
        >
          只读
        </span>
      </div>
      <span v-if="node" class="truncate font-mono text-[10px] text-fg-subtle max-w-28" :title="node.id">
        {{ node.id.slice(0, 8) }}
      </span>
    </div>

    <!-- Empty State -->
    <div v-if="!node" class="flex flex-1 flex-col items-center justify-start pt-10 px-4 text-center">
      <div class="text-[11px] font-medium text-fg-muted">属性面板</div>
      <div class="mt-2 text-sm font-semibold text-fg">未选择算子</div>
      <p class="mt-6 text-xs italic text-fg-subtle">请在画布中选择一个算子</p>
    </div>

    <!-- Full-Height Property Form (Clean, Spacious, Long-Name Safe) -->
    <div v-else class="flex-1 min-h-0 overflow-y-auto px-3.5 py-3">
      <!-- Operator Identity Header with Built-in 36px SVG Asset -->
      <div class="mb-3.5 flex items-center gap-2.5 border-b border-border pb-3">
        <OperatorIcon
          :type="node.type"
          :category="metadata?.category"
          :icon-name="metadata?.iconName"
          :icon-path="node.iconPath || metadata?.iconPath"
          :color="node.color || metadata?.color"
          size="lg"
          badged
        />
        <div class="min-w-0 flex-1">
          <div class="text-[11px] font-medium text-fg-subtle">属性面板</div>
          <h4 class="truncate text-sm font-semibold text-fg" :title="nodeDisplayName">
            {{ nodeDisplayName }}
          </h4>
          <div class="truncate text-[11px] text-fg-muted" :title="typeDisplayLabel">
            {{ typeDisplayLabel }}
          </div>
        </div>
      </div>

      <!-- Basic Information Section -->
      <div class="mb-4 space-y-2 border-b border-border pb-3.5">
        <div class="text-xs font-semibold text-fg">基础信息</div>
        <div class="space-y-0.5">
          <div class="text-[11px] text-fg-subtle">当前算子</div>
          <div class="truncate text-xs text-fg" :title="nodeDisplayName">{{ nodeDisplayName }}</div>
        </div>
        <div class="space-y-0.5">
          <div class="text-[11px] text-fg-subtle">类型</div>
          <div class="truncate text-xs text-fg-muted" :title="typeDisplayLabel">{{ typeDisplayLabel }}</div>
        </div>
      </div>

      <!-- Parameters Section -->
      <div class="space-y-3.5">
        <div class="flex items-center justify-between">
          <span class="text-xs font-semibold text-fg">参数</span>
          <span class="font-mono text-[10px] tabular-nums text-fg-subtle">
            {{ normalizedParams.length }} 项
          </span>
        </div>

        <div v-if="normalizedParams.length === 0" class="py-4 text-center text-xs text-fg-subtle">
          该算子无需要配置的参数
        </div>

        <div
          v-for="param in normalizedParams"
          :key="param.name"
          class="space-y-1.5 min-w-0"
          :data-param-name="param.name"
        >
          <!-- Long-label safe two-line header -->
          <div class="flex items-baseline justify-between gap-2 min-w-0">
            <label
              class="min-w-0 truncate text-xs font-medium text-fg-muted"
              :title="param.description ? `${param.displayName} (${param.name})\n${param.description}` : `${param.displayName} (${param.name})`"
            >
              <span>{{ param.displayName }}</span>
              <span v-if="param.isRequired" class="ml-0.5 text-action">*</span>
            </label>
            <span
              class="shrink-0 max-w-28 truncate font-mono text-[10px] text-fg-subtle"
              :title="param.name"
            >
              {{ param.name }}
            </span>
          </div>

          <!-- Bool via Reka UI Switch -->
          <div v-if="param.kind === 'bool'" class="flex items-center justify-between pt-0.5">
            <SwitchRoot
              :model-value="Boolean(param.value)"
              :disabled="readOnly"
              class="relative inline-flex h-5 w-9 shrink-0 cursor-pointer items-center rounded-full border border-border transition-colors duration-100 data-[state=checked]:border-action data-[state=checked]:bg-action data-[state=unchecked]:bg-surface-2 disabled:opacity-55 disabled:cursor-not-allowed focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/25"
              @update:model-value="(val) => emitUpdate(param.name, Boolean(val))"
            >
              <SwitchThumb
                class="block size-3.5 translate-x-0.5 rounded-full bg-white shadow-xs transition-transform duration-100 data-[state=checked]:translate-x-4"
              />
            </SwitchRoot>
            <span class="text-[11px]" :class="Boolean(param.value) ? 'text-action font-medium' : 'text-fg-subtle'">
              {{ Boolean(param.value) ? '是' : '否' }}
            </span>
          </div>

          <!-- Enum via Reka UI Select -->
          <SelectRoot
            v-else-if="param.kind === 'enum'"
            :model-value="String(param.value ?? '')"
            :disabled="readOnly"
            @update:model-value="(val) => emitUpdate(param.name, val)"
          >
            <SelectTrigger
              :disabled="readOnly"
              class="flex h-8 w-full min-w-0 items-center justify-between rounded-md border border-border bg-toolbar px-2.5 text-xs text-fg hover:border-border-strong disabled:opacity-60 disabled:cursor-not-allowed focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 cursor-pointer transition-colors"
            >
              <SelectValue placeholder="请选择..." class="truncate" />
              <ChevronDown class="size-3.5 shrink-0 text-fg-subtle" />
            </SelectTrigger>
            <SelectPortal>
              <SelectContent
                position="popper"
                :side-offset="4"
                class="z-50 max-h-60 min-w-[var(--reka-select-trigger-width)] overflow-hidden rounded-lg border border-border bg-surface cv-shadow-float"
              >
                <SelectViewport class="p-1">
                  <SelectItem
                    v-for="opt in param.options"
                    :key="opt.value"
                    :value="opt.value"
                    class="relative flex h-7.5 cursor-pointer select-none items-center rounded-md px-2.5 pr-7 text-xs text-fg outline-none data-[highlighted]:bg-action-soft data-[highlighted]:text-action-soft-fg"
                  >
                    <SelectItemText>{{ opt.label }}</SelectItemText>
                    <SelectItemIndicator class="absolute right-2 inline-flex items-center">
                      <Check class="size-3.5 text-action" />
                    </SelectItemIndicator>
                  </SelectItem>
                </SelectViewport>
              </SelectContent>
            </SelectPortal>
          </SelectRoot>

          <!-- Int / Float via Reka UI NumberField + Slider -->
          <div v-else-if="param.kind === 'int' || param.kind === 'float'" class="space-y-1.5">
            <NumberFieldRoot
              :model-value="numericValue(param)"
              :min="param.min"
              :max="param.max"
              :step="param.step"
              :disabled="readOnly"
              class="flex h-8 w-full items-center overflow-hidden rounded-md border border-border bg-toolbar data-[disabled]:opacity-60 focus-within:border-action focus-within:bg-surface focus-within:ring-2 focus-within:ring-action/15 transition-colors"
              @update:model-value="(val) => { if (typeof val === 'number' && Number.isFinite(val)) emitUpdate(param.name, param.kind === 'int' ? Math.round(val) : val); }"
            >
              <NumberFieldDecrement
                class="flex h-full w-7.5 shrink-0 items-center justify-center border-r border-border text-fg-muted hover:bg-surface-2 hover:text-fg disabled:opacity-40 cursor-pointer transition-colors"
              >
                <Minus class="size-3" />
              </NumberFieldDecrement>
              <NumberFieldInput
                :data-testid="`param-input-${param.name}`"
                class="h-full w-full min-w-0 bg-transparent px-2 text-center font-mono text-xs font-medium tabular-nums text-fg focus:outline-none"
              />
              <NumberFieldIncrement
                class="flex h-full w-7.5 shrink-0 items-center justify-center border-l border-border text-fg-muted hover:bg-surface-2 hover:text-fg disabled:opacity-40 cursor-pointer transition-colors"
              >
                <Plus class="size-3" />
              </NumberFieldIncrement>
            </NumberFieldRoot>

            <div v-if="hasSliderRange(param)" class="space-y-0.5">
              <SliderRoot
                :model-value="[numericValue(param)]"
                :min="param.min"
                :max="param.max"
                :step="param.step"
                :disabled="readOnly"
                class="relative flex h-4 w-full touch-none select-none items-center data-[disabled]:opacity-50"
                @update:model-value="(vals) => { if (vals && typeof vals[0] === 'number') emitUpdate(param.name, param.kind === 'int' ? Math.round(vals[0]) : vals[0]); }"
              >
                <SliderTrack class="relative h-1.5 grow rounded-full bg-surface-2">
                  <SliderRange class="absolute h-full rounded-full bg-action" />
                </SliderTrack>
                <SliderThumb
                  class="block size-3.5 rounded-full border-2 border-action bg-white shadow-xs focus:outline-none focus:ring-2 focus:ring-action/25 cursor-pointer"
                />
              </SliderRoot>
              <div class="flex items-center justify-between font-mono text-[10px] tabular-nums text-fg-subtle">
                <span>{{ param.min }}</span>
                <span>{{ param.max }}</span>
              </div>
            </div>
          </div>

          <!-- File / Path input with native Windows Explorer picker (...) -->
          <div v-else-if="param.kind === 'file'" class="flex items-center gap-1.5 min-w-0">
            <input
              type="text"
              :value="String(param.value ?? '')"
              :title="String(param.value ?? '')"
              :disabled="readOnly"
              placeholder="输入文件路径或点击右侧浏览..."
              :data-testid="`param-input-${param.name}`"
              class="h-8 flex-1 min-w-0 rounded-md border border-border bg-toolbar px-2.5 font-mono text-xs text-fg placeholder:font-sans placeholder:text-fg-subtle disabled:opacity-60 disabled:cursor-not-allowed focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
              @change="(e) => emitUpdate(param.name, (e.target as HTMLInputElement).value)"
            />
            <button
              type="button"
              :disabled="readOnly || Boolean(pendingPick)"
              :aria-busy="isPickingParam(param.name)"
              :title="readOnly ? '只读模式：无法选择文件' : isPickingParam(param.name) ? '等待文件选择...' : '浏览选择文件'"
              :data-testid="`param-pick-file-${param.name}`"
              class="inline-flex h-8 w-8 shrink-0 items-center justify-center rounded-md border border-border bg-surface text-xs font-semibold text-fg-muted hover:border-border-strong hover:bg-surface-2 hover:text-fg disabled:cursor-not-allowed disabled:opacity-55 cursor-pointer transition-colors"
              @click="handlePickFile(param)"
            >
              <Loader2 v-if="isPickingParam(param.name)" class="size-3.5 animate-spin text-action" />
              <span v-else class="leading-none tracking-wider">...</span>
            </button>
          </div>

          <!-- Text fallback -->
          <input
            v-else
            type="text"
            :value="String(param.value ?? '')"
            :disabled="readOnly"
            :data-testid="`param-input-${param.name}`"
            class="h-8 w-full min-w-0 rounded-md border border-border bg-toolbar px-2.5 text-xs text-fg disabled:opacity-60 disabled:cursor-not-allowed focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
            @change="(e) => emitUpdate(param.name, (e.target as HTMLInputElement).value)"
          />

          <p v-if="param.description" class="text-[11px] leading-snug text-fg-subtle">
            {{ param.description }}
          </p>
        </div>
      </div>
    </div>
  </section>
</template>
