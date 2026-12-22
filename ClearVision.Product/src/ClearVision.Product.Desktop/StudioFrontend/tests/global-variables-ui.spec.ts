import { afterEach, describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { nextTick } from 'vue';
import GlobalVariableDialog from '@/components/workspace/GlobalVariableDialog.vue';
import ParameterPanel from '@/components/workspace/ParameterPanel.vue';
import RuntimeVariablesDrawer from '@/components/inspection/RuntimeVariablesDrawer.vue';
import { createOperatorFlowNode, deserializeFlowToGraph, serializeGraphToFlow } from '@/lib/flowGraphBridge';
import { patchNodeParametersInGraph } from '@/lib/flowGraphEditing';
import {
  buildDefaultVariableName, extractFlowTargetParameters, extractFlowVariableOperatorRefs,
  type ProjectGlobalVariableSchema,
} from '@/types/globalVariables';
import type { FlowOperatorNode, OperatorMetadata, ProjectFlowData } from '@/types/studio';

const FLOW_WITH_REFS: ProjectFlowData = {
  operators: [
    {
      id: 'op-th', name: '二值化', type: 'Threshold',
      outputPorts: [{ id: 'port-area', name: 'Area', displayName: '面积', dataType: 'Float' }],
      parameters: [
        { id: 'p-thresh', name: 'Threshold', displayName: '阈值', dataType: 'int', value: 128 },
        { id: 'p-file', name: 'TemplatePath', displayName: '路径', dataType: 'file', value: '' },
      ],
    },
    {
      id: 'op-loop', name: '批量循环', type: 'ForEach',
      parameters: [{
        id: 'p-sub', name: 'SubGraph', dataType: 'string',
        value: JSON.stringify({
          operators: [{
            id: 'sub-read', name: '读取阈值', type: 'VariableRead',
            parameters: [{ name: 'Scope', value: 'Project' }, { name: 'VariableName', value: 'threshold_val' }],
          }],
          connections: [],
        }),
      }],
    },
  ],
  connections: [],
};

const $ = <T extends Element = HTMLElement>(sel: string) => document.body.querySelector<T>(sel);

describe('Phase 3 global variable UI upgrade contracts', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('stabilizes parameter IDs on load, creation, and patch, and extracts bindable targets & nested VariableRead refs', () => {
    const meta: OperatorMetadata = {
      type: 'Threshold', displayName: '二值化', category: '滤波',
      parameters: [{ name: 'Threshold', dataType: 'int', defaultValue: 128 }],
    };
    const created = createOperatorFlowNode(meta, 10, 20);
    const createdParamId = String(created.data?.parameters[0]?.id ?? '');
    expect(createdParamId).toBeTruthy();

    const firstFlow = serializeGraphToFlow([created], [], null);
    const secondFlow = serializeGraphToFlow([created], [], null);
    expect((firstFlow.operators[0]?.parameters as Array<{ id: string }>)[0]?.id).toBe(createdParamId);
    expect((secondFlow.operators[0]?.parameters as Array<{ id: string }>)[0]?.id).toBe(createdParamId);

    const parsed = deserializeFlowToGraph({ operators: [{ id: 'op-x', type: 'Threshold', parameters: [{ name: 'MaxVal', value: 255 }] }], connections: [] });
    expect(parsed.nodes[0]?.data?.parameters[0]?.id).toBeTruthy();

    const patched = patchNodeParametersInGraph(parsed.nodes, 'op-x', { NewParam: 1 });
    expect(patched.updatedNode?.data?.parameters.find((p) => p.name === 'NewParam')?.id).toBeTruthy();

    expect(extractFlowTargetParameters(FLOW_WITH_REFS).map((p) => p.parameterName)).toEqual(['Threshold', 'SubGraph']);
    expect(extractFlowVariableOperatorRefs(FLOW_WITH_REFS)).toEqual([
      expect.objectContaining({ operatorId: 'sub-read', operatorType: 'VariableRead', variableName: 'threshold_val', isNestedSubGraph: true }),
    ]);
    expect(buildDefaultVariableName('ThresholdValue', ['threshold_value'])).toBe('threshold_value_2');
  });

  it('supports inline parameter binding, create-and-bind, and hides binding popover on file/cameraBinding parameters', async () => {
    const node: FlowOperatorNode = {
      id: 'op-th', type: 'Threshold', title: '二值化',
      parameters: [
        { id: 'p-thresh', name: 'Threshold', displayName: '阈值', dataType: 'int', value: 120 },
        { id: 'p-file', name: 'FilePath', displayName: '文件路径', dataType: 'file', value: '' },
      ],
    };
    const wrapper = mount(ParameterPanel, {
      attachTo: document.body,
      props: {
        projectId: 'p1', node, metadata: undefined,
        globalVariables: {
          schemaVersion: '1.0',
          variables: [
            { id: 'gv-dbl', name: 'ratio', displayName: '浮点系数', valueType: 'Double', initialValue: 12.6, order: 0 },
            { id: 'gv-str', name: 'label', displayName: '标签', valueType: 'String', initialValue: 'ok', order: 1 },
          ],
          sourceBindings: [], targetBindings: [],
        },
      },
    });
    await nextTick();

    expect($('[data-testid="param-gv-trigger-FilePath"]')).toBeNull();
    $('[data-testid="param-gv-trigger-Threshold"]')!.click();
    await vi.waitFor(() => expect($('[data-testid="param-gv-option-gv-dbl"]')).not.toBeNull());
    expect($('[data-testid="param-gv-option-gv-str"]')).toBeNull();

    $('[data-testid="param-gv-option-gv-dbl"]')!.click();
    await flushPromises();
    expect(wrapper.emitted('bind-global-variable')?.[0]?.[0]).toMatchObject({
      nodeId: 'op-th', parameterId: 'p-thresh', parameterName: 'Threshold', variableId: 'gv-dbl', conversionMode: 'Round',
    });

    $('[data-testid="param-gv-trigger-Threshold"]')!.click();
    await vi.waitFor(() => expect($('[data-testid="param-gv-create-bind-Threshold"]')).not.toBeNull());
    $('[data-testid="param-gv-create-bind-Threshold"]')!.click();
    await flushPromises();
    expect(wrapper.emitted('create-bind-global-variable')?.[0]?.[0]).toMatchObject({
      nodeId: 'op-th', parameterName: 'Threshold', parameterValue: 120,
    });
    wrapper.unmount();
  });

  it('supports adding target binding, reordering, issue filter, cleanup invalid bindings, and displaying operator refs in dialog', async () => {
    const wrapper = mount(GlobalVariableDialog, {
      attachTo: document.body,
      props: {
        open: true, flow: FLOW_WITH_REFS, initialVariableId: 'gv-2',
        schema: {
          schemaVersion: '1.0',
          variables: [
            { id: 'gv-1', name: 'first_var', displayName: '第一变量', valueType: 'Double', initialValue: 1.5, order: 0 },
            { id: 'gv-2', name: 'threshold_val', displayName: '阈值变量', valueType: 'Int64', initialValue: '100', order: 1 },
          ],
          sourceBindings: [{ id: 'sb-bad', variableId: 'gv-2', operatorId: 'deleted-op', outputPortId: 'missing' }],
          targetBindings: [],
        },
      },
    });
    await nextTick();

    expect($('[data-testid="gvar-operator-refs"]')?.textContent).toContain('读取阈值');
    expect($('[data-testid="gvar-operator-refs"]')?.textContent).toContain('ForEach 子图');

    $('[data-testid="gvar-filter-issues"]')!.click();
    await nextTick();
    expect($('[data-testid="gvar-item-gv-1"]')).toBeNull();
    expect($('[data-testid="gvar-item-gv-2"]')).not.toBeNull();

    $('[data-testid="gvar-cleanup-invalid-btn"]')!.click();
    await nextTick();
    $('[data-testid="gvar-filter-all"]')!.click();
    await nextTick();

    $('[data-testid="gvar-add-target-picker"]')!.click();
    await vi.waitFor(() => expect($('[data-testid="gvar-target-opt-op-th::p-thresh"]')).not.toBeNull());
    $('[data-testid="gvar-target-opt-op-th::p-thresh"]')!.click();
    await flushPromises();
    $('[data-testid="gvar-move-up-gv-2"]')!.click();
    await nextTick();
    $('[data-testid="gvar-apply-btn"]')!.click();
    await nextTick();

    const applied = wrapper.emitted('apply')?.[0]?.[0] as ProjectGlobalVariableSchema;
    expect(applied.variables.map((v) => v.id)).toEqual(['gv-2', 'gv-1']);
    expect(applied.sourceBindings).toEqual([]);
    expect(applied.targetBindings).toEqual([
      expect.objectContaining({ variableId: 'gv-2', operatorId: 'op-th', parameterId: 'p-thresh', conversionMode: 'Exact' }),
    ]);
    wrapper.unmount();
  });

  it('filters runtime drawer rows, gates Save button on dirty state, and displays initial value comparison', async () => {
    const wrapper = mount(RuntimeVariablesDrawer, {
      attachTo: document.body,
      props: {
        open: true, canEdit: true,
        projectSchema: {
          schemaVersion: '1.0',
          variables: [
            { id: 'v1', name: 'defect_count', displayName: '缺陷计数', valueType: 'Int64', initialValue: '0' },
            { id: 'v2', name: 'enable_alarm', displayName: '报警开关', valueType: 'Boolean', initialValue: false },
          ],
          sourceBindings: [], targetBindings: [],
        },
        variables: [
          { variableId: 'v1', name: 'defect_count', displayName: '缺陷计数', valueType: 'Int64', value: '5', version: 2, manualWriteAllowed: true, includeInResultMetadata: false, updatedBy: 'Operator', updatedAtUtc: null, runId: null, operatorId: null },
          { variableId: 'v2', name: 'enable_alarm', displayName: '报警开关', valueType: 'Boolean', value: false, version: 1, manualWriteAllowed: true, includeInResultMetadata: false, updatedBy: 'Initial', updatedAtUtc: null, runId: null, operatorId: null },
        ],
        onRefresh: vi.fn(async () => {}), onUpdateValue: vi.fn(async () => {}),
        onResetVariable: vi.fn(async () => {}), onResetAll: vi.fn(async () => {}),
      },
    });
    await nextTick();

    expect($<HTMLButtonElement>('[data-testid="runtime-var-save-v1"]')!.disabled).toBe(true);
    expect($('[data-testid="runtime-var-row-v1"]')?.textContent).toContain('初值：0');

    const input = $<HTMLInputElement>('[data-testid="runtime-var-input-v1"]')!;
    input.value = '8';
    input.dispatchEvent(new Event('input', { bubbles: true }));
    await nextTick();
    expect($('[data-testid="runtime-var-dirty-v1"]')).not.toBeNull();
    expect($<HTMLButtonElement>('[data-testid="runtime-var-save-v1"]')!.disabled).toBe(false);

    const search = $<HTMLInputElement>('[data-testid="runtime-vars-search-input"]')!;
    search.value = 'alarm';
    search.dispatchEvent(new Event('input', { bubbles: true }));
    await nextTick();
    expect($('[data-testid="runtime-var-row-v1"]')).toBeNull();
    expect($('[data-testid="runtime-var-row-v2"]')).not.toBeNull();
    wrapper.unmount();
  });
});
