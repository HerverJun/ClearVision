const { randomUUID } = require('node:crypto');
const { deepStrictEqual, ok } = require('node:assert/strict');
const { expect } = require('@playwright/test');

function fixture(catalog) {
  function node(type, x, y) {
    const meta = catalog.operators.find(o => o.id === type);
    const ports = (items, direction) => items.map(({ name, dataType, isRequired }) =>
      ({ id: randomUUID(), name, dataType, direction, isRequired }));
    return { id: randomUUID(), type, name: meta.displayName, x, y, isEnabled: true, parameters: [],
      inputPorts: ports(meta.inputPorts, 'Input'), outputPorts: ports(meta.outputPorts, 'Output') };
  }
  const dl = node('DeepLearning', 50, 180);
  const match = node('TemplateMatching', 440, 50);
  const calib = node('NPointCalibration', 440, 390);
  const result = node('ResultOutput', 850, 180);
  const isolated = node('ImageAcquisition', 50, 490);
  function wire(source, out, target, input) {
    return { id: randomUUID(), sourceOperatorId: source.id, targetOperatorId: target.id,
      sourcePortId: source.outputPorts.find(p => p.name === out).id,
      targetPortId: target.inputPorts.find(p => p.name === input).id };
  }
  return { name: '主流程', operators: [dl, match, calib, result, isolated], connections: [
    wire(dl, 'Image', match, 'Image'), wire(dl, 'Image', calib, 'Image'),
    wire(match, 'Image', result, 'Image'), wire(dl, 'TaskResolutionSource', result, 'Text'),
  ] };
}

function topology(flow) {
  return {
    nodes: flow.operators.map(o => [o.id, ...[...o.inputPorts, ...o.outputPorts]
      .map(p => p.id + '/' + p.name).sort()]).sort(),
    connections: flow.connections.map(c =>
      [c.sourceOperatorId, c.sourcePortId, c.targetOperatorId, c.targetPortId]).sort(),
  };
}

