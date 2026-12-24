<script setup lang="ts">
import { Trash2, X } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import type { AgentV2Attachment, AgentV2LightboxImage } from '@/types/agentV2';

defineProps<{
  attachments: AgentV2Attachment[];
  activeAttachment: AgentV2Attachment;
  disabled: boolean;
}>();

const emit = defineEmits<{
  select: [imageId: string];
  remove: [imageId: string];
  preview: [image: AgentV2LightboxImage];
}>();

function previewAttachment(att: AgentV2Attachment): void {
  if (!att.previewUrl) return;
  emit('preview', {
    src: att.previewUrl,
    title: att.fileName,
    meta: `样本原图 · ${att.width}×${att.height}`,
  });
}
</script>

<template>
  <div class="space-y-1.5" data-testid="ai-active-attachment-bar">
    <div class="flex items-center justify-between gap-2.5 rounded-lg border border-border/80 bg-toolbar/70 px-2.5 py-1.5">
      <button
        type="button"
        class="flex min-w-0 cursor-pointer items-center gap-2.5 text-left"
        @click="previewAttachment(activeAttachment)"
      >
        <img
          v-if="activeAttachment.previewUrl"
          :src="activeAttachment.previewUrl"
          :alt="activeAttachment.fileName"
          class="size-9 shrink-0 rounded border border-border object-cover"
        />
        <div class="min-w-0">
          <div class="truncate text-xs font-medium text-fg">{{ activeAttachment.fileName }}</div>
          <div class="font-mono text-[11px] text-fg-subtle tabular-nums">
            <template v-if="attachments.length > 1">
              {{ activeAttachment.width }}×{{ activeAttachment.height }} · 已加载 {{ attachments.length }} 张样本图，发送时将一并传给视觉模型（支持双图/多图对比试跑）
            </template>
            <template v-else>
              {{ activeAttachment.width }}×{{ activeAttachment.height }} · 本轮及后续试跑默认使用此样本图
            </template>
          </div>
        </div>
      </button>
      <UiButton
        variant="ghost"
        size="xs"
        :disabled="disabled"
        data-testid="btn-remove-attachment"
        @click="emit('remove', activeAttachment.imageId)"
      >
        <Trash2 class="size-3" />
        <span>移除</span>
      </UiButton>
    </div>

    <div
      v-if="attachments.length > 1"
      class="flex flex-wrap items-center gap-1.5 px-0.5"
      data-testid="ai-attachment-switcher"
    >
      <span class="text-[11px] text-fg-subtle">已上传样本（{{ attachments.length }}）：</span>
      <div
        v-for="(att, idx) in attachments"
        :key="att.imageId"
        class="inline-flex max-w-[210px] items-center rounded-full border text-xs transition-colors"
        :class="att.imageId === activeAttachment.imageId ? 'border-action bg-action-soft text-action-soft-fg font-medium' : 'border-border bg-surface text-fg-muted hover:border-border-strong hover:text-fg'"
      >
        <button
          type="button"
          :disabled="disabled"
          :data-testid="`ai-attachment-chip-${att.imageId}`"
          class="inline-flex min-w-0 cursor-pointer items-center gap-1.5 py-0.5 pl-2 pr-1.5 disabled:opacity-50"
          @click="emit('select', att.imageId)"
        >
          <span class="font-mono text-[10px] opacity-75">#{{ idx + 1 }}</span>
          <img
            v-if="att.previewUrl"
            :src="att.previewUrl"
            :alt="att.fileName"
            class="size-4 shrink-0 rounded-full object-cover"
          />
          <span class="truncate">{{ att.fileName }}</span>
        </button>
        <button
          type="button"
          :disabled="disabled"
          :aria-label="`移除 ${att.fileName}`"
          :data-testid="`btn-remove-attachment-chip-${att.imageId}`"
          class="mr-1 grid size-4 shrink-0 cursor-pointer place-items-center rounded-full opacity-70 transition-colors hover:bg-border/60 hover:opacity-100 disabled:opacity-40"
          @click.stop="emit('remove', att.imageId)"
        >
          <X class="size-2.5" />
        </button>
      </div>
    </div>
  </div>
</template>
