const { execFileSync, spawn } = require('node:child_process');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const { chromium } = require('@playwright/test');

const repoRoot = path.resolve(__dirname, '../../../../../');
const desktopBinDir = path.join(repoRoot, 'ClearVision.Product/src/ClearVision.Product.Desktop/bin/Debug/net8.0-windows/win-x64');
const apiBase = process.env.CV_API_BASE || 'http://localhost:5000/api';

const EMPTY_TOP_DIRS = new Set(['app_data', 'logs', 'ai_model_secrets']);
const WRITABLE_EXTS = new Set(['.json', '.config', '.xml', '.db', '.ini', '.previous', '.log']);
const READONLY_EXTS = new Set(['.dll', '.exe', '.pdb', '.so', '.dylib', '.pak', '.wasm', '.onnx', '.bin', '.dat']);
const TINY_PNG_BASE64 = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=';
const MIME_BY_EXT = {
  '.html': 'text/html; charset=utf-8', '.js': 'application/javascript; charset=utf-8',
  '.mjs': 'application/javascript; charset=utf-8', '.css': 'text/css; charset=utf-8',
  '.json': 'application/json; charset=utf-8', '.svg': 'image/svg+xml', '.png': 'image/png', '.ico': 'image/x-icon',
};

function assert(cond, msg) {
  if (!cond) throw new Error(`SMOKE ASSERTION FAILED: ${msg}`);
}

function linkOrCopy(src, dst) {
  try { fs.linkSync(src, dst); } catch { fs.copyFileSync(src, dst); }
}

function prepareIsolatedDesktop(srcRoot, dstRoot) {
  fs.mkdirSync(path.join(dstRoot, 'App_Data'), { recursive: true });
  function walk(curSrc, curDst, relParts) {
    for (const entry of fs.readdirSync(curSrc, { withFileTypes: true })) {
      const srcPath = path.join(curSrc, entry.name);
      const dstPath = path.join(curDst, entry.name);
      const lower = entry.name.toLowerCase();
      if (entry.isDirectory()) {
        fs.mkdirSync(dstPath, { recursive: true });
        if (relParts.length === 0 && EMPTY_TOP_DIRS.has(lower)) continue;
        walk(srcPath, dstPath, [...relParts, lower]);
      } else if (entry.isFile()) {
        const ext = path.extname(lower);
        if (lower === 'config.json' || WRITABLE_EXTS.has(ext)) fs.copyFileSync(srcPath, dstPath);
        else if (relParts[0] === 'wwwroot' || READONLY_EXTS.has(ext)) linkOrCopy(srcPath, dstPath);
        else fs.copyFileSync(srcPath, dstPath);
      }
    }
  }
  walk(srcRoot, dstRoot, []);
}

async function removeDirWithRetry(dir, attempts = 10) {
  for (let i = 0; i < attempts; i += 1) {
    try {
      fs.rmSync(dir, { recursive: true, force: true });
      if (!fs.existsSync(dir)) return;
    } catch { /* wait for process handles to release */ }
    await new Promise((r) => setTimeout(r, 300));
  }
  fs.rmSync(dir, { recursive: true, force: true });
}

