<script setup lang="ts">
import { computed, inject, onBeforeUnmount, onMounted, ref } from 'vue';
import { Plus, RefreshCw } from 'lucide-vue-next';
import UiButton from '@/components/ui/UiButton.vue';
import { STUDIO_TOPBAR_ACTIONS_SELECTOR, STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import { getCurrentUiStyle, type StudioUiStyle } from '@/lib/uiStyle';

defineProps<{
  hasProject: boolean;
  projectBadgeText: string;
  isWelcomeStage: boolean;
  modelsLoading: boolean;
  newSessionDisabled: boolean;
}>();

const emit = defineEmits<{
  'refresh-models': [];
  'new-session': [];
}>();

const topbarActionsReady = inject(STUDIO_TOPBAR_READY_KEY, ref(false));
const uiStyle = ref<StudioUiStyle>(getCurrentUiStyle());

function syncUiStyle(): void {
  uiStyle.value = getCurrentUiStyle();
}

onMounted(() => {
  syncUiStyle();
  window.addEventListener('cv:ui-style-changed', syncUiStyle);
});

onBeforeUnmount(() => {
  window.removeEventListener('cv:ui-style-changed', syncUiStyle);
});

const useMacTopbar = computed(() => uiStyle.value === 'macos' && topbarActionsReady.value);
</script>

<template>
  <!-- macOS Unified Topbar Integration: Teleport compact capsule actions into #studio-topbar-actions -->
  <Teleport v-if="useMacTopbar" :to="STUDIO_TOPBAR_ACTIONS_SELECTOR">
    <div class="cv-mac-glass-pill flex h-8 items-center gap-0.5 rounded-full px-1">
      <UiButton
        variant="ghost"
        size="xs"
        :disabled="modelsLoading"
        title="刷新模型列表"
        aria-label="刷新模型列表"
        data-testid="btn-refresh-models"
        class="size-7 rounded-full p-0"
        @click="emit('refresh-models')"
      >
        <RefreshCw class="size-3.5" :class="{ 'animate-spin': modelsLoading }" />
      </UiButton>
      <UiButton
        variant="ghost"
        size="xs"
        :disabled="newSessionDisabled"
        title="新建对话"
        aria-label="新建对话"
        data-testid="btn-new-session"
        class="h-7 rounded-full px-2.5"
        @click="emit('new-session')"
      >
        <Plus class="size-3.5" />
        <span>新建会话</span>
      </UiButton>
    </div>
  </Teleport>

  <!-- macOS Unified Topbar: active project is shown in centered Xcode pill; avoid redundant floating status bar -->
  <span
    v-if="useMacTopbar"
    class="sr-only"
    data-testid="ai-project-status-badge"
  >
    {{ projectBadgeText }}
  </span>

  <!-- Classic UI Fallback (or isolated unit test mount without AppShell topbar slot) -->
  <header
    v-else
    class="relative z-10 flex h-13 shrink-0 items-center justify-between gap-3 px-5 transition-colors duration-200"
    :class="isWelcomeStage ? 'bg-transparent' : 'bg-gradient-to-b from-bg via-bg/85 to-transparent'"
  >
    <div class="flex min-w-0 items-center gap-2">
      <span
        class="cv-mac-glass-pill inline-flex max-w-[360px] items-center gap-2 truncate rounded-full border border-border/60 bg-surface/75 px-3 py-1.5 text-xs font-medium text-fg-muted"
        data-testid="ai-project-status-badge"
      >
        <span
          class="size-2 shrink-0 rounded-full"
          :class="hasProject ? 'bg-ok' : 'bg-fg-subtle/60'"
          aria-hidden="true"
        />
        <span class="truncate">{{ projectBadgeText }}</span>
      </span>
    </div>

    <div class="cv-mac-glass-pill flex shrink-0 items-center gap-1 rounded-full border border-border/60 bg-surface/75 p-1">
      <UiButton
        variant="ghost"
        size="xs"
        :disabled="modelsLoading"
        title="刷新模型列表"
        aria-label="刷新模型列表"
        data-testid="btn-refresh-models"
        class="rounded-full"
        @click="emit('refresh-models')"
      >
        <RefreshCw class="size-3.5" :class="{ 'animate-spin': modelsLoading }" />
      </UiButton>
      <UiButton
        variant="ghost"
        size="xs"
        :disabled="newSessionDisabled"
        data-testid="btn-new-session"
        class="rounded-full px-3"
        @click="emit('new-session')"
      >
        <Plus class="size-3.5" />
        <span>新建会话</span>
      </UiButton>
    </div>
  </header>
</template>
