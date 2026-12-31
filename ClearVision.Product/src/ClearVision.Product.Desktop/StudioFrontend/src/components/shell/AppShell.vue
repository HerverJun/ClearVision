<script setup lang="ts">
import { ref, computed, watch, onMounted, onBeforeUnmount, provide } from 'vue';
import { useRoute } from 'vue-router';
import { useAuthStore } from '@/stores/auth';
import { useGeneralSettingsStore } from '@/stores/generalSettings';
import { STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import { getCurrentTheme, toggleStudioTheme } from '@/lib/theme';
import { useDesktopWindow } from '@/lib/desktopWindow';
import { pushToast } from '@/lib/toast';
import MacOsSidebar from '@/components/shell/MacOsSidebar.vue';
import MacOsTopbar from '@/components/shell/MacOsTopbar.vue';
import CommandPalette from '@/components/shell/CommandPalette.vue';

const route = useRoute();
const auth = useAuthStore();
const generalStore = useGeneralSettingsStore();
const { invokeAppAction } = useDesktopWindow();

const topbarActionsReady = ref(false);
provide(STUDIO_TOPBAR_READY_KEY, topbarActionsReady);

const theme = ref<'dark' | 'light'>(getCurrentTheme());
const commandPaletteOpen = ref(false);

const SIDEBAR_PREF_KEY = 'cv_macos_sidebar_collapsed';
function readSidebarPref(): boolean {
  try {
    return window.localStorage.getItem(SIDEBAR_PREF_KEY) === '1';
  } catch {
    return false;
  }
}

const userCollapsed = ref<boolean>(readSidebarPref());
const routeAutoSlimOverride = ref<boolean | null>(null);

// Document Window immersion: Workspace & Inspection run full-bleed without a permanent admin sidebar
const isDocumentRoute = computed(() => route.name === 'workspace' || route.name === 'inspection');
const isAutoSlimRoute = computed(() => route.name === 'settings');
const docDrawerOpen = ref(false);

const isSidebarCollapsed = computed(() => {
  if (isAutoSlimRoute.value) {
    return routeAutoSlimOverride.value !== null ? routeAutoSlimOverride.value : true;
  }
  return userCollapsed.value;
});

watch(
  () => route.name,
  () => {
    routeAutoSlimOverride.value = null;
    docDrawerOpen.value = false;
  }
);

function toggleSidebar(): void {
  if (isDocumentRoute.value) {
    docDrawerOpen.value = !docDrawerOpen.value;
    return;
  }
  if (isAutoSlimRoute.value) {
    routeAutoSlimOverride.value = !isSidebarCollapsed.value;
    return;
  }
  userCollapsed.value = !userCollapsed.value;
  try {
    window.localStorage.setItem(SIDEBAR_PREF_KEY, userCollapsed.value ? '1' : '0');
  } catch {
    // ignore storage failure
  }
}

const brandTitle = computed(() =>
  generalStore.loaded && generalStore.config.softwareTitle ? generalStore.config.softwareTitle : 'ClearVision'
);

function handleThemeChanged(): void {
  theme.value = getCurrentTheme();
}

function handleGlobalKeydown(event: KeyboardEvent): void {
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') {
    event.preventDefault();
    commandPaletteOpen.value = !commandPaletteOpen.value;
  } else if (event.key === 'Escape' && docDrawerOpen.value) {
    docDrawerOpen.value = false;
  }
}

watch(
  () => auth.isAuthenticated,
  (authed) => {
    if (authed && !generalStore.loaded && !generalStore.loading) {
      void generalStore.hydrateFromShell().catch(() => {});
    }
  },
  { immediate: true }
);

onMounted(() => {
  topbarActionsReady.value = true;
  theme.value = getCurrentTheme();
  window.addEventListener('cv:theme-changed', handleThemeChanged);
  window.addEventListener('keydown', handleGlobalKeydown);
});

onBeforeUnmount(() => {
  window.removeEventListener('cv:theme-changed', handleThemeChanged);
  window.removeEventListener('keydown', handleGlobalKeydown);
});

function handleToggleTheme(event?: MouseEvent | Event): void {
  theme.value = toggleStudioTheme(event);
}

function handleDesktopForceReload(): void {
  if (invokeAppAction('forceReload')) {
    pushToast('正在清除缓存并刷新界面...', 'info', 2000);
  }
}

function handleDesktopClearCache(): void {
  if (invokeAppAction('clearCache')) {
    pushToast('已请求清除 WebView2 磁盘缓存', 'success', 2200);
  }
}

function handleDesktopOpenDevTools(): void {
  invokeAppAction('openDevTools');
}
</script>

<template>
  <div
    class="relative flex h-full w-full flex-row bg-bg text-fg overflow-clip"
    data-testid="macos-app-shell"
    :data-shell-mode="isDocumentRoute ? 'document' : 'browser'"
  >
    <!-- Standard Browser-Mode Permanent Source-List Sidebar -->
    <MacOsSidebar
      v-if="!isDocumentRoute"
      :theme="theme"
      :brand-title="brandTitle"
      :is-sidebar-collapsed="isSidebarCollapsed"
      @open-command-palette="commandPaletteOpen = true"
      @toggle-theme="handleToggleTheme"
      @desktop-force-reload="handleDesktopForceReload"
      @desktop-clear-cache="handleDesktopClearCache"
      @desktop-open-devtools="handleDesktopOpenDevTools"
    />

    <!-- Document-Mode On-Demand Navigation Overlay Drawer -->
    <template v-if="isDocumentRoute && docDrawerOpen">
      <div
        class="fixed inset-0 z-40 bg-black/25 backdrop-blur-[2px]"
        aria-hidden="true"
        @click="docDrawerOpen = false"
      />
      <div class="fixed inset-y-0 left-0 z-50 shadow-2xl">
        <MacOsSidebar
          :theme="theme"
          :brand-title="brandTitle"
          :is-sidebar-collapsed="false"
          @open-command-palette="docDrawerOpen = false; commandPaletteOpen = true"
          @toggle-theme="handleToggleTheme"
          @desktop-force-reload="handleDesktopForceReload"
          @desktop-clear-cache="handleDesktopClearCache"
          @desktop-open-devtools="handleDesktopOpenDevTools"
        />
      </div>
    </template>

    <div class="flex min-w-0 flex-1 flex-col overflow-hidden bg-bg">
      <MacOsTopbar
        :theme="theme"
        :is-sidebar-collapsed="isSidebarCollapsed"
        :is-document-mode="isDocumentRoute"
        @toggle-sidebar="toggleSidebar"
        @toggle-theme="handleToggleTheme"
        @open-command-palette="commandPaletteOpen = true"
        @desktop-force-reload="handleDesktopForceReload"
        @desktop-clear-cache="handleDesktopClearCache"
        @desktop-open-devtools="handleDesktopOpenDevTools"
      />

      <main class="flex-1 min-h-0 overflow-hidden bg-bg">
        <slot />
      </main>
    </div>
  </div>

  <CommandPalette v-model:open="commandPaletteOpen" @toggle-theme="handleToggleTheme" />
</template>
