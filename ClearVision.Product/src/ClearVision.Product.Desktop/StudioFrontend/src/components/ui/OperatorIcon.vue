<script setup lang="ts">
import { computed } from 'vue';
import {
  resolveCategoryVisualPreset,
  resolveNodeVisualPreset,
} from '@/lib/flowNodeVisuals';
import {
  resolveCategoryIconDef,
  resolveOperatorIconDef,
  resolveSvgPrimitiveAttrs,
} from '@/lib/operatorIcons';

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

const iconPrimitives = computed(() =>
  props.kind === 'category'
    ? resolveCategoryIconDef(props.category)
    : resolveOperatorIconDef(props.type, props.category, props.iconName)
);

const resolvedColor = computed(() => {
  if (props.color && /^#[0-9a-f]{3,8}$/i.test(props.color.trim())) {
    return props.color.trim();
  }
  return preset.value.accent;
});

const iconSizeClass = computed(() => {
  if (props.size === 'sm') return props.badged ? 'size-3.5' : 'size-4';
  if (props.size === 'lg') return props.badged ? 'size-[18px]' : 'size-5';
  return 'size-4';
});

const badgeSizeClass = computed(() => {
  if (props.size === 'sm') return 'size-5 rounded';
  if (props.size === 'lg') return 'size-7 rounded-lg';
  return 'size-6 rounded-md';
});

const badgeStyle = computed(() => {
  if (props.monochrome) {
    return {
      color: 'var(--cv-fg-subtle)',
      backgroundColor: 'var(--cv-surface-2)',
      borderColor: 'var(--cv-border)',
    };
  }
  return {
    color: resolvedColor.value,
    backgroundColor: `color-mix(in srgb, ${resolvedColor.value} 12%, transparent)`,
    borderColor: `color-mix(in srgb, ${resolvedColor.value} 24%, transparent)`,
  };
});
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
    <svg
      v-else
      viewBox="0 0 24 24"
      :class="iconSizeClass"
      fill="none"
      stroke-linecap="round"
      stroke-linejoin="round"
    >
      <component
        v-for="(el, idx) in iconPrimitives"
        :key="idx"
        :is="el.tag"
        v-bind="resolveSvgPrimitiveAttrs(el)"
      />
    </svg>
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
  <svg
    v-else
    viewBox="0 0 24 24"
    class="shrink-0"
    :class="iconSizeClass"
    :style="monochrome ? undefined : { color: resolvedColor }"
    fill="none"
    stroke-linecap="round"
    stroke-linejoin="round"
    aria-hidden="true"
  >
    <component
      v-for="(el, idx) in iconPrimitives"
      :key="idx"
      :is="el.tag"
      v-bind="resolveSvgPrimitiveAttrs(el)"
    />
  </svg>
</template>
