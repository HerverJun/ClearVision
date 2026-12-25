import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { mount, flushPromises } from '@vue/test-utils';
import { nextTick } from 'vue';
import { syncApiSessionBinding } from '@/lib/apiClient';
import FinalDecisionDialog from '@/components/workspace/FinalDecisionDialog.vue';
import {
  buildDecisionConfigurationDto, createBindingFromCandidate, extractDecisionOutputCandidates,
  getDecisionCandidateKey, normalizeDecisionConfiguration, type DecisionConfigurationDto,
} from '@/types/decision';
import type { OperatorMetadata, ProjectFlowData } from '@/types/studio';

const OP_JUDGE = '11111111-1111-1111-1111-111111111111';
const OP_BLOB = '22222222-2222-2222-2222-222222222222';
const OP_DISABLED = '33333333-3333-3333-3333-333333333333';
const PORT_IS_OK = 'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa';
const PORT_RESULT = 'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb';
const PORT_COUNT = 'cccccccc-cccc-cccc-cccc-cccccccccccc';

const jsonRes = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const byTestId = <T extends HTMLElement = HTMLElement>(id: string) =>
  document.body.querySelector(`[data-testid="${id}"]`) as T | null;

const createSampleFlow = (): ProjectFlowData => ({
  id: '99999999-9999-9999-9999-999999999999',
  name: 'MainFlow',
  operators: [
    {
      id: OP_JUDGE, name: '结果判定', type: 'ResultJudgment', isEnabled: true,
      outputPorts: [
        { id: PORT_IS_OK, name: 'IsOk', dataType: 'Boolean' },
        { id: PORT_RESULT, name: 'JudgmentResult', dataType: 'String' },
        { id: 'dddddddd-dddd-dddd-dddd-dddddddddddd', name: 'DebugImage', dataType: 'Image' },
      ],
    },
    { id: OP_BLOB, name: 'Blob 分析', type: 'BlobAnalysis', isEnabled: true, outputPorts: [] },
    {
      id: OP_DISABLED, name: '禁用节点', type: 'Comparator', isEnabled: false,
      outputPorts: [{ id: 'eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee', name: 'Result', dataType: 'Boolean' }],
    },
  ],
  connections: [],
});

const createOperatorMap = (): Map<string, OperatorMetadata> =>
  new Map([['BlobAnalysis', {
    type: 'BlobAnalysis', displayName: 'Blob 分析', category: '检测',
    outputPorts: [{ id: PORT_COUNT, name: 'BlobCount', dataType: 'Integer' }, { name: 'BlobImage', dataType: 'Image' }],
  }]]);

async function setControl(testId: string, value: string, event: 'change' | 'input' = 'change') {
  const el = byTestId<HTMLInputElement | HTMLSelectElement>(testId)!;
  el.value = value;
  el.dispatchEvent(new Event(event, { bubbles: true }));
  await nextTick();
}

