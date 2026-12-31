import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { flushPromises, mount } from '@vue/test-utils';
import { nextTick } from 'vue';
import GlobalVariableDialog from '@/components/workspace/GlobalVariableDialog.vue';
import RuntimeVariablesDrawer from '@/components/inspection/RuntimeVariablesDrawer.vue';
import { coerceGlobalVariableValue } from '@/engine/features/global-variables/globalVariableStore.js';
import { ApiError, syncApiSessionBinding } from '@/lib/apiClient';
import { computeGlobalVarBadgeMap } from '@/lib/flowGraphEditing';
import { createLocalDraftStore } from '@/lib/localDraft';
import { useInspectionStore } from '@/stores/inspection';
import { resolveFlowTargetParameter } from '@/types/globalVariables';
import type { ProjectFlowData } from '@/types/studio';

const FLOW: ProjectFlowData = {
  operators: [
    {
      id: 'op-1',
      name: 'Blob检测',
      type: 'BlobAnalysis',
      outputPorts: [{ id: 'port-score', name: 'Score', displayName: '置信度', dataType: 'Float' }],
      parameters: [{ name: 'Threshold', dataType: 'int' }],
    },
  ],
  connections: [],
};

const jsonRes = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

describe('Global variable data consistency, draft sync & runtime guards', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.localStorage.clear();
    syncApiSessionBinding('gv-sync-token');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    useInspectionStore().reset();
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('rejects whitespace Double input, matches badges case-insensitively, falls back target parameter by name, and round-trips draft globalVariables', () => {
    expect(coerceGlobalVariableValue('Double', '   ').ok).toBe(false);
    expect(coerceGlobalVariableValue('Double', ' 1.5 ').value).toBe(1.5);

    const badges = computeGlobalVarBadgeMap({
      variables: [{ id: 'GV-UPPER', name: 'stats.count' }],
      sourceBindings: [{ operatorId: 'OP-UPPER', variableId: 'gv-upper' }],
      targetBindings: [{ operatorId: 'op-upper', variableId: 'GV-UPPER' }],
    });
    expect(badges.get('op-upper')).toEqual({ writes: ['stats.count'], reads: ['stats.count'] });

    expect(resolveFlowTargetParameter(FLOW, 'op-1', '', 'threshold')).toEqual({ exists: true, dataType: 'int' });

    const draftStore = createLocalDraftStore({ userProvider: () => ({ id: 'u1', username: 'u1' }) });
    const gv = { schemaVersion: '1.0', variables: [{ id: 'v1', name: 'k', valueType: 'Int64', initialValue: '3' }], sourceBindings: [], targetBindings: [] };
    draftStore.write({ id: 'p1', name: 'Demo' }, FLOW, 2, gv);
    expect(draftStore.read('p1')?.globalVariables).toEqual(gv);
  });

  it('blocks dangling bindings on apply and clears stale conversionMode when changing valueType', async () => {
    const wrapper = mount(GlobalVariableDialog, {
      attachTo: document.body,
      props: {
        open: true,
        flow: FLOW,
        schema: {
          schemaVersion: '1.0',
          variables: [{ id: 'gv-1', name: 'stats.score', valueType: 'Int64', initialValue: '1' }],
          sourceBindings: [{ id: 'sb-1', variableId: 'gv-1', operatorId: 'deleted-op', outputPortId: 'missing', conversionMode: 'Round' }],
          targetBindings: [],
        },
      },
    });
    await nextTick();

    // Dangling source binding must be blocked instead of silently applied
    document.body.querySelector<HTMLElement>('[data-testid="gvar-apply-btn"]')!.click();
    await nextTick();
    expect(document.body.querySelector('[data-testid="gvar-error-sourceBinding"]')?.textContent).toContain('不存在');
    expect(wrapper.emitted('apply')).toBeUndefined();

    // Bind valid float port -> sets Round -> switch valueType to Double -> resets conversionMode to Exact
    document.body.querySelector<HTMLElement>('[data-testid="gvar-source-picker"]')!.click();
    await vi.waitFor(() =>
      expect(document.body.querySelector('[data-testid="gvar-source-opt-op-1::port-score"]')).not.toBeNull()
    );
    document.body.querySelector<HTMLElement>('[data-testid="gvar-source-opt-op-1::port-score"]')!.click();
    await flushPromises();
    expect(document.body.querySelector('[data-testid="gvar-source-conversion-Round"]')?.className).toContain('bg-action');

    document.body.querySelector<HTMLElement>('[data-testid="gvar-type-Double"]')!.click();
    await nextTick();
    document.body.querySelector<HTMLElement>('[data-testid="gvar-apply-btn"]')!.click();
    await nextTick();

    const applied = wrapper.emitted('apply')?.[0]?.[0] as { sourceBindings: Array<{ conversionMode: string }> } | undefined;
    expect(applied?.sourceBindings[0]?.conversionMode).toBe('Exact');
    wrapper.unmount();
  });

  it('guards inspection runtime variable fetches across project switches and sends expectedVersions on resetAll', async () => {
    const store = useInspectionStore();
    let releaseProjA!: (res: Response) => void;
    let capturedResetBody: unknown = null;
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.includes('/projects/proj-a/global-variable-values')) {
        return await new Promise<Response>((r) => { releaseProjA = r; });
      }
      if (url.includes('/projects/proj-b/global-variable-values/reset')) {
        capturedResetBody = JSON.parse(String(init?.body ?? '{}'));
        return jsonRes([{ variableId: 'vb', name: 'B', valueType: 'Int64', value: '0', version: 4, manualWriteAllowed: true }]);
      }
      if (url.includes('/projects/proj-b/global-variable-values')) {
        return jsonRes([{ variableId: 'vb', name: 'B', valueType: 'Int64', value: '7', version: 3, manualWriteAllowed: true }]);
      }
      return jsonRes([]);
    }));

    store.switchProject('proj-a');
    const pendingA = store.loadRuntimeVariables('proj-a');
    await vi.waitFor(() => expect(releaseProjA).toBeTypeOf('function'));

    store.switchProject('proj-b');
    await store.loadRuntimeVariables('proj-b');
    releaseProjA(jsonRes([{ variableId: 'va', name: 'A', valueType: 'Int64', value: '99', version: 1, manualWriteAllowed: true }]));
    await pendingA;

    expect(store.runtimeVariables.map((v) => v.variableId)).toEqual(['vb']);
    await store.resetRuntimeVariables('proj-b');
    expect(capturedResetBody).toEqual({ expectedVersions: { vb: 3 } });
  });

  it('preserves other unsaved row drafts on save, disables resetAll when blocked, and refreshes on GV025 conflict', async () => {
    const onRefresh = vi.fn(async () => {});
    const onUpdateValue = vi.fn()
      .mockResolvedValueOnce(undefined)
      .mockRejectedValueOnce(new ApiError('stale version', { status: 409, code: 'GV025' }));
    const vars = [
      { variableId: 'v1', name: 'A', displayName: 'A', valueType: 'Int64' as const, value: '1', version: 1, manualWriteAllowed: true, includeInResultMetadata: false, updatedBy: '', updatedAtUtc: null, runId: null, operatorId: null },
      { variableId: 'v2', name: 'B', displayName: 'B', valueType: 'Int64' as const, value: '2', version: 1, manualWriteAllowed: true, includeInResultMetadata: false, updatedBy: '', updatedAtUtc: null, runId: null, operatorId: null },
      { variableId: 'v3', name: 'C', displayName: 'C', valueType: 'Int64' as const, value: '3', version: 1, manualWriteAllowed: false, includeInResultMetadata: false, updatedBy: '', updatedAtUtc: null, runId: null, operatorId: null },
    ];

    const wrapper = mount(RuntimeVariablesDrawer, {
      attachTo: document.body,
      props: {
        open: true,
        variables: vars,
        canEdit: true,
        onRefresh,
        onUpdateValue,
        onResetVariable: vi.fn(async () => {}),
        onResetAll: vi.fn(async () => {}),
      },
    });
    await nextTick();
    onRefresh.mockClear();

    expect(document.body.querySelector<HTMLButtonElement>('[data-testid="btn-reset-all-runtime-vars"]')!.disabled).toBe(true);

    const input1 = document.body.querySelector<HTMLInputElement>('[data-testid="runtime-var-input-v1"]')!;
    const input2 = document.body.querySelector<HTMLInputElement>('[data-testid="runtime-var-input-v2"]')!;
    input1.value = '10';
    input1.dispatchEvent(new Event('input', { bubbles: true }));
    input2.value = '20';
    input2.dispatchEvent(new Event('input', { bubbles: true }));
    await nextTick();

    document.body.querySelector<HTMLButtonElement>('[data-testid="runtime-var-save-v1"]')!.click();
    await vi.waitFor(() => expect(onUpdateValue).toHaveBeenCalledTimes(1));
    await wrapper.setProps({ variables: [{ ...vars[0]!, value: '10', version: 2 }, vars[1]!, vars[2]!] });
    await nextTick();

    // Row v2 unsaved draft must remain intact
    expect(document.body.querySelector<HTMLInputElement>('[data-testid="runtime-var-input-v2"]')!.value).toBe('20');

    // Trigger GV025 conflict on v2 -> shows Chinese guidance and triggers onRefresh
    document.body.querySelector<HTMLButtonElement>('[data-testid="runtime-var-save-v2"]')!.click();
    await vi.waitFor(() => expect(onRefresh).toHaveBeenCalledTimes(1));
    expect(document.body.querySelector('[data-testid="runtime-vars-error-banner"]')?.textContent).toContain('变量值已在后台更新');
    wrapper.unmount();
  });
});
