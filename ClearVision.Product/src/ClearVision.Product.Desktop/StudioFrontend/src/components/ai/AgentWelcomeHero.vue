<script setup lang="ts">
import { ArrowUpRight, CircleDot, Images, ScanSearch, SlidersHorizontal } from 'lucide-vue-next';
import type { Component } from 'vue';
import ClearVisionLogo from '@/components/ui/ClearVisionLogo.vue';
import { handleCardPointerLeave, handleCardPointerMove } from '@/lib/pointerGlow';
import type { AgentV2QuickPrompt, AgentV2QuickPromptIcon } from '@/lib/agentV2Format';

defineProps<{
  prompts: readonly AgentV2QuickPrompt[];
  disabled: boolean;
  hasActiveProject: boolean;
}>();

const emit = defineEmits<{
  'select-prompt': [text: string];
}>();

const ICON_MAP: Record<AgentV2QuickPromptIcon, Component> = {
  count: ScanSearch,
  circle: CircleDot,
  compare: Images,
  tune: SlidersHorizontal,
};

const ICON_TONE_MAP: Record<AgentV2QuickPromptIcon, string> = {
  count: 'bg-info-soft text-info-soft-fg',
  circle: 'bg-ok-soft text-ok-soft-fg',
  compare: 'bg-action-soft text-action-soft-fg',
  tune: 'bg-surface-2 text-fg-muted',
};
</script>

<template>
  <div class="mx-auto flex w-full max-w-[760px] flex-col pt-4 pb-12">
    <!-- Apple Intelligence Inspired Optical Emblem + Large Editorial Headline -->
    <div class="mb-8 flex flex-col items-center text-center select-none">
      <div
        class="cv-mac-stagger mb-5 grid size-14 place-items-center rounded-[20px] bg-surface cv-shadow-card"
        style="--cv-stagger-i: 0"
      >
        <ClearVisionLogo class="size-8" />
      </div>

      <h1
        class="cv-ai-hero-title cv-mac-stagger text-[32px] tracking-[-0.03em] text-fg sm:text-[38px] lg:text-[42px]"
        style="--cv-stagger-i: 1"
      >
        需要设计什么方案？
      </h1>

      <p
        class="cv-mac-stagger mt-3 flex flex-wrap items-center justify-center gap-2 text-[12.5px] font-medium text-fg-muted"
        style="--cv-stagger-i: 2"
      >
        <span class="rounded-full bg-surface/75 px-3 py-1 cv-shadow-card">多图审阅</span>
        <span class="rounded-full bg-surface/75 px-3 py-1 cv-shadow-card">沙盒试跑</span>
        <span class="rounded-full bg-surface/75 px-3 py-1 cv-shadow-card">自动调参</span>
        <span class="rounded-full bg-surface/75 px-3 py-1 cv-shadow-card">一键应用可撤销</span>
      </p>
    </div>

    <div class="cv-mac-stagger" style="--cv-stagger-i: 3">
      <slot name="composer" />
    </div>

    <!-- 2x2 Floating Scenario Cards (Staggered Reveal + Pointer Specular Sheen) -->
    <div class="mt-6 grid grid-cols-1 gap-3 sm:grid-cols-2" aria-label="推荐视觉方案">
      <button
        v-for="(prompt, idx) in prompts"
        :key="prompt.label"
        type="button"
        :disabled="disabled"
        :data-testid="`ai-quick-prompt-${prompt.icon}`"
        :style="{ '--cv-stagger-i': idx + 4 }"
        class="cv-ai-prompt-card cv-mac-stagger cv-mac-specular cv-mac-tactile group flex min-w-0 cursor-pointer items-start gap-3.5 overflow-hidden rounded-[20px] p-4 text-left focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/35 disabled:cursor-not-allowed disabled:opacity-45"
        @pointermove="handleCardPointerMove"
        @pointerleave="handleCardPointerLeave"
        @click="emit('select-prompt', prompt.text)"
      >
        <span
          class="mt-0.5 grid size-10 shrink-0 place-items-center rounded-2xl transition-transform duration-200 ease-out group-hover:scale-[1.06]"
          :class="ICON_TONE_MAP[prompt.icon]"
        >
          <component :is="ICON_MAP[prompt.icon]" class="size-[18px]" :stroke-width="1.9" />
        </span>

        <span class="min-w-0 flex-1">
          <span class="flex items-center justify-between gap-2">
            <span class="truncate text-[14.5px] font-semibold tracking-[-0.01em] text-fg">{{ prompt.label }}</span>
            <ArrowUpRight class="size-4 shrink-0 text-action opacity-0 transition-all duration-150 group-hover:translate-x-0.5 group-hover:-translate-y-0.5 group-hover:opacity-100" />
          </span>
          <span class="mt-1 block truncate text-[12.5px] text-fg-muted">
            {{ prompt.suggestion }}
            <span v-if="prompt.requiresProject && !hasActiveProject" class="text-fg-subtle">（需打开工程）</span>
          </span>
        </span>
      </button>
    </div>
  </div>
</template>
