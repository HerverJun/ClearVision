<!--
  Xcode 27 Coding Intelligence inspired welcome surface for ClearVision AI Assistant.
  Zero decorative mascot boxes or floating pill clutter: calm editorial typography,
  floating Liquid Glass composer, and a crisp 2x2 native macOS prompt grid.
-->
<script setup lang="ts">
import { ArrowUpRight, CircleDot, Images, ScanSearch, SlidersHorizontal } from 'lucide-vue-next';
import type { Component } from 'vue';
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
  tune: 'bg-warn-soft text-warn-soft-fg',
};
</script>

<template>
  <div class="mx-auto flex w-full max-w-[740px] flex-col pt-4 pb-10">
    <!-- Calm Apple Editorial Header (Zero heavy logo boxes or marketing badges) -->
    <div class="mb-7 flex flex-col items-center text-center select-none">
      <h1
        class="cv-ai-hero-title cv-mac-stagger text-[28px] font-semibold tracking-[-0.03em] text-fg sm:text-[32px]"
        style="--cv-stagger-i: 0"
      >
        需要设计什么方案？
      </h1>

      <p
        class="cv-mac-stagger mt-2 max-w-[520px] text-[13.5px] leading-relaxed text-fg-muted"
        style="--cv-stagger-i: 1"
      >
        {{
          hasActiveProject
            ? '基于当前工程进行沙盒试跑、参数调优与一键应用'
            : '上传样本图并描述检测目标，自动构建并验证工业视觉流程'
        }}
      </p>
    </div>

    <!-- Primary Focal Point: Floating Liquid Glass Composer (+ Scoped Status Notice) -->
    <div class="cv-mac-stagger" style="--cv-stagger-i: 2">
      <slot name="composer" />
    </div>

    <!-- Native 2x2 macOS Pro Action Rows -->
    <div class="mt-6" aria-label="推荐视觉方案">
      <div class="grid grid-cols-1 gap-2.5 sm:grid-cols-2">
        <button
          v-for="(prompt, idx) in prompts"
          :key="prompt.label"
          type="button"
          :disabled="disabled"
          :title="`${prompt.suggestion}${prompt.requiresProject && !hasActiveProject ? '（需打开工程）' : ''}`"
          :data-testid="`ai-quick-prompt-${prompt.icon}`"
          :style="{ '--cv-stagger-i': idx + 3 }"
          class="cv-mac-stagger cv-mac-card cv-mac-tactile group flex w-full cursor-pointer items-center gap-3 rounded-[14px] border border-border bg-surface px-3.5 py-3 text-left transition-all duration-150 hover:-translate-y-[1px] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/35 disabled:cursor-not-allowed disabled:opacity-45"
          @click="emit('select-prompt', prompt.text)"
        >
          <span
            class="grid size-8.5 shrink-0 place-items-center rounded-[9px]"
            :class="ICON_TONE_MAP[prompt.icon]"
          >
            <component :is="ICON_MAP[prompt.icon]" class="size-4" :stroke-width="1.95" />
          </span>

          <span class="min-w-0 flex-1">
            <span class="flex items-center gap-1.5">
              <span class="truncate text-[13px] font-semibold tracking-[-0.01em] text-fg group-hover:text-action transition-colors">
                {{ prompt.label }}
              </span>
              <span
                v-if="prompt.requiresProject && !hasActiveProject"
                class="shrink-0 rounded-full bg-toolbar px-1.5 py-0.25 text-[10.5px] font-normal text-fg-subtle"
              >
                需打开工程
              </span>
            </span>
            <span class="mt-0.5 block truncate text-[11.5px] text-fg-subtle">
              {{ prompt.suggestion }}
            </span>
          </span>

          <ArrowUpRight class="size-3.5 shrink-0 text-fg-subtle/70 transition-transform duration-150 group-hover:translate-x-0.5 group-hover:-translate-y-0.5 group-hover:text-action" />
        </button>
      </div>
    </div>
  </div>
</template>
