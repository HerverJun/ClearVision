import test from 'node:test';
import assert from 'node:assert/strict';
import { createViewManager } from '../../../../src/ClearVision.Product.Desktop/wwwroot/src/core/app/viewManager.js';
import { StationMonitorView } from '../../../../src/ClearVision.Product.Desktop/wwwroot/src/features/stations/stationMonitorView.js';
import { installSettingsNormalizers } from '../../../../src/ClearVision.Product.Desktop/wwwroot/src/features/settings/settingsNormalizers.js';
import { installSystemTabs } from '../../../../src/ClearVision.Product.Desktop/wwwroot/src/features/settings/tabs/systemTabs.js';

function createContainer() {
  const values = new Set();
  return {
    classList: {
      add(value) {
        values.add(value);
      },
      remove(value) {
        values.delete(value);
      },
      contains(value) {
        return values.has(value);
      },
      toggle(value, enabled) {
        if (enabled) {
          values.add(value);
        } else {
          values.delete(value);
        }
      }
    },
    setAttribute() {},
    removeAttribute() {}
  };
}

function createDocumentRef() {
  const containers = new Map([
    ['flow-editor', createContainer()],
    ['image-viewer', createContainer()],
    ['inspection-view', createContainer()],
    ['results-view', createContainer()],
    ['stations-view', createContainer()],
    ['project-view', createContainer()],
    ['ai-view', createContainer()],
    ['settings-view', createContainer()],
    ['main-content', createContainer()]
  ]);

  return {
    getElementById(id) {
      return containers.get(id) || null;
    },
    querySelector() {
      return null;
    },
    querySelectorAll() {
      return [];
    }
  };
}