module.exports = async function verifyCanvas(page, api, token, catalog) {
  const flow = fixture(catalog);
  const created = await api('POST', '/projects', token, { name: '主线冒烟_画布', flow });
  ok(created.status === 201, 'create canvas project ' + created.status + ' ' + created.data?.title);
  const id = created.data.id;
  const open = async (projectId = id, count = 1) => {
    await page.getByTestId('open-project-' + projectId).click();
    await expect(page.locator('.cv-vf-node')).toHaveCount(5 * count);
    await expect(edges).toHaveCount(4 * count);
  };
  const projects = async () => {
    await page.locator('nav[aria-label="主导航"] button', { hasText: '工程' }).click();
    await page.waitForURL(/#\/projects$/);
  };
  const edges = page.locator('.cv-studio-edge-group');
  const button = name => page.getByTestId('canvas-btn-' + name);
  const nodes = page.locator('.vue-flow__node');
  const positions = () => nodes.evaluateAll(items => items.map(n => n.style.transform));
  const [dl, match, calib] = flow.operators;
  const diagnostic = page.locator('[data-port-name="TaskResolutionSource"]');
  await projects();
  await open();
  await verifyWorkspaceFocusAndMinimap(page);
  await expect(diagnostic).toBeVisible();
  // Hover node emphasizes direct edges and dims unrelated edges; leaving restores normal state.
  await page.getByTestId('flow-node-' + dl.id).locator('header').hover();
  await expect(page.locator('.cv-studio-edge-group[data-edge-trace="direct"]')).toHaveCount(3);
  await expect(page.locator('.cv-studio-edge-group[data-edge-trace="dimmed"]')).toHaveCount(1);
  const hostBox = await page.getByTestId('flow-canvas-host').boundingBox();
  await page.mouse.move(hostBox.x + 12, hostBox.y + 12);
  await expect(page.locator('.cv-studio-edge-group[data-edge-trace="normal"]')).toHaveCount(4);
  console.log('hover edge trace passed');
  for (const op of [dl, match, calib]) {
    const handles = page.getByTestId('flow-node-' + op.id).locator('.vue-flow__handle.source');
    const compact = await handles.count();
    ok(compact > 0 && compact <= 4, op.type + ' compact outputs ' + compact);
    await page.getByTestId('node-ports-expand-' + op.id).click({ timeout: 5000 });
    await expect(handles).toHaveCount(op.outputPorts.length);
    await page.getByTestId('node-ports-collapse-top-' + op.id).click({ timeout: 5000 });
    await expect(handles).toHaveCount(compact);
    console.log(op.type, compact, '->', op.outputPorts.length, '->', compact);
  }
  const before = await positions();
  await button('auto-layout').click();
  await expect.poll(positions).not.toEqual(before);
  const arranged = await positions();
  await button('undo').click();
  await expect.poll(positions).toEqual(before);
  await button('redo').click();
  await expect.poll(positions).toEqual(arranged);
  async function checkSeparation() {
    const boxes = await nodes.evaluateAll(items => items.map(n => n.getBoundingClientRect().toJSON()));
    boxes.forEach((a, i) => boxes.slice(i + 1).forEach(b =>
      ok(a.right <= b.left || b.right <= a.left || a.bottom <= b.top || b.bottom <= a.top, 'layout overlap')));
  }
  await checkSeparation();
  console.log('layout undo/redo and separation passed');
  // Wait for the fit-view animation before reading screen coordinates.
  await page.getByTestId('flow-node-' + dl.id).locator('header').hover();
  const edgePointAt = fraction => edges.first().locator('path').first().evaluate((p, ratio) => {
    const { x, y } = p.getPointAtLength(p.getTotalLength() * ratio).matrixTransform(p.getScreenCTM());
    return { x, y };
  }, fraction);
  const point = await edgePointAt(0.5);
  await page.mouse.move(point.x, point.y);
  await page.getByRole('button', { name: '断开连线' }).click({ timeout: 5000 });
  await expect(edges).toHaveCount(3);
  await button('undo').click();
  await expect(edges).toHaveCount(4);
  const output = page.getByTestId('flow-node-' + flow.operators[4].id).locator('.source[data-port-name="Image"]');
  const input = page.getByTestId('flow-node-' + dl.id).locator('.target[data-port-name="Image"]');
  await output.hover();
  await page.mouse.down();
  try {
    await input.hover({ force: true });
    await expect(input).toHaveClass(/cv-vf-handle-compatible/);
  } finally {
    await page.mouse.up();
  }
  await expect(edges).toHaveCount(5);
  await button('undo').click();
  await expect(edges).toHaveCount(4);
  console.log('disconnect, drag connect, compatibility and undo passed');
  await page.getByTestId('flow-node-' + match.id).locator('header').click();
  await page.getByTestId('node-action-delete-' + match.id).click({ timeout: 5000 });
  await expect(nodes).toHaveCount(4);
  await expect(edges).toHaveCount(2);
  await button('undo').click();
  await expect(nodes).toHaveCount(5);
  await expect(edges).toHaveCount(4);
  console.log('toolbar delete and undo passed');
  // Select the edge away from its disconnect button, then duplicate by hover.
  const edgePoint = await edgePointAt(0.25);
  await page.mouse.click(edgePoint.x, edgePoint.y);
  await expect(page.locator('.vue-flow__edge.selected')).toHaveCount(1);
  await page.getByTestId('flow-node-' + match.id).locator('header').hover();
  await page.getByTestId('node-action-duplicate-' + match.id).click({ timeout: 5000 });
  await expect(nodes).toHaveCount(6);
  await expect(page.locator('.vue-flow__edge.selected')).toHaveCount(0);
  await page.keyboard.press('Delete');
  await expect(nodes).toHaveCount(5);
  await expect(edges).toHaveCount(4);
  console.log('deleting duplicate preserves previously selected edge');
  await button('undo').click();
  await expect(nodes).toHaveCount(6);
  await button('undo').click();
  await expect(nodes).toHaveCount(5);
  await button('redo').click();
  await expect(nodes).toHaveCount(6);
  await button('redo').click();
  await expect(nodes).toHaveCount(5);
  await expect(edges).toHaveCount(4);
  const saved = page.waitForResponse(r => r.url().endsWith('/projects/' + id + '/bundle') && r.request().method() === 'PUT');
  await page.keyboard.press('Control+s');
  ok((await saved).status() === 200, 'save canvas');
  await projects();
  await open();
  const persisted = await api('GET', '/projects/' + id, token);
  deepStrictEqual(topology(persisted.data.flow), topology(flow));
  await expect(diagnostic).toBeVisible();
  await verifyImageEditors(page, match, calib);
  await verifyFilteringDropAndDiagnostics(page, api, token, catalog);
  await projects();
  ok((await api('DELETE', '/projects/' + id, token)).status === 204);
  console.log('CANVAS_ROUNDTRIP_PASS 5 nodes, 4 connections, all port IDs preserved');
  // Start with overlapping copies to exercise Dagre across disconnected components.
  for (const count of (process.env.CV_CANVAS_STRESS ? [20, 60, 100] : [10])) {
    await checkLargeLayout(count);
  }

  async function checkLargeLayout(count) {
    const groups = Array.from({ length: count }, () => fixture(catalog));
    const large = await api('POST', '/projects', token, {
      name: '主线冒烟_批量布局' + count,
      flow: { name: '主流程', operators: groups.flatMap(g => g.operators), connections: groups.flatMap(g => g.connections) },
    });
    ok(large.status === 201, 'create large canvas ' + large.status);
    await page.reload({ waitUntil: 'domcontentloaded' });
    await open(large.data.id, groups.length);
    const start = Date.now();
    await button('auto-layout').click();
    await expect.poll(async () => new Set(await positions()).size).toBe(count * 5);
    await checkSeparation();
    console.log(count * 5, 'nodes, layout + UI check (ms)', Date.now() - start);
    await button('undo').click();
    await expect.poll(async () => new Set(await positions()).size).toBe(5);
    const restored = page.waitForResponse(r => r.url().endsWith('/projects/' + large.data.id + '/bundle') && r.request().method() === 'PUT');
    await page.keyboard.press('Control+s');
    ok((await restored).status() === 200, 'save restored large canvas');
    await projects();
    ok((await api('DELETE', '/projects/' + large.data.id, token)).status === 204);
  }
};

async function verifyImageEditors(page, match, calib) {
  const get = id => page.getByTestId(id);
  const png = await page.evaluate(() => {
    const canvas = document.createElement('canvas');
    canvas.width = 400;
    canvas.height = 300;
    const ctx = canvas.getContext('2d');
    ctx.fillStyle = 'white';
    ctx.fillRect(0, 0, 400, 300);
    ctx.fillStyle = 'black';
    ctx.fillRect(140, 110, 120, 80);
    return canvas.toDataURL().split(',')[1];
  });
  const upload = async op => {
    await get('flow-node-' + op.id).locator('header').click({ timeout: 5000 });
    await get('preview-file-input').setInputFiles({
      name: 'rectangle.png', mimeType: 'image/png', buffer: Buffer.from(png, 'base64'),
    }, { timeout: 5000 });
  };
  await upload(match);
  await get('btn-open-roi-modal').click({ timeout: 5000 });
  await expect(get('roi-modal-metrics')).toContainText('400×300');
  await get('roi-editor-modal').getByRole('button', { name: '1:1' }).click();
  await expect(get('roi-zoom-label')).toHaveText('100%');
  const box = await get('roi-editor-canvas').boundingBox();
  const cx = box.x + box.width / 2;
  const cy = box.y + box.height / 2;
  await page.mouse.move(cx - 60, cy - 40);
  await page.mouse.down();
  await page.mouse.move(cx + 60, cy + 40, { steps: 8 });
  await page.mouse.up();
  const metrics = await get('roi-modal-metrics').locator('strong').allTextContents();
  deepStrictEqual(metrics.map(Number), [140, 110, 120, 80]);
  console.log('ROI rectangle passed', metrics);
  await expect(get('btn-roi-modal-confirm')).toBeEnabled();
  await get('btn-roi-modal-cancel').click();
  await checkDialogCycles(page, 'ROI', 50, async () => {
    await get('btn-open-roi-modal').click();
    await expect(get('roi-modal-metrics')).toContainText('400×300');
    await get('btn-roi-modal-cancel').click();
    await expect(get('roi-editor-canvas')).toHaveCount(0);
  });
  await upload(calib);
  await get('btn-open-npoint-workbench').click({ timeout: 5000 });
  await expect(get('npoint-zoom-label')).toBeVisible();
  await get('btn-npoint-actual').click();
  await expect(get('npoint-zoom-label')).toHaveText('100%');
  await get('npoint-stage-canvas').click();
  for (const [axis, value] of [['X', 200], ['Y', 150]]) {
    const field = get('npoint-row-pixel' + axis + '-0');
    await expect(field).toBeVisible();
    const coordinate = Number(await field.inputValue());
    ok(Math.abs(coordinate - value) <= 1, 'calibration center ' + axis + ' = ' + coordinate);
  }
  await page.keyboard.press('Escape');
  await expect(get('npoint-workbench-modal')).toBeHidden();
  console.log('NPoint center pixel passed');
  await checkDialogCycles(page, 'NPoint', 10, async () => {
    await get('btn-open-npoint-workbench').click();
    await expect(get('npoint-zoom-label')).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(get('npoint-workbench-modal')).toBeHidden();
  });
}

async function verifyWorkspaceFocusAndMinimap(page) {
  const get = id => page.getByTestId(id);
  // Minimap is off by default and manually toggleable
  await expect(page.locator('.cv-vf-minimap')).toHaveCount(0);
  await get('canvas-btn-minimap').click();
  await expect(page.locator('.cv-vf-minimap')).toHaveCount(1);
  await get('canvas-btn-minimap').click();
  await expect(page.locator('.cv-vf-minimap')).toHaveCount(0);

  const widthOf = async id => Math.round((await get(id).boundingBox()).width);
  const leftInit = await widthOf('property-inspector-panel');
  const canvasInit = await widthOf('flow-canvas-host');
  const rightInit = await widthOf('node-preview-panel');

  // Dual panels -> focus mode -> restore both with preserved widths
  await get('btn-toggle-focus-mode').click();
  await expect(get('btn-toggle-focus-mode')).toHaveAttribute('aria-pressed', 'true');
  ok(await widthOf('flow-canvas-host') > canvasInit + 300, 'focus mode expands canvas');
  await get('btn-toggle-focus-mode').click();
  await expect(get('btn-toggle-focus-mode')).toHaveAttribute('aria-pressed', 'false');
  ok(Math.abs(await widthOf('property-inspector-panel') - leftInit) <= 3, 'dual restore left width');
  ok(Math.abs(await widthOf('node-preview-panel') - rightInit) <= 3, 'dual restore right width');

  // Single panel expanded (collapse right first) -> focus mode -> restore left only
  await get('btn-toggle-preview-panel').click();
  await expect(get('btn-toggle-preview-panel')).toHaveAttribute('aria-pressed', 'false');
  const leftSingle = await widthOf('property-inspector-panel');
  await get('btn-toggle-focus-mode').click();
  await expect(get('btn-toggle-focus-mode')).toHaveAttribute('aria-pressed', 'true');
  await expect(get('btn-toggle-inspector-panel')).toHaveAttribute('aria-pressed', 'false');
  await get('btn-toggle-focus-mode').click();
  await expect(get('btn-toggle-focus-mode')).toHaveAttribute('aria-pressed', 'false');
  await expect(get('btn-toggle-inspector-panel')).toHaveAttribute('aria-pressed', 'true');
  await expect(get('btn-toggle-preview-panel')).toHaveAttribute('aria-pressed', 'false');
  ok(Math.abs(await widthOf('property-inspector-panel') - leftSingle) <= 3, 'single restore left width');

  // Keyboard focus: Tab moves focus without toggling focus mode; Enter toggles it cleanly
  await get('btn-toggle-inspector-panel').focus();
  await page.keyboard.press('Tab');
  const focusedId = await page.evaluate(() => document.activeElement?.getAttribute('data-testid'));
  ok(focusedId === 'btn-toggle-focus-mode', 'Tab reaches focus button, got ' + focusedId);
  await expect(get('btn-toggle-focus-mode')).toHaveAttribute('aria-pressed', 'false');
  await page.keyboard.press('Enter');
  await expect(get('btn-toggle-focus-mode')).toHaveAttribute('aria-pressed', 'true');
  await page.keyboard.press('Enter');
  await expect(get('btn-toggle-focus-mode')).toHaveAttribute('aria-pressed', 'false');

  // Re-expand right panel for downstream checks
  await get('btn-toggle-preview-panel').click();
  await expect(get('btn-toggle-preview-panel')).toHaveAttribute('aria-pressed', 'true');
  console.log('focus mode (dual/single), keyboard Tab/Enter and minimap toggle passed');
}

async function verifyFilteringDropAndDiagnostics(page, api, token, catalog) {
  const get = id => page.getByTestId(id);
  const resMeta = catalog.operators.find(o => o.id === 'ResultOutput');
  const ports = (items, direction) => items.map(({ name, dataType, isRequired }) =>
    ({ id: randomUUID(), name, dataType, direction, isRequired }));
  const resultNode = {
    id: randomUUID(), type: 'ResultOutput', name: resMeta.displayName, x: 420, y: 160, isEnabled: true,
    parameters: [], inputPorts: ports(resMeta.inputPorts, 'Input'), outputPorts: ports(resMeta.outputPorts, 'Output'),
  };
  const created = await api('POST', '/projects', token, {
    name: '主线冒烟_滤波与拖入',
    flow: { name: '主流程', operators: [resultNode], connections: [] },
  });
  ok(created.status === 201, 'create filtering project ' + created.status);
  const pid = created.data.id;
  try {
    await page.locator('nav[aria-label="主导航"] button', { hasText: '工程' }).click();
    await page.waitForURL(/#\/projects$/);
    await get('open-project-' + pid).click();
    await expect(page.locator('.cv-vf-node')).toHaveCount(1);

    // Drag Filtering from operator flyout onto canvas and check landing position near drop point
    await get('flow-node-' + resultNode.id).locator('header').hover();
    await get('rail-btn-search').click();
    await get('operator-search-input').fill('Filtering');
    const item = get('flyout-operator-Filtering');
    await expect(item).toBeVisible();
    const hostBox = await get('flow-canvas-host').boundingBox();
    const dropX = Math.round(hostBox.width * 0.72);
    const dropY = Math.round(hostBox.height * 0.28);
    await item.dragTo(get('flow-canvas-host'), { targetPosition: { x: dropX, y: dropY }, steps: 10 });
    await expect(page.locator('.cv-vf-node')).toHaveCount(2);
    const filterNode = page.locator('.cv-vf-node[data-operator-type="Filtering"]');
    await expect(filterNode).toBeVisible();
    const landed = await filterNode.boundingBox();
    const centerDx = Math.abs((landed.x + landed.width / 2) - (hostBox.x + dropX));
    const centerDy = Math.abs((landed.y + landed.height / 2) - (hostBox.y + dropY));
    ok(centerDx <= 32 && centerDy <= 32, `drop landing offset too large: dx=${centerDx}, dy=${centerDy}`);
    console.log('drag-drop landing passed', { centerDx: Math.round(centerDx), centerDy: Math.round(centerDy) });
    await page.keyboard.press('Escape');

    // Filtering defaults to Image output only; connect FilterDiagnostics then collapse -> stays visible
    const filterId = (await filterNode.getAttribute('data-testid')).replace('flow-node-', '');
    const sourceHandles = filterNode.locator('.vue-flow__handle.source');
    await expect(sourceHandles).toHaveCount(1);
    await expect(filterNode.locator('.source[data-port-name="Image"]')).toBeVisible();
    await get('node-ports-expand-' + filterId).click();
    await expect(sourceHandles).toHaveCount(3);
    const diagOut = filterNode.locator('.source[data-port-name="FilterDiagnostics"]');
    const dataIn = get('flow-node-' + resultNode.id).locator('.target[data-port-name="Data"]');
    await diagOut.hover();
    await page.mouse.down();
    try {
      await dataIn.hover({ force: true });
    } finally {
      await page.mouse.up();
    }
    await expect(page.locator('.cv-studio-edge-group')).toHaveCount(1);
    await get('node-ports-collapse-top-' + filterId).click();
    await expect(sourceHandles).toHaveCount(2);
    await expect(diagOut).toBeVisible();

    // Save, leave and reopen -> connected diagnostic port remains persisted and visible
    const saved = page.waitForResponse(r => r.url().endsWith('/projects/' + pid + '/bundle') && r.request().method() === 'PUT');
    await page.keyboard.press('Control+s');
    ok((await saved).status() === 200, 'save filtering project');
    await page.locator('nav[aria-label="主导航"] button', { hasText: '工程' }).click();
    await page.waitForURL(/#\/projects$/);
    await get('open-project-' + pid).click();
    await expect(page.locator('.cv-vf-node')).toHaveCount(2);
    await expect(page.locator('.cv-studio-edge-group')).toHaveCount(1);
    await expect(page.locator('.cv-vf-node[data-operator-type="Filtering"] .source[data-port-name="FilterDiagnostics"]')).toBeVisible();
    console.log('filtering diagnostic connect + collapse + reopen passed');
  } finally {
    await page.locator('nav[aria-label="主导航"] button', { hasText: '工程' }).click().catch(() => {});
    await api('DELETE', '/projects/' + pid, token).catch(() => {});
  }
}

async function checkDialogCycles(page, name, count, cycle) {
  if (!process.env.CV_CANVAS_STRESS) return;
  const session = await page.context().newCDPSession(page);
  for (let i = 0; i <= count; i++) {
    if (i) await cycle();
    if (i % 10 === 0) {
      await session.send('HeapProfiler.collectGarbage');
      console.log(name, 'cycles', i, await session.send('Memory.getDOMCounters'),
        'heap bytes', (await session.send('Runtime.getHeapUsage')).usedSize);
    }
  }
  await session.detach();
}
