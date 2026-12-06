import settingsApi from '../settingsApi.js';
import { showToast } from '../../../shared/components/uiComponents.js';
import { Capabilities } from '../../auth/auth.js';

// 服务商模板：只填充协议 / 地址 / 鉴权，不会改动 Key。
export const AI_PROVIDER_PRESETS = [
    { id: 'openai', label: 'OpenAI', provider: 'OpenAI API', protocol: 'openai_compatible', baseUrl: 'https://api.openai.com/v1', authMode: 'bearer' },
    { id: 'anthropic', label: 'Anthropic Claude', provider: 'Anthropic Claude', protocol: 'anthropic', baseUrl: 'https://api.anthropic.com', authMode: 'header_key' },
    { id: 'deepseek', label: 'DeepSeek', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://api.deepseek.com', authMode: 'bearer' },
    { id: 'moonshot', label: 'Moonshot Kimi', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://api.moonshot.cn/v1', authMode: 'bearer' },
    { id: 'zhipu', label: '智谱 GLM', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://open.bigmodel.cn/api/paas/v4', authMode: 'bearer' },
    { id: 'dashscope', label: '阿里云百炼（通义千问）', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://dashscope.aliyuncs.com/compatible-mode/v1', authMode: 'bearer' },
    { id: 'siliconflow', label: '硅基流动', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://api.siliconflow.cn/v1', authMode: 'bearer' },
    { id: 'openrouter', label: 'OpenRouter', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'https://openrouter.ai/api/v1', authMode: 'bearer' },
    { id: 'ollama', label: 'Ollama（本地）', provider: 'OpenAI Compatible', protocol: 'ollama_native', baseUrl: 'http://127.0.0.1:11434', authMode: 'none' },
    { id: 'lmstudio', label: 'LM Studio（本地）', provider: 'OpenAI Compatible', protocol: 'openai_compatible', baseUrl: 'http://127.0.0.1:1234/v1', authMode: 'none' }
];

const DISCOVER_RENDER_LIMIT = 300;

export function installAiProviderTools(SettingsView) {
    Object.assign(SettingsView.prototype, {
        async loadAiProviders() {
            if (!this.hasCapability(Capabilities.AI_MODELS_UPDATE)) {
                this.aiProviders = [];
                return;
            }
            try {
                const list = await settingsApi.listAiProviders();
                this.aiProviders = Array.isArray(list) ? list : [];
            } catch (e) {
                console.warn('[SettingsView] Failed to load AI providers:', e);
                this.aiProviders = [];
            }
        }
        ,
        getAiProviderForModel(model) {
            if (!model?.providerId) return null;
            return (this.aiProviders || []).find(p => p.id === model.providerId) || null;
        }
        ,
        getAiProviderDisplayName(model) {
            return this.getAiProviderForModel(model)?.name || '';
        }
        ,
        renderAiProviderToolbarHtml(model) {
            const provider = this.getAiProviderForModel(model);
            const sharedCount = model?.providerId
                ? this.aiModels.filter(x => x.providerId === model.providerId).length
                : 0;
            const options = AI_PROVIDER_PRESETS
                .map(p => `<option value="${this.escapeHtml(p.id)}">${this.escapeHtml(p.label)}</option>`)
                .join('');
            const providerBadge = provider
                ? `<span class="type-badge">服务商：${this.escapeHtml(provider.name || provider.id)} · ${sharedCount} 个模型</span>`
                : '';
            const sharedHint = sharedCount > 1
                ? '<span class="settings-ai-provider-hint">地址、协议与 Key 属于服务商，修改后会同步到同服务商的全部模型。</span>'
                : '';
            return `
                <div class="settings-ai-provider-toolbar">
                    <label for="ai-provider-template" class="settings-ai-provider-toolbar-label">服务商模板</label>
                    <select class="cv-input" id="ai-provider-template">
                        <option value="">选择模板快速填充…</option>${options}
                    </select>
                    ${providerBadge}${sharedHint}
                </div>`;
        }
        ,
        applyAiProviderTemplate(presetId) {
            const preset = AI_PROVIDER_PRESETS.find(p => p.id === presetId);
            const aiTab = this.container?.querySelector('[data-section="ai"]');
            if (!preset || !aiTab) return;

            const fire = (selector, value) => {
                const el = aiTab.querySelector(selector);
                if (!el) return;
                if (el.tagName === 'SELECT' && !Array.from(el.options).some(o => o.value === value)) return;
                el.value = value;
                el.dispatchEvent(new Event('change', { bubbles: true }));
            };

            fire('#cfg-ai-provider', preset.provider);
            fire('#cfg-ai-protocol', preset.protocol);
            fire('#cfg-ai-authmode', preset.authMode);
            const baseUrlEl = aiTab.querySelector('#cfg-ai-baseurl');
            if (baseUrlEl) {
                baseUrlEl.value = preset.baseUrl;
                baseUrlEl.dispatchEvent(new Event('input', { bubbles: true }));
            }
            const nameEl = aiTab.querySelector('#cfg-ai-name');
            if (nameEl && (!nameEl.value.trim() || nameEl.value === '新建模型')) {
                nameEl.value = preset.label;
                nameEl.dispatchEvent(new Event('input', { bubbles: true }));
            }
        }
        ,
        scheduleAiEndpointPreview(immediate = false) {
            if (this._aiEndpointPreviewDebounce) {
                this.clearTrackedTimeout(this._aiEndpointPreviewDebounce);
                this._aiEndpointPreviewDebounce = null;
            }
            if (immediate) {
                this.refreshAiEndpointPreview();
                return;
            }
            this._aiEndpointPreviewDebounce = this.setTrackedTimeout(() => {
                this._aiEndpointPreviewDebounce = null;
                this.refreshAiEndpointPreview();
            }, 250);
        }
        ,
        async refreshAiEndpointPreview() {
            const aiTab = this.container?.querySelector('[data-section="ai"]');
            const target = aiTab?.querySelector('#ai-endpoint-preview');
            if (!target || !this.hasCapability(Capabilities.AI_MODELS_UPDATE)) return;

            const requestId = (this._aiEndpointPreviewRequestId = (this._aiEndpointPreviewRequestId || 0) + 1);
            try {
                const preview = await settingsApi.previewAiEndpoint({
                    provider: aiTab.querySelector('#cfg-ai-provider')?.value || '',
                    protocol: aiTab.querySelector('#cfg-ai-protocol')?.value || '',
                    baseUrl: aiTab.querySelector('#cfg-ai-baseurl')?.value || '',
                    wireApi: aiTab.querySelector('#cfg-ai-wireapi')?.value || ''
                });
                if (requestId !== this._aiEndpointPreviewRequestId) return;
                if (!preview || typeof preview !== 'object' || Array.isArray(preview) || !('modelsSupported' in preview)) {
                    target.textContent = '';
                    return;
                }
                const chat = preview.chatUrl
                    ? `<code>${this.escapeHtml(preview.chatUrl)}</code>`
                    : '<span>由 Deployment 决定</span>';
                const models = preview.modelsSupported
                    ? `<code>${this.escapeHtml(preview.modelsUrl)}</code>`
                    : '<span>该协议不支持</span>';
                target.innerHTML = `
                    <div class="settings-ai-endpoint-preview-row"><span class="settings-ai-endpoint-preview-label">请求地址：</span>${chat}</div>
                    <div class="settings-ai-endpoint-preview-row"><span class="settings-ai-endpoint-preview-label">模型列表：</span>${models}</div>`;
            } catch (error) {
                if (requestId !== this._aiEndpointPreviewRequestId) return;
                target.textContent = '';
            }
        }
        ,
        renderAiDiscoverDatalistHtml() {
            const state = this.aiDiscoverState;
            if (!state || state.modelId !== this.editingAiModelId || !state.result?.ok) return '';
            return (state.result.models || [])
                .map(item => `<option value="${this.escapeHtml(item.id)}"></option>`)
                .join('');
        }
        ,
        renderAiDiscoverPanelHtml(model) {
            const state = this.aiDiscoverState;
            if (!state || state.modelId !== (model?.id ?? this.editingAiModelId)) return '';
            if (state.loading) {
                return '<div class="settings-ai-discover is-status">正在获取上游模型列表…</div>';
            }

            const result = state.result;
            if (!result || !result.ok) {
                const code = this.escapeHtml(result?.errorCode || 'failed');
                const message = this.escapeHtml(result?.message || '获取失败');
                return `<div class="settings-ai-discover is-status is-error" role="alert">获取模型失败（${code}）：${message}</div>`;
            }

            const canBatch = !!model?.providerId && this.hasCapability(Capabilities.AI_MODELS_CREATE);
            return `
                <div class="settings-ai-discover">
                    <div class="settings-ai-discover-header">
                        <span class="settings-ai-discover-title">上游模型</span>
                        <span class="settings-ai-discover-meta">共 ${(result.models || []).length} 个 · ${Number(result.latencyMs) || 0} ms</span>
                        <input type="search" class="cv-input" id="ai-discover-search" placeholder="搜索模型 ID" value="${this.escapeHtml(state.filter || '')}">
                        <button type="button" class="cv-btn settings-btn-light" id="btn-ai-discover-close">关闭</button>
                    </div>
                    <div id="ai-discover-list" class="settings-ai-discover-list">${this.renderAiDiscoverListHtml(model)}</div>
                    <div class="settings-ai-discover-footer">
                        <div class="settings-ai-discover-footer-left">
                            ${canBatch ? `
                                <button type="button" class="cv-btn settings-btn-light ai-table-role-btn" id="btn-ai-discover-select-all">全选当前列表</button>
                                <button type="button" class="cv-btn settings-btn-light ai-table-role-btn" id="btn-ai-discover-clear">清空勾选</button>
                            ` : ''}
                            <span class="settings-ai-discover-footer-hint">${canBatch ? '勾选后可一次添加为同一服务商下的多个模型。' : '请先保存当前模型以绑定服务商后再批量添加。'}</span>
                        </div>
                        <button type="button" class="cv-btn settings-btn-light" id="btn-ai-discover-batch" ${canBatch && state.selected.size > 0 ? '' : 'disabled aria-disabled="true"'}>批量添加所选 (${state.selected.size})</button>
                    </div>
                </div>`;
        }
        ,
        getFilteredDiscoveredAiModels(model) {
            const state = this.aiDiscoverState;
            const all = state?.result?.models || [];
            const keyword = String(state?.filter || '').trim().toLowerCase();
            const existing = new Set(
                this.aiModels
                    .filter(x => model?.providerId && x.providerId === model.providerId)
                    .map(x => String(x.model || '').toLowerCase()));
            const matched = keyword ? all.filter(item => item.id.toLowerCase().includes(keyword)) : all;
            return { matched, existing };
        }
        ,
        renderAiDiscoverListHtml(model) {
            const state = this.aiDiscoverState;
            const { matched, existing } = this.getFilteredDiscoveredAiModels(model);
            if (matched.length === 0) {
                return '<div class="settings-ai-discover-empty">没有匹配的模型。</div>';
            }

            const badge = text => `<span class="type-badge">${this.escapeHtml(text)}</span>`;
            const currentModel = String(this.container?.querySelector('#cfg-ai-model')?.value || '').trim().toLowerCase();
            const rows = matched.slice(0, DISCOVER_RENDER_LIMIT).map(item => {
                const id = this.escapeHtml(item.id);
                const added = existing.has(item.id.toLowerCase());
                const isCurrent = currentModel !== '' && item.id.toLowerCase() === currentModel;
                const normalizedDisplay = String(item.displayName || '').trim().toLowerCase().replace(/[\s_-]+/g, '');
                const normalizedId = String(item.id || '').trim().toLowerCase().replace(/[\s_-]+/g, '');
                const showDisplayName = normalizedDisplay && normalizedDisplay !== normalizedId;
                const badges = [
                    item.supportsVision === true ? badge('视觉') : '',
                    item.supportsReasoning === true ? badge('推理') : '',
                    item.contextLength ? badge(`${item.contextLength} ctx`) : '',
                    showDisplayName ? badge(item.displayName) : '',
                    added ? badge('已添加') : ''
                ].join('');
                const useButton = isCurrent
                    ? '<button type="button" class="cv-btn settings-btn-light settings-ai-discover-use-btn" disabled aria-disabled="true">✓ 当前模型</button>'
                    : `<button type="button" class="cv-btn settings-btn-light settings-ai-discover-use-btn" data-discover-use="${id}">设为当前模型</button>`;
                return `
                    <div class="settings-ai-discover-row${isCurrent ? ' is-current' : ''}${added ? ' is-added' : ''}">
                        <label class="settings-ai-discover-main">
                            <input type="checkbox" data-discover-model="${id}" aria-label="选择模型 ${id}" ${added ? 'disabled' : ''} ${state.selected.has(item.id) ? 'checked' : ''}>
                            <span class="font-mono settings-ai-discover-id">${id}</span>
                            ${badges}
                        </label>
                        ${useButton}
                    </div>`;
            }).join('');
            const overflow = matched.length > DISCOVER_RENDER_LIMIT
                ? `<div class="settings-ai-discover-empty">仅显示前 ${DISCOVER_RENDER_LIMIT} 条，请通过搜索缩小范围。</div>`
                : '';
            return rows + overflow;
        }
        ,
        refreshAiDiscoverPanel() {
            const aiTab = this.container?.querySelector('[data-section="ai"]');
            const panel = aiTab?.querySelector('#ai-discover-panel');
            if (!panel) return;
            const model = this.aiModels.find(x => x.id === this.editingAiModelId);
            panel.innerHTML = this.renderAiDiscoverPanelHtml(model);
            const datalist = aiTab.querySelector('#ai-discover-datalist');
            if (datalist) datalist.innerHTML = this.renderAiDiscoverDatalistHtml();
        }
        ,
        async discoverAiModelsFromUpstream() {
            if (!this.requireCapability(Capabilities.AI_MODELS_TEST)) return;
            const aiTab = this.container?.querySelector('[data-section="ai"]');
            const model = this.aiModels.find(x => x.id === this.editingAiModelId);
            if (!aiTab || !model) return;

            const modelId = model.id;
            this.aiDiscoverState = { modelId, loading: true, result: null, filter: '', selected: new Set() };
            this.refreshAiDiscoverPanel();

            const provider = aiTab.querySelector('#cfg-ai-provider')?.value || '';
            const protocol = this.normalizeAiProtocol(aiTab.querySelector('#cfg-ai-protocol')?.value, provider);
            const baseUrl = aiTab.querySelector('#cfg-ai-baseurl')?.value || '';
            const authMode = this.normalizeAiAuthMode(aiTab.querySelector('#cfg-ai-authmode')?.value, protocol);
            const reuseEl = aiTab.querySelector('#cfg-ai-discover-use-saved-credentials');
            const useSavedCredentials = Boolean(reuseEl?.checked && !reuseEl.disabled && model.providerId);
            const request = useSavedCredentials
                ? {
                    useSavedCredentials: true,
                    providerId: model.providerId,
                    provider,
                    protocol,
                    baseUrl,
                    authMode
                }
                : {
                    useSavedCredentials: false,
                    providerId: null,
                    provider,
                    protocol,
                    baseUrl,
                    authMode,
                    apiKey: aiTab.querySelector('#cfg-ai-apikey')?.value || ''
                };
            let result;
            try {
                result = await settingsApi.discoverAiModels(request);
            } catch (err) {
                result = { ok: false, errorCode: 'request_failed', message: err.message, models: [] };
            }

            if (this.aiDiscoverState?.modelId !== modelId) return;
            this.aiDiscoverState = { ...this.aiDiscoverState, loading: false, result };
            this.refreshAiDiscoverPanel();
        }
        ,
        useDiscoveredAiModel(id) {
            const aiTab = this.container?.querySelector('[data-section="ai"]');
            const modelEl = aiTab?.querySelector('#cfg-ai-model');
            if (!modelEl) return;
            modelEl.value = id;
            modelEl.dispatchEvent(new Event('input', { bubbles: true }));
            const nameEl = aiTab.querySelector('#cfg-ai-name');
            if (nameEl && (!nameEl.value.trim() || nameEl.value === '新建模型')) {
                nameEl.value = id;
                nameEl.dispatchEvent(new Event('input', { bubbles: true }));
            }
            this.refreshAiDiscoverList();
            modelEl.classList.remove('is-just-updated');
            void modelEl.offsetWidth;
            modelEl.classList.add('is-just-updated');
        }
        ,
        refreshAiDiscoverList() {
            const listEl = this.container?.querySelector('#ai-discover-list');
            if (!listEl || !this.aiDiscoverState?.result?.ok) return;
            const model = this.aiModels.find(x => x.id === this.editingAiModelId);
            listEl.innerHTML = this.renderAiDiscoverListHtml(model);
        }
        ,
        async batchAddDiscoveredAiModels() {
            if (!this.requireCapability(Capabilities.AI_MODELS_CREATE)) return;
            const state = this.aiDiscoverState;
            const editing = this.aiModels.find(x => x.id === this.editingAiModelId);
            if (!state || !editing?.providerId || state.selected.size === 0) return;

            const lookup = new Map((state.result?.models || []).map(item => [item.id, item]));
            const aiTab = this.container?.querySelector('[data-section="ai"]');
            let ids = Array.from(state.selected);
            let usedForCurrent = 0;
            try {
                // 当前模型还没填模型 ID（典型场景：刚新建）时，把第一个勾选项作为当前模型，避免保存校验失败。
                const modelInput = aiTab?.querySelector('#cfg-ai-model');
                if (modelInput && !modelInput.value.trim()) {
                    this.useDiscoveredAiModel(ids[0]);
                    ids = ids.slice(1);
                    usedForCurrent = 1;
                }

                // 批量添加使用已保存的服务商连接，先保存当前表单以保证两者一致。
                if (this.hasPendingAiChanges()) {
                    await this._saveCurrentForm();
                }

                const result = ids.length > 0
                    ? await settingsApi.batchAddAiModels(editing.providerId, {
                        wireApi: aiTab?.querySelector('#cfg-ai-wireapi')?.value || null,
                        models: ids.map(id => ({ model: id, displayName: lookup.get(id)?.displayName || null }))
                    })
                    : { added: [], skipped: 0 };
                this.aiDiscoverState = { ...this.aiDiscoverState, selected: new Set() };
                await this.loadAiModels({ preserveEditingId: true });
                this.refreshAiTableAndForm();
                const added = (Array.isArray(result?.added) ? result.added.length : 0) + usedForCurrent;
                showToast(`已添加 ${added} 个模型${result?.skipped ? `，跳过 ${result.skipped} 个已存在` : ''}`, 'success');
            } catch (err) {
                showToast('批量添加失败: ' + err.message, 'error');
            }
        }
        ,
        updateAiDiscoverBatchButton() {
            const btn = this.container?.querySelector('#btn-ai-discover-batch');
            const state = this.aiDiscoverState;
            if (!btn || !state) return;
            const editing = this.aiModels.find(x => x.id === this.editingAiModelId);
            const canBatch = !!editing?.providerId && this.hasCapability(Capabilities.AI_MODELS_CREATE);
            btn.textContent = `批量添加所选 (${state.selected.size})`;
            const disabled = !canBatch || state.selected.size === 0;
            btn.disabled = disabled;
            btn.setAttribute('aria-disabled', String(disabled));
        }
        ,
        bindAiProviderToolEvents(aiTab) {
            aiTab.addEventListener('click', async (e) => {
                const btn = e.target.closest('button');
                if (!btn) return;
                if (btn.id === 'btn-ai-discover') {
                    await this.discoverAiModelsFromUpstream();
                } else if (btn.id === 'btn-ai-discover-close') {
                    this.aiDiscoverState = null;
                    this.refreshAiDiscoverPanel();
                } else if (btn.id === 'btn-ai-discover-batch') {
                    await this.batchAddDiscoveredAiModels();
                } else if (btn.id === 'btn-ai-discover-select-all' && this.aiDiscoverState?.result?.ok) {
                    const editing = this.aiModels.find(x => x.id === this.editingAiModelId);
                    const { matched, existing } = this.getFilteredDiscoveredAiModels(editing);
                    matched.slice(0, DISCOVER_RENDER_LIMIT).forEach(item => {
                        if (!existing.has(item.id.toLowerCase())) {
                            this.aiDiscoverState.selected.add(item.id);
                        }
                    });
                    this.refreshAiDiscoverList();
                    this.updateAiDiscoverBatchButton();
                } else if (btn.id === 'btn-ai-discover-clear' && this.aiDiscoverState) {
                    this.aiDiscoverState.selected.clear();
                    this.refreshAiDiscoverList();
                    this.updateAiDiscoverBatchButton();
                } else if (btn.dataset.discoverUse) {
                    this.useDiscoveredAiModel(btn.dataset.discoverUse);
                    showToast(`已设为当前模型：${btn.dataset.discoverUse}，点击“保存并应用该模型集”后生效`, 'info');
                }
            });

            aiTab.addEventListener('change', (e) => {
                const el = e.target;
                if (el?.id === 'ai-provider-template') {
                    this.applyAiProviderTemplate(el.value);
                    el.value = '';
                } else if (el?.id === 'cfg-ai-apikey-clear' && el.checked) {
                    const reuseEl = aiTab.querySelector('#cfg-ai-discover-use-saved-credentials');
                    if (reuseEl?.checked) reuseEl.checked = false;
                } else if (el?.id === 'cfg-ai-apikey' && String(el.value || '').trim().length > 0) {
                    const reuseEl = aiTab.querySelector('#cfg-ai-discover-use-saved-credentials');
                    if (reuseEl?.checked) reuseEl.checked = false;
                } else if (el?.dataset?.discoverModel && this.aiDiscoverState) {
                    const id = el.dataset.discoverModel;
                    if (el.checked) this.aiDiscoverState.selected.add(id);
                    else this.aiDiscoverState.selected.delete(id);
                    this.updateAiDiscoverBatchButton();
                }
            });

            aiTab.addEventListener('input', (e) => {
                if (e.target?.id === 'cfg-ai-apikey' && String(e.target.value || '').trim().length > 0) {
                    const reuseEl = aiTab.querySelector('#cfg-ai-discover-use-saved-credentials');
                    if (reuseEl?.checked) reuseEl.checked = false;
                }
                if (!this.aiDiscoverState) return;
                if (e.target?.id === 'ai-discover-search') {
                    this.aiDiscoverState.filter = e.target.value;
                    this.refreshAiDiscoverList();
                } else if (e.target?.id === 'cfg-ai-model') {
                    this.refreshAiDiscoverList();
                }
            });
        }
    });
}
