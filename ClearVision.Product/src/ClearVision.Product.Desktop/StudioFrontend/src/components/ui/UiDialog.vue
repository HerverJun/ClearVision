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
    dismissible?: boolean;
    testId?: string;
    contentClass?: string;
  }>(),
  {
    description: '',
    size: 'md',
    dismissible: true,
    testId: undefined,
    contentClass: '',
  }
);

const emit = defineEmits<{
  'update:open': [value: boolean];
}>();

const widthClass = computed(() => {
  switch (props.size) {
    case 'sm':
      return 'w-[min(440px,calc(100vw-24px))]';
    case 'lg':
      return 'w-[min(760px,calc(100vw-28px))]';
    case 'xl':
      return 'w-[min(980px,calc(100vw-32px))]';
    default:
      return 'w-[min(560px,calc(100vw-24px))]';
  }
});

function handleOpenChange(next: boolean): void {
  if (!next && !props.dismissible) return;
  emit('update:open', next);
}
</script>

<template>
  <DialogRoot :open="open" @update:open="handleOpenChange">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
      <DialogContent
        :data-testid="testId"
        :class="
          cn(
            'cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] flex max-h-[88vh] -translate-x-1/2 -translate-y-1/2 flex-col overflow-hidden rounded-[var(--cv-radius-sheet)] border focus:outline-none',
            widthClass,
            contentClass
          )
        "
        @pointer-down-outside="(e) => { if (!dismissible) e.preventDefault(); }"
        @escape-key-down="(e) => { if (!dismissible) e.preventDefault(); }"
      >
        <header class="flex shrink-0 items-start justify-between gap-3 border-b border-[var(--cv-hairline)] px-5 py-4">
          <div class="min-w-0">
            <DialogTitle class="text-[16px] font-semibold tracking-[-0.015em] text-fg">{{ title }}</DialogTitle>
            <DialogDescription v-if="description" class="mt-1 text-[13px] leading-relaxed text-fg-muted">
              {{ description }}
            </DialogDescription>
            <DialogDescription v-else class="sr-only">{{ title }}</DialogDescription>
          </div>
          <button
            v-if="dismissible"
            type="button"
            aria-label="关闭弹窗"
            class="cv-modal-close-btn inline-flex size-8 shrink-0 items-center justify-center rounded-md border border-transparent text-fg-subtle hover:border-border hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer"
            @click="emit('update:open', false)"
          >
            <X class="size-4" />
          </button>
        </header>

        <div class="flex-1 min-h-0 overflow-y-auto px-5 py-4 text-[13px]">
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
