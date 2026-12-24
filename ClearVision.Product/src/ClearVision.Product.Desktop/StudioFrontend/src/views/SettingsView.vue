<script setup lang="ts">
import { computed, defineAsyncComponent, type Component } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { m } from 'motion-v';
import { SPRING_SNAPPY } from '@/lib/motion';
import {
  Bot,
  Camera,
  Database,
  HardDrive,
  Network,
  Radio,
  ShieldCheck,
  SlidersHorizontal,
  Users,
} from 'lucide-vue-next';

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

type SettingsTabId =
  | 'general'
  | 'camera'
  | 'communication'
  | 'station'
  | 'runtime'
  | 'storage'
  | 'ai'
  | 'users'
  | 'database';

interface SettingsNavItem {
  id: SettingsTabId;
  label: string;
  description: string;
  icon: Component;
}

const SETTINGS_TABS: readonly SettingsNavItem[] = [
  {
    id: 'general',
    label: '常规设置',
    description: '软件标题、外观主题、开机自启与恢复默认',
    icon: SlidersHorizontal,
  },
  {
    id: 'camera',
    label: '相机管理',
    description: '设备发现、绑定、参数与触发预览',
    icon: Camera,
  },
  {
    id: 'communication',
    label: '设备通讯',
    description: 'PLC / Modbus、TCP 与串口通讯 Profile 统一管理与调试',
    icon: Network,
  },
  {
    id: 'station',
    label: '工站通讯',
    description: '监听入口、本机工站同步与共享 Token',
    icon: Radio,
  },
  {
    id: 'runtime',
    label: '生产运行保护',
    description: '自动运行、连续 NG 停机与缺料超时保护',
    icon: ShieldCheck,
  },
  {
    id: 'storage',
    label: '文件存储',
    description: '图像保存目录、留图策略与磁盘空间检测',
    icon: HardDrive,
  },
  {
    id: 'ai',
    label: 'AI 模型',
    description: '服务商共享连接、上游发现、测试与角色路由',
    icon: Bot,
  },
  {
    id: 'users',
    label: '用户管理',
    description: '账号角色维护、重置密码与登录安全策略',
    icon: Users,
  },
  {
    id: 'database',
    label: '数据库维护',
    description: '健康检查、备份恢复、修复与历史清理',
    icon: Database,
  },
];

const VALID_TABS = new Set<SettingsTabId>(SETTINGS_TABS.map((item) => item.id));

const route = useRoute();
const router = useRouter();

function resolveTab(raw: unknown): SettingsTabId {
  const value = Array.isArray(raw) ? raw[0] : raw;
  if (typeof value === 'string' && VALID_TABS.has(value as SettingsTabId)) {
    return value as SettingsTabId;
  }
  return 'general';
}

const activeTab = computed<SettingsTabId>(() => resolveTab(route.query.tab));

function selectTab(tab: SettingsTabId): void {
  if (activeTab.value === tab && route.query.tab === tab) {
    return;
  }
  void router.replace({
    name: 'settings',
    query: { ...route.query, tab },
  });
}
</script>

<template>
  <div class="flex h-full overflow-hidden bg-bg" data-testid="settings-view">
    <!-- Left Settings Navigation (Compact Linear-style single-row items; all 9 visible without scroll) -->
    <aside class="flex w-56 shrink-0 flex-col border-r border-border bg-surface">
      <div class="shrink-0 border-b border-border px-4 py-3">
        <h1 class="text-[15px] font-semibold text-fg">系统设置</h1>
      </div>

      <nav class="flex flex-1 flex-col gap-0.5 overflow-y-auto p-2" aria-label="设置目录">
        <button
          v-for="item in SETTINGS_TABS"
          :key="item.id"
          type="button"
          :title="item.description"
          class="relative flex h-9.5 w-full items-center gap-2.5 rounded-md border border-transparent px-3 text-left transition-colors duration-100 cursor-pointer"
          :class="
            activeTab === item.id
              ? 'text-action-soft-fg'
              : 'text-fg-muted hover:bg-surface-2 hover:text-fg'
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
            class="pointer-events-none absolute -inset-px rounded-md border border-action/65 bg-action-soft"
          />
          <component :is="item.icon" class="relative z-10 size-4 shrink-0" />
          <span
            class="relative z-10 truncate text-[13.5px]"
            :class="activeTab === item.id ? 'font-semibold' : 'font-medium'"
          >
            {{ item.label }}
          </span>
        </button>
      </nav>
    </aside>

    <!-- Right Content Pane -->
    <section class="min-w-0 flex-1 overflow-hidden bg-bg">
      <div :key="activeTab" class="cv-view-enter h-full min-h-0 overflow-hidden">
        <GeneralSettingsTab v-if="activeTab === 'general'" />
        <CameraSettingsTab v-else-if="activeTab === 'camera'" />
        <CommunicationSettingsTab v-else-if="activeTab === 'communication'" />
        <StationCommunicationTab v-else-if="activeTab === 'station'" />
        <div v-else-if="activeTab === 'runtime'" class="h-full overflow-y-auto p-4">
          <RuntimeSettingsTab />
        </div>
        <StorageSettingsTab v-else-if="activeTab === 'storage'" />
        <AiSettingsTab v-else-if="activeTab === 'ai'" />
        <UserManagementTab v-else-if="activeTab === 'users'" />
        <DatabaseMaintenanceTab v-else-if="activeTab === 'database'" />
      </div>
    </section>
  </div>
</template>
