import { describe, it, expect, vi, beforeEach, afterEach } from 'vitest';
import { createPinia, setActivePinia } from 'pinia';
import { mount, flushPromises } from '@vue/test-utils';
import { nextTick } from 'vue';
import { syncApiSessionBinding } from '@/lib/apiClient';
import { convertTemplateToCanvasFlow, type FlowTemplateDto } from '@/lib/templateFlowConverter';
import TemplateLibraryDialog from '@/components/workspace/TemplateLibraryDialog.vue';
import ExportRuntimePackageDialog from '@/components/projects/ExportRuntimePackageDialog.vue';
import { useAuthStore } from '@/stores/auth';
import type { OperatorMetadata, ProjectFlowData } from '@/types/studio';

const jsonRes = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const byTestId = <T extends HTMLElement = HTMLElement>(id: string) => document.body.querySelector(`[data-testid="${id}"]`) as T | null;
const parseReq = (input: RequestInfo | URL, init?: RequestInit) => ({ url: String(input), method: init?.method ?? 'GET', body: init?.body ? (JSON.parse(String(init.body)) as Record<string, unknown>) : undefined });
async function setInput(id: string, value: string) {
  const el = byTestId<HTMLInputElement | HTMLSelectElement>(id)!;
  el.value = value;
  el.dispatchEvent(new Event('input', { bubbles: true }));
  await nextTick();
}
async function clickId(id: string, flush = false) { byTestId<HTMLElement>(id)!.click(); await (flush ? flushPromises() : nextTick()); }
async function submitForm(id: string) { byTestId<HTMLFormElement>(id)!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true })); await flushPromises(); }

const OP_METADATA: OperatorMetadata[] = [
  { type: 'ImageAcquisition', displayName: '图像采集', category: '采集', inputPorts: [], outputPorts: [{ name: 'Image', dataType: 'Image' }], parameters: [{ name: 'ExposureTime', dataType: 'int', defaultValue: 5000 }] },
  { type: 'DeepLearning', displayName: '深度学习检测', category: 'AI', inputPorts: [{ name: 'Image', dataType: 'Image', isRequired: true }], outputPorts: [{ name: 'Objects', dataType: 'DetectionList' }], parameters: [{ name: 'Confidence', dataType: 'double', defaultValue: 0.5 }, { name: 'EnableInternalNms', dataType: 'bool', defaultValue: false }] },
  { type: 'ResultOutput', displayName: '结果输出', category: '输出', inputPorts: [{ name: 'Result', dataType: 'Any' }], outputPorts: [], parameters: [] },
];

const SKELETON_TEMPLATE: FlowTemplateDto = {
  id: '11111111-1111-1111-1111-111111111111', name: '端子线序检测', description: '内置骨架模板',
  industry: '线束装配', tags: ['线序', 'YOLO'], scenarioKey: 'wire-sequence',
  flowJson: JSON.stringify({
    operators: [
      { tempId: 'op_1', operatorType: 'ImageAcquisition', displayName: '采集', parameters: { exposuretime: '8000', ExtraKey: 'v1' } },
      { tempId: 'op_2', operatorType: 'DeepLearning', displayName: 'AI检测', parameters: { Confidence: '0.25', EnableInternalNms: 'true' } },
      { tempId: 'op_3', operatorType: 'ResultOutput', displayName: '输出' },
    ],
    connections: [
      { sourceTempId: 'op_1', sourcePortName: 'image', targetTempId: 'op_2', targetPortName: 'IMAGE' },
      { sourceTempId: 'op_1', sourcePortName: 'Image', targetTempId: 'op_3', targetPortName: 'ExtraInput' },
      { sourceTempId: 'op_2', sourcePortName: 'Objects', targetTempId: 'op_3', targetPortName: 'Result' },
    ],
  }),
};

const CANVAS_FLOW: ProjectFlowData = {
  operators: [{ id: 'aaaa-1111', name: '自定义节点', type: 'Thresholding', x: 320, y: 240, isEnabled: true, inputPorts: [], outputPorts: [], parameters: [] }],
  connections: [],
  decisionConfiguration: { missingDecisionPolicy: 'Undetermined' },
};