describe('M2-A Slice 4: FinalDecisionDialog & decision configuration contracts', () => {
  beforeEach(() => {
    window.sessionStorage.setItem('cv_auth_token', 'tok-eng');
    syncApiSessionBinding('tok-eng');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
  });

  afterEach(() => {
    vi.restoreAllMocks();
    document.body.innerHTML = '';
  });

  it('extracts eligible scalar output candidates with operatorMap fallback and initializes default rules', () => {
    const candidates = extractDecisionOutputCandidates(createSampleFlow(), createOperatorMap());
    expect(candidates.map((c) => `${c.operatorName}.${c.outputName}:${c.dataType}->${c.rule}`)).toEqual([
      'Blob 分析.BlobCount:Integer->NumericComparison',
      '结果判定.IsOk:Boolean->Boolean',
      '结果判定.JudgmentResult:String->StringMap',
    ]);

    expect(createBindingFromCandidate(candidates[0])).toEqual({
      sourceOperatorId: OP_BLOB, sourceOutputPortId: PORT_COUNT, sourceOutputName: 'BlobCount',
      dataType: 'Integer', rule: 'NumericComparison', comparator: null, threshold: null,
    });
    expect(createBindingFromCandidate(candidates[1])).toEqual({
      sourceOperatorId: OP_JUDGE, sourceOutputPortId: PORT_IS_OK, sourceOutputName: 'IsOk',
      dataType: 'Boolean', rule: 'Boolean', trueMeansOk: true,
    });
    expect(createBindingFromCandidate(candidates[2])).toEqual({
      sourceOperatorId: OP_JUDGE, sourceOutputPortId: PORT_RESULT, sourceOutputName: 'JudgmentResult',
      dataType: 'String', rule: 'StringMap', okValue: null, ngValue: null,
    });
  });

  it('normalizes Boolean, StringMap, NumericComparison and missingDecisionPolicy without fake fields', () => {
    const boolCfg = normalizeDecisionConfiguration({
      FinalDecisionBinding: { SourceOperatorId: OP_JUDGE, SourceOutputPortId: PORT_IS_OK, SourceOutputName: 'IsOk', DataType: 'Boolean', Rule: 'Boolean', TrueMeansOk: false },
      MissingDecisionPolicy: 'NotApplicable',
      failMode: 'ShouldBeStripped',
    });
    expect(boolCfg).toEqual({
      finalDecisionBinding: { sourceOperatorId: OP_JUDGE, sourceOutputPortId: PORT_IS_OK, sourceOutputName: 'IsOk', dataType: 'Boolean', rule: 'Boolean', trueMeansOk: false },
      missingDecisionPolicy: 'NotApplicable',
    });
    expect('failMode' in boolCfg).toBe(false);

    expect(buildDecisionConfigurationDto(
      { sourceOperatorId: OP_JUDGE, sourceOutputPortId: PORT_RESULT, sourceOutputName: 'JudgmentResult', dataType: 'String', rule: 'StringMap', okValue: ' OK ', ngValue: ' NG ', threshold: 99 },
      'Invalid'
    )).toEqual({
      finalDecisionBinding: { sourceOperatorId: OP_JUDGE, sourceOutputPortId: PORT_RESULT, sourceOutputName: 'JudgmentResult', dataType: 'String', rule: 'StringMap', okValue: 'OK', ngValue: 'NG' },
      missingDecisionPolicy: 'Invalid',
    });

    expect(buildDecisionConfigurationDto(
      { sourceOperatorId: OP_BLOB, sourceOutputPortId: PORT_COUNT, sourceOutputName: 'BlobCount', dataType: 'Integer', rule: 'NumericComparison', comparator: 'GreaterThanOrEqual', threshold: 2, okValue: 'ignored' },
      'Undetermined'
    )).toEqual({
      finalDecisionBinding: { sourceOperatorId: OP_BLOB, sourceOutputPortId: PORT_COUNT, sourceOutputName: 'BlobCount', dataType: 'Integer', rule: 'NumericComparison', comparator: 'GreaterThanOrEqual', threshold: 2 },
      missingDecisionPolicy: 'Undetermined',
    });
  });

  it('prefetches eligibleOutputs on open, locks rule to contract, blocks apply on error, and keeps policy on clear', async () => {
    const postedBodies: Array<{ decisionConfiguration: DecisionConfigurationDto | null }> = [];
    vi.stubGlobal('fetch', vi.fn(async (_input: RequestInfo | URL, init?: RequestInit) => {
      const body = JSON.parse(String(init?.body)) as { decisionConfiguration: DecisionConfigurationDto | null };
      postedBodies.push(body);
      const b = body.decisionConfiguration?.finalDecisionBinding;
      const eligibleOutputs = [
        { operatorId: OP_BLOB, operatorName: 'Blob 分析', outputPortId: PORT_COUNT, outputName: 'BlobCount', dataType: 'Integer', rule: 'NumericComparison' },
        { operatorId: OP_JUDGE, operatorName: '结果判定', outputPortId: PORT_IS_OK, outputName: 'IsOk', dataType: 'Boolean', rule: 'Boolean', defaultTrueMeansOk: false },
      ];
      if (b?.rule === 'NumericComparison' && (!b.comparator || b.threshold === null || b.threshold === undefined)) {
        return jsonRes({ isValid: false, issues: [{ code: 'DECISION_NUMERIC_COMPARISON_REQUIRED', message: 'Comparator and threshold required.' }], eligibleOutputs });
      }
      return jsonRes({ isValid: true, issues: [], eligibleOutputs });
    }));

    const wrapper = mount(FinalDecisionDialog, {
      attachTo: document.body,
      props: { open: true, projectId: 'proj-1', decisionConfiguration: null, flow: createSampleFlow(), operatorMap: createOperatorMap() },
    });
    await flushPromises();
    expect(postedBodies).toHaveLength(1);
    expect(byTestId('decision-validation-status')).toBeNull();
    const optionTexts = Array.from(byTestId<HTMLSelectElement>('decision-source-select')!.options).map((o) => o.textContent?.trim());
    expect(optionTexts.some((t) => t?.includes('JudgmentResult'))).toBe(false);

    await setControl('decision-source-select', getDecisionCandidateKey(OP_JUDGE, PORT_IS_OK, 'IsOk'));
    expect(byTestId<HTMLSelectElement>('decision-boolean-select')!.value).toBe('false');
    expect(byTestId<HTMLSelectElement>('decision-rule-select')!.disabled).toBe(true);

    await setControl('decision-source-select', getDecisionCandidateKey(OP_BLOB, PORT_COUNT, 'BlobCount'));
    await setControl('decision-missing-policy-select', 'Invalid');
    byTestId<HTMLButtonElement>('decision-apply-btn')!.click();
    await flushPromises();
    expect(wrapper.emitted('apply')).toBeUndefined();
    expect(byTestId('decision-validation-error')?.textContent).toContain('DECISION_NUMERIC_COMPARISON_REQUIRED');

    await setControl('decision-comparator-select', 'GreaterThanOrEqual');
    await setControl('decision-threshold-input', '3', 'input');
    byTestId<HTMLButtonElement>('decision-apply-btn')!.click();
    await flushPromises();
    expect(wrapper.emitted('apply')?.[0]).toEqual([{
      finalDecisionBinding: { sourceOperatorId: OP_BLOB, sourceOutputPortId: PORT_COUNT, sourceOutputName: 'BlobCount', dataType: 'Integer', rule: 'NumericComparison', comparator: 'GreaterThanOrEqual', threshold: 3 },
      missingDecisionPolicy: 'Invalid',
    }]);
    expect(wrapper.emitted('update:open')?.at(-1)).toEqual([false]);

    await wrapper.setProps({ open: false });
    await wrapper.setProps({
      open: true,
      decisionConfiguration: { finalDecisionBinding: { sourceOperatorId: OP_JUDGE, sourceOutputPortId: '99999999-aaaa-aaaa-aaaa-aaaaaaaaaaaa', sourceOutputName: 'IsOk', dataType: 'Boolean', rule: 'Boolean', trueMeansOk: true }, missingDecisionPolicy: 'NotApplicable' },
    });
    await flushPromises();
    expect(byTestId('decision-orphaned-notice')).not.toBeNull();
    expect(byTestId<HTMLSelectElement>('decision-source-select')!.value).toBe('');
    await setControl('decision-source-select', getDecisionCandidateKey(OP_JUDGE, PORT_IS_OK, 'IsOk'));
    expect(byTestId('decision-orphaned-notice')).toBeNull();
    byTestId<HTMLButtonElement>('decision-clear-btn')!.click();
    await nextTick();
    byTestId<HTMLButtonElement>('decision-apply-btn')!.click();
    await flushPromises();
    expect(wrapper.emitted('apply')?.[1]).toEqual([{ finalDecisionBinding: null, missingDecisionPolicy: 'NotApplicable' }]);
    wrapper.unmount();
  });

  it('disables editing controls and apply button in readOnly mode', async () => {
    vi.stubGlobal('fetch', vi.fn(async () => jsonRes({ isValid: true, issues: [], eligibleOutputs: null })));
    const wrapper = mount(FinalDecisionDialog, {
      attachTo: document.body,
      props: {
        open: true, projectId: 'proj-ro', readOnly: true, flow: createSampleFlow(), operatorMap: createOperatorMap(),
        decisionConfiguration: { finalDecisionBinding: { sourceOperatorId: OP_JUDGE, sourceOutputPortId: PORT_RESULT, sourceOutputName: 'JudgmentResult', dataType: 'String', rule: 'StringMap', okValue: 'OK', ngValue: 'NG' }, missingDecisionPolicy: 'Undetermined' },
      },
    });
    await flushPromises();
    expect(byTestId('decision-readonly-badge')).not.toBeNull();
    for (const id of ['decision-source-select', 'decision-rule-select', 'decision-ok-value-input', 'decision-missing-policy-select', 'decision-clear-btn', 'decision-apply-btn']) {
      expect((byTestId<HTMLButtonElement>(id))!.disabled).toBe(true);
    }
    wrapper.unmount();
  });
});