async function api(method, route, token, body) {
  const res = await fetch(`${apiBase}${route}`, {
    method,
    headers: {
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
      ...(body !== undefined ? { 'Content-Type': 'application/json; charset=utf-8' } : {}),
    },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  const text = await res.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch { data = text; }
  return { status: res.status, ok: res.ok, data };
}

async function waitForBackend(timeoutMs = 35000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try { if ((await fetch(`${apiBase}/auth/setup-status`)).ok) return; } catch { /* retry */ }
    await new Promise((r) => setTimeout(r, 250));
  }
  throw new Error('Desktop backend did not become ready within timeout.');
}

function startupInjection(apiUrl) {
  const startup = {
    nodePreviewInspectorEnabled: true,
    apiBaseUrl: apiUrl,
    hostKind: 'desktop-webview2',
    featureFlags: {
      'Studio:NodePreviewInspectorEnabled': true, 'Studio2.PropertyPanel': true,
      'Studio2.PreviewPanel': true, 'Studio2.GlobalVariables': true, 'Studio2.ProjectPage': true,
    },
  };
  return `(() => {
    window.__CLEARVISION_STARTUP__ = Object.freeze(${JSON.stringify(startup)});
    window.__API_BASE_URL__ = ${JSON.stringify(apiUrl)};
    window.__CSS_VERSION__ = "1.0.0.0";
  })();`;
}

function buildExecutableSmokeFlow() {
  const opId = crypto.randomUUID();
  const outPortId = crypto.randomUUID();
  return {
    name: '主流程',
    decisionConfiguration: {
      finalDecisionBinding: {
        sourceOperatorId: opId, sourceOutputPortId: outPortId, sourceOutputName: 'JudgmentResult',
        dataType: 'String', rule: 'StringMap', okValue: 'OK', ngValue: 'NG',
      },
    },
    operators: [{
      id: opId, name: '结果判定', type: 'ResultJudgment', x: 160, y: 120, isEnabled: true,
      inputPorts: [],
      outputPorts: [{ id: outPortId, name: 'JudgmentResult', direction: 'Output', dataType: 'String', isRequired: false }],
      parameters: [],
    }],
    connections: [],
  };
}

async function main() {
  assert(fs.existsSync(path.join(desktopBinDir, 'ClearVision.Product.Desktop.exe')), `Desktop exe missing: ${desktopBinDir}`);
  assert(fs.existsSync(path.join(desktopBinDir, 'wwwroot/app/index.html')), 'StudioFrontend dist missing under bin wwwroot/app');

  const runTmpDir = path.join(repoRoot, '.tmp', `studio-smoke-${Date.now()}`);
  const appDir = path.join(runTmpDir, 'desktop');
  const imagesDir = path.join(runTmpDir, 'images');
  const downloadDir = path.join(runTmpDir, 'downloads');
  const sampleImagePath = path.join(runTmpDir, 'smoke-1x1.png');

  fs.mkdirSync(imagesDir, { recursive: true });
  fs.mkdirSync(downloadDir, { recursive: true });
  fs.writeFileSync(sampleImagePath, Buffer.from(TINY_PNG_BASE64, 'base64'));
  prepareIsolatedDesktop(desktopBinDir, appDir);

  const isolatedExe = path.join(appDir, 'ClearVision.Product.Desktop.exe');
  const isolatedWebRoot = path.join(appDir, 'wwwroot');
  const child = spawn(isolatedExe, [], {
    cwd: appDir,
    env: { ...process.env, Database__Path: path.join(runTmpDir, 'smoke.db') },
    stdio: 'ignore',
    windowsHide: true,
  });

  let browser = null;
  try {
    await waitForBackend();

    const setupStatus = await api('GET', '/auth/setup-status');
    assert(setupStatus.ok && setupStatus.data.requiresInitialAdminSetup === true, 'Expected clean setup-status');

    const adminPass = 'Admin@2026#Smoke';
    const setupRes = await api('POST', '/auth/setup-admin', null, {
      username: 'admin', password: adminPass, confirmPassword: adminPass, displayName: 'SmokeAdmin',
    });
    assert(setupRes.ok && setupRes.data?.token, `Admin setup failed: ${setupRes.status}`);
    const adminToken = setupRes.data.token;

    const settingsGet = await api('GET', '/settings', adminToken);
    assert(settingsGet.ok && Number.isFinite(settingsGet.data?.revision), `GET /settings failed: ${settingsGet.status}`);
    const storageCur = settingsGet.data?.storage || {};
    const settingsPut = await api('PUT', '/settings', adminToken, {
      saveScope: 'storage',
      expectedRevision: settingsGet.data.revision,
      storage: {
        imageSavePath: imagesDir,
        savePolicy: storageCur.savePolicy || 'NgOnly',
        retentionDays: Number.isFinite(storageCur.retentionDays) ? storageCur.retentionDays : 30,
      },
    });
    assert(settingsPut.ok, `PUT /settings (storage) failed: ${settingsPut.status} ${JSON.stringify(settingsPut.data)}`);

    const pageErrors = [];
    browser = await chromium.launch({ headless: true, args: ['--disable-web-security', '--allow-insecure-localhost'] });
    const context = await browser.newContext({ viewport: { width: 1536, height: 864 }, acceptDownloads: true });
    await context.addInitScript(startupInjection(apiBase));

    await context.route('https://app.local/**', async (route) => {
      const u = new URL(route.request().url());
      const rel = decodeURIComponent(u.pathname === '/' ? '/index.html' : u.pathname).replace(/^\/+/, '');
      const full = path.resolve(isolatedWebRoot, rel);
      if (!full.startsWith(path.resolve(isolatedWebRoot)) || !fs.existsSync(full) || fs.statSync(full).isDirectory()) {
        await route.fulfill({ status: 404, body: 'Not Found' });
        return;
      }
      await route.fulfill({
        status: 200,
        headers: { 'Content-Type': MIME_BY_EXT[path.extname(full).toLowerCase()] || 'application/octet-stream' },
        body: fs.readFileSync(full),
      });
    });

    const page = await context.newPage();
    page.on('pageerror', (err) => pageErrors.push(err.message));

    // 1. UI Login -> Create Demo Project -> Rename
    await page.goto('https://app.local/app/index.html#/login', { waitUntil: 'domcontentloaded' });
    await page.locator('[data-testid="login-username-input"]').fill('admin');
    await page.locator('[data-testid="login-password-input"]').fill(adminPass);
    await page.locator('[data-testid="login-submit-btn"]').click();
    await page.waitForURL(/#\/projects/, { timeout: 15000 });

    await page.locator('[data-testid="btn-create-project"]').click();
    await page.locator('[data-testid="create-mode-demo-simple"]').click();
    const createRespWait = page.waitForResponse((r) => r.url().endsWith('/api/demo/create-simple'));
    await page.locator('[data-testid="create-project-submit-btn"]').click();
    const createResp = await createRespWait;
    assert(createResp.status() === 200, `Demo create expected 200, got ${createResp.status()}`);
    const sourceProj = await createResp.json();
    await page.waitForURL(new RegExp(`#/projects/${sourceProj.id}/workspace`), { timeout: 15000 });

    await page.locator('header nav button', { hasText: '工程' }).click();
    await page.waitForURL(/#\/projects$/, { timeout: 10000 });

    await page.locator(`[data-testid="rename-project-${sourceProj.id}"]`).click();
    await page.locator('[data-testid="rename-project-input"]').fill('主线冒烟_源工程');
    const renameWait = page.waitForResponse((r) => r.url().endsWith(`/api/projects/${sourceProj.id}`) && r.request().method() === 'PUT');
    await page.locator('[data-testid="rename-submit-btn"]').click();
    assert((await renameWait).status() === 200, 'Rename expected 200');

    // 2. Open Workspace -> Save (Ctrl+S) -> Export Saved JSON -> Import as New Copy
    const openGetWait = page.waitForResponse((r) => r.url().endsWith(`/api/projects/${sourceProj.id}`) && r.request().method() === 'GET');
    await page.locator(`[data-testid="open-project-${sourceProj.id}"]`).click();
    await page.waitForURL(new RegExp(`#/projects/${sourceProj.id}/workspace`), { timeout: 15000 });
    assert((await openGetWait).status() === 200, 'Open workspace GET expected 200');
    await page.locator('[data-testid="btn-reload-project"]:not([disabled])').waitFor({ state: 'visible', timeout: 15000 });
    const saveWait = page.waitForResponse((r) => r.url().endsWith(`/api/projects/${sourceProj.id}/flow`) && r.request().method() === 'PUT');
    await page.keyboard.press('Control+s');
    assert((await saveWait).status() === 200, 'Workspace Ctrl+S expected 200');

    await page.locator('header nav button', { hasText: '工程' }).click();
    await page.waitForURL(/#\/projects$/, { timeout: 10000 });

    const dlPromise = page.waitForEvent('download');
    await page.locator(`[data-testid="export-project-${sourceProj.id}"]`).click();
    const dl = await dlPromise;
    const exportedPath = path.join(downloadDir, dl.suggestedFilename());
    await dl.saveAs(exportedPath);

    await page.locator('[data-testid="btn-import-project"]').click();
    await page.locator('[data-testid="import-project-file-input"]').setInputFiles(exportedPath);
    await page.locator('[data-testid="import-summary-card"]').waitFor({ state: 'visible' });
    const importOpenCb = page.locator('[data-testid="import-open-after-checkbox"]');
    if (await importOpenCb.isChecked()) await importOpenCb.click();
    const importWait = page.waitForResponse((r) => r.url().endsWith('/api/projects') && r.request().method() === 'POST');
    await page.locator('[data-testid="import-submit-btn"]').click();
    const importResp = await importWait;
    assert(importResp.status() === 201, `Import expected 201, got ${importResp.status()}`);
    const importedProj = await importResp.json();
    assert(importedProj.flow.id === importedProj.id, 'Imported flow.id must equal new project.id');
    assert((importedProj.flow.operators || []).length === 2, `Imported flow expected 2 operators`);

    // 3. Clean-environment real 204 deletion (current open project)
    const delWait = page.waitForResponse((r) => r.url().endsWith(`/api/projects/${sourceProj.id}`) && r.request().method() === 'DELETE');
    await page.locator(`[data-testid="delete-project-${sourceProj.id}"]`).click();
    await page.locator('[data-testid="delete-confirm-btn"]').click();
    const delResp = await delWait;
    assert(delResp.status() === 204, `Expected real 204 on delete, got ${delResp.status()}`);
    assert((await api('GET', `/projects/${sourceProj.id}`, adminToken)).status === 404, 'Deleted project GET must be 404');
    assert(await page.locator('header nav button', { hasText: '流程' }).isDisabled(), 'Flow nav disabled after deleting open project');

    // 4. M3 Loop: Single-Image Inspection -> Results History & Detail -> 3 M3-2 Settings Tabs
    const inspProjRes = await api('POST', '/projects', adminToken, {
      name: '主线冒烟_检测闭环', description: 'M3 smoke executable flow', flow: buildExecutableSmokeFlow(),
    });
    assert(inspProjRes.status === 201 && inspProjRes.data?.id, `Create executable smoke project failed: ${inspProjRes.status}`);
    const inspProj = inspProjRes.data;

    const inspDetailWait = page.waitForResponse((r) => r.url().endsWith(`/api/projects/${inspProj.id}`) && r.request().method() === 'GET');
    const inspStateWait = page.waitForResponse((r) => r.url().endsWith(`/api/inspection/realtime/${inspProj.id}/state`) && r.request().method() === 'GET');
    await page.goto(`https://app.local/app/index.html#/inspection?projectId=${inspProj.id}`, { waitUntil: 'domcontentloaded' });
    await page.locator('[data-testid="inspection-view"]').waitFor({ state: 'visible', timeout: 15000 });
    assert((await inspDetailWait).status() === 200, 'Inspection project detail expected 200');
    assert((await inspStateWait).status() === 200, 'Inspection state expected 200');
    const execWait = page.waitForResponse((r) => r.url().endsWith('/api/inspection/execute') && r.request().method() === 'POST');
    await page.locator('[data-testid="inspection-image-file-input"]').setInputFiles(sampleImagePath);
    const execResp = await execWait;
    const execText = await execResp.text();
    assert(execResp.status() === 200, `Inspection execute expected 200, got ${execResp.status()}: ${execText}`);
    const resultId = String(JSON.parse(execText).id ?? JSON.parse(execText).resultId ?? '');
    assert(resultId.length > 0, `Inspection result id missing: ${execText}`);

    await page.goto('https://app.local/app/index.html#/results', { waitUntil: 'domcontentloaded' });
    await page.locator('[data-testid="results-view"]').waitFor({ state: 'visible', timeout: 15000 });
    const resultsProjSelect = page.locator('[data-testid="filter-project-select"]');
    await page.waitForFunction(
      (pid) => Boolean(Array.from(document.querySelector('[data-testid="filter-project-select"]')?.options || []).some((o) => o.value === pid)),
      inspProj.id,
      { timeout: 10000 }
    );
    if ((await resultsProjSelect.inputValue()) !== inspProj.id) await resultsProjSelect.selectOption(inspProj.id);
    await page.locator(`[data-testid="result-row-${resultId}"]`).waitFor({ state: 'visible', timeout: 15000 });
    await page.locator(`[data-testid="btn-row-detail-${resultId}"]`).click();
    await page.locator('[data-testid="result-detail-drawer"]').waitFor({ state: 'visible', timeout: 10000 });
    await page.locator('[data-testid="drawer-close-btn"]').click();

    for (const [tab, testId] of [
      ['general', 'general-settings-tab'],
      ['runtime', 'runtime-settings-tab'],
      ['storage', 'storage-settings-tab'],
      ['station', 'station-communication-tab'],
      ['ai', 'ai-settings-tab'],
      ['users', 'user-management-tab'],
      ['database', 'database-maintenance-tab'],
    ]) {
      await page.goto(`https://app.local/app/index.html#/settings?tab=${tab}`, { waitUntil: 'domcontentloaded' });
      await page.locator(`[data-testid="${testId}"]`).waitFor({ state: 'visible', timeout: 15000 });
      if (tab === 'storage') {
        await page.waitForFunction(
          (dirName) => (document.querySelector('[data-testid="storage-summary-path"]')?.textContent || '').includes(dirName),
          path.basename(runTmpDir),
          { timeout: 15000 }
        );
      } else if (tab === 'station') {
        await page.locator('[data-testid="station-saved-summary"]').waitFor({ state: 'visible', timeout: 10000 });
        await page.locator('[data-testid="station-running-summary"]').waitFor({ state: 'visible', timeout: 10000 });
      } else if (tab === 'users') {
        await page.locator('[data-testid="user-row-admin"]').waitFor({ state: 'visible', timeout: 10000 });
      } else if (tab === 'database') {
        await page.locator('[data-testid="db-overview-card"]').waitFor({ state: 'visible', timeout: 10000 });
      }
    }
    assert((await page.locator('[data-testid^="settings-tab-"]').count()) === 10, 'Expected 10 settings tabs mounted');

    await page.locator('[data-testid="nav-ai"]').click();
    await page.waitForURL(/#\/ai/, { timeout: 10000 });
    await page.locator('[data-testid="ai-assistant-view"]').waitFor({ state: 'visible', timeout: 15000 });
    await page.locator('[data-testid="ai-models-unavailable-banner"]').waitFor({ state: 'visible', timeout: 10000 });
    await page.locator('[data-testid="btn-goto-ai-settings"]').click();
    await page.waitForURL(/#\/settings\?tab=ai/, { timeout: 10000 });
    await page.locator('[data-testid="ai-settings-tab"]').waitFor({ state: 'visible', timeout: 10000 });

    // 5. Switch to Legacy Entry -> Reopen Imported Project & Verify Parity
    await page.evaluate(() => window.localStorage.setItem('cv_welcome_shown', 'true'));
    await page.goto('https://app.local/index.html', { waitUntil: 'domcontentloaded' });
    await page.waitForFunction(
      () => Boolean(window.flowCanvas && document.querySelector('.nav-btn[data-view="project"]') && !document.getElementById('loading-screen')),
      { timeout: 25000 }
    );
    const welcomeBtn = page.locator('#btn-welcome-start');
    if (await welcomeBtn.isVisible()) { await welcomeBtn.click(); await page.waitForTimeout(350); }
    await page.click('.nav-btn[data-view="project"]');
    const legacyOpenBtn = page.locator(`[data-project-id="${importedProj.id}"] .btn-open`);
    await legacyOpenBtn.waitFor({ state: 'visible', timeout: 15000 });
    await legacyOpenBtn.click();
    await page.waitForFunction(() => (window.flowCanvas?.serialize?.()?.operators || []).length === 2, { timeout: 15000 });

    for (const pid of [importedProj.id, inspProj.id]) {
      const cleanRes = await api('DELETE', `/projects/${pid}`, adminToken);
      assert(cleanRes.status === 204, `Cleanup delete expected 204, got ${cleanRes.status}`);
    }
    assert(pageErrors.length === 0, `Unexpected page errors: ${pageErrors.join('; ')}`);

    console.log(JSON.stringify({
      status: 'STUDIO_SMOKE_PASS',
      importedFlowIdMatched: importedProj.flow.id === importedProj.id,
      deleteCurrentStatus: delResp.status(),
      inspectionResultId: resultId,
      settingsTabsVerified: ['general', 'runtime', 'storage', 'station', 'ai', 'users', 'database'],
      aiOfflineToSettingsNavVerified: true,
      legacyReopenOperators: 2,
      pageErrors: pageErrors.length,
    }));
  } finally {
    if (browser) await browser.close().catch(() => {});
    if (child.pid) {
      try { execFileSync('taskkill', ['/PID', String(child.pid), '/T', '/F'], { stdio: 'ignore' }); } catch { /* exited */ }
    }
    await new Promise((r) => setTimeout(r, 400));
    await removeDirWithRetry(runTmpDir);
  }
}

main().catch((err) => { console.error(err); process.exit(1); });
