import { createRouter, createWebHashHistory } from 'vue-router';
import { useAuthStore } from '@/stores/auth';
import { useWorkspaceStore } from '@/stores/workspace';
import LoginView from '@/views/LoginView.vue';
import ProjectsView from '@/views/ProjectsView.vue';
import WorkspaceView from '@/views/WorkspaceView.vue';

export const router = createRouter({
  history: createWebHashHistory(),
  routes: [
    { path: '/', redirect: '/projects' },
    { path: '/login', name: 'login', component: LoginView, meta: { public: true } },
    { path: '/projects', name: 'projects', component: ProjectsView },
    { path: '/projects/:id/workspace', name: 'workspace', component: WorkspaceView },
    { path: '/:pathMatch(.*)*', redirect: '/projects' },
  ],
});

export function installAuthSessionHooks(targetRouter = router): void {
  const auth = useAuthStore();
  const workspace = useWorkspaceStore();

  auth.registerSessionHooks({
    onResetWorkspace: () => workspace.resetWorkspaceSession(),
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
