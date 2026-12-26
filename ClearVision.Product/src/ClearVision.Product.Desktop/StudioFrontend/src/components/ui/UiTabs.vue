<script setup lang="ts">
import type { Component } from 'vue';
import { TabsList, TabsRoot, TabsTrigger } from 'reka-ui';
import { cn } from '@/lib/utils';

export interface UiTabItem {
  value: string;
  label: string;
  count?: number;
  icon?: Component;
  testId?: string;
  disabled?: boolean;
  activeClass?: string;
}

withDefaults(
  defineProps<{
    modelValue: string;
    items: readonly UiTabItem[];
    variant?: 'segmented' | 'underline';
    ariaLabel?: string;
    fullWidth?: boolean;
    listClass?: string;
  }>(),
  {
    variant: 'segmented',
    ariaLabel: undefined,
    fullWidth: false,
    listClass: '',
  }
);

const emit = defineEmits<{
  'update:modelValue': [value: string];
}>();
</script>

<template>
  <TabsRoot
    :model-value="modelValue"
    @update:model-value="(val) => emit('update:modelValue', String(val))"
  >
    <TabsList
      :aria-label="ariaLabel"
      :class="
        cn(
          variant === 'segmented'
            ? 'cv-tabs-segmented inline-flex h-9 items-center rounded-md border border-border bg-toolbar p-0.5 text-[13px]'
            : 'flex items-center border-b border-border bg-toolbar/60 text-[13px]',
          fullWidth && 'w-full',
          listClass
        )
      "
    >
      <TabsTrigger
        v-for="item in items"
        :key="item.value"
        :value="item.value"
        :disabled="item.disabled"
        :data-testid="item.testId"
        :class="
          cn(
            'inline-flex items-center justify-center gap-1 whitespace-nowrap font-medium transition-colors cursor-pointer select-none focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/25 disabled:opacity-45 disabled:cursor-not-allowed',
            fullWidth && 'min-w-0 flex-1',
            variant === 'segmented'
              ? fullWidth
                ? 'cv-tabs-segmented-trigger h-full rounded px-1.5 text-fg-muted hover:text-fg data-[state=active]:bg-surface data-[state=active]:text-action data-[state=active]:cv-shadow-card'
                : 'cv-tabs-segmented-trigger h-full rounded px-3 text-fg-muted hover:text-fg data-[state=active]:bg-surface data-[state=active]:text-action data-[state=active]:cv-shadow-card'
              : fullWidth
                ? 'h-9.5 border-b-2 border-transparent px-1.5 text-xs text-fg-muted hover:text-fg data-[state=active]:border-action data-[state=active]:bg-surface data-[state=active]:text-action-soft-fg'
                : 'h-9.5 border-b-2 border-transparent px-3 text-fg-muted hover:text-fg data-[state=active]:border-action data-[state=active]:bg-surface data-[state=active]:text-action-soft-fg',
            item.activeClass
          )
        "
        @click="!item.disabled && item.value !== modelValue && emit('update:modelValue', item.value)"
      >
        <component :is="item.icon" v-if="item.icon" class="size-3 shrink-0" />
        <span class="truncate">{{ item.label }}</span>
        <span v-if="item.count !== undefined" class="shrink-0 text-[11px] tabular-nums opacity-80">({{ item.count }})</span>
      </TabsTrigger>
    </TabsList>
  </TabsRoot>
</template>
