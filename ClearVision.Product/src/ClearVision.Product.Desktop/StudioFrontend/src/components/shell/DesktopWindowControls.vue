<script setup lang="ts">
import { useDesktopWindow } from '@/lib/desktopWindow';

withDefaults(
  defineProps<{
    variant?: 'chrome' | 'overlay';
  }>(),
  {
    variant: 'chrome',
  }
);

const { state: desktop, minimize, toggleMaximize, close } = useDesktopWindow();
</script>

<template>
  <div
    v-if="desktop.isDesktopHost"
    class="cv-window-no-drag flex shrink-0 items-stretch select-none"
    :class="variant === 'overlay' ? 'h-[36px] self-start' : 'h-full'"
    data-testid="desktop-window-controls"
  >
    <!-- Minimize -->
    <button
      type="button"
      class="inline-flex h-full w-[46px] items-center justify-center transition-colors duration-100 cursor-pointer focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-inset focus-visible:ring-action/50"
      :class="[
        variant === 'overlay'
          ? 'text-fg hover:bg-fg/10 active:bg-fg/15'
          : 'text-fg-muted hover:bg-surface-hover hover:text-fg active:bg-border/70',
        !desktop.isActive && 'opacity-55 hover:opacity-100',
      ]"
      title="最小化"
      aria-label="最小化窗口"
      data-testid="btn-window-minimize"
      @click="minimize"
    >
      <svg class="size-2.5" viewBox="0 0 10 10" fill="none" aria-hidden="true">
        <line
          x1="0"
          y1="5.5"
          x2="10"
          y2="5.5"
          stroke="currentColor"
          stroke-width="1"
          shape-rendering="crispEdges"
        />
      </svg>
    </button>

    <!-- Maximize / Restore -->
    <button
      type="button"
      class="inline-flex h-full w-[46px] items-center justify-center transition-colors duration-100 cursor-pointer focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-inset focus-visible:ring-action/50"
      :class="[
        variant === 'overlay'
          ? 'text-fg hover:bg-fg/10 active:bg-fg/15'
          : 'text-fg-muted hover:bg-surface-hover hover:text-fg active:bg-border/70',
        !desktop.isActive && 'opacity-55 hover:opacity-100',
      ]"
      :title="desktop.isMaximized ? '向下还原' : '最大化'"
      :aria-label="desktop.isMaximized ? '向下还原窗口' : '最大化窗口'"
      data-testid="btn-window-maximize"
      @click="toggleMaximize"
    >
      <!-- Restore icon (dual overlapping 1px frames) -->
      <svg v-if="desktop.isMaximized" class="size-2.5" viewBox="0 0 10 10" fill="none" aria-hidden="true">
        <path
          d="M2.5 2.5V0.5H9.5V7.5H7.5"
          stroke="currentColor"
          stroke-width="1"
          shape-rendering="crispEdges"
        />
        <rect
          x="0.5"
          y="2.5"
          width="7"
          height="7"
          stroke="currentColor"
          stroke-width="1"
          shape-rendering="crispEdges"
        />
      </svg>
      <!-- Maximize icon (crisp 1px frame) -->
      <svg v-else class="size-2.5" viewBox="0 0 10 10" fill="none" aria-hidden="true">
        <rect
          x="0.5"
          y="0.5"
          width="9"
          height="9"
          stroke="currentColor"
          stroke-width="1"
          shape-rendering="crispEdges"
        />
      </svg>
    </button>

    <!-- Close -->
    <button
      type="button"
      class="inline-flex h-full w-[46px] items-center justify-center transition-colors duration-100 cursor-pointer hover:bg-window-close-hover hover:text-white active:bg-window-close-active focus-visible:outline-none focus-visible:ring-1 focus-visible:ring-inset focus-visible:ring-window-close-hover"
      :class="[
        variant === 'overlay' ? 'text-fg' : 'text-fg-muted',
        !desktop.isActive && 'opacity-55 hover:opacity-100',
      ]"
      title="关闭"
      aria-label="关闭窗口"
      data-testid="btn-window-close"
      @click="close"
    >
      <svg class="size-2.5" viewBox="0 0 10 10" fill="none" aria-hidden="true">
        <path
          d="M0.75 0.75L9.25 9.25M9.25 0.75L0.75 9.25"
          stroke="currentColor"
          stroke-width="1.05"
          stroke-linecap="square"
        />
      </svg>
    </button>
  </div>
</template>
