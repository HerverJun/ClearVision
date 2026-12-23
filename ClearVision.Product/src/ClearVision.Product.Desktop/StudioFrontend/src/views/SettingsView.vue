<script setup lang="ts">
import { computed, defineAsyncComponent, type Component } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { m } from 'motion-v';
import { SPRING_SNAPPY } from '@/lib/motion';
import {
  Bot,
  Cable,
  Camera,
  Cpu,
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
const DatabaseMaintenanceTab = defineAsyncComponent(() => import('@/components/settings/DatabaseMaintenanceTab.vue'));
const ExecutionResourcesTab = defineAsyncComponent(() => import('@/components/settings/ExecutionResourcesTab.vue'));
const PlcSettingsTab = defineAsyncComponent(() => import('@/components/settings/PlcSettingsTab.vue'));
const RuntimeSettingsTab = defineAsyncComponent(() => import('@/components/settings/RuntimeSettingsTab.vue'));
const StationCommunicationTab = defineAsyncComponent(() => import('@/components/settings/StationCommunicationTab.vue'));
const StorageSettingsTab = defineAsyncComponent(() => import('@/components/settings/StorageSettingsTab.vue'));
const TcpSettingsTab = defineAsyncComponent(() => import('@/components/settings/TcpSettingsTab.vue'));
const UserManagementTab = defineAsyncComponent(() => import('@/components/settings/UserManagementTab.vue'));

type SettingsTabId =
  | 'general'
  | 'camera'
  | 'plc'
  | 'tcp'
  | 'resources'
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
    id: 'plc',
    label: 'PLC 通讯',
    description: '协议连接参数、地址映射与连通性测试',
    icon: Cpu,
  },
  {
    id: 'tcp',
    label: 'TCP 通讯',
    description: '服务端 / 客户端配置与在线收发调试',
    icon: Network,
  },
  {
    id: 'resources',
    label: '设备资源 Profile',
    description: 'Modbus / 通用 PLC 白名单与串口 Profile',
    icon: Cable,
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
    <!-- Left Settings Navigation -->
    <aside class="flex w-64 shrink-0 flex-col border-r border-border bg-surface">
      <div class="shrink-0 border-b border-border px-4 py-3.5">
        <h1 class="text-base font-semibold text-fg">系统设置</h1>
        <p class="mt-0.5 text-xs text-fg-muted">常规、设备通讯、AI 模型与系统维护</p>
      </div>

      <nav class="flex flex-1 flex-col gap-1 overflow-y-auto p-2.5" aria-label="设置目录">
        <button
          v-for="item in SETTINGS_TABS"
          :key="item.id"
          type="button"
          class="relative flex w-full items-start gap-3 rounded-md border border-transparent px-3 py-2.5 text-left transition-colors duration-100 cursor-pointer"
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
          <component :is="item.icon" class="relative z-10 mt-0.5 size-4.5 shrink-0" />
          <span class="relative z-10 min-w-0">
            <span
              class="block text-[13.5px]"
              :class="activeTab === item.id ? 'font-semibold' : 'font-medium text-fg'"
            >
              {{ item.label }}
            </span>
            <span class="mt-0.5 block text-xs leading-snug text-fg-subtle">
              {{ item.description }}
            </span>
          </span>
        </button>
      </nav>

      <div
        class="shrink-0 border-t border-border px-4 py-3 text-xs leading-relaxed text-fg-subtle"
        data-testid="settings-footer-hint"
      >
        所有常规、设备通讯、AI 与系统维护配置均已集成于此。
      </div>
    </aside>

    <!-- Right Content Pane -->
    <section class="min-w-0 flex-1 overflow-hidden bg-bg">
      <div :key="activeTab" class="cv-view-enter h-full min-h-0 overflow-hidden">
        <GeneralSettingsTab v-if="activeTab === 'general'" />
        <CameraSettingsTab v-else-if="activeTab === 'camera'" />
        <div v-else-if="activeTab === 'plc'" class="h-full overflow-y-auto p-4">
          <PlcSettingsTab />
        </div>
        <TcpSettingsTab v-else-if="activeTab === 'tcp'" />
        <div v-else-if="activeTab === 'resources'" class="h-full overflow-y-auto p-4">
          <ExecutionResourcesTab />
        </div>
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
