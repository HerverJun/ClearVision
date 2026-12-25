import { describe, expect, it } from 'vitest';
import { reactive } from 'vue';
import { flushPromises, mount } from '@vue/test-utils';
import AgentCommSimCard from '@/components/ai/AgentCommSimCard.vue';
import AgentMessageCard from '@/components/ai/AgentMessageCard.vue';
import { createAgentV2Turn } from '@/lib/agentV2Format';
import {
  appendTimelineEvent,
  formatCommunicationSimSummary,
  resolveTurnPresentation,
} from '@/lib/agentV2Timeline';
import type {
  AgentV2CommunicationSimulationRecord,
  AgentV2SandboxRunRecord,
  AgentV2SseEvent,
} from '@/types/agentV2';

const makeSim = (
  overrides: Partial<AgentV2CommunicationSimulationRecord> = {}
): AgentV2CommunicationSimulationRecord => ({
  nodeAlias: 'plc_write',
  nodeName: 'PLC写入结果',
  operatorType: 'ModbusCommunication',
  mode: 'DryRun',
  direction: 'Write',
  profileId: 'plc_main',
  protocol: 'ModbusTcp',
  target: '40001',
  operation: 'WriteSingleRegister',
  isSuccess: true,
  resolvedValue: '1',
  encodedPreview: '00 01 00 00 00 06 01 06 00 00 00 01',
  responsePreview: null,
  errorMessage: null,
  note: null,
  ...overrides,
});

const makeRun = (
  runIndex: number,
  communicationSimulations?: AgentV2CommunicationSimulationRecord[]
): AgentV2SandboxRunRecord => ({
  runIndex,
  isSuccess: true,
  executionTimeMs: 28,
  errorMessage: null,
  skippedSideEffectNodes: [],
  nodes: [{
    nodeAlias: 'blob',
    nodeName: 'Blob检测',
    operatorType: 'BlobAnalysis',
    isSuccess: true,
    executionTimeMs: 12,
    errorMessage: null,
    outputs: { BlobCount: 3 },
  }],
  images: [],
  ...(communicationSimulations !== undefined ? { communicationSimulations } : {}),
});

function emitEvent(turn: ReturnType<typeof createAgentV2Turn>, ev: AgentV2SseEvent): void {
  appendTimelineEvent(turn, ev, '10:30:00');
  if (ev.kind === 'sandbox_run_completed' && ev.run) turn.runs.push(ev.run);
  if (ev.kind === 'text_delta') turn.text += ev.message;
  if (ev.kind === 'done') {
    turn.status = 'done';
    turn.completionStatus = 'completed';
    turn.modelName = ev.data?.model ?? 'gpt-5';
  }
}