const CUSTOM_TEMPLATE: FlowTemplateDto = {
  id: '22222222-2222-2222-2222-222222222222', name: '产线自定义模板',
  description: 'Canvas 直通模板', industry: '3C电子', tags: ['自定义'], flowJson: JSON.stringify(CANVAS_FLOW),
};

describe('M2C-A: 流程模板转换、单次建工程与工站运行包导出', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    window.sessionStorage.setItem('cv_auth_token', 'tok-admin');
    syncApiSessionBinding('tok-admin');
    (window as unknown as { __API_BASE_URL__?: string }).__API_BASE_URL__ = 'http://localhost:5000/api';
    const auth = useAuthStore();
    auth.token = 'tok-admin';
    auth.user = { username: 'admin', role: 'Admin', capabilities: ['project.edit', 'users.read'] };
  });

  afterEach(() => { vi.restoreAllMocks(); document.body.innerHTML = ''; });

  it('converts skeleton template with DAG layout/ports/typed params and passes through Canvas template', () => {
    let seq = 0;
    const flow = convertTemplateToCanvasFlow(SKELETON_TEMPLATE, OP_METADATA, () => `id-${++seq}`);
    expect(flow.operators).toHaveLength(3);
    expect(flow.connections).toHaveLength(3);

    const [op1, op2, op3] = flow.operators as Array<Record<string, unknown>>;
    expect([op1.x, op2.x, op3.x]).toEqual([140, 390, 640]);
    const p1 = op1.parameters as Array<Record<string, unknown>>;
    const p2 = op2.parameters as Array<Record<string, unknown>>;
    expect(p1.find((p) => p.name === 'ExposureTime')?.value).toBe(8000);
    expect(p1.find((p) => p.name === 'ExtraKey')?.value).toBe('v1');
    expect(p2.find((p) => p.name === 'Confidence')?.value).toBe(0.25);
    expect(p2.find((p) => p.name === 'EnableInternalNms')?.value).toBe(true);
    expect((op3.inputPorts as Array<Record<string, unknown>>).some((p) => p.name === 'ExtraInput')).toBe(true);
    expect(flow.decisionConfiguration).toBeNull();

    const remapped = convertTemplateToCanvasFlow(
      {
        operators: [{ tempId: 'op_1', operatorType: 'ImageAcquisition', displayName: '采集' }],
        connections: [],
        decisionConfiguration: {
          finalDecisionBinding: { sourceOperatorId: 'op_1', sourceOutputName: 'image', dataType: 'Boolean', rule: 'Boolean', trueMeansOk: true },
          missingDecisionPolicy: 'Invalid',
        },
      },
      OP_METADATA,
      () => `r-${++seq}`
    );
    const remappedOp = remapped.operators[0] as Record<string, unknown>;
    const remappedPort = (remappedOp.outputPorts as Array<Record<string, unknown>>)[0];
    expect(remapped.decisionConfiguration).toEqual({
      finalDecisionBinding: {
        sourceOperatorId: remappedOp.id, sourceOutputPortId: remappedPort.id, sourceOutputName: 'Image',
        dataType: 'Boolean', rule: 'Boolean', trueMeansOk: true,
      },
      missingDecisionPolicy: 'Invalid',
    });

    const passthrough = convertTemplateToCanvasFlow(CUSTOM_TEMPLATE, OP_METADATA);
    expect(passthrough).toEqual(CANVAS_FLOW);
    expect(passthrough.operators[0]).not.toBe(CANVAS_FLOW.operators[0]);
  });

  it('creates project from template via a single POST /api/projects with flow and zero PUT /flow', async () => {
    const requests: Array<{ method: string; url: string; body?: Record<string, unknown> }> = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const req = parseReq(input, init);
      requests.push(req);
      if (req.url.endsWith('/templates')) return jsonRes([SKELETON_TEMPLATE, CUSTOM_TEMPLATE]);
      if (req.url.endsWith('/operators/library')) return jsonRes(OP_METADATA);
      if (req.method === 'POST' && req.url.endsWith('/projects')) return jsonRes({ id: 'proj-new', name: req.body?.name, description: req.body?.description, flow: req.body?.flow, persistenceRevision: 1 }, 201);
      return jsonRes({}, 404);
    }));

    const wrapper = mount(TemplateLibraryDialog, { attachTo: document.body, props: { open: true, mode: 'create-project' } });
    await flushPromises();
    await setInput('template-project-name-input', '新工位线序工程');
    await setInput('template-project-desc-input', '一键创建');
    await submitForm('template-create-project-form');

    const postProjects = requests.filter((r) => r.method === 'POST' && r.url.endsWith('/projects'));
    expect(postProjects).toHaveLength(1);
    expect(postProjects[0]!.body?.name).toBe('新工位线序工程');
    expect((postProjects[0]!.body?.flow as ProjectFlowData)?.operators).toHaveLength(3);
    expect(requests.some((r) => r.method === 'PUT' && r.url.includes('/flow'))).toBe(false);
    expect(wrapper.emitted('created')?.[0]?.[0]).toMatchObject({ id: 'proj-new', name: '新工位线序工程' });
    wrapper.unmount();
  });

  it('applies, creates and updates templates in workspace mode', async () => {
    const mutations: Array<{ method: string; url: string; body?: Record<string, unknown> }> = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const req = parseReq(input, init);
      if (req.method === 'POST' || req.method === 'PUT') mutations.push(req);
      if (req.method === 'GET' && req.url.endsWith('/templates')) return jsonRes([SKELETON_TEMPLATE, CUSTOM_TEMPLATE]);
      if (req.method === 'POST' && req.url.endsWith('/templates')) return jsonRes({ ...CUSTOM_TEMPLATE, id: 'tpl-created', name: req.body?.name }, 201);
      if (req.method === 'PUT' && req.url.includes('/templates/')) return jsonRes({ ...CUSTOM_TEMPLATE, name: req.body?.name }, 200);
      return jsonRes([]);
    }));

    const wrapper = mount(TemplateLibraryDialog, { attachTo: document.body, props: { open: true, mode: 'workspace', operatorMetadata: OP_METADATA, currentFlowProvider: () => CANVAS_FLOW } });
    await flushPromises();
    await clickId('template-apply-btn', true);
    expect(wrapper.emitted('apply-flow')?.[0]?.[0]).toMatchObject({ template: { id: SKELETON_TEMPLATE.id } });

    await wrapper.setProps({ open: false });
    await wrapper.setProps({ open: true });
    await flushPromises();
    await clickId('template-tab-save');
    await setInput('template-save-name-input', '新保存模板');
    await setInput('template-save-tags-input', '视觉, 定位');
    await submitForm('template-save-form');

    await clickId('template-tab-save');
    await clickId('template-save-mode-update');
    await setInput('template-save-name-input', '已更新模板');
    await submitForm('template-save-form');

    expect(mutations[0]).toMatchObject({ method: 'POST', url: 'http://localhost:5000/api/templates', body: { name: '新保存模板', tags: ['视觉', '定位'], flowData: CANVAS_FLOW } });
    expect(mutations[1]).toMatchObject({ method: 'PUT', url: `http://localhost:5000/api/templates/${CUSTOM_TEMPLATE.id}`, body: { name: '已更新模板', flowData: CANVAS_FLOW } });
    wrapper.unmount();
  });

  it('exports runtime package with expectedPersistenceRevision without flow bypass, renders success report and 400 validation issues', async () => {
    let failValidation = false;
    const postedBodies: Record<string, unknown>[] = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const req = parseReq(input, init);
      if (req.method === 'GET' && req.url.endsWith('/projects/proj-1')) {
        return jsonRes({ id: 'proj-1', name: '产线工程', persistenceRevision: 4, stationUiProfile: { preset: 'Engineer', toolbar: { allowHardwareSettings: true } } });
      }
      postedBodies.push(req.body ?? {});
      if (failValidation) return jsonRes({ error: '运行包校验未通过', validation: { issues: [{ severity: 2, code: 'RP001', message: '缺少模型文件', relativePath: 'models/a.onnx' }] } }, 400);
      return jsonRes({ packageRootPath: 'D:\\Exports\\pkg-01', packageId: 'cvpkg-001', packageName: '产线工程', flowHash: 'sha256:abcd', registeredForStationDeployment: true, stationPackageId: 'cvpkg-001', readmePath: 'D:\\Exports\\pkg-01\\README.runtime.md', validationReport: { isValid: true, notes: ['OperatorCount=3'] } });
    }));

    const wrapper = mount(ExportRuntimePackageDialog, {
      attachTo: document.body,
      props: { open: true, projectId: 'proj-1', projectName: '产线工程', expectedPersistenceRevision: 4 },
    });
    await flushPromises();
    await setInput('runtime-target-root-input', 'D:\\Exports');
    await submitForm('export-runtime-package-form');

    expect(postedBodies[0]).toEqual({
      targetRootDirectory: 'D:\\Exports',
      expectedPersistenceRevision: 4,
      registerForStationDeployment: true,
      stationUiProfile: { preset: 'Engineer', toolbar: { allowHardwareSettings: true } },
    });
    expect(postedBodies[0]?.flow).toBeUndefined();
    expect(byTestId('runtime-export-root-path')?.textContent).toContain('D:\\Exports\\pkg-01');
    expect(byTestId('runtime-export-flow-hash')?.textContent).toContain('sha256:abcd');
    expect(byTestId('runtime-export-station-status')?.textContent).toContain('已注册到工站部署库');
    expect(byTestId('runtime-export-validation-report')?.textContent).toContain('OperatorCount=3');

    failValidation = true;
    await wrapper.setProps({ open: false });
    await wrapper.setProps({ open: true });
    await flushPromises();
    await submitForm('export-runtime-package-form');

    expect(postedBodies[1]).toEqual({
      expectedPersistenceRevision: 4,
      registerForStationDeployment: true,
      stationUiProfile: { preset: 'Engineer', toolbar: { allowHardwareSettings: true } },
    });
    expect(byTestId('runtime-export-validation-issues')?.textContent).toContain('[Error] RP001');
    expect(byTestId('runtime-export-validation-issues')?.textContent).toContain('models/a.onnx');
    wrapper.unmount();
  });

  it('exports runtime package with saved Station UI preset, card overrides and highlighted outputs', async () => {
    const postedBodies: Record<string, unknown>[] = [];
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const req = parseReq(input, init);
      if (req.method === 'GET' && req.url.endsWith('/projects/proj-1')) {
        return jsonRes({ id: 'proj-1', name: '产线工程', persistenceRevision: 2 });
      }
      postedBodies.push(req.body ?? {});
      return jsonRes({
        packageRootPath: 'D:\\Exports\\pkg-ui',
        packageId: 'cvpkg-ui',
        packageName: '产线工程',
        flowHash: 'sha256:ui',
        registeredForStationDeployment: true,
        stationPackageId: 'cvpkg-ui',
        stationUiPreset: 'Operator',
        validationReport: { isValid: true, notes: ['StationUiPreset=Operator'] },
      });
    }));

    const wrapper = mount(ExportRuntimePackageDialog, {
      attachTo: document.body,
      props: { open: true, projectId: 'proj-1', projectName: '产线工程', expectedPersistenceRevision: 2 },
    });
    await flushPromises();

    await clickId('station-ui-preset-operator');
    await clickId('station-ui-advanced-toggle');
    const logSelect = byTestId<HTMLSelectElement>('station-ui-card-runtimeLog')!;
    logSelect.value = 'Show';
    logSelect.dispatchEvent(new Event('change', { bubbles: true }));
    await nextTick();
    const hwSelect = byTestId<HTMLSelectElement>('station-ui-toolbar-allowHardwareSettings')!;
    hwSelect.value = 'allow';
    hwSelect.dispatchEvent(new Event('change', { bubbles: true }));
    await nextTick();
    await setInput('station-ui-highlighted-outputs-input', 'WidthMm, ');
    expect(byTestId<HTMLInputElement>('station-ui-highlighted-outputs-input')?.value).toBe('WidthMm, ');
    await setInput('station-ui-highlighted-outputs-input', 'WidthMm, Barcode');
    await submitForm('export-runtime-package-form');

    expect(postedBodies[0]).toEqual({
      expectedPersistenceRevision: 2,
      registerForStationDeployment: true,
      stationUiProfile: {
        preset: 'Operator',
        cards: { runtimeLog: 'Show' },
        toolbar: { allowHardwareSettings: true },
        highlightedOutputs: ['WidthMm', 'Barcode'],
      },
    });
    expect(byTestId('runtime-export-station-ui-preset')?.textContent).toContain('操作员');
    wrapper.unmount();
  });
});
