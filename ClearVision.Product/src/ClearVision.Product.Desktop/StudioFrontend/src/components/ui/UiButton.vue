<script setup lang="ts">
import { computed } from 'vue';
import { cn } from '@/lib/utils';

const props = withDefaults(
  defineProps<{
    variant?: 'primary' | 'secondary' | 'ghost' | 'danger';
    size?: 'xs' | 'sm' | 'md';
    type?: 'button' | 'submit' | 'reset';
    disabled?: boolean;
    class?: string;
  }>(),
  {
    variant: 'secondary',
    size: 'sm',
    type: 'button',
    disabled: false,
    class: '',
  }
);

const classes = computed(() =>
  cn(
    'inline-flex items-center justify-center gap-1.5 rounded font-medium transition-colors select-none cursor-pointer',
    'focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/60',
    'disabled:opacity-45 disabled:pointer-events-none',
    props.size === 'xs' && 'h-6 px-2 text-xs',
    props.size === 'sm' && 'h-7 px-2.5 text-xs',
    props.size === 'md' && 'h-8 px-3 text-[13px]',
    props.variant === 'primary' && 'bg-action text-action-fg hover:bg-action-hover border border-transparent',
    props.variant === 'secondary' && 'bg-surface-2 text-fg hover:bg-surface-hover border border-border',
    props.variant === 'ghost' && 'bg-transparent text-fg-muted hover:text-fg hover:bg-surface-2 border border-transparent',
    props.variant === 'danger' && 'bg-ng-soft text-ng hover:bg-ng/25 border border-ng/30',
    props.class
  )
);
</script>

<template>
  <button :type="type" :disabled="disabled" :class="classes">
    <slot />
  </button>
</template>
