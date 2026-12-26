<script setup lang="ts">
import { computed } from 'vue';
import { cn } from '@/lib/utils';

const props = withDefaults(
  defineProps<{
    tone?: 'neutral' | 'action' | 'info' | 'ok' | 'ng' | 'warn';
    pill?: boolean;
    dot?: boolean;
    pulse?: boolean;
    mono?: boolean;
    class?: string;
  }>(),
  {
    tone: 'neutral',
    pill: false,
    dot: false,
    pulse: false,
    mono: false,
    class: '',
  }
);

const toneClass = computed(() => {
  switch (props.tone) {
    case 'action':
      return 'border-action/30 bg-action-soft text-action-soft-fg';
    case 'info':
      return 'border-info/30 bg-info-soft text-info-soft-fg';
    case 'ok':
      return 'border-ok/30 bg-ok-soft text-ok-soft-fg';
    case 'ng':
      return 'border-ng/30 bg-ng-soft text-ng-soft-fg';
    case 'warn':
      return 'border-warn/35 bg-warn-soft text-warn-soft-fg';
    default:
      return 'border-border bg-toolbar text-fg-muted';
  }
});

const dotClass = computed(() => {
  switch (props.tone) {
    case 'action':
      return 'bg-action';
    case 'info':
      return 'bg-info';
    case 'ok':
      return 'bg-ok';
    case 'ng':
      return 'bg-ng';
    case 'warn':
      return 'bg-warn';
    default:
      return 'bg-fg-subtle';
  }
});
</script>

<template>
  <span
    :class="
      cn(
        'cv-badge-chip inline-flex items-center gap-1.5 border px-2 py-0.5 text-xs font-medium leading-tight',
        pill ? 'rounded-full' : 'rounded',
        mono && 'font-mono tabular-nums',
        toneClass,
        props.class
      )
    "
  >
    <span v-if="dot" class="size-1.5 shrink-0 rounded-full" :class="[dotClass, pulse && 'animate-pulse']" />
    <slot />
  </span>
</template>
