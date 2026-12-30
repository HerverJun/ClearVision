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
    'cv-mac-tactile inline-flex items-center justify-center gap-1.5 rounded-[var(--cv-radius-control)] font-medium whitespace-nowrap transition-[color,background-color,border-color,box-shadow,transform] duration-150 ease-out active:scale-[0.98] motion-reduce:active:scale-100 select-none cursor-pointer',
    'focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/35 focus-visible:ring-offset-1 focus-visible:ring-offset-surface',
    'disabled:pointer-events-none',
    props.size === 'xs' && 'h-7.5 px-2.5 text-xs',
    props.size === 'sm' && 'h-8.5 px-3 text-[13px]',
    props.size === 'md' && 'h-9.5 px-4 text-sm',
    props.variant === 'primary' &&
      'cv-btn-primary-craft bg-action text-action-fg hover:bg-action-hover border border-action/90 disabled:bg-surface-2 disabled:border-border disabled:text-fg-subtle',
    props.variant === 'secondary' &&
      'cv-btn-secondary-craft bg-surface text-fg hover:bg-surface-2 hover:border-border-strong border border-border disabled:opacity-45',
    props.variant === 'ghost' &&
      'bg-transparent text-fg-muted hover:text-fg hover:bg-surface-2 border border-transparent disabled:opacity-45',
    props.variant === 'danger' &&
      'cv-btn-danger-craft bg-ng-soft text-ng-soft-fg hover:bg-ng/20 border border-ng/30 disabled:opacity-45',
    props.class
  )
);
</script>

<template>
  <button :type="type" :disabled="disabled" :class="classes">
    <slot />
  </button>
</template>
