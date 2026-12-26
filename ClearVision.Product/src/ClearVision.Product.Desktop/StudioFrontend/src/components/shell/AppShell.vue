<script setup lang="ts">
import { ref, computed, watch, nextTick, onMounted, onBeforeUnmount, provide } from 'vue';
import { useAuthStore } from '@/stores/auth';
import { useGeneralSettingsStore } from '@/stores/generalSettings';
import { STUDIO_TOPBAR_READY_KEY } from '@/lib/topbarSlot';
import { getCurrentTheme, toggleStudioTheme } from '@/lib/theme';
import { getCurrentUiStyle, initUiStyle, toggleUiStyle, type StudioUiStyle } from '@/lib/uiStyle';
import { useDesktopWindow } from '@/lib/desktopWindow';
import { pushToast } from '@/lib/toast';
import ClassicAppShell from '@/components/shell/ClassicAppShell.vue';
import MacOsAppShell from '@/components/shell/MacOsAppShell.vue';
import CommandPalette from '@/components/shell/CommandPalette.vue';

const auth = useAuthStore();
const generalStore = useGeneralSettingsStore();
const { invokeAppAction } = useDesktopWindow();

const topbarActionsReady = ref(false);
provide(STUDIO_TOPBAR_READY_KEY, topbarActionsReady);

const theme = ref<'dark' | 'light'>(getCurrentTheme());
const uiStyle = ref<StudioUiStyle>(initUiStyle());
const commandPaletteOpen = ref(false);

const brandTitle = computed(() =>
  generalStore.loaded && generalStore.config.softwareTitle ? generalStore.config.softwareTitle : 'ClearVision'
);

function handleThemeChanged(): void {
  theme.value = getCurrentTheme();
}

function handleUiStyleChanged(): void {
  const next = getCurrentUiStyle();
  if (next === uiStyle.value) return;
  topbarActionsReady.value = false;
  uiStyle.value = next;
  void nextTick(() => {
    topbarActionsReady.value = true;
  });
}

function handleGlobalKeydown(event: KeyboardEvent): void {
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') {
    event.preventDefault();
    commandPaletteOpen.value = !commandPaletteOpen.value;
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
  uiStyle.value = initUiStyle();
  topbarActionsReady.value = true;
  theme.value = getCurrentTheme();
  window.addEventListener('cv:theme-changed', handleThemeChanged);
  window.addEventListener('cv:ui-style-changed', handleUiStyleChanged);
  window.addEventListener('keydown', handleGlobalKeydown);
});

onBeforeUnmount(() => {
  window.removeEventListener('cv:theme-changed', handleThemeChanged);
  window.removeEventListener('cv:ui-style-changed', handleUiStyleChanged);
  window.removeEventListener('keydown', handleGlobalKeydown);
});

function handleToggleTheme(event?: MouseEvent | Event): void {
  theme.value = toggleStudioTheme(event);
}

function handleToggleUiStyle(event?: MouseEvent | Event): void {
  const next = toggleUiStyle(event);
  pushToast(
    next === 'macos' ? '已切换至 Apple macOS 原生风格' : '已回归经典稳定工作台风格',
    'info',
    2200
  );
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
  <ClassicAppShell
    v-if="uiStyle === 'classic'"
    :theme="theme"
    :brand-title="brandTitle"
    @open-command-palette="commandPaletteOpen = true"
    @toggle-theme="handleToggleTheme"
    @toggle-ui-style="handleToggleUiStyle"
    @desktop-force-reload="handleDesktopForceReload"
    @desktop-clear-cache="handleDesktopClearCache"
    @desktop-open-devtools="handleDesktopOpenDevTools"
  >
    <slot />
  </ClassicAppShell>

  <MacOsAppShell
    v-else
    :theme="theme"
    :brand-title="brandTitle"
    @open-command-palette="commandPaletteOpen = true"
    @toggle-theme="handleToggleTheme"
    @toggle-ui-style="handleToggleUiStyle"
    @desktop-force-reload="handleDesktopForceReload"
    @desktop-clear-cache="handleDesktopClearCache"
    @desktop-open-devtools="handleDesktopOpenDevTools"
  >
    <slot />
  </MacOsAppShell>

  <CommandPalette v-model:open="commandPaletteOpen" @toggle-theme="handleToggleTheme" />
</template>
