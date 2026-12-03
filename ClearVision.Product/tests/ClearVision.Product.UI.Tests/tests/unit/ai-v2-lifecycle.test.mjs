import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import test from 'node:test';
import { runInNewContext } from 'node:vm';

const source = new URL('../../../../src/ClearVision.Product.Desktop/wwwroot/src/', import.meta.url);
globalThis.window = {
  location: { protocol: 'http:', hostname: 'localhost', port: '5000' },
  localStorage: { getItem: () => null, setItem() {} }
};
const { AiV2Panel } = await import(new URL('features/ai-v2/aiV2Panel.js', source));
const { AuthImageCache } = await import(new URL('features/ai-v2/aiV2Api.js', source));
const { default: httpClient } = await import(new URL('core/messaging/httpClient.js', source));

function deferred() {
  let resolve;
  let reject;
  const promise = new Promise((accept, fail) => {
    resolve = accept;
    reject = fail;
  });
  return { promise, resolve, reject };
}

function panelForProject() {
  let project = { id: 'A' };
  const toasts = [];
  const panel = Object.assign(Object.create(AiV2Panel.prototype), {
    options: { getCurrentProject: () => project, showToast: message => toasts.push(message) },
    boundProjectId: project.id,
    sessionGeneration: 0,
    imageSelection: 0,
    turns: [],
    els: {},
    lightboxState: {},
    imageCache: new AuthImageCache(),
    _captureCanvasBaseline: () => ({ projectId: project.id }),
    _updateProjectContextBadge() {},
    _renderAttachmentBar() {},
    _renderMessagesEmpty() {}
  });
  return {
    panel,
    toasts,
    switchProject(id) {
      project = { id };
      panel._handleProjectChanged(project);
    }
  };
}

test('Agent shares a pending session and discards its result after switching projects', async (t) => {
  const { panel, switchProject } = panelForProject();
  const first = deferred();
  const second = deferred();
  const projects = [];
  t.mock.method(httpClient, 'post', (_path, { projectId }) => {
    projects.push(projectId);
    return projectId === 'A' ? first.promise : second.promise;
  });

  const beforeSwitch = [panel._ensureSession(), panel._ensureSession()];
  assert.deepEqual(projects, ['A']);
  switchProject('B');
  const current = panel._ensureSession();
  second.resolve({ sessionId: 'session-B' });
  assert.equal(await current, 'session-B');
  first.resolve({ sessionId: 'session-A' });
  assert.deepEqual(await Promise.all(beforeSwitch), [null, null]);
  assert.equal(panel.sessionId, 'session-B');
  assert.deepEqual(projects, ['A', 'B']);
});

function selectLocalImage(panel, filePath) {
  return panel._attachLocalFilePath(filePath, ++panel.imageSelection);
}

test('Agent retains the latest selection and drops attachments after switching projects', async (t) => {
  const { panel, switchProject, toasts } = panelForProject();
  panel.sessionId = 'session-A';
  const slow = deferred();
  const started = deferred();
  t.mock.method(httpClient, 'post', (_path, { filePath }) => {
    if (filePath === 'fast.png') return Promise.resolve({ imageId: 'fast', fileName: filePath });
    started.resolve();
    return slow.promise;
  });

  const oldSelection = selectLocalImage(panel, 'slow.png');
  await started.promise;
  await selectLocalImage(panel, 'fast.png');
  slow.resolve({ imageId: 'slow', fileName: 'slow.png' });
  await oldSelection;
  assert.equal(panel.activeImage.imageId, 'fast');
  assert.equal(toasts.length, 1);

  const registration = deferred();
  const registering = deferred();
  httpClient.post.mock.mockImplementation(() => {
    registering.resolve();
    return registration.promise;
  });
  const oldProjectImage = selectLocalImage(panel, 'project-A.png');
  await registering.promise;
  switchProject('B');
  registration.resolve({ imageId: 'old-project' });
  await oldProjectImage;
  assert.equal(panel.activeImage, null);
  assert.equal(toasts.length, 1);
});

test('clearing the image cache discards a late preview even when the same URL is reloaded', async (t) => {
  const stale = deferred();
  const fresh = deferred();
  const cache = new AuthImageCache();
  t.after(() => cache.dispose());
  t.mock.method(globalThis, 'fetch').mock.mockImplementationOnce(() => stale.promise);
  globalThis.fetch.mock.mockImplementationOnce(() => fresh.promise, 1);

  const url = 'http://localhost:5000/image.png';
  const staleLoad = cache.load(url);
  cache.revokeAll();
  const freshLoad = cache.load(url);
  stale.resolve(new Response(new Blob(['old'])));
  assert.equal(await staleLoad, '');
  fresh.resolve(new Response(new Blob(['new'])));
  assert.match(await freshLoad, /^blob:/);
  assert.equal(await cache.load(url), await freshLoad);
});

test('concurrent Agent opens share one panel and switching modes discards stale initialization', async () => {
  const v2 = deferred();
  const legacy = deferred();
  const registrations = [];
  let preferredMode = 'v2';
  let constructed = 0;
  class Panel {
    constructor() { constructed += 1; }
  }
  const app = readFileSync(new URL('app.js', source), 'utf8');
  const lifecycle = app.slice(app.indexOf('async function switchAiPanelMode'), app.indexOf("window.addEventListener('pagehide', clearAiPanel"));
  const { ensureAiPanel, switchAiPanelMode } = runInNewContext(`
    let aiPanel = null, aiPanelCreation = null, aiPanelGeneration = 0;
    ${lifecycle.replaceAll("import('./features/", "loadModule('./features/")}
    ({ ensureAiPanel, switchAiPanelMode });
  `, {
    loadModule: path => path.includes('/ai-v2/') ? v2.promise : legacy.promise,
    getPreferredAiPanelMode: () => preferredMode,
    setPreferredAiPanelMode: value => { preferredMode = value; },
    serviceRegistry: { get: () => ({}), register: (_key, panel) => registrations.push(panel), unregister() {} },
    document: { getElementById: () => null },
    mountLegacyReturnToV2Banner() {},
    debugLogger: { debug() {} },
    showToast() {}
  });

  const firstOpen = ensureAiPanel();
  assert.equal(ensureAiPanel(), firstOpen);
  const switchMode = switchAiPanelMode('legacy');
  const pendingLegacy = ensureAiPanel();
  legacy.resolve({ AiPanel: Panel });
  await switchMode;
  const current = await pendingLegacy;
  v2.resolve({ AiV2Panel: Panel });
  assert.equal(await firstOpen, null);
  assert.equal(await ensureAiPanel(), current);
  assert.deepEqual(registrations, [current]);
  assert.equal(constructed, 1);
});
