<script setup lang="ts">
import { ArrowUpRight, CircleDot, Images, ScanSearch, SlidersHorizontal } from 'lucide-vue-next';
import type { Component } from 'vue';
import ClearVisionLogo from '@/components/ui/ClearVisionLogo.vue';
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
  <div class="cv-ai-step-enter mx-auto flex w-full max-w-[760px] flex-col pt-3 pb-10">
    <!-- ClearVision Optical Reticle Emblem + Headline -->
    <div class="mb-7 flex flex-col items-center text-center select-none">
      <div class="mb-4 grid size-12 place-items-center rounded-2xl border border-border/75 bg-surface/85 cv-shadow-card backdrop-blur-sm">
        <ClearVisionLogo class="size-7" />
      </div>

      <h1 class="cv-ai-hero-title text-[28px] text-fg sm:text-[34px] lg:text-[36px]">
        需要设计什么方案？
      </h1>

      <p class="mt-2.5 flex flex-wrap items-center justify-center gap-x-2.5 gap-y-1 text-xs tracking-[0.02em] text-fg-subtle">
        <span>多图审阅</span>
        <span class="size-0.5 rounded-full bg-border-strong" aria-hidden="true" />
        <span>沙盒试跑</span>
        <span class="size-0.5 rounded-full bg-border-strong" aria-hidden="true" />
        <span>自动调参</span>
        <span class="size-0.5 rounded-full bg-border-strong" aria-hidden="true" />
        <span>一键应用可撤销</span>
      </p>
    </div>

    <slot name="composer" />

    <!-- 2x2 ClearVision Scenario Cards -->
    <div class="mt-5 grid grid-cols-1 gap-2.5 sm:grid-cols-2" aria-label="推荐视觉方案">
      <button
        v-for="prompt in prompts"
        :key="prompt.label"
        type="button"
        :disabled="disabled"
        :data-testid="`ai-quick-prompt-${prompt.icon}`"
        class="cv-ai-prompt-card group flex min-w-0 cursor-pointer items-start gap-3 rounded-2xl px-3.5 py-3 text-left focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/30 disabled:cursor-not-allowed disabled:opacity-45"
        @click="emit('select-prompt', prompt.text)"
      >
        <span
          class="mt-0.5 grid size-8 shrink-0 place-items-center rounded-xl transition-transform duration-150 ease-out group-hover:scale-[1.04]"
          :class="ICON_TONE_MAP[prompt.icon]"
        >
          <component :is="ICON_MAP[prompt.icon]" class="size-4" :stroke-width="1.8" />
        </span>

        <span class="min-w-0 flex-1">
          <span class="flex items-center justify-between gap-2">
            <span class="truncate text-[13.5px] font-medium text-fg">{{ prompt.label }}</span>
            <ArrowUpRight class="size-3.5 shrink-0 text-fg-subtle opacity-0 transition-all duration-150 group-hover:translate-x-0.5 group-hover:-translate-y-0.5 group-hover:text-fg-muted group-hover:opacity-100" />
          </span>
          <span class="mt-0.5 block truncate text-xs text-fg-muted">
            {{ prompt.suggestion }}
            <span v-if="prompt.requiresProject && !hasActiveProject" class="text-fg-subtle">（需打开工程）</span>
          </span>
        </span>
      </button>
    </div>
  </div>
</template>
