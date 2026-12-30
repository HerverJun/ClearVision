<script setup lang="ts">
import { computed, useId } from 'vue';

const props = withDefaults(
  defineProps<{
    tone?: 'brand' | 'mono';
    class?: string;
  }>(),
  {
    tone: 'brand',
    class: 'size-6',
  }
);

const gradId = `cv-frost-grad-${useId()}`;
const ARM_ANGLES = [0, 60, 120, 180, 240, 300] as const;
const SUB_ANGLES = [30, 90, 150, 210, 270, 330] as const;

const paintFill = computed(() => (props.tone === 'mono' ? 'currentColor' : `url(#${gradId})`));
</script>

<template>
  <!-- ClearVision unified Frost Filigree snowflake emblem (tapered crystal + crown diamond + dual hex aperture + cinnabar eye) -->
  <svg
    viewBox="0 0 100 100"
    fill="none"
    xmlns="http://www.w3.org/2000/svg"
    aria-hidden="true"
    class="cv-logo-frost"
    :class="props.class"
  >
    <defs v-if="tone === 'brand'">
      <linearGradient :id="gradId" x1="20" y1="10" x2="80" y2="90" gradientUnits="userSpaceOnUse">
        <stop offset="0%" style="stop-color: var(--cv-logo-ice-hi)" />
        <stop offset="100%" style="stop-color: var(--cv-logo-ice-lo)" />
      </linearGradient>
    </defs>

    <!-- 6 floating secondary crystal lozenges (30° staggered) -->
    <g
      v-for="deg in SUB_ANGLES"
      :key="`sub-${deg}`"
      :transform="`rotate(${deg} 50 50)`"
    >
      <path
        d="M50 17.5 L52.7 22.8 L50 28.0 L47.3 22.8 Z"
        :style="tone === 'brand' ? { fill: 'var(--cv-logo-ice-hi)' } : undefined"
        :fill="tone === 'mono' ? 'currentColor' : undefined"
        opacity="0.84"
      />
    </g>

    <!-- 6 primary tapered shafts with crown diamonds and dual chevron wings -->
    <g
      v-for="deg in ARM_ANGLES"
      :key="`arm-${deg}`"
      :transform="`rotate(${deg} 50 50)`"
      data-logo-arm
    >
      <path d="M50 32.5 L47.7 21.5 L50 8.5 L52.3 21.5 Z" :fill="paintFill" />
      <path d="M50 2.5 L53.4 7.8 L50 13.0 L46.6 7.8 Z" :fill="paintFill" />
      <path d="M50 29.8 L35.0 20.6 L36.6 18.0 L50 26.2 L63.4 18.0 L65.0 20.6 Z" :fill="paintFill" />
      <path d="M50 20.2 L40.4 14.3 L41.8 12.1 L50 17.2 L58.2 12.1 L59.6 14.3 Z" :fill="paintFill" opacity="0.95" />
    </g>

    <!-- Dual interlocking hexagonal optical aperture rings -->
    <polygon
      points="50,31.5 66.02,40.75 66.02,59.25 50,68.5 33.98,59.25 33.98,40.75"
      :stroke="paintFill"
      stroke-width="2.6"
      stroke-linejoin="round"
      fill="none"
    />
    <polygon
      points="56.1,39.43 62.2,50 56.1,60.57 43.9,60.57 37.8,50 43.9,39.43"
      :style="tone === 'brand' ? { stroke: 'var(--cv-logo-ice-hi)' } : undefined"
      :stroke="tone === 'mono' ? 'currentColor' : undefined"
      stroke-width="1.5"
      stroke-linejoin="round"
      opacity="0.72"
      fill="none"
    />

    <!-- Cinnabar optical eye (always renders --cv-brand cinnabar even in macOS Apple Blue theme) -->
    <circle
      cx="50"
      cy="50"
      r="6.0"
      :class="tone === 'brand' ? 'fill-action' : 'fill-current'"
      :style="tone === 'brand' ? { fill: 'var(--cv-brand)' } : undefined"
    />
    <circle
      cx="50"
      cy="50"
      r="2.55"
      :style="{ fill: tone === 'brand' ? 'var(--cv-logo-core-bg)' : 'var(--cv-surface)' }"
      opacity="0.92"
    />
  </svg>
</template>

<style scoped>
.cv-logo-frost {
  --cv-logo-ice-hi: #5e9bc2;
  --cv-logo-ice-lo: #2f5a76;
  --cv-logo-core-bg: #ffffff;
}
:global(:root[data-theme="dark"]) .cv-logo-frost,
:global(.dark) .cv-logo-frost {
  --cv-logo-ice-hi: #b8e3fa;
  --cv-logo-ice-lo: #5b96ba;
  --cv-logo-core-bg: #161a20;
}
</style>
