<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { ChevronDown, ChevronRight, LayoutPanelLeft, RotateCcw } from 'lucide-vue-next';
import {
  createDefaultStationUiProfile,
  hasCustomStationUiProfile,
  parseHighlightedOutputs,
  type StationCardVisibility,
  type StationUiCardOverridesDto,
  type StationUiPreset,
  type StationUiProfileDto,
  type StationUiToolbarPolicyDto,
} from '@/lib/stationUiProfile';

const props = defineProps<{
  modelValue: StationUiProfileDto;
  disabled?: boolean;
}>();

const emit = defineEmits<{
  'update:modelValue': [value: StationUiProfileDto];
}>();

const advancedOpen = ref(false);

const PRESET_OPTIONS: Array<{ value: StationUiPreset; label: string; hint: string }> = [
  { value: 'Auto', label: '自动适配', hint: '由运行包算子自动裁剪相机、PLC、参数与主输出卡片' },
  { value: 'Operator', label: '操作员极简', hint: '聚焦图像与 OK/NG 判定，默认隐藏日志/调参并锁定本地换包与硬件设置' },
  { value: 'Engineer', label: '工程师完整', hint: '保留日志、现场参数、离线单张测试与全部诊断入口' },
];

const CARD_ITEMS: Array<{ key: keyof StationUiCardOverridesDto; label: string }> = [
  { key: 'cameraStatus', label: '相机状态' },
  { key: 'plcStatus', label: 'PLC 状态' },
  { key: 'yieldMetrics', label: '良率统计' },
  { key: 'primaryOutputs', label: '关键检测输出' },
  { key: 'runtimeParameters', label: '现场参数' },
  { key: 'globalVariables', label: '全局变量' },
  { key: 'recentResults', label: '最近结果' },
  { key: 'runtimeLog', label: '运行日志' },
];

const TOOLBAR_ITEMS: Array<{ key: keyof StationUiToolbarPolicyDto; label: string }> = [
  { key: 'allowLocalPackagePicker', label: '本地加载运行包' },
  { key: 'allowOfflineImageTest', label: '离线选图 / 单张测试' },
  { key: 'allowHardwareSettings', label: '现场硬件设置入口' },
];

const activePresetMeta = computed(
  () => PRESET_OPTIONS.find((item) => item.value === props.modelValue.preset) ?? PRESET_OPTIONS[0]!
);

const isCustomized = computed(() => hasCustomStationUiProfile(props.modelValue));

const highlightedOutputsDraft = ref((props.modelValue.highlightedOutputs ?? []).join(', '));

watch(
  () => props.modelValue.highlightedOutputs,
  (externalList) => {
    const incoming = externalList ?? [];
    const currentParsed = parseHighlightedOutputs(highlightedOutputsDraft.value);
    const same =
      incoming.length === currentParsed.length &&
      incoming.every((value, idx) => value === currentParsed[idx]);
    if (!same) {
      highlightedOutputsDraft.value = incoming.join(', ');
    }
  }
);

function cloneProfile(): StationUiProfileDto {
  return {
    preset: props.modelValue.preset,
    cards: { ...createDefaultStationUiProfile().cards, ...(props.modelValue.cards ?? {}) },
    toolbar: { ...createDefaultStationUiProfile().toolbar, ...(props.modelValue.toolbar ?? {}) },
    highlightedOutputs: [...(props.modelValue.highlightedOutputs ?? [])],
  };
}

function setPreset(preset: StationUiPreset): void {
  if (props.disabled) return;
  const next = cloneProfile();
  next.preset = preset;
  emit('update:modelValue', next);
}

function setCardVisibility(key: keyof StationUiCardOverridesDto, value: StationCardVisibility): void {
  if (props.disabled) return;
  const next = cloneProfile();
  next.cards![key] = value;
  emit('update:modelValue', next);
}

function setToolbarPolicy(key: keyof StationUiToolbarPolicyDto, rawValue: string): void {
  if (props.disabled) return;
  const next = cloneProfile();
  next.toolbar![key] = rawValue === 'allow' ? true : rawValue === 'deny' ? false : null;
  emit('update:modelValue', next);
}

function getToolbarSelectValue(key: keyof StationUiToolbarPolicyDto): string {
  const val = props.modelValue.toolbar?.[key];
  if (val === true) return 'allow';
  if (val === false) return 'deny';
  return 'preset';
}

function handleHighlightedOutputsInput(event: Event): void {
  if (props.disabled) return;
  const raw = (event.target as HTMLInputElement).value;
  highlightedOutputsDraft.value = raw;
  const next = cloneProfile();
  next.highlightedOutputs = parseHighlightedOutputs(raw);
  emit('update:modelValue', next);
}

function handleHighlightedOutputsBlur(): void {
  highlightedOutputsDraft.value = parseHighlightedOutputs(highlightedOutputsDraft.value).join(', ');
}

function resetToDefault(): void {
  if (props.disabled) return;
  highlightedOutputsDraft.value = '';
  emit('update:modelValue', createDefaultStationUiProfile());
}
</script>