function createDeferred() {
  let resolve;
  let reject;
  const promise = new Promise((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

function decodeHtmlEntities(encoded) {
  return String(encoded)
    .replace(/&quot;/g, '"')
    .replace(/&#39;/g, "'")
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&amp;/g, '&');
}

function extractInputTagById(html, id) {
  const match = html.match(new RegExp(`<input\\b[^>]*id="${id}"[^>]*>`));
  return match ? match[0] : null;
}

test('switching quickly from stations back to flow prevents late station activation and background subscriptions', async () => {
  const stationLoad = createDeferred();
  let sseConnectCalls = 0;
  let timerStartCalls = 0;
  let renderCalls = 0;
  let loadInitialCalls = 0;

  const monitorView = Object.create(StationMonitorView.prototype);
  monitorView.isActive = false;
  monitorView.refreshTimer = null;
  monitorView.eventSource = null;
  monitorView.loadInitialData = async () => {
    loadInitialCalls += 1;
  };
  monitorView.connectSse = () => {
    sseConnectCalls += 1;
  };
  monitorView.startRefreshTimer = () => {
    timerStartCalls += 1;
  };
  monitorView.stopRefreshTimer = () => {
    monitorView.refreshTimer = null;
  };
  monitorView.render = () => {
    renderCalls += 1;
  };

  let registeredStationView = null;
  const manager = createViewManager({
    documentRef: createDocumentRef(),
    serviceRegistry: {
      get(key) {
        return key === 'stationMonitorView' ? registeredStationView : null;
      }
    },
    setCurrentView() {},
    getFlowCanvas: () => null,
    getPropertySidebarController: () => null,
    ensureStationMonitorView: async () => {
      const instance = await stationLoad.promise;
      registeredStationView = instance;
      return instance;
    }
  });

  // First enter stations while module loading is still pending, then immediately leave to flow.
  const firstStationsNav = manager.switchView('stations');
  const backToFlowNav = manager.switchView('flow');

  stationLoad.resolve(monitorView);
  await Promise.all([firstStationsNav, backToFlowNav]);

  assert.equal(monitorView.isActive, false);
  assert.equal(loadInitialCalls, 0);
  assert.equal(sseConnectCalls, 0);
  assert.equal(timerStartCalls, 0);
  assert.equal(renderCalls, 0);

  // Entering stations again later should activate cleanly exactly once.
  await manager.switchView('stations');

  assert.equal(monitorView.isActive, true);
  assert.equal(loadInitialCalls, 1);
  assert.equal(sseConnectCalls, 1);
  assert.equal(timerStartCalls, 1);
  assert.equal(renderCalls, 1);

  // Leaving stations afterwards deactivates cleanly.
  await manager.switchView('flow');
  assert.equal(monitorView.isActive, false);
});

test('leaving stations while initial data is loading aborts background SSE and refresh timer startup', async () => {
  const initialLoad = createDeferred();
  let sseConnectCalls = 0;
  let timerStartCalls = 0;

  const monitorView = Object.create(StationMonitorView.prototype);
  monitorView.isActive = false;
  monitorView.refreshTimer = null;
  monitorView.eventSource = null;
  monitorView.loadInitialData = () => initialLoad.promise;
  monitorView.connectSse = () => {
    sseConnectCalls += 1;
  };
  monitorView.startRefreshTimer = () => {
    timerStartCalls += 1;
  };
  monitorView.stopRefreshTimer = () => {
    monitorView.refreshTimer = null;
  };
  monitorView.render = () => {};

  const manager = createViewManager({
    documentRef: createDocumentRef(),
    serviceRegistry: {
      get(key) {
        return key === 'stationMonitorView' ? monitorView : null;
      }
    },
    setCurrentView() {},
    getFlowCanvas: () => null,
    getPropertySidebarController: () => null,
    ensureStationMonitorView: async () => monitorView
  });

  const stationsNav = manager.switchView('stations');
  await Promise.resolve();
  const flowNav = manager.switchView('flow');

  initialLoad.resolve();
  await Promise.all([stationsNav, flowNav]);

  assert.equal(monitorView.isActive, false);
  assert.equal(sseConnectCalls, 0);
  assert.equal(timerStartCalls, 0);
});

test('general settings softwareTitle containing quotes and angle brackets renders literally without attribute breakout', () => {
  const previousDocument = globalThis.document;
  globalThis.document = {
    documentElement: {
      dataset: { theme: 'dark' }
    }
  };

  try {
    class TestSettingsView {}
    installSettingsNormalizers(TestSettingsView);
    installSystemTabs(TestSettingsView);

    const rawTitle = 'ClearVision "Pro" <v2> & \'LineA\'';
    const view = new TestSettingsView();
    view.config = {
      general: {
        softwareTitle: rawTitle,
        theme: 'dark',
        autoStart: false
      },
      storage: {
        imageSavePath: 'D:\\Vision "Data"\\<Img>'
      }
    };
    view.passwordPolicy = { minimumLength: 8 };
    view.appConfigAuthorityHealthy = true;
    view.renderScopeNotice = () => '';
    view.hasCapability = () => true;
    view.isAppConfigMutationAvailable = () => true;

    const generalHtml = view.renderGeneralTab();
    const inputTag = extractInputTagById(generalHtml, 'cfg-softwareTitle');
    assert.ok(inputTag, 'cfg-softwareTitle input should be rendered');
    assert.equal(generalHtml.includes(rawTitle), false, 'raw unescaped title must not appear in HTML markup');

    const valueAttrMatch = inputTag.match(/\bvalue="([^"]*)"/);
    assert.ok(valueAttrMatch, 'cfg-softwareTitle should keep a well-formed value attribute');
    assert.equal(valueAttrMatch[1], 'ClearVision &quot;Pro&quot; &lt;v2&gt; &amp; &#39;LineA&#39;');
    assert.equal(decodeHtmlEntities(valueAttrMatch[1]), rawTitle);
    assert.equal(inputTag.includes('<v2>'), false, 'angle brackets must not break out as nested tags');

    const storageHtml = view.renderStorageTab();
    const storageInputTag = extractInputTagById(storageHtml, 'cfg-imageSavePath');
    assert.ok(storageInputTag, 'cfg-imageSavePath input should be rendered');
    const storageValueMatch = storageInputTag.match(/\bvalue="([^"]*)"/);
    assert.ok(storageValueMatch);
    assert.equal(decodeHtmlEntities(storageValueMatch[1]), 'D:\\Vision "Data"\\<Img>');
  } finally {
    globalThis.document = previousDocument;
  }
});
