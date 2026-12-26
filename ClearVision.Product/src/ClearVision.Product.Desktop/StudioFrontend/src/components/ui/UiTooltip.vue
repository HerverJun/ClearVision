<script lang="ts">
import type { InjectionKey } from 'vue';

export const STUDIO_TOOLTIP_PROVIDER_KEY: InjectionKey<boolean> = Symbol('studio-tooltip-provider');
</script>

<script setup lang="ts">
import { inject } from 'vue';
import {
  TooltipContent,
  TooltipPortal,
  TooltipProvider,
  TooltipRoot,
  TooltipTrigger,
} from 'reka-ui';

withDefaults(
  defineProps<{
    content?: string;
    shortcut?: string;
    side?: 'top' | 'bottom' | 'left' | 'right';
    align?: 'start' | 'center' | 'end';
    disabled?: boolean;
  }>(),
  {
    content: '',
    shortcut: '',
    side: 'bottom',
    align: 'center',
    disabled: false,
  }
);

const hasOuterProvider = inject(STUDIO_TOOLTIP_PROVIDER_KEY, false);
</script>

<template>
  <template v-if="content && !disabled">
    <TooltipRoot v-if="hasOuterProvider" :disable-closing-trigger="true">
      <TooltipTrigger as-child>
        <slot />
      </TooltipTrigger>
      <TooltipPortal>
        <TooltipContent
          :side="side"
          :align="align"
          :side-offset="6"
          class="cv-popover-anim cv-glass-popover z-[var(--cv-z-toast)] max-w-xs rounded-lg border border-border-strong/75 px-2.5 py-1.5 text-xs leading-snug text-fg select-none"
        >
          <div class="flex items-center gap-2">
            <span>{{ content }}</span>
            <kbd
              v-if="shortcut"
              class="shrink-0 rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-xs font-medium text-fg-muted"
            >
              {{ shortcut }}
            </kbd>
          </div>
        </TooltipContent>
      </TooltipPortal>
    </TooltipRoot>

    <TooltipProvider v-else :delay-duration="220">
      <TooltipRoot :disable-closing-trigger="true">
        <TooltipTrigger as-child>
          <slot />
        </TooltipTrigger>
        <TooltipPortal>
          <TooltipContent
            :side="side"
            :align="align"
            :side-offset="6"
            class="cv-popover-anim cv-glass-popover z-[var(--cv-z-toast)] max-w-xs rounded-lg border border-border-strong/75 px-2.5 py-1.5 text-xs leading-snug text-fg select-none"
          >
            <div class="flex items-center gap-2">
              <span>{{ content }}</span>
              <kbd
                v-if="shortcut"
                class="shrink-0 rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-xs font-medium text-fg-muted"
              >
                {{ shortcut }}
              </kbd>
            </div>
          </TooltipContent>
        </TooltipPortal>
      </TooltipRoot>
    </TooltipProvider>
  </template>
  <slot v-else />
</template>
