import { defineStore } from 'pinia';
import { ref } from 'vue';
import { apiClient, isNotFoundError } from '@/lib/apiClient';
import {
  buildProjectExportEnvelope,
  createProjectExportFilename,
  triggerJsonFileDownload,
  type CreateProjectImportPayload,
} from '@/lib/projectTransfer';
import { readPersistenceRevision } from '@/lib/utils';
import { useWorkspaceStore } from '@/stores/workspace';
import type { DemoGuideDto, ProjectDetail, ProjectFlowData, ProjectSummary } from '@/types/studio';

export const useProjectsStore = defineStore('projects', () => {
  const projects = ref<ProjectSummary[]>([]);
  const loadingProjects = ref(false);
  let activeFetchCount = 0;

  function upsertProjectSummary(item: ProjectSummary | ProjectDetail): void {
    if (!item?.id) return;
    const rev = readPersistenceRevision(item as unknown as Record<string, unknown>);
    const nextSummary: ProjectSummary = {
      id: item.id,
      name: item.name,
      description: item.description ?? '',
      version: item.version ?? '1.0.0',
      createdAt: item.createdAt,
      modifiedAt: item.modifiedAt ?? item.createdAt,
      persistenceRevision: rev ?? item.persistenceRevision,
    };
    const idx = projects.value.findIndex((p) => p.id === item.id);
    if (idx >= 0) {
      const nextList = [...projects.value];
      nextList[idx] = { ...nextList[idx], ...nextSummary };
      projects.value = nextList;
    } else {
      projects.value = [nextSummary, ...projects.value];
    }
  }

  function removeProjectFromList(projectId: string): void {
    projects.value = projects.value.filter((p) => p.id !== projectId);
  }

  function resetProjectsSession(): void {
    projects.value = [];
    activeFetchCount = 0;
    loadingProjects.value = false;
  }

  async function fetchProjects(): Promise<ProjectSummary[]> {
    activeFetchCount += 1;
    loadingProjects.value = true;
    try {
      const data = await apiClient.get<ProjectSummary[]>('/projects');
      projects.value = Array.isArray(data) ? data : [];
      return projects.value;
    } finally {
      activeFetchCount = Math.max(0, activeFetchCount - 1);
      if (activeFetchCount === 0) {
        loadingProjects.value = false;
      }
    }
  }

  async function createProject(input: {
    name: string;
    description?: string;
    flow?: ProjectFlowData;
  }): Promise<ProjectDetail> {
    const created = await apiClient.post<ProjectDetail>('/projects', {
      name: input.name.trim(),
      description: (input.description ?? '').trim(),
      ...(input.flow ? { flow: input.flow } : {}),
    });
    upsertProjectSummary(created);
    return created;
  }

  async function importProject(payload: CreateProjectImportPayload): Promise<ProjectDetail> {
    const created = await apiClient.post<ProjectDetail>('/projects', {
      name: payload.name.trim(),
      description: payload.description ?? '',
      flow: payload.flow,
      ...(payload.globalVariables ? { globalVariables: payload.globalVariables } : {}),
      ...(payload.assets ? { assets: payload.assets } : {}),
      ...(payload.stationUiProfile ? { stationUiProfile: payload.stationUiProfile } : {}),
    });
    upsertProjectSummary(created);
    return created;
  }

  async function cloneProject(
    projectId: string,
    input: { name: string; description?: string }
  ): Promise<ProjectDetail> {
    const cloned = await apiClient.post<ProjectDetail>(`/projects/${projectId}/clone`, {
      name: input.name.trim(),
      ...(input.description !== undefined ? { description: input.description.trim() } : {}),
    });
    upsertProjectSummary(cloned);
    return cloned;
  }

  async function createDemoProject(kind: 'full' | 'simple'): Promise<ProjectDetail> {
    const endpoint = kind === 'simple' ? '/demo/create-simple' : '/demo/create';
    const created = await apiClient.post<ProjectDetail>(endpoint);
    upsertProjectSummary(created);
    return created;
  }

  async function fetchDemoGuide(): Promise<DemoGuideDto> {
    return await apiClient.get<DemoGuideDto>('/demo/guide');
  }

  async function refreshProjectDetail(projectId: string): Promise<ProjectDetail> {
    const workspace = useWorkspaceStore();
    try {
      const detail = await apiClient.get<ProjectDetail>(`/projects/${projectId}`);
      upsertProjectSummary(detail);
      workspace.syncCurrentProjectDetail(detail);
      return detail;
    } catch (error) {
      if (isNotFoundError(error)) {
        removeProjectFromList(projectId);
        if (workspace.currentProject?.id === projectId) {
          workspace.clearCurrentProject();
        }
      }
      throw error;
    }
  }

  async function renameProject(
    projectId: string,
    nextName: string,
    expectedPersistenceRevision: number
  ): Promise<ProjectDetail> {
    const workspace = useWorkspaceStore();
    const trimmedName = nextName.trim();
    try {
      const updated = await apiClient.put<ProjectDetail>(`/projects/${projectId}`, {
        name: trimmedName,
        expectedPersistenceRevision,
      });
      const updatedRev = readPersistenceRevision(updated as unknown as Record<string, unknown>);
      const updatedName = String(updated?.name ?? trimmedName);
      const updatedModifiedAt = updated?.modifiedAt ?? new Date().toISOString();

      upsertProjectSummary({
        ...updated,
        id: projectId,
        name: updatedName,
        modifiedAt: updatedModifiedAt,
        persistenceRevision: updatedRev ?? updated?.persistenceRevision,
      });
      workspace.syncRenamedProject(projectId, updatedName, updatedModifiedAt, updatedRev);
      return updated;
    } catch (error) {
      if (isNotFoundError(error)) {
        removeProjectFromList(projectId);
        if (workspace.currentProject?.id === projectId) {
          workspace.clearCurrentProject();
        }
      }
      throw error;
    }
  }

  async function deleteProject(
    projectId: string
  ): Promise<{ wasCurrent: boolean; alreadyGone: boolean }> {
    const workspace = useWorkspaceStore();
    const wasCurrent = workspace.currentProject?.id === projectId;
    try {
      await apiClient.delete<void>(`/projects/${projectId}`);
      removeProjectFromList(projectId);
      if (wasCurrent) {
        workspace.clearCurrentProject();
      }
      return { wasCurrent, alreadyGone: false };
    } catch (error) {
      if (isNotFoundError(error)) {
        removeProjectFromList(projectId);
        if (wasCurrent) {
          workspace.clearCurrentProject();
        }
        return { wasCurrent, alreadyGone: true };
      }
      throw error;
    }
  }

  async function exportProjectJson(options: {
    projectId: string;
    mode: 'draft' | 'saved';
  }): Promise<{ filename: string; includedUnsavedDraft: boolean }> {
    const workspace = useWorkspaceStore();
    let sourceProject: ProjectDetail;
    let flowOverride: ProjectFlowData | null | undefined;
    let includedUnsavedDraft = false;

    const draftSnap = workspace.getDraftExportSnapshot();
    if (options.mode === 'draft' && draftSnap && draftSnap.project.id === options.projectId) {
      sourceProject = draftSnap.project;
      flowOverride = draftSnap.flow;
      includedUnsavedDraft = draftSnap.dirty;
    } else {
      sourceProject = await apiClient.get<ProjectDetail>(`/projects/${options.projectId}`);
      flowOverride = sourceProject.flow;
    }

    const envelope = buildProjectExportEnvelope(sourceProject, flowOverride);
    const filename = createProjectExportFilename(sourceProject.name);
    triggerJsonFileDownload(JSON.stringify(envelope, null, 2), filename);
    return { filename, includedUnsavedDraft };
  }

  return {
    projects,
    loadingProjects,
    upsertProjectSummary,
    removeProjectFromList,
    resetProjectsSession,
    fetchProjects,
    createProject,
    importProject,
    cloneProject,
    createDemoProject,
    fetchDemoGuide,
    refreshProjectDetail,
    renameProject,
    deleteProject,
    exportProjectJson,
  };
});
