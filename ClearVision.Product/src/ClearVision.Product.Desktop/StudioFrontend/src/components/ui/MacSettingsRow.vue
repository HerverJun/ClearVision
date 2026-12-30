<script setup lang="ts">
defineProps<{
  label: string;
  description?: string;
  htmlFor?: string;
  stacked?: boolean;
}>();
</script>

<template>
  <div
    class="cv-mac-inset-row"
    :class="stacked && 'flex-col items-stretch gap-2.5 py-3'"
  >
    <div class="min-w-0" :class="!stacked && 'flex-1 pr-2'">
      <div class="flex items-center gap-2">
        <component
          :is="htmlFor ? 'label' : 'span'"
          :for="htmlFor"
          class="text-[13px] font-medium text-fg leading-snug"
        >
          {{ label }}
        </component>
        <slot name="label-extra" />
      </div>
      <p v-if="description" class="mt-0.5 text-[11.5px] leading-relaxed text-fg-subtle">
        {{ description }}
      </p>
    </div>

    <div class="shrink-0" :class="stacked ? 'w-full' : 'flex items-center gap-2'">
      <slot />
    </div>
  </div>
</template>
