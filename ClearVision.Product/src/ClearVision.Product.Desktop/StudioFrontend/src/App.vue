<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, provide } from 'vue';
import { useRoute, useRouter, RouterView } from 'vue-router';
import { TooltipProvider } from 'reka-ui';
import { LazyMotion, MotionConfig } from 'motion-v';
import AppShell from '@/components/shell/AppShell.vue';
import UiErrorBoundary from '@/components/ui/UiErrorBoundary.vue';
import UiToastHost from '@/components/ui/UiToastHost.vue';
import { loadMotionFeatures } from '@/lib/motion';
import { initDesktopWindowBridge } from '@/lib/desktopWindow';
import { STUDIO_TOOLTIP_PROVIDER_KEY } from '@/components/ui/UiTooltip.vue';
import { useWorkspaceStore } from '@/stores/workspace';
import { useAiAgentStore } from '@/stores/aiAgent';

provide(STUDIO_TOOLTIP_PROVIDER_KEY, true);
initDesktopWindowBridge();

const route = useRoute();
const router = useRouter();
const workspaceStore = useWorkspaceStore();
const aiAgentStore = useAiAgentStore();
const isPublicRoute = computed(() => route.meta.public === true);

function goProjectsHome(): void {
  void router.push({ name: 'projects' });
}

type UnsavedCheckerWindow = Window & {
  __clearVisionCheckUnsavedChanges?: () => { hasUnsavedChanges: boolean; reason: string };
};

function checkUnsavedChangesForClose(): { hasUnsavedChanges: boolean; reason: string } {
  const reasons: string[] = [];
  if (workspaceStore.dirty) {
    const projectName = workspaceStore.currentProject?.name;
    reasons.push(projectName ? `工程「${projectName}」有未保存修改` : '工作台有未保存修改');
  }
  if (aiAgentStore.streaming) {
    reasons.push('AI 助手正在生成方案');
  }
  const hasUnappliedAi = aiAgentStore.turns.some(
    (t) => t.role === 'assistant' && Boolean(t.flow) && !t.appliedProjectId
  );
  if (hasUnappliedAi && aiAgentStore.turns.length > 0 && !workspaceStore.dirty) {
    reasons.push('AI 助手中有尚未应用到工程的对话草稿');
  }
  return {
    hasUnsavedChanges: reasons.length > 0,
    reason: reasons.join('；'),
  };
}

onMounted(() => {
  (window as UnsavedCheckerWindow).__clearVisionCheckUnsavedChanges = checkUnsavedChangesForClose;
});

onBeforeUnmount(() => {
  const win = window as UnsavedCheckerWindow;
  if (win.__clearVisionCheckUnsavedChanges === checkUnsavedChangesForClose) {
    delete win.__clearVisionCheckUnsavedChanges;
  }
});
</script>

<template>
  <MotionConfig reduced-motion="user">
    <LazyMotion :features="loadMotionFeatures">
      <TooltipProvider :delay-duration="220" :skip-delay-duration="120">
        <UiErrorBoundary v-if="isPublicRoute" :reset-key="route.fullPath">
          <RouterView />
        </UiErrorBoundary>
        <AppShell v-else>
          <RouterView v-slot="{ Component, route: currentRoute }">
            <div
              v-if="Component"
              :key="String(currentRoute.name ?? currentRoute.path)"
              class="cv-view-enter h-full min-h-0 w-full"
            >
              <UiErrorBoundary :reset-key="currentRoute.fullPath" show-home-action @go-home="goProjectsHome">
                <component :is="Component" />
              </UiErrorBoundary>
            </div>
          </RouterView>
        </AppShell>
        <UiToastHost />
      </TooltipProvider>
    </LazyMotion>
  </MotionConfig>
</template>
