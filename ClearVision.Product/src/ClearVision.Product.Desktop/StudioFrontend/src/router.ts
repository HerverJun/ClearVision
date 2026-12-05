import { createRouter, createWebHashHistory } from 'vue-router';
import { useAuthStore } from '@/stores/auth';
import { useCameraStore } from '@/stores/camera';
import { useInspectionStore } from '@/stores/inspection';
import { usePlcStore } from '@/stores/plc';
import { useResultsStore } from '@/stores/results';
import { useRuntimeSettingsStore } from '@/stores/runtimeSettings';
import { useStationCommunicationStore } from '@/stores/stationCommunication';
import { useStationsStore } from '@/stores/stations';
import { useStorageSettingsStore } from '@/stores/storageSettings';
import { useTcpStore } from '@/stores/tcp';
import { useWorkspaceStore } from '@/stores/workspace';
import InspectionView from '@/views/InspectionView.vue';
import LoginView from '@/views/LoginView.vue';
import ProjectsView from '@/views/ProjectsView.vue';
import ResultsView from '@/views/ResultsView.vue';
import SettingsView from '@/views/SettingsView.vue';
import StationsView from '@/views/StationsView.vue';
import WorkspaceView from '@/views/WorkspaceView.vue';

export const router = createRouter({
  history: createWebHashHistory(),
  routes: [
    { path: '/', redirect: '/projects' },
    { path: '/login', name: 'login', component: LoginView, meta: { public: true } },
    { path: '/projects', name: 'projects', component: ProjectsView },
    { path: '/projects/:id/workspace', name: 'workspace', component: WorkspaceView },
    { path: '/inspection', name: 'inspection', component: InspectionView },
    { path: '/results', name: 'results', component: ResultsView },
    { path: '/stations', name: 'stations', component: StationsView },
    { path: '/settings', name: 'settings', component: SettingsView },
    { path: '/:pathMatch(.*)*', redirect: '/projects' },
  ],
});

export function installAuthSessionHooks(targetRouter = router): void {
  const auth = useAuthStore();
  const workspace = useWorkspaceStore();
  const camera = useCameraStore();
  const plc = usePlcStore();
  const tcp = useTcpStore();
  const inspection = useInspectionStore();
  const results = useResultsStore();
  const stations = useStationsStore();
  const runtimeSettings = useRuntimeSettingsStore();
  const storageSettings = useStorageSettingsStore();
  const stationCommunication = useStationCommunicationStore();

  auth.registerSessionHooks({
    onResetWorkspace: () => {
      const result = workspace.resetWorkspaceSession();
      camera.reset();
      plc.reset();
      tcp.reset();
      inspection.reset();
      results.reset();
      stations.reset();
      runtimeSettings.reset();
      storageSettings.reset();
      stationCommunication.reset();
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
  installAuthSessionHooks();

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
