<script setup lang="ts">
defineProps<{
  title?: string;
  description?: string;
  footer?: string;
}>();
</script>

<template>
  <section class="flex flex-col gap-1.5">
    <div v-if="title || $slots.header" class="flex items-baseline justify-between gap-3 px-1">
      <div class="min-w-0">
        <h3 v-if="title" class="text-[12px] font-semibold tracking-[0.01em] text-fg-muted">
          {{ title }}
        </h3>
        <p v-if="description" class="mt-0.5 text-[11.5px] text-fg-subtle">
          {{ description }}
        </p>
      </div>
      <slot name="header" />
    </div>

    <div class="cv-mac-inset-group">
      <slot />
    </div>

    <p v-if="footer || $slots.footer" class="px-1 text-[11.5px] leading-relaxed text-fg-subtle">
      <slot name="footer">{{ footer }}</slot>
    </p>
  </section>
</template>
