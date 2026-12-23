<script setup lang="ts">
import { computed } from 'vue';
import {
  resolveCategoryVisualPreset,
  resolveNodeVisualPreset,
} from '@/lib/flowNodeVisuals';

const props = withDefaults(
  defineProps<{
    type?: string;
    category?: string | null;
    iconName?: string | null;
    iconPath?: string | null;
    color?: string | null;
    kind?: 'operator' | 'category';
    size?: 'sm' | 'md' | 'lg';
    badged?: boolean;
    monochrome?: boolean;
  }>(),
  {
    type: '',
    category: null,
    iconName: null,
    iconPath: null,
    color: null,
    kind: 'operator',
    size: 'md',
    badged: false,
    monochrome: false,
  }
);

const customSvgPath = computed(() => {
  const trimmed = props.iconPath?.trim();
  return trimmed ? trimmed : null;
});

const preset = computed(() =>
  props.kind === 'category'
    ? resolveCategoryVisualPreset(props.category)
    : resolveNodeVisualPreset(props.type, props.category)
);

const resolvedColor = computed(() => {
  if (props.color && /^#[0-9a-f]{3,8}$/i.test(props.color.trim())) {
    return props.color.trim();
  }
  return preset.value.accent;
});

const iconSizeClass = computed(() => {
  if (props.size === 'sm') return 'size-3.5';
  if (props.size === 'lg') return props.badged ? 'size-4' : 'size-5';
  return 'size-3.5';
});

const badgeSizeClass = computed(() => {
  if (props.size === 'sm') return 'size-5 rounded';
  if (props.size === 'lg') return 'size-7 rounded-lg';
  return 'size-6 rounded-md';
});

const badgeStyle = computed(() => ({
  color: resolvedColor.value,
  backgroundColor: `color-mix(in srgb, ${resolvedColor.value} 12%, transparent)`,
  borderColor: `color-mix(in srgb, ${resolvedColor.value} 24%, transparent)`,
}));
</script>

<template>
  <span
    v-if="badged"
    class="inline-flex shrink-0 items-center justify-center border"
    :class="badgeSizeClass"
    :style="badgeStyle"
    aria-hidden="true"
  >
    <svg v-if="customSvgPath" viewBox="0 0 24 24" :class="iconSizeClass" fill="currentColor">
      <path :d="customSvgPath" />
    </svg>
    <component v-else :is="preset.icon" :class="iconSizeClass" class="stroke-[1.9]" />
  </span>
  <svg
    v-else-if="customSvgPath"
    viewBox="0 0 24 24"
    class="shrink-0"
    :class="iconSizeClass"
    :style="monochrome ? undefined : { color: resolvedColor }"
    fill="currentColor"
    aria-hidden="true"
  >
    <path :d="customSvgPath" />
  </svg>
  <component
    v-else
    :is="preset.icon"
    class="shrink-0 stroke-[1.9]"
    :class="iconSizeClass"
    :style="monochrome ? undefined : { color: resolvedColor }"
    aria-hidden="true"
  />
</template>
