import { createRouter, createWebHashHistory } from 'vue-router';
import { useAiAgentStore } from '@/stores/aiAgent';
import { useAiModelsStore } from '@/stores/aiModels';
import { useAuthStore } from '@/stores/auth';
import { useCameraStore } from '@/stores/camera';
import { useCommunicationProfilesStore } from '@/stores/communicationProfiles';
import { useDatabaseMaintenanceStore } from '@/stores/databaseMaintenance';
import { useGeneralSettingsStore } from '@/stores/generalSettings';
import { useInspectionStore } from '@/stores/inspection';
import { useResultsStore } from '@/stores/results';
import { useRuntimeSettingsStore } from '@/stores/runtimeSettings';
import { useStationCommunicationStore } from '@/stores/stationCommunication';
import { useStationsStore } from '@/stores/stations';
import { useStorageSettingsStore } from '@/stores/storageSettings';
import { useUsersStore } from '@/stores/users';
import { useUnsupervisedModelsStore } from '@/stores/unsupervisedModels';
import { useWorkspaceStore } from '@/stores/workspace';

export const router = createRouter({
  history: createWebHashHistory(),
  routes: [
    { path: '/', redirect: '/projects' },
    { path: '/login', name: 'login', component: () => import('@/views/LoginView.vue'), meta: { public: true } },
    { path: '/projects', name: 'projects', component: () => import('@/views/ProjectsView.vue') },
    { path: '/projects/:id/workspace', name: 'workspace', component: () => import('@/views/WorkspaceView.vue') },
    { path: '/inspection', name: 'inspection', component: () => import('@/views/InspectionView.vue') },
    { path: '/results', name: 'results', component: () => import('@/views/ResultsView.vue') },
    { path: '/stations', name: 'stations', component: () => import('@/views/StationsView.vue') },
    { path: '/unsupervised', name: 'unsupervised', component: () => import('@/views/UnsupervisedModelsView.vue') },
    { path: '/ai', name: 'ai', component: () => import('@/views/AiAssistantView.vue') },
    { path: '/settings', name: 'settings', component: () => import('@/views/SettingsView.vue') },
    { path: '/:pathMatch(.*)*', redirect: '/projects' },
  ],
});

let authSessionHooksInstalled = false;

export function installAuthSessionHooks(targetRouter = router): void {
  const auth = useAuthStore();
  const workspace = useWorkspaceStore();
  const camera = useCameraStore();
  const communicationProfiles = useCommunicationProfilesStore();
  const inspection = useInspectionStore();
  const results = useResultsStore();
  const stations = useStationsStore();
  const runtimeSettings = useRuntimeSettingsStore();
  const storageSettings = useStorageSettingsStore();
  const stationCommunication = useStationCommunicationStore();
  const generalSettings = useGeneralSettingsStore();
  const users = useUsersStore();
  const databaseMaintenance = useDatabaseMaintenanceStore();
  const aiModels = useAiModelsStore();
  const aiAgent = useAiAgentStore();
  const unsupervisedModels = useUnsupervisedModelsStore();

  auth.registerSessionHooks({
    onResetWorkspace: () => {
      const result = workspace.resetWorkspaceSession();
      camera.reset();
      communicationProfiles.reset();
      inspection.reset();
      results.reset();
      stations.reset();
      runtimeSettings.reset();
      storageSettings.reset();
      stationCommunication.reset();
      generalSettings.reset();
      users.reset();
      databaseMaintenance.reset();
      aiModels.reset();
      aiAgent.reset();
      unsupervisedModels.reset();
      return result;
    },
    onNavigateToLogin: async ({ preserveRedirect }) => {
      const current = targetRouter.currentRoute.value;
      if (current.name === 'login') {
        return;
      }
      const query =
        preserveRedirect && current.fullPath && current.fullPath !== '/login'
          ? { redirect: current.fullPath }
          : undefined;
      await targetRouter.replace({ name: 'login', query });
    },
  });
}

router.beforeEach(async (to) => {
  const auth = useAuthStore();
  if (!authSessionHooksInstalled) {
    installAuthSessionHooks();
    authSessionHooksInstalled = true;
  }

  if (!auth.initialized) {
    await auth.bootstrap();
  }

  if (to.meta.public) {
    if (auth.isAuthenticated) {
      return { name: 'projects' };
    }
    return true;
  }

  if (!auth.isAuthenticated) {
    const redirect = to.fullPath && to.fullPath !== '/' ? to.fullPath : undefined;
    return redirect ? { name: 'login', query: { redirect } } : { name: 'login' };
  }

  return true;
});