describe('Agent V2 sandbox communication simulation timeline & UI', () => {
  it('renders nothing when communicationSimulations is absent or empty (zero visual noise for pure vision tasks)', () => {
    const emptyCard = mount(AgentCommSimCard, { props: { records: [] } });
    expect(emptyCard.find('[data-testid="agent-comm-sim-card"]').exists()).toBe(false);
    emptyCard.unmount();

    const turn = createAgentV2Turn('assistant', { id: 'pure-vision' });
    emitEvent(turn, { kind: 'tool_call', message: 'run_flow_on_image(s1)', data: { tool: 'RunFlowOnImage', label: '沙盒试跑当前流程', detail: '样本 s1' } });
    emitEvent(turn, { kind: 'sandbox_run_completed', message: '试跑 #1', run: makeRun(1) });
    emitEvent(turn, { kind: 'text_delta', message: '纯视觉检测完成。' });
    emitEvent(turn, { kind: 'done', message: '完成', data: { sessionId: 's1', projectId: null, model: 'gpt-5', commitId: null, flow: null, parameterChanges: [], runCount: 1, assistantText: '纯视觉检测完成。' } });

    const pres = resolveTurnPresentation(turn);
    const runItem = pres.processItems[0];
    expect(runItem?.kind === 'sandbox_run' ? runItem.communicationSimulations : 'bad').toBeUndefined();

    const card = mount(AgentMessageCard, {
      props: { turn, canEditProject: true, canUndo: false, applying: false, undoing: false, streaming: false, hasActiveProject: true },
    });
    expect(card.find('[data-testid="agent-comm-sim-card"]').exists()).toBe(false);
    expect(card.find('[data-testid="agent-latest-comm-sim"]').exists()).toBe(false);
    expect(card.find('[data-testid="sandbox-run-detail"]').exists()).toBe(false);
    card.unmount();
  });

  it('attaches communicationSimulations and concise summary to timeline items (streaming & legacy fallback)', () => {
    expect(formatCommunicationSimSummary(undefined)).toBe('');
    expect(formatCommunicationSimSummary([makeSim(), makeSim({ nodeAlias: 'tcp_send' })])).toBe('含 2 条通讯预演');
    expect(formatCommunicationSimSummary([makeSim({ mode: 'VirtualLive' })])).toBe('含 1 条虚拟设备联调');
    expect(formatCommunicationSimSummary([makeSim(), makeSim({ mode: 'VirtualLive' })])).toBe('含 2 条通讯预演/联调');

    const turn = createAgentV2Turn('assistant', { id: 'tl-comm' });
    const sims = [
      makeSim(),
      makeSim({ nodeAlias: 'tcp_out', nodeName: 'TCP上报', protocol: 'TcpClient', profileId: 'mes_tcp', target: '127.0.0.1:9000', operation: 'SendAscii' }),
    ];
    emitEvent(turn, { kind: 'tool_call', message: 'run_flow_on_image(s1)', data: { tool: 'RunFlowOnImage', label: '沙盒试跑当前流程', detail: '' } });
    emitEvent(turn, { kind: 'sandbox_run_completed', message: '试跑 #1', run: makeRun(1, sims) });

    const runItem = turn.timeline?.[0];
    expect(runItem?.kind).toBe('sandbox_run');
    if (runItem?.kind === 'sandbox_run') {
      expect(runItem.detail).toBe('含 2 条通讯预演');
      expect(runItem.communicationSimulations).toHaveLength(2);
    }

    // Legacy fallback without turn.timeline
    const legacy = createAgentV2Turn('assistant', { id: 'legacy-comm', status: 'done', text: '完成', runs: [makeRun(1, [makeSim({ mode: 'VirtualLive' })])] });
    const legacyPres = resolveTurnPresentation(legacy);
    const legacyRun = legacyPres.processItems[0];
    expect(legacyRun?.kind === 'sandbox_run' ? legacyRun.detail : '').toBe('含 1 条虚拟设备联调');
    expect(legacyRun?.kind === 'sandbox_run' ? legacyRun.communicationSimulations?.length : 0).toBe(1);
  });

  it('renders all 4 simulation mode badges, endpoint/target info, monospace payload details, and Plan A collapse handoff', async () => {
    const records: AgentV2CommunicationSimulationRecord[] = [
      makeSim({ mode: 'DryRun', nodeName: 'PLC写入OK', protocol: 'ModbusTcp', profileId: 'plc_1', target: 'D100', operation: 'WriteInt16', resolvedValue: '1', encodedPreview: '01 06 00 64 00 01' }),
      makeSim({ mode: 'VirtualLive', nodeAlias: 'v_tcp', nodeName: '虚拟MES上报', protocol: 'TcpClient', profileId: 'virt_mes', target: '127.0.0.1:19001', operation: 'SendAndWait', resolvedValue: 'OK,3', responsePreview: 'ACK:OK' }),
      makeSim({ mode: 'SkippedBranch', nodeAlias: 'ng_alarm', nodeName: 'NG报警输出', protocol: 'ModbusTcp', profileId: 'plc_1', target: 'D200', operation: 'WriteCoil', resolvedValue: null, encodedPreview: null, note: '仅 NG 分支触发' }),
      makeSim({ mode: 'Blocked', nodeAlias: 'real_plc', nodeName: '产线主PLC', protocol: 'S7', profileId: 'prod_s7', target: 'DB1.DBW0', operation: 'WriteWord', isSuccess: false, resolvedValue: null, encodedPreview: null, errorMessage: '沙盒禁止直连真实设备' }),
    ];

    const turn = reactive(createAgentV2Turn('assistant', { id: 'comm-ui' }));
    emitEvent(turn, { kind: 'tool_call', message: 'run_flow_on_image(s1)', data: { tool: 'RunFlowOnImage', label: '沙盒试跑当前流程', detail: '' } });
    emitEvent(turn, { kind: 'sandbox_run_completed', message: '试跑 #1', run: makeRun(1, records) });
    emitEvent(turn, { kind: 'text_delta', message: '已完成通讯预演与虚拟设备联调。' });

    const wrapper = mount(AgentMessageCard, {
      props: { turn, canEditProject: true, canUndo: false, applying: false, undoing: false, streaming: true, hasActiveProject: true },
    });

    // Streaming: shown inside expanded timeline only, not duplicated on collapsed summary
    expect(wrapper.find('[data-testid="agent-latest-comm-sim"]').exists()).toBe(false);
    expect(wrapper.get('[data-testid="sandbox-run-detail"]').text()).toBe('含 4 条通讯预演/联调');
    expect(wrapper.get('[data-testid="agent-timeline-toggle"]').text()).toContain('含 4 条通讯预演/联调');

    const items = wrapper.findAll('[data-testid="comm-sim-item"]');
    expect(items).toHaveLength(4);
    expect(items.map((el) => el.get('[data-testid="comm-sim-mode-badge"]').text())).toEqual([
      '预演 · 未触真机',
      '虚拟设备实测',
      '未命中分支',
      '已拦截',
    ]);
    expect(items[0]!.text()).toContain('PLC写入OK');
    expect(items[0]!.text()).toContain('(ModbusTcp / plc_1)');
    expect(items[0]!.text()).toContain('D100 · WriteInt16');
    expect(items[0]!.get('[data-testid="comm-sim-payload"]').text()).toContain('值: 1');
    expect(items[0]!.get('[data-testid="comm-sim-payload"]').text()).toContain('报文: 01 06 00 64 00 01');
    expect(items[1]!.get('[data-testid="comm-sim-payload"]').text()).toContain('回包: ACK:OK');
    expect(items[2]!.get('[data-testid="comm-sim-payload"]').text()).toContain('备注: 仅 NG 分支触发');
    expect(items[3]!.get('[data-testid="comm-sim-payload"]').text()).toContain('错误: 沙盒禁止直连真实设备');

    // Done (Plan A auto-collapse): shows compact comm simulation card on the message card
    emitEvent(turn, { kind: 'done', message: '完成', data: { sessionId: 's1', projectId: null, model: 'gpt-5', commitId: null, flow: null, parameterChanges: [], runCount: 1, assistantText: turn.text } });
    await wrapper.setProps({ streaming: false });
    await flushPromises();

    expect(wrapper.get('[data-testid="agent-timeline-body"]').attributes('data-open')).toBe('false');
    expect(wrapper.find('[data-testid="agent-latest-comm-sim"]').exists()).toBe(true);
    expect(wrapper.get('[data-testid="agent-latest-comm-sim"]').text()).toContain('通讯预演 / 联调明细（#1）');
    expect(wrapper.get('[data-testid="agent-latest-comm-sim"]').findAll('[data-testid="comm-sim-item"]')).toHaveLength(4);
    wrapper.unmount();
  });
});
