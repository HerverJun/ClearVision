import { test, expect } from '@playwright/test';
import { bootAuthenticatedApp } from './authHelper';

const configurations = [
  { id: 'local-compatible', name: '本地兼容服务', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'http://127.0.0.1:11434/v1', authMode: 'none' },
  { id: 'ollama', name: 'Ollama 服务', provider: 'OpenAI Compatible', protocol: 'ollama_native', baseUrl: 'http://127.0.0.1:11434', authMode: 'none' },
  { id: 'cloud', name: '云端服务', provider: 'OpenAI API', protocol: 'openai_compatible', baseUrl: 'https://example.invalid/v1', authMode: 'bearer' }
];

test('one LLM list preserves local, Ollama, and cloud configuration operations', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 });
  const models: any[] = configurations.map((config, index) => ({ ...config, model: 'test-model',
    hasApiKey: config.authMode !== 'none', isActive: index === 0, isEnabled: true,
    wireApi: 'chat_completions', roleBindings: ['generation'], priority: 100, timeoutMs: 120000 }));
  const saves: any[] = [];
  const tested: string[] = [];
  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url());
    const method = route.request().method();
    const modelMatch = url.pathname.match(/^\/api\/ai\/models\/([^/]+)(?:\/(test|activate))?$/);
    let json: any = [];
    if (url.pathname === '/api/settings') json = { general: { theme: 'light', softwareTitle: 'ClearVision' } };
    else if (url.pathname === '/api/ai/reasoning-support') json = { familyName: 'Compatible', familyId: 'compatible', allowedModes: ['auto'], allowedEfforts: ['medium'] };
    else if (url.pathname === '/api/ai/models') {
      if (method === 'POST') { const model = { ...route.request().postDataJSON(), id: 'created-model' }; models.push(model); json = model; }
      else json = models;
    } else if (modelMatch) {
      const model = models.find(item => item.id === modelMatch[1]);
      if (method === 'PUT') { const payload = route.request().postDataJSON(); saves.push({ id: model.id, ...payload }); Object.assign(model, payload); json = model; }
      else if (modelMatch[2] === 'test') { tested.push(model.id); json = { connectionOk: true, sanitizedMessage: '测试通过', latencyMs: 25 }; }
      else if (modelMatch[2] === 'activate') { models.forEach(item => { item.isActive = item.id === model.id; }); json = model; }
    }
    await route.fulfill({ json });
  });
  await bootAuthenticatedApp(page);
  await page.locator('.nav-btn[data-view="settings"]').click();
  await page.locator('.settings-menu-item[data-tab="ai"]').click();
  await expect(page.getByRole('heading', { name: '大语言模型', exact: true })).toHaveCount(1);
  await expect(page.locator('[data-section="ai"]')).not.toContainText('本地模型');
  await expect(page.locator('#ai-models-table tbody tr')).toHaveCount(3);
  await expect(page.getByRole('button', { name: '添加模型', exact: true })).toBeEnabled();
  for (const config of configurations) {
    await page.getByRole('button', { name: `编辑模型 ${config.name}`, exact: true }).click();
    await expect(page.locator('#cfg-ai-protocol')).toHaveValue(config.protocol);
    await expect(page.locator('#cfg-ai-baseurl')).toHaveValue(config.baseUrl);
    await page.locator('#cfg-ai-display-name').fill(`${config.name}已编辑`);
    await page.locator('[data-ai-role="planner"]').check();
    await page.locator('#btn-ai-test').click();
    await expect.poll(() => tested.includes(config.id)).toBe(true);
    expect(saves.findLast(item => item.id === config.id)).toMatchObject({ protocol: config.protocol, baseUrl: config.baseUrl,
      authMode: config.authMode, roleBindings: ['generation', 'planner'], isEnabled: true, apiKeyOperation: 'keep' });
    await page.locator('#btn-ai-save').click();
    await expect(page.locator('#ai-models-table tbody tr').filter({ hasText: config.name })).toContainText('已启用');
    await expect(page.locator('#cfg-ai-display-name')).toHaveValue(`${config.name}已编辑`);
  }
  await page.getByRole('button', { name: '添加模型', exact: true }).press('Enter');
  await expect(page.locator('#ai-models-table tbody tr')).toHaveCount(4);
  await expect(page.locator('#cfg-ai-name')).toHaveValue('新建模型');
  expect(models.find(item => item.id === 'created-model').protocol).toBe('openai_compatible');
});

