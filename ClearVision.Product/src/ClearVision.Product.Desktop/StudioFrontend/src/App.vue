<script setup lang="ts">
import { computed, provide } from 'vue';
import { useRoute, RouterView } from 'vue-router';
import { TooltipProvider } from 'reka-ui';
import { LazyMotion, MotionConfig } from 'motion-v';
import AppShell from '@/components/shell/AppShell.vue';
import UiToastHost from '@/components/ui/UiToastHost.vue';
import { loadMotionFeatures } from '@/lib/motion';
import { STUDIO_TOOLTIP_PROVIDER_KEY } from '@/components/ui/UiTooltip.vue';

provide(STUDIO_TOOLTIP_PROVIDER_KEY, true);

const route = useRoute();
const isPublicRoute = computed(() => route.meta.public === true);
</script>

<template>
  <MotionConfig reduced-motion="user">
    <LazyMotion :features="loadMotionFeatures">
      <TooltipProvider :delay-duration="220" :skip-delay-duration="120">
        <RouterView v-if="isPublicRoute" />
        <AppShell v-else>
          <RouterView v-slot="{ Component, route: currentRoute }">
            <div
              v-if="Component"
              :key="String(currentRoute.name ?? currentRoute.path)"
              class="cv-view-enter h-full min-h-0 w-full"
            >
              <component :is="Component" />
            </div>
          </RouterView>
        </AppShell>
        <UiToastHost />
      </TooltipProvider>
    </LazyMotion>
  </MotionConfig>
</template>
