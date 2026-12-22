import { afterEach, describe, expect, it, vi } from 'vitest';
import { flushPromises, mount } from '@vue/test-utils';
import { nextTick } from 'vue';
import GlobalVariableDialog from '@/components/workspace/GlobalVariableDialog.vue';
import type { ProjectGlobalVariableSchema } from '@/types/globalVariables';
import type { ProjectFlowData } from '@/types/studio';

const FLOW: ProjectFlowData = {
  operators: [
    {
      id: 'op-1', name: 'Blob检测', type: 'BlobAnalysis',
      outputPorts: [
        { id: 'port-img', name: 'Image', displayName: '结果图', dataType: 0 },
        { id: 'port-cnt', name: 'Count', displayName: '缺陷数', dataType: 1 },
        { id: 'port-score', name: 'Score', displayName: '置信度', dataType: 'Float' },
      ],
      parameters: [{ id: 'param-th', name: 'Threshold', displayName: '阈值', dataType: 'int' }],
    },
    {
      id: 'op-2', name: '文本拼接', type: 'StringFormat',
      outputPorts: [{ id: 'port-msg', name: 'Text', displayName: '报文', dataType: 'String' }],
      parameters: [{ id: 'param-label', name: 'Label', displayName: '标签', dataType: 'string' }],
    },
  ],
  connections: [],
};

const $ = <T extends Element = HTMLElement>(sel: string) => document.body.querySelector<T>(sel);

async function setInput(sel: string, value: string): Promise<void> {
  const el = $<HTMLInputElement | HTMLTextAreaElement>(sel)!;
  el.value = value;
  el.dispatchEvent(new Event('input', { bubbles: true }));
  await nextTick();
}

async function click(sel: string): Promise<void> {
  $<HTMLElement>(sel)!.click();
  await nextTick();
}

