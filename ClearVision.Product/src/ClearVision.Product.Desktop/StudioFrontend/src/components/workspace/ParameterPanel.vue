<script setup lang="ts">
import { computed } from 'vue';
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
import { Play, Minus, Plus, ChevronDown, Check, SlidersHorizontal } from 'lucide-vue-next';
import { getOperatorTypeDisplayName } from '@legacy/shared/operatorDisplayNames.js';
import UiButton from '@/components/ui/UiButton.vue';
import type { FlowOperatorNode, OperatorMetadata, OperatorParameter, OperatorParameterOption } from '@/types/studio';

const props = defineProps<{
  node: FlowOperatorNode | null;
  metadata: OperatorMetadata | undefined;
  previewLoading: boolean;
}>();

const emit = defineEmits<{
  'update-parameter': [payload: { nodeId: string; name: string; value: unknown }];
  'preview-node': [nodeId: string];
}>();

interface NormalizedParam {
  name: string;
  displayName: string;
  description: string;
  kind: 'int' | 'float' | 'bool' | 'enum' | 'text';
  value: unknown;
  min?: number;
  max?: number;
  step: number;
  options: OperatorParameterOption[];
}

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
    } else if (rawType === 'double' || rawType === 'float' || rawType === 'single' || rawType === 'decimal' || rawType === 'number') {
      kind = 'float';
    }

    const step = kind === 'int' ? 1 : max !== undefined && min !== undefined && max - min <= 2 ? 0.05 : 0.1;

    return {
      name: param.name,
      displayName: String(record.displayName ?? record.DisplayName ?? param.name),
      description: String(record.description ?? record.Description ?? ''),
      kind,
      value,
      min,
      max,
      step,
      options,
    };
  });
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
  if (!props.node) return;
  emit('update-parameter', { nodeId: props.node.id, name, value });
}
</script>

