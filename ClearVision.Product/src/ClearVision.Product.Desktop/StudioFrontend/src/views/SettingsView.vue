<script setup lang="ts">
import { computed, defineAsyncComponent, onBeforeUnmount, onMounted, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { m } from 'motion-v';
import { Lock } from 'lucide-vue-next';
import { SPRING_SNAPPY } from '@/lib/motion';
import { getCurrentUiStyle, type StudioUiStyle } from '@/lib/uiStyle';
import {
  SETTINGS_NAV_GROUPS,
  canAccessSettingsTab,
  getSettingsTabMeta,
  resolveSettingsRouteTarget,
  type CommSectionId,
  type SettingsTabId,
} from '@/lib/settingsCatalog';
import { useAuthStore } from '@/stores/auth';
import GeneralSettingsTab from '@/components/settings/GeneralSettingsTab.vue';

const AiSettingsTab = defineAsyncComponent(() => import('@/components/settings/AiSettingsTab.vue'));
const CameraSettingsTab = defineAsyncComponent(() => import('@/components/settings/CameraSettingsTab.vue'));
const CommunicationSettingsTab = defineAsyncComponent(
  () => import('@/components/settings/CommunicationSettingsTab.vue')
);
const DatabaseMaintenanceTab = defineAsyncComponent(() => import('@/components/settings/DatabaseMaintenanceTab.vue'));
const RuntimeSettingsTab = defineAsyncComponent(() => import('@/components/settings/RuntimeSettingsTab.vue'));
const StationCommunicationTab = defineAsyncComponent(() => import('@/components/settings/StationCommunicationTab.vue'));
const StorageSettingsTab = defineAsyncComponent(() => import('@/components/settings/StorageSettingsTab.vue'));
const UserManagementTab = defineAsyncComponent(() => import('@/components/settings/UserManagementTab.vue'));

const route = useRoute();
const router = useRouter();
const auth = useAuthStore();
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

const resolvedTarget = computed(() =>
  resolveSettingsRouteTarget(route.query.tab, route.query.section)
);
const activeTab = computed<SettingsTabId>(() => resolvedTarget.value.tab);
const activeCommSection = computed<CommSectionId>(() => resolvedTarget.value.section ?? 'plc');

const visibleGroups = computed(() =>
  SETTINGS_NAV_GROUPS.map((group) => ({
    ...group,
    items: auth.isAuthenticated
      ? group.items.filter((item) => canAccessSettingsTab(item.id, auth.hasCapability))
      : group.items,
  })).filter((group) => group.items.length > 0)
);

const canAccessActiveTab = computed(
  () => !auth.isAuthenticated || canAccessSettingsTab(activeTab.value, auth.hasCapability)
);

const activeTabMeta = computed(() => getSettingsTabMeta(activeTab.value));
const WIDE_SETTINGS_TABS = new Set<SettingsTabId>(['camera', 'communication', 'ai', 'users']);
const contentGuideClass = computed(() =>
  WIDE_SETTINGS_TABS.has(activeTab.value) ? 'max-w-[1280px]' : 'max-w-[960px]'
);

watch(
  resolvedTarget,
  (target) => {
    if (!target.redirected) return;
    const nextQuery: Record<string, unknown> = { ...route.query, tab: target.tab };
    if (target.section) {
      nextQuery.section = target.section;
    } else {
      delete nextQuery.section;
    }
    void router.replace({ name: 'settings', query: nextQuery as Record<string, string> });
  },
  { immediate: true }
);

function selectTab(tab: SettingsTabId): void {
  if (activeTab.value === tab && route.query.tab === tab) {
    return;
  }
  const nextQuery: Record<string, unknown> = { ...route.query, tab };
  if (tab !== 'communication') {
    delete nextQuery.section;
  }
  void router.replace({
    name: 'settings',
    query: nextQuery as Record<string, string>,
  });
}

function selectCommSection(section: CommSectionId): void {
  if (activeTab.value === 'communication' && route.query.section === section) {
    return;
  }
  void router.replace({
    name: 'settings',
    query: { ...route.query, tab: 'communication', section },
  });
}
</script>

<template>
  <div class="flex h-full overflow-hidden bg-bg" data-testid="settings-view">
    <!-- Left Settings Navigation (macOS System Settings Source List) -->
    <aside class="cv-mac-settings-rail flex w-[204px] shrink-0 flex-col border-r border-border bg-surface/90">
      <div v-if="uiStyle !== 'macos'" class="shrink-0 px-4 pt-4 pb-2.5">
        <h1 class="text-[16px] font-semibold tracking-[-0.02em] text-fg">系统设置</h1>
      </div>

      <nav class="flex flex-1 flex-col gap-3.5 overflow-y-auto px-2.5 py-2.5" aria-label="设置目录">
        <div
          v-for="group in visibleGroups"
          :key="group.id"
          class="flex flex-col gap-0.5"
          :data-testid="`settings-nav-group-${group.id}`"
        >
          <div class="px-2.5 pb-1 text-[11px] font-semibold tracking-[0.02em] text-fg-subtle">
            {{ group.label }}
          </div>
          <button
            v-for="item in group.items"
            :key="item.id"
            type="button"
            :title="item.description"
            class="relative flex h-9 w-full items-center gap-2.5 rounded-[10px] px-2.5 text-left transition-colors duration-150 cursor-pointer"
            :class="
              activeTab === item.id
                ? 'text-action dark:text-fg'
                : 'text-fg-muted hover:bg-black/[0.045] dark:hover:bg-white/[0.06] hover:text-fg'
            "
            :aria-current="activeTab === item.id ? 'page' : undefined"
            :data-testid="`settings-tab-${item.id}`"
            @click="selectTab(item.id)"
          >
            <m.span
              v-if="activeTab === item.id"
              layout-id="settings-tab-pill"
              :transition="SPRING_SNAPPY"
              aria-hidden="true"
              data-testid="settings-active-pill"
              class="cv-mac-sidebar-active pointer-events-none absolute inset-0 rounded-[10px]"
            />
            <component
              :is="item.icon"
              class="relative z-10 size-4 shrink-0"
              :class="activeTab === item.id && 'text-action'"
              :stroke-width="1.9"
            />
            <span
              class="relative z-10 truncate text-[13px]"
              :class="activeTab === item.id ? 'font-semibold' : 'font-medium'"
            >
              {{ item.label }}
            </span>
          </button>
        </div>
      </nav>
    </aside>

    <!-- Right Content Pane -->
    <section class="min-w-0 flex-1 overflow-y-auto bg-bg px-6 py-5 sm:px-8">
      <div
        v-if="!canAccessActiveTab"
        class="flex min-h-full items-center justify-center p-6"
        data-testid="settings-access-denied"
      >
        <div class="max-w-md rounded-xl border border-border bg-surface p-6 text-center cv-shadow-card">
          <div class="mx-auto mb-3 grid size-11 place-items-center rounded-full bg-info-soft text-info">
            <Lock class="size-5" />
          </div>
          <h2 class="text-[15px] font-semibold text-fg">当前账号无权访问「{{ activeTabMeta.label }}」</h2>
          <p class="mt-1.5 text-xs leading-relaxed text-fg-muted">
            {{ activeTabMeta.deniedHint || '当前账号缺少该设置模块的访问权限，请切换具备相应权限的账号。' }}
          </p>
        </div>
      </div>
      <div
        v-else
        :key="activeTab"
        class="cv-view-enter cv-mac-settings-content cv-mac-form-scope cv-mac-stagger-scope mx-auto flex min-h-full w-full flex-col"
        :class="contentGuideClass"
        data-testid="settings-content-guide"
      >
        <GeneralSettingsTab v-if="activeTab === 'general'" />
        <CameraSettingsTab v-else-if="activeTab === 'camera'" />
        <CommunicationSettingsTab
          v-else-if="activeTab === 'communication'"
          :section="activeCommSection"
          @update:section="selectCommSection"
        />
        <StationCommunicationTab v-else-if="activeTab === 'station'" />
        <RuntimeSettingsTab v-else-if="activeTab === 'runtime'" />
        <StorageSettingsTab v-else-if="activeTab === 'storage'" />
        <AiSettingsTab v-else-if="activeTab === 'ai'" />
        <UserManagementTab v-else-if="activeTab === 'users'" />
        <DatabaseMaintenanceTab v-else-if="activeTab === 'database'" />
      </div>
    </section>
  </div>
</template>
