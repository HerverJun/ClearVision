<script setup lang="ts">
import { computed, provide } from 'vue';
import { useRoute, useRouter, RouterView } from 'vue-router';
import { TooltipProvider } from 'reka-ui';
import { LazyMotion, MotionConfig } from 'motion-v';
import AppShell from '@/components/shell/AppShell.vue';
import UiErrorBoundary from '@/components/ui/UiErrorBoundary.vue';
import UiToastHost from '@/components/ui/UiToastHost.vue';
import { loadMotionFeatures } from '@/lib/motion';
import { initDesktopWindowBridge } from '@/lib/desktopWindow';
import { STUDIO_TOOLTIP_PROVIDER_KEY } from '@/components/ui/UiTooltip.vue';

provide(STUDIO_TOOLTIP_PROVIDER_KEY, true);
initDesktopWindowBridge();

const route = useRoute();
const router = useRouter();
const isPublicRoute = computed(() => route.meta.public === true);

function goProjectsHome(): void {
  void router.push({ name: 'projects' });
}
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
