<script setup lang="ts">
import { computed } from 'vue';
import {
  DialogContent,
  DialogDescription,
  DialogOverlay,
  DialogPortal,
  DialogRoot,
  DialogTitle,
} from 'reka-ui';
import { X } from 'lucide-vue-next';
import { cn } from '@/lib/utils';

const props = withDefaults(
  defineProps<{
    open: boolean;
    title: string;
    description?: string;
    size?: 'sm' | 'md' | 'lg' | 'xl';
    testId?: string;
    closeTestId?: string;
    headerClass?: string;
    bodyClass?: string;
    contentClass?: string;
  }>(),
  {
    description: '',
    size: 'lg',
    testId: undefined,
    closeTestId: 'drawer-close-btn',
    headerClass: '',
    bodyClass: 'px-5 py-4 text-[13px]',
    contentClass: '',
  }
);

const emit = defineEmits<{
  'update:open': [value: boolean];
}>();

const widthClass = computed(() => {
  switch (props.size) {
    case 'sm':
      return 'w-[min(480px,100vw)]';
    case 'md':
      return 'w-[min(560px,calc(100vw-24px))]';
    case 'xl':
      return 'w-[min(860px,calc(100vw-32px))]';
    default:
      return 'w-[min(720px,100vw)]';
  }
});
</script>

<template>
  <DialogRoot :open="open" @update:open="(v) => emit('update:open', v)">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
      <DialogContent
        :data-testid="testId"
        :class="
          cn(
            'cv-drawer-right-anim cv-modal-surface fixed top-0 right-0 bottom-0 z-[var(--cv-z-modal)] flex flex-col overflow-hidden border-l focus:outline-none',
            widthClass,
            contentClass
          )
        "
      >
        <header
          :class="cn('flex shrink-0 items-start justify-between gap-3 border-b border-[var(--cv-hairline)] px-5 py-3.5', headerClass)"
        >
          <div class="min-w-0 flex-1">
            <slot name="header">
              <DialogTitle class="text-[16px] font-semibold tracking-[-0.015em] text-fg">{{ title }}</DialogTitle>
              <DialogDescription v-if="description" class="mt-0.5 text-xs text-fg-muted">
                {{ description }}
              </DialogDescription>
              <DialogDescription v-else class="sr-only">{{ title }}</DialogDescription>
            </slot>
          </div>
          <div class="flex shrink-0 items-center gap-1.5">
            <slot name="header-actions" />
            <button
              type="button"
              aria-label="关闭抽屉"
              :data-testid="closeTestId"
              class="cv-modal-close-btn inline-flex size-8 items-center justify-center rounded-md border border-border bg-surface text-fg-muted hover:border-border-strong hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer"
              @click="emit('update:open', false)"
            >
              <X class="size-4" />
            </button>
          </div>
        </header>

        <slot name="subheader" />

        <div :class="cn('flex-1 min-h-0 overflow-y-auto', bodyClass)">
          <slot />
        </div>

        <footer
          v-if="$slots.footer"
          class="flex shrink-0 items-center justify-end gap-2 border-t border-[var(--cv-hairline)] bg-toolbar/35 px-5 py-3.5"
        >
          <slot name="footer" />
        </footer>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
