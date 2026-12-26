<script setup lang="ts">
import { computed } from 'vue';
import {
  SelectContent,
  SelectItem,
  SelectItemIndicator,
  SelectItemText,
  SelectPortal,
  SelectRoot,
  SelectTrigger,
  SelectValue,
  SelectViewport,
} from 'reka-ui';
import { Check, ChevronDown } from 'lucide-vue-next';
import { cn } from '@/lib/utils';

export interface UiSelectOption {
  value: string;
  label: string;
  description?: string;
  badge?: string;
  disabled?: boolean;
}

const EMPTY_SENTINEL = '__CV_SELECT_EMPTY__';

const props = withDefaults(
  defineProps<{
    modelValue: string;
    options: readonly UiSelectOption[];
    placeholder?: string;
    disabled?: boolean;
    size?: 'sm' | 'md';
    ariaLabel?: string;
    testId?: string;
    triggerClass?: string;
    contentClass?: string;
  }>(),
  {
    placeholder: '请选择...',
    disabled: false,
    size: 'md',
    ariaLabel: undefined,
    testId: undefined,
    triggerClass: '',
    contentClass: '',
  }
);

const emit = defineEmits<{
  'update:modelValue': [value: string];
}>();

const encodedOptions = computed(() =>
  props.options.map((opt) => ({
    ...opt,
    encodedValue: opt.value === '' ? EMPTY_SENTINEL : opt.value,
  }))
);

const hasEmptyOption = computed(() => props.options.some((opt) => opt.value === ''));

const internalValue = computed<string | undefined>(() => {
  if (props.modelValue === '') {
    return hasEmptyOption.value ? EMPTY_SENTINEL : undefined;
  }
  return props.modelValue;
});

const selectedLabel = computed(() => {
  const matched = props.options.find((opt) => opt.value === props.modelValue);
  return matched ? matched.label : '';
});

function handleUpdate(val: unknown): void {
  const str = typeof val === 'string' ? val : String(val ?? '');
  emit('update:modelValue', str === EMPTY_SENTINEL ? '' : str);
}
</script>

<template>
  <SelectRoot :model-value="internalValue" :disabled="disabled" @update:model-value="handleUpdate">
    <SelectTrigger
      :disabled="disabled"
      :aria-label="ariaLabel"
      :data-testid="testId"
      :class="
        cn(
          'cv-select-trigger group inline-flex w-full min-w-0 items-center justify-between gap-2 rounded-[var(--cv-radius-control)] border border-border bg-toolbar text-fg',
          'hover:border-border-strong focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/20',
          'disabled:opacity-55 disabled:cursor-not-allowed transition-colors cursor-pointer select-none',
          size === 'sm' ? 'h-8 px-2.5 text-xs' : 'h-9 px-3 text-[13px]',
          triggerClass
        )
      "
    >
      <span class="flex min-w-0 items-center gap-1.5 truncate">
        <slot name="prefix" />
        <SelectValue :placeholder="placeholder" class="truncate">
          <template v-if="selectedLabel">{{ selectedLabel }}</template>
        </SelectValue>
      </span>
      <ChevronDown class="size-4 shrink-0 text-fg-subtle transition-transform duration-150 group-data-[state=open]:rotate-180 motion-reduce:transition-none" />
    </SelectTrigger>

    <SelectPortal>
      <SelectContent
        position="popper"
        :side-offset="4"
        :class="
          cn(
            'cv-select-content cv-popover-anim cv-glass-popover z-[var(--cv-z-modal-popover)] max-h-72 min-w-[var(--reka-select-trigger-width)] overflow-hidden rounded-xl border border-border-strong/75',
            contentClass
          )
        "
      >
        <SelectViewport class="p-1.5">
          <div v-if="encodedOptions.length === 0" class="px-3 py-2 text-xs text-fg-subtle">
            暂无可选项
          </div>
          <SelectItem
            v-for="opt in encodedOptions"
            :key="opt.encodedValue"
            :value="opt.encodedValue"
            :disabled="opt.disabled"
            class="relative flex min-h-8.5 cursor-pointer select-none items-center justify-between gap-2 rounded-lg px-2.5 py-1.5 pr-8 text-[13px] text-fg outline-none data-[highlighted]:bg-action-soft data-[highlighted]:text-action-soft-fg data-[disabled]:opacity-45 data-[disabled]:pointer-events-none"
          >
            <div class="min-w-0 flex-1">
              <SelectItemText class="block truncate">{{ opt.label }}</SelectItemText>
              <span v-if="opt.description" class="block truncate text-xs text-fg-subtle">
                {{ opt.description }}
              </span>
            </div>
            <span
              v-if="opt.badge"
              class="shrink-0 rounded-full border border-transparent bg-toolbar px-2 py-0.25 text-[11px] text-fg-muted"
            >
              {{ opt.badge }}
            </span>
            <SelectItemIndicator class="absolute right-2.5 inline-flex items-center">
              <Check class="size-4 text-action" />
            </SelectItemIndicator>
          </SelectItem>
        </SelectViewport>
      </SelectContent>
    </SelectPortal>
  </SelectRoot>
</template>
