<script setup lang="ts">
import { computed, provide } from 'vue';
import { useRoute, RouterView } from 'vue-router';
import { TooltipProvider } from 'reka-ui';
import AppShell from '@/components/shell/AppShell.vue';
import UiToastHost from '@/components/ui/UiToastHost.vue';
import { STUDIO_TOOLTIP_PROVIDER_KEY } from '@/components/ui/UiTooltip.vue';

provide(STUDIO_TOOLTIP_PROVIDER_KEY, true);

const route = useRoute();
const isPublicRoute = computed(() => route.meta.public === true);
</script>

<template>
  <TooltipProvider :delay-duration="220" :skip-delay-duration="120">
    <RouterView v-if="isPublicRoute" />
    <AppShell v-else>
      <RouterView />
    </AppShell>
    <UiToastHost />
  </TooltipProvider>
</template>
