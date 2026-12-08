<script setup lang="ts">
import { computed } from 'vue';
import {
  getCategoryIconPath,
  getOperatorColor,
  getOperatorIconPath,
} from '@/engine/shared/operatorVisuals.js';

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

const resolvedPath = computed(() => {
  if (props.iconPath && props.iconPath.trim()) {
    return props.iconPath.trim();
  }
  if (props.kind === 'category') {
    return getCategoryIconPath(props.category);
  }
  return getOperatorIconPath(props.type, props.category, props.iconName);
});

const resolvedColor = computed(() => {
  if (props.color && /^#[0-9a-f]{3,8}$/i.test(props.color.trim())) {
    return props.color.trim();
  }
  return getOperatorColor(props.type, props.category);
});

const iconSizeClass = computed(() => {
  if (props.size === 'sm') return 'size-3.5';
  if (props.size === 'lg') return 'size-4';
  return 'size-3.5';
});

const badgeSizeClass = computed(() => {
  if (props.size === 'sm') return 'size-5 rounded';
  if (props.size === 'lg') return 'size-7 rounded-md';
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
    <svg viewBox="0 0 24 24" :class="iconSizeClass" fill="currentColor">
      <path :d="resolvedPath" />
    </svg>
  </span>
  <svg
    v-else
    viewBox="0 0 24 24"
    class="shrink-0"
    :class="iconSizeClass"
    :style="monochrome ? undefined : { color: resolvedColor }"
    fill="currentColor"
    aria-hidden="true"
  >
    <path :d="resolvedPath" />
  </svg>
</template>