test('provider tools: template, endpoint preview, discover upstream models and batch add', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 900 });
  const base = { name: '深度求索', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://x.example/v1',
    authMode: 'bearer', hasApiKey: true, isActive: true, isEnabled: true, wireApi: 'chat_completions',
    roleBindings: ['generation'], priority: 100, timeoutMs: 120000 };
  const models: any[] = [{ ...base, id: 'm-existing', model: 'test-model', providerId: 'p1' }];
  const providers = [{ id: 'p1', name: 'DeepSeek', modelCount: 1 }];
  const discoverPayloads: any[] = [];
  const batchPayloads: any[] = [];
  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url());
    const method = route.request().method();
    let json: any = [];
    if (url.pathname === '/api/settings') json = { general: { theme: 'light', softwareTitle: 'ClearVision' } };
    else if (url.pathname === '/api/ai/reasoning-support') json = { familyName: 'Compatible', familyId: 'compatible', allowedModes: ['auto'], allowedEfforts: ['medium'] };
    else if (url.pathname === '/api/ai/models') json = models;
    else if (url.pathname === '/api/ai/providers') json = providers;
    else if (url.pathname === '/api/ai/endpoint-preview') json = { protocol: 'openai_compatible', chatUrl: 'https://x.example/v1/chat/completions', modelsUrl: 'https://x.example/v1/models', modelsSupported: true };
    else if (url.pathname === '/api/ai/providers/discover') {
      discoverPayloads.push(route.request().postDataJSON());
      json = { ok: true, errorCode: 'ok', latencyMs: 12, models: [{ id: 'm-a' }, { id: 'm-b', supportsVision: true }, { id: 'test-model' }] };
    } else if (url.pathname === '/api/ai/providers/p1/models/batch' && method === 'POST') {
      const payload = route.request().postDataJSON();
      batchPayloads.push(payload);
      const added = payload.models.map((item: any) => ({ ...base, id: `new-${item.model}`, name: item.model, model: item.model, providerId: 'p1', isActive: false }));
      models.push(...added);
      json = { added, skipped: 0 };
    }
    await route.fulfill({ json });
  });
  await bootAuthenticatedApp(page);
  await page.locator('.nav-btn[data-view="settings"]').click();
  await page.locator('.settings-menu-item[data-tab="ai"]').click();

  await expect(page.locator('#ai-endpoint-preview')).toContainText('https://x.example/v1/chat/completions');
  await expect(page.locator('.settings-ai-provider-toolbar')).toContainText('DeepSeek');

  await page.locator('#ai-provider-template').selectOption('zhipu');
  await expect(page.locator('#cfg-ai-baseurl')).toHaveValue('https://open.bigmodel.cn/api/paas/v4');
  await page.locator('#cfg-ai-baseurl').fill('https://x.example/v1');

  await page.getByRole('button', { name: '获取模型' }).click();
  await expect(page.locator('#ai-discover-list')).toContainText('m-b');
  expect(discoverPayloads[0]).toMatchObject({ providerId: 'p1', protocol: 'openai_compatible', apiKey: '' });
  await expect(page.locator('[data-discover-model="test-model"]')).toBeDisabled();

  await page.locator('#ai-discover-search').fill('m-b');
  await expect(page.locator('[data-discover-model]')).toHaveCount(1);
  await page.locator('[data-discover-use="m-b"]').click();
  await expect(page.locator('#cfg-ai-model')).toHaveValue('m-b');
  await expect(page.locator('.settings-ai-discover-row.is-current')).toContainText('m-b');
  await expect(page.locator('.settings-ai-discover-row.is-current button')).toBeDisabled();

  await page.locator('#ai-discover-search').fill('');
  await page.locator('[data-discover-model="m-a"]').check();
  await expect(page.locator('#btn-ai-discover-batch')).toContainText('(1)');
  await page.locator('#btn-ai-discover-batch').click();
  await expect.poll(() => batchPayloads.length).toBe(1);
  expect(batchPayloads[0].models.map((item: any) => item.model)).toEqual(['m-a']);
  await expect(page.locator('#ai-models-table tbody tr')).toHaveCount(2);
});

