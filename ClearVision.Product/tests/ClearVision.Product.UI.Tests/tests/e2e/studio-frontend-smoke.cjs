const { execFileSync, spawn } = require('node:child_process');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { chromium } = require('@playwright/test');

const repoRoot = path.resolve(__dirname, '../../../../../');
const desktopDir = path.join(repoRoot, 'ClearVision.Product/src/ClearVision.Product.Desktop');
const desktopExe = path.join(desktopDir, 'bin/Debug/net8.0-windows/win-x64/ClearVision.Product.Desktop.exe');
const webRoot = path.join(desktopDir, 'wwwroot');
const apiBase = process.env.CV_API_BASE || 'http://localhost:5000/api';

const MIME_BY_EXT = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'application/javascript; charset=utf-8',
  '.mjs': 'application/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.ico': 'image/x-icon',
};

function assert(cond, msg) {
  if (!cond) throw new Error(`SMOKE ASSERTION FAILED: ${msg}`);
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
  try {
    data = text ? JSON.parse(text) : null;
  } catch {
    data = text;
  }
  return { status: res.status, ok: res.ok, data };
}

async function waitForBackend(timeoutMs = 35000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const r = await fetch(`${apiBase}/auth/setup-status`);
      if (r.ok) return;
    } catch {
      // retry until ready
    }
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
      'Studio:NodePreviewInspectorEnabled': true,
      'Studio2.PropertyPanel': true,
      'Studio2.PreviewPanel': true,
      'Studio2.GlobalVariables': true,
      'Studio2.ProjectPage': true,
    },
  };
  return `(() => {
    window.__CLEARVISION_STARTUP__ = Object.freeze(${JSON.stringify(startup)});
    window.__API_BASE_URL__ = ${JSON.stringify(apiUrl)};
    window.__CSS_VERSION__ = "1.0.0.0";
  })();`;
}

async function main() {
  assert(fs.existsSync(desktopExe), `Desktop executable not found: ${desktopExe}`);
  assert(fs.existsSync(path.join(webRoot, 'app/index.html')), 'StudioFrontend dist missing under wwwroot/app');

  // 数据库已隔离到临时目录；流程文件写入 Desktop 输出目录的 App_Data\ProjectFlows，脚本结束时通过 API 删除工程来清理
  const runTmpDir = fs.mkdtempSync(path.join(os.tmpdir(), 'cv-studio-smoke-'));
  const downloadDir = path.join(runTmpDir, 'downloads');
  fs.mkdirSync(downloadDir, { recursive: true });

  const child = spawn(desktopExe, [], {
    cwd: path.dirname(desktopExe),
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
      username: 'admin',
      password: adminPass,
      confirmPassword: adminPass,
      displayName: 'SmokeAdmin',
    });
    assert(setupRes.ok && setupRes.data?.token, `Admin setup failed: ${setupRes.status}`);
    const adminToken = setupRes.data.token;

    const pageErrors = [];
    browser = await chromium.launch({
      headless: true,
      args: ['--disable-web-security', '--allow-insecure-localhost'],
    });
    const context = await browser.newContext({
      viewport: { width: 1536, height: 864 },
      acceptDownloads: true,
    });
    await context.addInitScript(startupInjection(apiBase));

    await context.route('https://app.local/**', async (route) => {
      const u = new URL(route.request().url());
      const rel = decodeURIComponent(u.pathname === '/' ? '/index.html' : u.pathname).replace(/^\/+/, '');
      const full = path.resolve(webRoot, rel);
      if (!full.startsWith(path.resolve(webRoot)) || !fs.existsSync(full) || fs.statSync(full).isDirectory()) {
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
    await page.locator(`[data-testid="open-project-${sourceProj.id}"]`).click();
    await page.waitForURL(new RegExp(`#/projects/${sourceProj.id}/workspace`), { timeout: 15000 });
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

    // 3. High-Risk Regression: Clean-environment real 204 deletion (current open project)
    const delWait = page.waitForResponse((r) => r.url().endsWith(`/api/projects/${sourceProj.id}`) && r.request().method() === 'DELETE');
    await page.locator(`[data-testid="delete-project-${sourceProj.id}"]`).click();
    await page.locator('[data-testid="delete-confirm-btn"]').click();
    const delResp = await delWait;
    assert(delResp.status() === 204, `Expected real 204 on delete, got ${delResp.status()}`);
    assert((await api('GET', `/projects/${sourceProj.id}`, adminToken)).status === 404, 'Deleted project GET must be 404');
    assert(await page.locator('header nav button', { hasText: '流程' }).isDisabled(), 'Flow nav disabled after deleting open project');

    // 4. Switch to Legacy Entry -> Reopen Imported Project & Verify Parity
    await page.evaluate(() => window.localStorage.setItem('cv_welcome_shown', 'true'));
    await page.goto('https://app.local/index.html', { waitUntil: 'domcontentloaded' });
    await page.waitForFunction(
      () =>
        Boolean(
          window.flowCanvas &&
          document.querySelector('.nav-btn[data-view="project"]') &&
          !document.getElementById('loading-screen')
        ),
      { timeout: 25000 }
    );
    const welcomeBtn = page.locator('#btn-welcome-start');
    if (await welcomeBtn.isVisible()) {
      await welcomeBtn.click();
      await page.waitForTimeout(350);
    }
    await page.click('.nav-btn[data-view="project"]');
    const legacyOpenBtn = page.locator(`[data-project-id="${importedProj.id}"] .btn-open`);
    await legacyOpenBtn.waitFor({ state: 'visible', timeout: 15000 });
    await legacyOpenBtn.click();
    await page.waitForFunction(() => (window.flowCanvas?.serialize?.()?.operators || []).length === 2, { timeout: 15000 });

    // Clean up imported project via real API so disk flows are also cleaned
    const cleanImported = await api('DELETE', `/projects/${importedProj.id}`, adminToken);
    assert(cleanImported.status === 204, `Cleanup delete expected 204, got ${cleanImported.status}`);
    assert(pageErrors.length === 0, `Unexpected page errors: ${pageErrors.join('; ')}`);

    console.log(
      JSON.stringify({
        status: 'STUDIO_SMOKE_PASS',
        importedFlowIdMatched: importedProj.flow.id === importedProj.id,
        deleteCurrentStatus: delResp.status(),
        legacyReopenOperators: 2,
        pageErrors: pageErrors.length,
      })
    );
  } finally {
    if (browser) await browser.close().catch(() => {});
    if (child.pid) {
      try {
        execFileSync('taskkill', ['/PID', String(child.pid), '/T', '/F'], { stdio: 'ignore' });
      } catch {
        // already exited
      }
    }
    await new Promise((r) => setTimeout(r, 400));
    fs.rmSync(runTmpDir, { recursive: true, force: true });
  }
}

main().catch((err) => {
  console.error(err);
  process.exit(1);
});
