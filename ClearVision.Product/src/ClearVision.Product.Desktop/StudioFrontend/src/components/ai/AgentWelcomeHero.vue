<!--
  Suggestion chips pattern inspired by Eduardo Calvo "AI Suggestions"
  (MIT License, https://21st.dev/@educalvolpz/components/ai-suggestions),
  adapted natively for Vue 3 + Tailwind CSS v4.
-->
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

const ICON_COLOR_MAP: Record<AgentV2QuickPromptIcon, string> = {
  count: 'text-info',
  circle: 'text-ok',
  compare: 'text-action',
  tune: 'text-warn',
};
</script>

<template>
  <div class="mx-auto flex w-full max-w-[740px] flex-col pt-2 pb-10">
    <!-- Restrained Pro Editorial Header (Zero decorative feature pills) -->
    <div class="mb-6 flex flex-col items-center text-center select-none">
      <div
        class="cv-mac-stagger mb-3.5 grid size-11 place-items-center rounded-xl border border-border bg-surface shadow-2xs"
        style="--cv-stagger-i: 0"
      >
        <ClearVisionLogo class="size-6" />
      </div>

      <h1
        class="cv-ai-hero-title cv-mac-stagger text-[24px] tracking-[-0.025em] text-fg sm:text-[27px]"
        style="--cv-stagger-i: 1"
      >
        需要设计什么方案？
      </h1>

      <p
        class="cv-mac-stagger mt-1.5 text-[13px] text-fg-muted"
        style="--cv-stagger-i: 2"
      >
        {{
          hasActiveProject
            ? '可直接基于当前打开工程进行沙盒试跑、参数调优与一键应用'
            : '上传样本图并描述检测目标，自动构建并验证视觉流程'
        }}
      </p>
    </div>

    <!-- Primary Focal Point: Hairline Precision Composer -->
    <div class="cv-mac-stagger" style="--cv-stagger-i: 3">
      <slot name="composer" />
    </div>

    <!-- Compact Lightweight Suggestion Chips (21st.dev C2 Inspired) -->
    <div class="mt-5 space-y-2" aria-label="推荐视觉方案">
      <div class="text-center text-[11px] font-medium tracking-wider text-fg-subtle">
        快捷场景
      </div>
      <div class="flex flex-wrap items-center justify-center gap-2">
        <button
          v-for="(prompt, idx) in prompts"
          :key="prompt.label"
          type="button"
          :disabled="disabled"
          :title="`${prompt.suggestion}${prompt.requiresProject && !hasActiveProject ? '（需打开工程）' : ''}`"
          :data-testid="`ai-quick-prompt-${prompt.icon}`"
          :style="{ '--cv-stagger-i': idx + 4 }"
          class="cv-mac-stagger cv-mac-tactile group inline-flex max-w-full cursor-pointer items-center gap-2 rounded-full border border-border bg-surface px-3.5 py-1.5 text-[12.5px] font-medium text-fg shadow-2xs transition-colors hover:border-border-strong hover:bg-surface-2/70 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/35 disabled:cursor-not-allowed disabled:opacity-45"
          @click="emit('select-prompt', prompt.text)"
        >
          <component
            :is="ICON_MAP[prompt.icon]"
            class="size-3.5 shrink-0"
            :class="ICON_COLOR_MAP[prompt.icon]"
            :stroke-width="2"
          />
          <span class="truncate">{{ prompt.label }}</span>
          <span
            v-if="prompt.requiresProject && !hasActiveProject"
            class="text-[11px] font-normal text-fg-subtle"
          >
            （需打开工程）
          </span>
          <ArrowUpRight class="size-3 shrink-0 text-fg-subtle transition-transform duration-150 group-hover:translate-x-0.5 group-hover:-translate-y-0.5 group-hover:text-action" />
        </button>
      </div>
    </div>
  </div>
</template>