<template>
  <div class="grid gap-2.5 rounded-[14px] bg-toolbar/55 p-3.5" data-testid="station-ui-profile-editor">
    <div class="flex items-center justify-between gap-2">
      <div class="flex items-center gap-1.5 text-xs font-medium text-fg">
        <LayoutPanelLeft class="size-3.5 text-action" />
        <span>工站界面配置（Station UI）</span>
      </div>
      <button
        v-if="isCustomized"
        type="button"
        :disabled="disabled"
        data-testid="station-ui-reset-btn"
        class="inline-flex items-center gap-1 rounded-full px-2 py-0.5 text-[11px] text-fg-subtle hover:bg-surface hover:text-fg transition-colors cursor-pointer disabled:opacity-40"
        @click="resetToDefault"
      >
        <RotateCcw class="size-3" />
        <span>重置自动</span>
      </button>
    </div>

    <!-- Preset segmented control -->
    <div class="cv-mac-segment-track grid grid-cols-3 gap-1 rounded-full bg-surface/80 p-1">
      <button
        v-for="opt in PRESET_OPTIONS"
        :key="opt.value"
        type="button"
        :disabled="disabled"
        :data-testid="`station-ui-preset-${opt.value.toLowerCase()}`"
        :class="[
          'rounded-full px-2.5 py-1.5 text-xs font-medium transition-colors cursor-pointer disabled:opacity-50',
          modelValue.preset === opt.value
            ? 'cv-mac-segment-thumb bg-action text-action-fg shadow-xs'
            : 'text-fg-muted hover:text-fg',
        ]"
        @click="setPreset(opt.value)"
      >
        {{ opt.label }}
      </button>
    </div>

    <p class="text-[11px] leading-relaxed text-fg-subtle">
      {{ activePresetMeta.hint }}
    </p>

    <!-- Collapsible advanced overrides -->
    <div>
      <button
        type="button"
        data-testid="station-ui-advanced-toggle"
        class="inline-flex items-center gap-1 text-xs font-medium text-fg-muted hover:text-fg transition-colors cursor-pointer"
        @click="advancedOpen = !advancedOpen"
      >
        <ChevronDown v-if="advancedOpen" class="size-3.5" />
        <ChevronRight v-else class="size-3.5" />
        <span>高级卡片与权限覆写</span>
      </button>

      <div
        v-if="advancedOpen"
        class="mt-2.5 grid gap-3 border-t border-[var(--cv-hairline)] pt-2.5"
        data-testid="station-ui-advanced-panel"
      >
        <div class="grid gap-1.5">
          <div class="text-[11px] font-medium text-fg-muted">卡片显示策略</div>
          <div class="grid gap-1.5 sm:grid-cols-2">
            <label
              v-for="card in CARD_ITEMS"
              :key="card.key"
              class="flex items-center justify-between gap-2 rounded-[10px] border border-[var(--cv-hairline)] bg-surface/90 px-2.5 py-1.5 text-xs"
            >
              <span class="truncate text-fg-muted">{{ card.label }}</span>
              <select
                :value="modelValue.cards?.[card.key] ?? 'Auto'"
                :disabled="disabled"
                :data-testid="`station-ui-card-${card.key}`"
                class="cv-native-select cv-native-select-compact appearance-none rounded-lg border border-border bg-toolbar pl-2 pr-6 py-0.5 text-[11px] text-fg focus:border-action focus:outline-none"
                @change="setCardVisibility(card.key, ($event.target as HTMLSelectElement).value as StationCardVisibility)"
              >
                <option value="Auto" class="bg-surface text-fg">自动</option>
                <option value="Show" class="bg-surface text-fg">强制显示</option>
                <option value="Hide" class="bg-surface text-fg">强制隐藏</option>
              </select>
            </label>
          </div>
        </div>

        <div class="grid gap-1.5">
          <div class="text-[11px] font-medium text-fg-muted">工站工具栏权限</div>
          <div class="grid gap-1.5">
            <label
              v-for="item in TOOLBAR_ITEMS"
              :key="item.key"
              class="flex items-center justify-between gap-2 rounded-[10px] border border-[var(--cv-hairline)] bg-surface/90 px-2.5 py-1.5 text-xs"
            >
              <span class="text-fg-muted">{{ item.label }}</span>
              <select
                :value="getToolbarSelectValue(item.key)"
                :disabled="disabled"
                :data-testid="`station-ui-toolbar-${item.key}`"
                class="cv-native-select cv-native-select-compact appearance-none rounded-lg border border-border bg-toolbar pl-2 pr-6 py-0.5 text-[11px] text-fg focus:border-action focus:outline-none"
                @change="setToolbarPolicy(item.key, ($event.target as HTMLSelectElement).value)"
              >
                <option value="preset" class="bg-surface text-fg">跟随预设</option>
                <option value="allow" class="bg-surface text-fg">允许</option>
                <option value="deny" class="bg-surface text-fg">隐藏锁定</option>
              </select>
            </label>
          </div>
        </div>

        <div class="grid gap-1">
          <label for="station-ui-highlighted-outputs" class="text-[11px] font-medium text-fg-muted">
            重点展示主输出字段（选填，逗号分隔）
          </label>
          <input
            id="station-ui-highlighted-outputs"
            :value="highlightedOutputsDraft"
            type="text"
            autocomplete="off"
            :disabled="disabled"
            placeholder="例如：WidthMm, Barcode, Confidence（留空则自动展示全部）"
            data-testid="station-ui-highlighted-outputs-input"
            class="h-9 w-full rounded-[10px] border border-border bg-surface px-3 font-mono text-[13px] text-fg placeholder:font-sans placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
            @input="handleHighlightedOutputsInput"
            @blur="handleHighlightedOutputsBlur"
          />
        </div>
      </div>
    </div>
  </div>
</template>