describe('M2-A global variable dialog & editor contracts', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('validates empty/duplicate names & invalid initial values via globalVariableStore and emits normalized schema with zero HTTP calls', async () => {
    const fetchSpy = vi.fn();
    vi.stubGlobal('fetch', fetchSpy);

    const wrapper = mount(GlobalVariableDialog, {
      attachTo: document.body,
      props: {
        open: true,
        flow: FLOW,
        schema: {
          SchemaVersion: '1.0',
          Variables: [{ Id: 'gv-1', Name: 'defect.count', DisplayName: '缺陷数', ValueType: 'Int64', InitialValue: '5', Order: 0 }],
          SourceBindings: [],
          TargetBindings: [],
        },
      },
    });
    await nextTick();

    // Empty name blocked
    await click('[data-testid="gvar-add-btn"]');
    await click('[data-testid="gvar-apply-btn"]');
    expect($('[data-testid="gvar-summary-error"]')?.textContent).toContain('名称不能为空');
    expect(wrapper.emitted('apply')).toBeUndefined();

    // Case-insensitive duplicate name blocked
    await setInput('[data-testid="gvar-input-name"]', 'DEFECT.COUNT');
    await click('[data-testid="gvar-apply-btn"]');
    expect($('[data-testid="gvar-error-name"]')?.textContent).toContain('名称已存在');
    expect(wrapper.emitted('apply')).toBeUndefined();

    // Invalid Int64 initial value blocked
    await setInput('[data-testid="gvar-input-name"]', 'batch.limit');
    await click('[data-testid="gvar-type-Int64"]');
    await setInput('[data-testid="gvar-input-initial"]', 'abc');
    await click('[data-testid="gvar-apply-btn"]');
    expect($('[data-testid="gvar-error-initialValue"]')?.textContent).toContain('整数');
    expect(wrapper.emitted('apply')).toBeUndefined();

    // Valid Int64 + compatible output port filtering (excludes Image/String)
    await setInput('[data-testid="gvar-input-initial"]', '42');
    await click('[data-testid="gvar-source-picker"]');
    await vi.waitFor(() => expect($('[data-testid="gvar-source-opt-op-1::port-cnt"]')).not.toBeNull());
    expect($('[data-testid="gvar-source-opt-op-1::port-score"]')).not.toBeNull();
    expect($('[data-testid="gvar-source-opt-op-1::port-img"]')).toBeNull();
    expect($('[data-testid="gvar-source-opt-op-2::port-msg"]')).toBeNull();

    // Int64 <- Float defaults to Round; switching back to Exact must be blocked to prevent backend GV017
    await click('[data-testid="gvar-source-opt-op-1::port-score"]');
    await flushPromises();
    await click('[data-testid="gvar-source-conversion-Exact"]');
    await click('[data-testid="gvar-apply-btn"]');
    expect($('[data-testid="gvar-error-sourceBinding"]')?.textContent).toContain('Exact');
    expect(wrapper.emitted('apply')).toBeUndefined();

    await click('[data-testid="gvar-source-conversion-Round"]');
    await click('[data-testid="gvar-advanced-toggle"]');
    await vi.waitFor(() => expect($('[data-testid="gvar-check-metadata"]')).not.toBeNull());
    await click('[data-testid="gvar-check-metadata"]');
    await click('[data-testid="gvar-apply-btn"]');

    const applied = wrapper.emitted('apply')?.[0]?.[0] as ProjectGlobalVariableSchema | undefined;
    expect(applied?.schemaVersion).toBe('1.0');
    expect(applied?.variables).toHaveLength(2);
    const created = applied!.variables.find((v) => v.name === 'batch.limit')!;
    expect(created).toMatchObject({ valueType: 'Int64', initialValue: '42', includeInResultMetadata: true });
    expect(applied!.sourceBindings).toEqual([
      expect.objectContaining({ variableId: created.id, operatorId: 'op-1', outputPortId: 'port-score', conversionMode: 'Round' }),
    ]);
    expect(wrapper.emitted('update:open')?.at(-1)).toEqual([false]);
    expect(fetchSpy).not.toHaveBeenCalled();
    wrapper.unmount();
  });

  it('cascades sourceBindings/targetBindings cleanup on delete, blocks conflicting targets, and supports search & unbind', async () => {
    const wrapper = mount(GlobalVariableDialog, {
      attachTo: document.body,
      props: {
        open: true,
        flow: FLOW,
        schema: {
          schemaVersion: '1.0',
          variables: [
            { id: 'gv-a', name: 'var_a', valueType: 'Int64', initialValue: 1, order: 0 },
            { id: 'gv-b', name: 'var_b', valueType: 'Int64', initialValue: 2, order: 1 },
          ],
          sourceBindings: [
            { id: 'sb-a', variableId: 'gv-a', operatorId: 'op-1', outputPortId: 'port-cnt', operatorName: 'Blob检测', outputPortName: '缺陷数' },
          ],
          targetBindings: [
            { id: 'tb-a', variableId: 'gv-a', operatorId: 'op-1', parameterId: 'param-th', operatorName: 'Blob检测', parameterName: 'Threshold' },
            { id: 'tb-b', variableId: 'gv-b', operatorId: 'op-1', parameterId: 'param-th', operatorName: 'Blob检测', parameterName: 'Threshold' },
          ],
        },
      },
    });
    await nextTick();

    // Duplicate target binding on same operator parameter blocked
    await click('[data-testid="gvar-apply-btn"]');
    expect($('[data-testid="gvar-summary-error"]')?.textContent).toContain('冲突');
    expect(wrapper.emitted('apply')).toBeUndefined();

    // Search filters list
    await setInput('[data-testid="gvar-search-input"]', 'var_b');
    expect($('[data-testid="gvar-item-gv-a"]')).toBeNull();
    expect($('[data-testid="gvar-item-gv-b"]')).not.toBeNull();
    await setInput('[data-testid="gvar-search-input"]', '');

    // Delete gv-a cascades sb-a & tb-a; unbind remaining tb-b on gv-b
    await click('[data-testid="gvar-delete-btn-gv-a"]');
    await click('[data-testid="gvar-unbind-target-tb-b"]');
    await click('[data-testid="gvar-apply-btn"]');

    const applied = wrapper.emitted('apply')?.[0]?.[0] as ProjectGlobalVariableSchema;
    expect(applied.variables.map((v) => v.id)).toEqual(['gv-b']);
    expect(applied.sourceBindings).toEqual([]);
    expect(applied.targetBindings).toEqual([]);
    wrapper.unmount();
  });

  it('disables all editing inputs and hides apply button in readOnly mode', async () => {
    const wrapper = mount(GlobalVariableDialog, {
      attachTo: document.body,
      props: {
        open: true,
        readOnly: true,
        flow: FLOW,
        schema: {
          schemaVersion: '1.0',
          variables: [{ id: 'gv-ro', name: 'ro_flag', valueType: 'Boolean', initialValue: true }],
          sourceBindings: [],
          targetBindings: [{ id: 'tb-ro', variableId: 'gv-ro', operatorId: 'op-2', parameterId: 'param-label', operatorName: '文本拼接', parameterName: 'Label' }],
        },
      },
    });
    await nextTick();

    expect($('[data-testid="gvar-readonly-badge"]')).not.toBeNull();
    expect($<HTMLButtonElement>('[data-testid="gvar-add-btn"]')!.disabled).toBe(true);
    expect($<HTMLInputElement>('[data-testid="gvar-input-name"]')!.disabled).toBe(true);
    expect($<HTMLButtonElement>('[data-testid="gvar-type-Boolean"]')!.disabled).toBe(true);
    expect($<HTMLButtonElement>('[data-testid="gvar-source-picker"]')!.disabled).toBe(true);
    expect($('[data-testid="gvar-add-target-picker"]')).toBeNull();
    expect($<HTMLButtonElement>('[data-testid="gvar-unbind-target-tb-ro"]')!.disabled).toBe(true);
    expect($('[data-testid="gvar-apply-btn"]')).toBeNull();
    wrapper.unmount();
  });
});
