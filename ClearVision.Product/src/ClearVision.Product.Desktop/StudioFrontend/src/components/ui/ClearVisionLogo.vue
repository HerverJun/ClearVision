<script setup lang="ts">
withDefaults(
  defineProps<{
    tone?: 'brand' | 'mono';
    class?: string;
  }>(),
  {
    tone: 'brand',
    class: 'size-6',
  }
);

const ARM_ANGLES = [0, 60, 120, 180, 240, 300] as const;
</script>

<template>
  <!-- ClearVision unified geometric snowflake emblem (6-fold precision optical crystal + cinnabar core) -->
  <svg
    viewBox="0 0 36 36"
    fill="none"
    xmlns="http://www.w3.org/2000/svg"
    aria-hidden="true"
    :class="$props.class"
  >
    <g
      v-for="angle in ARM_ANGLES"
      :key="angle"
      :transform="`rotate(${angle} 18 18)`"
      :class="tone === 'brand' ? 'text-info' : 'text-current'"
      stroke="currentColor"
      stroke-linecap="round"
      stroke-linejoin="round"
    >
      <!-- Primary crystal axis anchored to hexagon vertex -->
      <path d="M18 12.6V3.6" stroke-width="2" />
      <!-- Outer 60-degree symmetrical chevron branch -->
      <path d="M14.88 6.4L18 8.2L21.12 6.4" stroke-width="1.8" />
    </g>
    <!-- Inner optical hexagon aperture connecting all six axes -->
    <polygon
      points="18,12.6 22.68,15.3 22.68,20.7 18,23.4 13.32,20.7 13.32,15.3"
      :class="tone === 'brand' ? 'text-info' : 'text-current'"
      stroke="currentColor"
      stroke-width="1.55"
      stroke-linejoin="round"
      :stroke-opacity="tone === 'brand' ? 0.78 : 1"
    />
    <!-- Signature cinnabar optical core -->
    <circle
      cx="18"
      cy="18"
      r="2.25"
      :class="tone === 'brand' ? 'fill-action' : 'fill-current'"
    />
  </svg>
</template>
