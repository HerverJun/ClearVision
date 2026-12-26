<script setup lang="ts">
import {
  DropdownMenuRoot,
  DropdownMenuTrigger,
  DropdownMenuPortal,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
} from 'reka-ui';
import { ChevronDown, Command, RefreshCw, Trash2, Terminal } from 'lucide-vue-next';

withDefaults(
  defineProps<{
    isDebug: boolean;
    variant?: 'macos' | 'classic';
    triggerClass?: string;
    sideOffset?: number;
  }>(),
  {
    variant: 'macos',
    triggerClass: '',
    sideOffset: 8,
  }
);

const emit = defineEmits<{
  'open-command-palette': [];
  'desktop-force-reload': [];
  'desktop-clear-cache': [];
  'desktop-open-devtools': [];
}>();
</script>

<template>
  <DropdownMenuRoot>
    <DropdownMenuTrigger as-child>
      <button
        type="button"
        :class="triggerClass"
        title="应用与窗口工具"
        aria-label="应用与窗口工具"
        data-testid="btn-desktop-app-menu"
      >
        <ChevronDown class="size-3.5" />
      </button>
    </DropdownMenuTrigger>
    <DropdownMenuPortal>
      <DropdownMenuContent
        align="start"
        :side-offset="sideOffset"
        class="cv-popover-anim cv-glass-popover cv-window-no-drag z-[var(--cv-z-popover)] w-56 overflow-hidden border p-1.5"
        :class="variant === 'macos' ? 'rounded-2xl' : 'rounded-xl border-border-strong/75'"
        data-testid="desktop-app-menu-content"
      >
        <DropdownMenuItem
          class="flex h-8.5 cursor-pointer select-none items-center justify-between gap-2 px-2.5 text-[12.5px] text-fg outline-none"
          :class="
            variant === 'macos'
              ? 'rounded-lg data-[highlighted]:bg-action-soft data-[highlighted]:text-action-soft-fg'
              : 'rounded-md data-[highlighted]:bg-surface-2'
          "
          data-testid="app-menu-command-palette"
          @select="emit('open-command-palette')"
        >
          <span class="inline-flex items-center gap-2">
            <Command class="size-3.5 text-fg-muted" />
            <span>命令面板与快搜</span>
          </span>
          <kbd
            class="rounded bg-toolbar font-mono text-fg-subtle"
            :class="variant === 'macos' ? 'px-1.5 py-0.5 text-[10.5px]' : 'border border-border px-1 py-0.25 text-[11px]'"
          >Ctrl+K</kbd>
        </DropdownMenuItem>
        <DropdownMenuSeparator class="my-1 h-px bg-border" />
        <DropdownMenuItem
          class="flex h-8.5 cursor-pointer select-none items-center justify-between gap-2 px-2.5 text-[12.5px] text-fg outline-none data-[highlighted]:bg-surface-2"
          :class="variant === 'macos' ? 'rounded-lg' : 'rounded-md'"
          data-testid="app-menu-force-reload"
          @select="emit('desktop-force-reload')"
        >
          <span class="inline-flex items-center gap-2">
            <RefreshCw class="size-3.5 text-fg-muted" />
            <span>强制刷新（清除缓存）</span>
          </span>
          <kbd
            class="rounded bg-toolbar font-mono text-fg-subtle"
            :class="variant === 'macos' ? 'px-1.5 py-0.5 text-[10.5px]' : 'border border-border px-1 py-0.25 text-[11px]'"
          >Ctrl+F5</kbd>
        </DropdownMenuItem>
        <DropdownMenuItem
          class="flex h-8.5 cursor-pointer select-none items-center justify-between gap-2 px-2.5 text-[12.5px] text-fg outline-none data-[highlighted]:bg-surface-2"
          :class="variant === 'macos' ? 'rounded-lg' : 'rounded-md'"
          data-testid="app-menu-clear-cache"
          @select="emit('desktop-clear-cache')"
        >
          <span class="inline-flex items-center gap-2">
            <Trash2 class="size-3.5 text-fg-muted" />
            <span>清除缓存</span>
          </span>
        </DropdownMenuItem>
        <template v-if="isDebug">
          <DropdownMenuSeparator class="my-1 h-px bg-border" />
          <DropdownMenuItem
            class="flex h-8.5 cursor-pointer select-none items-center justify-between gap-2 px-2.5 text-[12.5px] text-fg outline-none data-[highlighted]:bg-surface-2"
            :class="variant === 'macos' ? 'rounded-lg' : 'rounded-md'"
            data-testid="app-menu-devtools"
            @select="emit('desktop-open-devtools')"
          >
            <span class="inline-flex items-center gap-2">
              <Terminal class="size-3.5 text-fg-muted" />
              <span>开发者工具</span>
            </span>
            <kbd
              class="rounded bg-toolbar font-mono text-fg-subtle"
              :class="variant === 'macos' ? 'px-1.5 py-0.5 text-[10.5px]' : 'border border-border px-1 py-0.25 text-[11px]'"
            >F12</kbd>
          </DropdownMenuItem>
        </template>
      </DropdownMenuContent>
    </DropdownMenuPortal>
  </DropdownMenuRoot>
</template>
