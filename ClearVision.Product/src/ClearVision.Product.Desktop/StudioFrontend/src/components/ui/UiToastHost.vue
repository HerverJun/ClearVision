<script setup lang="ts">
import { X, CheckCircle2, AlertTriangle, Info, XCircle } from 'lucide-vue-next';
import { useToasts } from '@/lib/toast';

const { items, dismissToast } = useToasts();
</script>

<template>
  <TransitionGroup
    tag="div"
    name="cv-toast"
    class="pointer-events-none fixed bottom-5 right-4 z-[var(--cv-z-toast)] flex max-w-[min(28rem,calc(100vw-32px))] flex-col-reverse gap-2"
    aria-live="polite"
  >
    <div
      v-for="item in items"
      :key="item.id"
      class="cv-toast-item cv-glass-popover pointer-events-auto flex items-start gap-2.5 rounded-xl border px-3.5 py-2.5 text-[13px]"
      :class="{
        'border-border-strong text-fg': item.tone === 'info',
        'border-ok/50 text-fg': item.tone === 'success',
        'border-warn/50 text-fg': item.tone === 'warning',
        'border-ng/60 text-fg': item.tone === 'error',
      }"
    >
      <CheckCircle2 v-if="item.tone === 'success'" class="size-4 shrink-0 text-ok mt-0.5" />
      <AlertTriangle v-else-if="item.tone === 'warning'" class="size-4 shrink-0 text-warn mt-0.5" />
      <XCircle v-else-if="item.tone === 'error'" class="size-4 shrink-0 text-ng mt-0.5" />
      <Info v-else class="size-4 shrink-0 text-action mt-0.5" />
      <span class="min-w-0 flex-1 leading-relaxed break-words">{{ item.message }}</span>
      <button
        type="button"
        class="rounded-full p-1 text-fg-subtle hover:bg-surface-hover hover:text-fg transition-colors cursor-pointer"
        aria-label="关闭通知"
        @click="dismissToast(item.id)"
      >
        <X class="size-4" />
      </button>
    </div>
  </TransitionGroup>
</template>