test('batch add from a freshly created empty model uses the first selection as the current model', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 900 });
  const models: any[] = [{ id: 'm-new', name: '新建模型', model: '', providerId: 'p-new', provider: 'OpenAI Compatible',
    protocol: 'openai_compatible', baseUrl: '', authMode: 'bearer', hasApiKey: false, isActive: true, isEnabled: true,
    wireApi: 'chat_completions', roleBindings: ['generation'], priority: 100, timeoutMs: 120000 }];
  const saves: any[] = [];
  const batchPayloads: any[] = [];
  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url());
    const method = route.request().method();
    let json: any = [];
    if (url.pathname === '/api/settings') json = { general: { theme: 'light', softwareTitle: 'ClearVision' } };
    else if (url.pathname === '/api/ai/reasoning-support') json = { familyName: 'Compatible', familyId: 'compatible', allowedModes: ['auto'], allowedEfforts: ['medium'] };
    else if (url.pathname === '/api/ai/models') json = models;
    else if (url.pathname === '/api/ai/providers') json = [{ id: 'p-new', name: 'x.example', modelCount: 1 }];
    else if (url.pathname === '/api/ai/endpoint-preview') json = { chatUrl: 'https://x.example/v1/chat/completions', modelsUrl: 'https://x.example/v1/models', modelsSupported: true };
    else if (url.pathname === '/api/ai/providers/discover') json = { ok: true, latencyMs: 5, models: [{ id: 'm-a' }, { id: 'm-b' }] };
    else if (url.pathname === '/api/ai/models/m-new' && method === 'PUT') {
      const payload = route.request().postDataJSON();
      saves.push(payload);
      Object.assign(models[0], payload, { hasApiKey: true });
      json = models[0];
    } else if (url.pathname === '/api/ai/providers/p-new/models/batch') {
      const payload = route.request().postDataJSON();
      batchPayloads.push(payload);
      const added = payload.models.map((item: any) => ({ ...models[0], id: `new-${item.model}`, name: item.model, model: item.model, isActive: false }));
      models.push(...added);
      json = { added, skipped: 0 };
    }
    await route.fulfill({ json });
  });
  await bootAuthenticatedApp(page);
  await page.locator('.nav-btn[data-view="settings"]').click();
  await page.locator('.settings-menu-item[data-tab="ai"]').click();

  await page.locator('#cfg-ai-baseurl').fill('https://x.example/v1');
  await page.locator('#cfg-ai-apikey').fill('sk-new');
  await page.getByRole('button', { name: '获取模型' }).click();
  await page.locator('[data-discover-model="m-a"]').check();
  await page.locator('[data-discover-model="m-b"]').check();
  await page.locator('#btn-ai-discover-batch').click();

  await expect.poll(() => batchPayloads.length).toBe(1);
  expect(saves[0]).toMatchObject({ model: 'm-a', name: 'm-a', baseUrl: 'https://x.example/v1', apiKey: 'sk-new', apiKeyOperation: 'new' });
  expect(batchPayloads[0].models.map((item: any) => item.model)).toEqual(['m-b']);
  await expect(page.locator('#ai-models-table tbody tr')).toHaveCount(2);
});