<template>
  <section class="flex h-full flex-col bg-surface">
    <div class="flex h-9 shrink-0 items-center justify-between border-b border-border px-3">
      <div class="flex items-center gap-1.5 min-w-0">
        <SlidersHorizontal class="size-3.5 shrink-0 text-fg-subtle" />
        <span class="truncate text-xs font-semibold text-fg">
          {{ node ? (node.title || node.name || getOperatorTypeDisplayName(node.type, node.type)) : '参数属性' }}
        </span>
      </div>
      <UiButton
        v-if="node"
        variant="primary"
        size="xs"
        :disabled="previewLoading"
        data-testid="btn-preview-selected-node"
        @click="emit('preview-node', node.id)"
      >
        <Play class="size-3" />
        <span>{{ previewLoading ? '预览中...' : '节点预览' }}</span>
      </UiButton>
    </div>

    <div v-if="!node" class="flex flex-1 flex-col items-center justify-center p-6 text-center text-xs text-fg-subtle">
      <p>点击画布中的算子节点以查看和编辑参数</p>
      <p class="mt-1 text-[11px]">支持 Reka UI 数值步进、滑块、枚举下拉与实时预览</p>
    </div>

    <div v-else class="flex-1 overflow-y-auto p-3 space-y-3">
      <div class="rounded border border-border bg-bg/60 px-2.5 py-1.5 text-[11px] text-fg-muted flex items-center justify-between">
        <span class="font-mono truncate">{{ node.type }}</span>
        <span class="font-mono text-[10px] text-fg-subtle truncate ml-2">{{ node.id.slice(0, 8) }}</span>
      </div>

      <div v-if="normalizedParams.length === 0" class="py-4 text-center text-xs text-fg-subtle">
        该节点无可编辑参数
      </div>

      <div
        v-for="param in normalizedParams"
        :key="param.name"
        class="space-y-1.5 rounded border border-border/70 bg-surface-2/40 p-2"
        :data-param-name="param.name"
      >
        <div class="flex items-center justify-between gap-2">
          <label class="text-xs font-medium text-fg truncate" :title="param.description || param.name">
            {{ param.displayName }}
          </label>
          <span class="font-mono text-[10px] text-fg-subtle">{{ param.name }}</span>
        </div>

        <!-- Bool via Reka UI Switch -->
        <div v-if="param.kind === 'bool'" class="flex items-center justify-between pt-0.5">
          <span class="text-[11px] text-fg-muted">{{ Boolean(param.value) ? '已开启' : '已关闭' }}</span>
          <SwitchRoot
            :model-value="Boolean(param.value)"
            class="relative inline-flex h-5 w-9 shrink-0 cursor-pointer items-center rounded-full border border-border transition-colors data-[state=checked]:bg-action data-[state=unchecked]:bg-bg focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/60"
            @update:model-value="(val) => emitUpdate(param.name, Boolean(val))"
          >
            <SwitchThumb
              class="block size-3.5 translate-x-0.5 rounded-full bg-fg transition-transform data-[state=checked]:translate-x-4 data-[state=checked]:bg-white"
            />
          </SwitchRoot>
        </div>

        <!-- Enum via Reka UI Select -->
        <SelectRoot
          v-else-if="param.kind === 'enum'"
          :model-value="String(param.value ?? '')"
          @update:model-value="(val) => emitUpdate(param.name, val)"
        >
          <SelectTrigger
            class="flex h-7 w-full items-center justify-between rounded border border-border bg-bg px-2 text-xs text-fg focus:border-action focus:outline-none cursor-pointer"
          >
            <SelectValue placeholder="请选择..." />
            <ChevronDown class="size-3.5 text-fg-subtle" />
          </SelectTrigger>
          <SelectPortal>
            <SelectContent
              position="popper"
              :side-offset="4"
              class="z-50 max-h-60 min-w-[var(--reka-select-trigger-width)] overflow-hidden rounded-md border border-border-strong bg-surface shadow-lg"
            >
              <SelectViewport class="p-1">
                <SelectItem
                  v-for="opt in param.options"
                  :key="opt.value"
                  :value="opt.value"
                  class="relative flex h-7 cursor-pointer select-none items-center rounded px-2 pr-7 text-xs text-fg outline-none data-[highlighted]:bg-action-soft data-[highlighted]:text-action"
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

        <!-- Int / Float via Reka UI NumberField + optional Slider -->
        <div v-else-if="param.kind === 'int' || param.kind === 'float'" class="space-y-1.5">
          <NumberFieldRoot
            :model-value="numericValue(param)"
            :min="param.min"
            :max="param.max"
            :step="param.step"
            class="flex h-7 items-center overflow-hidden rounded border border-border bg-bg focus-within:border-action"
            @update:model-value="(val) => { if (typeof val === 'number' && Number.isFinite(val)) emitUpdate(param.name, param.kind === 'int' ? Math.round(val) : val); }"
          >
            <NumberFieldDecrement
              class="flex h-full w-7 shrink-0 items-center justify-center border-r border-border text-fg-muted hover:bg-surface-2 hover:text-fg disabled:opacity-40 cursor-pointer"
            >
              <Minus class="size-3" />
            </NumberFieldDecrement>
            <NumberFieldInput
              :data-testid="`param-input-${param.name}`"
              class="h-full w-full bg-transparent px-2 text-center font-mono text-xs tabular-nums text-fg focus:outline-none"
            />
            <NumberFieldIncrement
              class="flex h-full w-7 shrink-0 items-center justify-center border-l border-border text-fg-muted hover:bg-surface-2 hover:text-fg disabled:opacity-40 cursor-pointer"
            >
              <Plus class="size-3" />
            </NumberFieldIncrement>
          </NumberFieldRoot>

          <SliderRoot
            v-if="hasSliderRange(param)"
            :model-value="[numericValue(param)]"
            :min="param.min"
            :max="param.max"
            :step="param.step"
            class="relative flex h-4 w-full touch-none select-none items-center"
            @update:model-value="(vals) => { if (vals && typeof vals[0] === 'number') emitUpdate(param.name, param.kind === 'int' ? Math.round(vals[0]) : vals[0]); }"
          >
            <SliderTrack class="relative h-1.5 grow rounded-full bg-bg border border-border">
              <SliderRange class="absolute h-full rounded-full bg-action" />
            </SliderTrack>
            <SliderThumb
              class="block size-3.5 rounded-full border border-action bg-white shadow focus:outline-none focus:ring-2 focus:ring-action/60 cursor-pointer"
            />
          </SliderRoot>
        </div>

        <!-- Text fallback -->
        <input
          v-else
          type="text"
          :value="String(param.value ?? '')"
          :data-testid="`param-input-${param.name}`"
          class="h-7 w-full rounded border border-border bg-bg px-2 text-xs text-fg focus:border-action focus:outline-none"
          @change="(e) => emitUpdate(param.name, (e.target as HTMLInputElement).value)"
        />

        <p v-if="param.description" class="text-[11px] leading-snug text-fg-subtle">
          {{ param.description }}
        </p>
      </div>
    </div>
  </section>
</template>
