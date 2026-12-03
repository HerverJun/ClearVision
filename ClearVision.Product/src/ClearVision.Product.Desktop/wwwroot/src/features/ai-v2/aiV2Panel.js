/**
 * ClearVision 桌面端视觉 Agent V2 面板
 * 聚焦单主线闭环：选图 -> 流式对话 -> 工具进度与沙盒实跑 -> 标注结果图查看 -> 手动应用到画布（带冲突保护） -> 一次撤销。
 */

import eventBus from '../../core/app/eventBus.js';
import webMessageBridge from '../../core/messaging/webMessageBridge.js';
import {
    AuthImageCache,
    cancelV2Turn,
    createV2Session,
    listV2Models,
    registerV2ImagePath,
    streamV2Chat,
    uploadV2ImageFile
} from './aiV2Api.js';

const PICK_PARAM_NAME = 'aiV2SampleImage';
let nextFilePickerId = 0;

const QUICK_PROMPTS = [
    {
        label: '计数并滤除噪点',
        text: '请分析这张样本图，搭建一套稳定的视觉检测流程统计图中目标零件的数量，先试跑看结果图，如有误检或漏检请调整参数并复跑确认。'
    },
    {
        label: '检测圆形并测量尺寸',
        text: '请在样本图上检测圆形目标并输出数量与关键位置/尺寸参数，搭好流程后实际试跑并查看标注图验证效果。'
    },
    {
        label: '基于当前画布调优',
        text: '请先读取当前画布上的已有流程，在这张样本图上试跑并查看结果图，诊断存在的问题并优化参数。'
    }
];

function escapeHtml(text) {
    return String(text ?? '')
        .replace(/&/g, '&amp;')
        .replace(/</g, '&lt;')
        .replace(/>/g, '&gt;')
        .replace(/"/g, '&quot;')
        .replace(/'/g, '&#39;');
}

/**
 * 轻量且安全的基础 Markdown 渲染（所有用户输入与模型输出先转义再格式化，防止 XSS）。
 */
function renderSafeMarkdown(rawText) {
    const source = String(rawText ?? '');
    if (!source) {
        return '';
    }

    const codeBlocks = [];
    const withPlaceholders = source.replace(/```([\w-]*)\n([\s\S]*?)```/g, (_, lang, code) => {
        const idx = codeBlocks.length;
        const safeLang = lang ? `<span class="aiv2-code-lang">${escapeHtml(lang)}</span>` : '';
        codeBlocks.push(`<pre class="aiv2-code-block">${safeLang}<code>${escapeHtml(code.replace(/\n$/, ''))}</code></pre>`);
        return `@@CODEBLOCK_${idx}@@`;
    });

    const lines = withPlaceholders.split(/\r?\n/);
    const htmlParts = [];
    let inUl = false;
    let inOl = false;

    const closeLists = () => {
        if (inUl) {
            htmlParts.push('</ul>');
            inUl = false;
        }
        if (inOl) {
            htmlParts.push('</ol>');
            inOl = false;
        }
    };

    const formatInline = (line) => {
        let escaped = escapeHtml(line);
        escaped = escaped.replace(/`([^`]+)`/g, '<code class="aiv2-inline-code">$1</code>');
        escaped = escaped.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>');
        return escaped;
    };

    for (const line of lines) {
        const trimmed = line.trim();
        const codeMatch = trimmed.match(/^@@CODEBLOCK_(\d+)@@$/);
        if (codeMatch) {
            closeLists();
            htmlParts.push(codeBlocks[Number(codeMatch[1])] || '');
            continue;
        }

        if (!trimmed) {
            closeLists();
            continue;
        }

        const headingMatch = trimmed.match(/^(#{1,4})\s+(.+)$/);
        if (headingMatch) {
            closeLists();
            const level = Math.min(4, headingMatch[1].length + 1);
            htmlParts.push(`<h${level} class="aiv2-md-heading">${formatInline(headingMatch[2])}</h${level}>`);
            continue;
        }

        const ulMatch = trimmed.match(/^[-*•]\s+(.+)$/);
        if (ulMatch) {
            if (inOl) {
                htmlParts.push('</ol>');
                inOl = false;
            }
            if (!inUl) {
                htmlParts.push('<ul class="aiv2-md-list">');
                inUl = true;
            }
            htmlParts.push(`<li>${formatInline(ulMatch[1])}</li>`);
            continue;
        }

        const olMatch = trimmed.match(/^\d+[.)]\s+(.+)$/);
        if (olMatch) {
            if (inUl) {
                htmlParts.push('</ul>');
                inUl = false;
            }
            if (!inOl) {
                htmlParts.push('<ol class="aiv2-md-list">');
                inOl = true;
            }
            htmlParts.push(`<li>${formatInline(olMatch[1])}</li>`);
            continue;
        }

        closeLists();
        htmlParts.push(`<p class="aiv2-md-p">${formatInline(line)}</p>`);
    }

    closeLists();
    return htmlParts.join('');
}

function roleLabel(role) {
    const normalized = String(role || '').toLowerCase();
    if (normalized === 'renderedoverlay') {
        return { text: '标注叠加图', cls: 'role-overlay' };
    }
    if (normalized === 'actualoutput') {
        return { text: '实际输出图', cls: 'role-output' };
    }
    return { text: '样本原图', cls: 'role-input' };
}

function formatOutputsSummary(outputs) {
    if (!outputs || typeof outputs !== 'object') {
        return '';
    }
    const entries = Object.entries(outputs)
        .filter(([, val]) => val !== null && val !== undefined && typeof val !== 'object')
        .slice(0, 5);
    return entries.map(([k, v]) => `${k}=${v}`).join(' · ');
}

function stableCanonicalStringify(value) {
    if (value === null || value === undefined) {
        return 'null';
    }
    if (typeof value !== 'object') {
        return JSON.stringify(value);
    }
    if (Array.isArray(value)) {
        return `[${value.map(item => stableCanonicalStringify(item)).join(',')}]`;
    }
    const keys = Object.keys(value).sort();
    return `{${keys.map(k => `${JSON.stringify(k)}:${stableCanonicalStringify(value[k])}`).join(',')}}`;
}

function computeSimpleHash(str) {
    let hash = 2166136261;
    for (let i = 0; i < str.length; i++) {
        hash ^= str.charCodeAt(i);
        hash = Math.imul(hash, 16777619);
    }
    return (hash >>> 0).toString(16);
}

export class AiV2Panel {
    constructor(containerId, flowCanvasService, options = {}) {
        this.containerId = containerId;
        this.container = document.getElementById(containerId);
        this.flowCanvasService = flowCanvasService;
        this.options = options;

        this.sessionId = null;
        this.sessionCreation = null;
        this.sessionGeneration = 0;
        this.imageSelection = 0;
        this.pendingFilePicker = null;
        this.boundProjectId = this.options.getCurrentProject?.()?.id || null;
        this._bindingSelfCreatedProject = false;
        this.models = [];
        this.selectedModelId = '';
        this.modelsLoaded = false;

        this.activeImage = null; // { imageId, fileName, filePath, width, height, imageUrl, previewUrl }
        this.isStreaming = false;
        this.abortController = null;
        this.turns = []; // [{ id, role: 'user'|'assistant', ... }]
        this.activeAssistantTurn = null;

        this.imageCache = new AuthImageCache();
        this.cleanupCallbacks = [];
        this.lightboxState = { open: false, src: '', title: '', meta: '', scale: 1 };
        this.disposed = false;

        this._renderShell();
        this._bindEvents();
        void this._refreshModels();
    }

    activate() {
        if (this.disposed) {
            return;
        }
        const currentProject = this.options.getCurrentProject?.() || null;
        const currentProjectId = currentProject?.id || null;
        if (currentProjectId !== this.boundProjectId) {
            this._handleProjectChanged(currentProject, { silent: false });
        } else {
            this._updateProjectContextBadge();
        }
        this._refreshAllCommitActions();
        if (!this.modelsLoaded) {
            void this._refreshModels();
        }
        this.els.input?.focus?.();
    }

    dispose() {
        if (this.disposed) {
            return;
        }
        this.disposed = true;
        this.sessionGeneration += 1;
        this.sessionCreation = null;
        this.pendingFilePicker = null;
        this.abortController?.abort?.();
        this.abortController = null;
        if (this.sessionId && this.isStreaming) {
            void cancelV2Turn(this.sessionId);
        }
        this.activeAssistantTurn = null;
        this.cleanupCallbacks.splice(0).forEach(fn => {
            try {
                fn();
            } catch {
                // ignore
            }
        });
        this._revokeActiveImagePreview();
        this.imageCache.dispose();
        if (this.container) {
            this.container.innerHTML = '';
        }
    }

    _toast(message, type = 'info') {
        if (typeof this.options.showToast === 'function') {
            this.options.showToast(message, type);
        } else {
            console.log(`[AiV2Panel][${type}] ${message}`);
        }
    }

    _getRawCanvas() {
        return this.flowCanvasService?.raw || this.flowCanvasService || null;
    }

    _getFlowEditorInteraction() {
        return this.options.getFlowEditorInteraction?.() || null;
    }

    _serializeCurrentCanvasFlow() {
        const canvas = this._getRawCanvas();
        if (!canvas || typeof canvas.serialize !== 'function') {
            return null;
        }
        try {
            const raw = canvas.serialize();
            const project = this.options.getCurrentProject?.() || null;
            const flowId = project?.flow?.id || project?.flow?.Id || raw?.id || raw?.Id || undefined;
            const flowName = project?.flow?.name || project?.flow?.Name || raw?.name || raw?.Name || project?.name || '当前画布流程';
            return {
                ...(flowId ? { id: flowId } : {}),
                name: flowName,
                operators: Array.isArray(raw?.operators) ? raw.operators : [],
                connections: Array.isArray(raw?.connections) ? raw.connections : [],
                decisionConfiguration: raw?.decisionConfiguration ?? null
            };
        } catch {
            return null;
        }
    }

    _captureCanvasBaseline() {
        const project = this.options.getCurrentProject?.() || null;
        const canvas = this._getRawCanvas();
        const flow = this._serializeCurrentCanvasFlow();
        const flowRevision = typeof canvas?.getFlowRevision === 'function'
            ? canvas.getFlowRevision()
            : (canvas?.flowRevision ?? 0);
        const persistenceRevision = project?.persistenceRevision ?? project?.PersistenceRevision ?? null;
        const canonicalFlowHash = computeSimpleHash(stableCanonicalStringify(flow || {}));
        return {
            projectId: project?.id || null,
            projectName: project?.name || '',
            persistenceRevision,
            flowRevision,
            canonicalFlowHash,
            flow
        };
    }

    _handleProjectChanged(project, { silent = true } = {}) {
        const nextProjectId = project?.id || null;
        if (this._bindingSelfCreatedProject) {
            this.boundProjectId = nextProjectId;
            this._updateProjectContextBadge();
            return;
        }

        if (nextProjectId === this.boundProjectId) {
            this._updateProjectContextBadge();
            return;
        }

        const hadSessionOrTurns = Boolean(this.sessionId || this.turns.length > 0 || this.activeImage);
        this.boundProjectId = nextProjectId;

        this._clearSession();
        this._updateProjectContextBadge();

        if (!silent && hadSessionOrTurns) {
            const label = project?.name ? `工程「${project.name}」` : '未命名画布';
            this._toast(`已切换到${label}，AI 会话已同步最新画布流程`, 'info');
        }
    }

    _renderShell() {
        if (!this.container) {
            return;
        }

        const quickPromptButtons = QUICK_PROMPTS.map((item, idx) => `
            <button type="button" class="aiv2-quick-chip" data-quick-index="${idx}">
                ${escapeHtml(item.label)}
            </button>
        `).join('');

        this.container.innerHTML = `
            <div class="aiv2-root" data-drag-over="false">
                <header class="aiv2-header">
                    <div class="aiv2-header-left">
                        <div class="aiv2-title-row">
                            <h2 class="aiv2-title">视觉流程助手</h2>
                            <span class="aiv2-badge">Agent V2</span>
                            <span class="aiv2-project-chip" id="aiv2-project-chip">当前画布</span>
                        </div>
                        <p class="aiv2-subtitle">选图描述目标，自动查算子、搭流程、沙盒试跑并看标注图调参，认可后再手动应用到画布。</p>
                    </div>
                    <div class="aiv2-header-actions">
                        <label class="aiv2-model-picker" title="选择用于视觉 Agent 的模型">
                            <span class="aiv2-model-label">模型</span>
                            <select id="aiv2-model-select" class="aiv2-select">
                                <option value="">加载模型中...</option>
                            </select>
                        </label>
                        <button type="button" id="aiv2-btn-refresh-models" class="aiv2-btn aiv2-btn-ghost" title="刷新模型列表">刷新</button>
                        <button type="button" id="aiv2-btn-new-session" class="aiv2-btn aiv2-btn-secondary">新建会话</button>
                        <button type="button" id="aiv2-btn-switch-legacy" class="aiv2-btn aiv2-btn-ghost" title="临时切回旧版 AI 面板">旧版 AI</button>
                    </div>
                </header>

                <main class="aiv2-messages" id="aiv2-messages" aria-live="polite">
                    <div class="aiv2-empty-state" id="aiv2-empty-state">
                        <div class="aiv2-empty-icon" aria-hidden="true">
                            <svg viewBox="0 0 24 24" width="28" height="28" fill="none" stroke="currentColor" stroke-width="1.7">
                                <rect x="3" y="4" width="18" height="14" rx="2.5"></rect>
                                <circle cx="8.5" cy="9.5" r="1.5"></circle>
                                <path d="M21 15l-4.5-4.5a1.5 1.5 0 0 0-2.1 0L9 16"></path>
                                <path d="M7 21h10"></path>
                            </svg>
                        </div>
                        <h3>给一张样本图，告诉我想测什么</h3>
                        <p>支持点击「选择样本图」、直接拖入图片到窗口，或在输入框按 <code>Ctrl+V</code> 粘贴截图。</p>
                        <div class="aiv2-quick-chips">${quickPromptButtons}</div>
                    </div>
                </main>

                <footer class="aiv2-composer-wrap">
                    <div class="aiv2-attachment-bar hidden" id="aiv2-attachment-bar"></div>
                    <div class="aiv2-composer">
                        <div class="aiv2-composer-tools">
                            <button type="button" id="aiv2-btn-pick-image" class="aiv2-btn aiv2-btn-secondary aiv2-btn-icon-text" title="选择本地样本图（PNG/JPG/BMP/WEBP）">
                                <svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="1.8">
                                    <rect x="3" y="4" width="18" height="16" rx="2"></rect>
                                    <circle cx="8.5" cy="9.5" r="1.5"></circle>
                                    <path d="M21 15l-5-5L5 20"></path>
                                </svg>
                                <span>选择样本图</span>
                            </button>
                            <input type="file" id="aiv2-file-input" class="hidden" accept="image/png,image/jpeg,image/bmp,image/webp,image/*" />
                            <span class="aiv2-composer-hint">Enter 发送 · Shift+Enter 换行 · 支持拖拽或 Ctrl+V 贴图</span>
                        </div>
                        <div class="aiv2-input-row">
                            <textarea
                                id="aiv2-input"
                                class="aiv2-textarea"
                                rows="2"
                                placeholder="例如：统计图中所有零件数量，过滤背景亮点噪点，跑完给我看标注结果图..."
                            ></textarea>
                            <button type="button" id="aiv2-btn-send" class="aiv2-btn aiv2-btn-primary aiv2-send-btn">发送</button>
                            <button type="button" id="aiv2-btn-stop" class="aiv2-btn aiv2-btn-danger aiv2-send-btn hidden">停止</button>
                        </div>
                    </div>
                </footer>

                <div class="aiv2-drop-overlay" aria-hidden="true">
                    <div class="aiv2-drop-card">松开鼠标即可作为样本图加入当前会话</div>
                </div>

                <div class="aiv2-lightbox hidden" id="aiv2-lightbox" role="dialog" aria-modal="true" aria-label="结果图放大查看">
                    <div class="aiv2-lightbox-backdrop" data-lightbox-close="true"></div>
                    <div class="aiv2-lightbox-dialog">
                        <div class="aiv2-lightbox-bar">
                            <div class="aiv2-lightbox-info">
                                <span class="aiv2-lightbox-title" id="aiv2-lightbox-title"></span>
                                <span class="aiv2-lightbox-meta" id="aiv2-lightbox-meta"></span>
                            </div>
                            <div class="aiv2-lightbox-controls">
                                <button type="button" class="aiv2-btn aiv2-btn-ghost" id="aiv2-lb-zoom-out">缩小</button>
                                <button type="button" class="aiv2-btn aiv2-btn-ghost" id="aiv2-lb-zoom-reset">100%</button>
                                <button type="button" class="aiv2-btn aiv2-btn-ghost" id="aiv2-lb-zoom-in">放大</button>
                                <button type="button" class="aiv2-btn aiv2-btn-secondary" data-lightbox-close="true">关闭 (Esc)</button>
                            </div>
                        </div>
                        <div class="aiv2-lightbox-stage" id="aiv2-lightbox-stage">
                            <img id="aiv2-lightbox-img" alt="结果图大图预览" />
                        </div>
                    </div>
                </div>
            </div>
        `;

        this.els = {
            root: this.container.querySelector('.aiv2-root'),
            projectChip: this.container.querySelector('#aiv2-project-chip'),
            modelSelect: this.container.querySelector('#aiv2-model-select'),
            btnRefreshModels: this.container.querySelector('#aiv2-btn-refresh-models'),
            btnNewSession: this.container.querySelector('#aiv2-btn-new-session'),
            btnSwitchLegacy: this.container.querySelector('#aiv2-btn-switch-legacy'),
            messages: this.container.querySelector('#aiv2-messages'),
            emptyState: this.container.querySelector('#aiv2-empty-state'),
            attachmentBar: this.container.querySelector('#aiv2-attachment-bar'),
            btnPickImage: this.container.querySelector('#aiv2-btn-pick-image'),
            fileInput: this.container.querySelector('#aiv2-file-input'),
            input: this.container.querySelector('#aiv2-input'),
            btnSend: this.container.querySelector('#aiv2-btn-send'),
            btnStop: this.container.querySelector('#aiv2-btn-stop'),
            lightbox: this.container.querySelector('#aiv2-lightbox'),
            lightboxTitle: this.container.querySelector('#aiv2-lightbox-title'),
            lightboxMeta: this.container.querySelector('#aiv2-lightbox-meta'),
            lightboxImg: this.container.querySelector('#aiv2-lightbox-img'),
            lightboxStage: this.container.querySelector('#aiv2-lightbox-stage'),
            lbZoomOut: this.container.querySelector('#aiv2-lb-zoom-out'),
            lbZoomReset: this.container.querySelector('#aiv2-lb-zoom-reset'),
            lbZoomIn: this.container.querySelector('#aiv2-lb-zoom-in')
        };

        this._updateProjectContextBadge();
    }

    _bindEvents() {
        const on = (target, eventName, handler) => {
            if (!target) return;
            target.addEventListener(eventName, handler);
            this.cleanupCallbacks.push(() => target.removeEventListener(eventName, handler));
        };

        on(this.els.modelSelect, 'change', () => {
            this.selectedModelId = this.els.modelSelect.value || '';
        });

        on(this.els.btnRefreshModels, 'click', () => {
            void this._refreshModels({ notify: true });
        });

        on(this.els.btnNewSession, 'click', () => {
            void this._resetSession();
        });

        on(this.els.btnSwitchLegacy, 'click', () => {
            if (this.isStreaming) {
                this._toast('请先停止当前生成再切换面板', 'warning');
                return;
            }
            this.options.onSwitchToLegacy?.();
        });

        on(this.els.btnPickImage, 'click', () => {
            if (this.isStreaming) return;
            const hasNativeWebView = Boolean(window.chrome?.webview && !webMessageBridge.mockMode);
            const selection = ++this.imageSelection;
            const parameterName = hasNativeWebView ? `${PICK_PARAM_NAME}-${++nextFilePickerId}` : null;
            this.pendingFilePicker = { selection, parameterName };
            if (hasNativeWebView) {
                webMessageBridge.sendMessage('PickFileCommand', {
                    parameterName,
                    filter: 'Image Files|*.png;*.jpg;*.jpeg;*.bmp;*.webp|All Files|*.*'
                });
            } else {
                this.els.fileInput.value = '';
                this.els.fileInput.click();
            }
        });

        on(this.els.fileInput, 'change', async (e) => {
            const file = e.target?.files?.[0];
            const picker = this.pendingFilePicker;
            if (!file || !picker || picker.parameterName !== null || picker.selection !== this.imageSelection) return;
            this.pendingFilePicker = null;
            await this._attachBrowserFile(file, picker.selection);
        });

        // 监听工程切换：切换工程后立即隔离旧会话与上下文，确保 Agent 读到新工程的画布流程
        const offProjectChanged = eventBus.on('project:changed', ({ project } = {}) => {
            this._handleProjectChanged(project || null, { silent: false });
        });
        this.cleanupCallbacks.push(offProjectChanged);

        // WebView2 原生选图返回
        const offFilePicked = webMessageBridge.on('FilePickedEvent', async (data) => {
            const payload = data?.payload || data || {};
            const picker = this.pendingFilePicker;
            if (!picker?.parameterName || payload.parameterName !== picker.parameterName ||
                picker.selection !== this.imageSelection) return;
            this.pendingFilePicker = null;
            if (payload.isCancelled || !payload.filePath) {
                return;
            }
            await this._attachLocalFilePath(String(payload.filePath).trim(), picker.selection);
        });
        this.cleanupCallbacks.push(offFilePicked);

        // 快捷提示词芯片
        on(this.els.messages, 'click', (e) => {
            const chip = e.target.closest?.('.aiv2-quick-chip');
            if (chip) {
                const idx = Number(chip.dataset.quickIndex);
                const prompt = QUICK_PROMPTS[idx];
                if (prompt && this.els.input) {
                    this.els.input.value = prompt.text;
                    this._autoResizeInput();
                    this.els.input.focus();
                }
                return;
            }

            // 结果图点击放大
            const thumb = e.target.closest?.('[data-lightbox-src]');
            if (thumb) {
                const src = thumb.dataset.lightboxSrc || thumb.querySelector('img')?.src || '';
                if (src) {
                    this._openLightbox(src, thumb.dataset.lightboxTitle || '结果图', thumb.dataset.lightboxMeta || '');
                }
                return;
            }

            // 手动应用到画布 / 撤销本次应用 / 去画布查看
            const applyBtn = e.target.closest?.('[data-action="apply-flow"]');
            if (applyBtn) {
                const turnId = applyBtn.dataset.turnId;
                void this._handleApplyTurnFlow(turnId);
                return;
            }

            const undoBtn = e.target.closest?.('[data-action="undo-flow"]');
            if (undoBtn) {
                const turnId = undoBtn.dataset.turnId;
                this._handleUndoTurnFlow(turnId);
                return;
            }

            const gotoBtn = e.target.closest?.('[data-action="goto-canvas"]');
            if (gotoBtn) {
                void this._handleGotoCanvas();
            }
        });

        // 输入框发送、自适应高度与粘贴截图
        on(this.els.input, 'input', () => this._autoResizeInput());
        on(this.els.input, 'keydown', (e) => {
            if (e.key === 'Enter' && !e.shiftKey && !e.isComposing && e.keyCode !== 229) {
                e.preventDefault();
                void this._handleSend();
            }
        });
        on(this.els.input, 'paste', async (e) => {
            const items = Array.from(e.clipboardData?.items || []);
            const imageItem = items.find(item => item.type && item.type.startsWith('image/'));
            if (!imageItem) {
                return;
            }
            const file = imageItem.getAsFile();
            if (file) {
                e.preventDefault();
                await this._attachBrowserFile(file);
            }
        });

        on(this.els.btnSend, 'click', () => {
            void this._handleSend();
        });
        on(this.els.btnStop, 'click', () => {
            void this._handleStop();
        });

        // 拖拽图片到整个面板
        let dragCounter = 0;
        on(this.els.root, 'dragenter', (e) => {
            if (!e.dataTransfer?.types?.includes?.('Files')) return;
            e.preventDefault();
            dragCounter += 1;
            this.els.root.dataset.dragOver = 'true';
        });
        on(this.els.root, 'dragover', (e) => {
            if (!e.dataTransfer?.types?.includes?.('Files')) return;
            e.preventDefault();
        });
        on(this.els.root, 'dragleave', () => {
            dragCounter = Math.max(0, dragCounter - 1);
            if (dragCounter === 0) {
                this.els.root.dataset.dragOver = 'false';
            }
        });
        on(this.els.root, 'drop', async (e) => {
            dragCounter = 0;
            this.els.root.dataset.dragOver = 'false';
            const files = Array.from(e.dataTransfer?.files || []);
            const imageFile = files.find(f => (f.type || '').startsWith('image/') || /\.(png|jpe?g|bmp|webp)$/i.test(f.name));
            if (!imageFile) return;
            e.preventDefault();
            await this._attachBrowserFile(imageFile);
        });

        // 灯箱控制
        on(this.els.lightbox, 'click', (e) => {
            if (e.target.closest?.('[data-lightbox-close="true"]')) {
                this._closeLightbox();
            }
        });
        on(this.els.lbZoomOut, 'click', () => this._setLightboxScale(this.lightboxState.scale - 0.25));
        on(this.els.lbZoomReset, 'click', () => this._setLightboxScale(1));
        on(this.els.lbZoomIn, 'click', () => this._setLightboxScale(this.lightboxState.scale + 0.25));
        on(this.els.lightboxStage, 'wheel', (e) => {
            if (!this.lightboxState.open) return;
            e.preventDefault();
            const delta = e.deltaY < 0 ? 0.15 : -0.15;
            this._setLightboxScale(this.lightboxState.scale + delta);
        });
        on(document, 'keydown', (e) => {
            if (e.key === 'Escape' && this.lightboxState.open) {
                this._closeLightbox();
            }
        });
    }

    _autoResizeInput() {
        const el = this.els.input;
        if (!el) return;
        el.style.height = 'auto';
        el.style.height = `${Math.min(180, Math.max(46, el.scrollHeight))}px`;
    }

    _updateProjectContextBadge() {
        if (!this.els.projectChip) return;
        const project = this.options.getCurrentProject?.() || null;
        if (project?.id) {
            this.els.projectChip.textContent = `当前工程：${project.name || project.id}`;
            this.els.projectChip.title = `工程 ID: ${project.id}`;
        } else {
            this.els.projectChip.textContent = '未打开工程（应用时自动创建）';
            this.els.projectChip.title = '当前画布尚未绑定工程，手动应用流程后会自动新建并保存工程';
        }
    }

    async _refreshModels({ notify = false } = {}) {
        try {
            const models = await listV2Models();
            this.models = models;
            this.modelsLoaded = true;
            this._renderModelSelect();
            if (notify) {
                this._toast(`已刷新模型列表（${models.length} 个已启用模型）`, 'success');
            }
        } catch (error) {
            console.error('[AiV2Panel] 加载模型列表失败:', error);
            if (this.els.modelSelect) {
                this.els.modelSelect.innerHTML = '<option value="">加载模型失败</option>';
            }
            if (notify) {
                this._toast(`加载模型列表失败: ${error?.message || error}`, 'error');
            }
        }
    }

    _renderModelSelect() {
        const select = this.els.modelSelect;
        if (!select) return;

        if (!this.models.length) {
            select.innerHTML = '<option value="">未配置启用模型（请前往设置）</option>';
            this.selectedModelId = '';
            return;
        }

        const supportedModels = this.models.filter(m => m.supportedByV2);
        const preferred =
            supportedModels.find(m => m.id === this.selectedModelId) ||
            supportedModels.find(m => m.isActive) ||
            supportedModels[0] ||
            this.models[0];

        this.selectedModelId = preferred?.supportedByV2 ? preferred.id : '';

        select.innerHTML = this.models.map(m => {
            const wireTag = m.wireApi ? ` · ${m.wireApi}` : '';
            const suffix = m.supportedByV2 ? `${wireTag}${m.isActive ? ' [默认]' : ''}` : ' [暂不支持协议]';
            const label = `${m.name || m.model} (${m.model}${suffix})`;
            const disabledAttr = m.supportedByV2 ? '' : 'disabled';
            const selectedAttr = m.id === this.selectedModelId ? 'selected' : '';
            return `<option value="${escapeHtml(m.id)}" ${disabledAttr} ${selectedAttr}>${escapeHtml(label)}</option>`;
        }).join('');
    }

    async _ensureSession() {
        const currentProject = this.options.getCurrentProject?.() || null;
        const currentProjectId = currentProject?.id || null;
        if (currentProjectId !== this.boundProjectId) {
            this._handleProjectChanged(currentProject, { silent: true });
        }

        if (this.sessionId) {
            return this.sessionId;
        }

        if (this.disposed) return null;
        if (this.sessionCreation) return this.sessionCreation;

        const generation = this.sessionGeneration;
        const baseline = this._captureCanvasBaseline();
        this.sessionCreation = createV2Session({
            projectId: baseline.projectId,
            currentFlow: baseline.flow,
            canvasFlowHash: baseline.canonicalFlowHash
        }).then(res => {
            if (generation !== this.sessionGeneration) return null;
            if (!res?.sessionId) {
                throw new Error('后端未返回有效会话 ID。');
            }
            this.sessionId = res.sessionId;
            return this.sessionId;
        }).finally(() => {
            if (generation === this.sessionGeneration) this.sessionCreation = null;
        });
        return this.sessionCreation;
    }

    _clearSession() {
        void this._handleStop();
        this.sessionGeneration += 1;
        this.sessionCreation = null;
        this.sessionId = null;
        this.turns = [];
        this.activeAssistantTurn = null;
        this.abortController = null;
        this._setStreamingUi(false);
        this._clearActiveImage();
        this._closeLightbox();
        this.imageCache.revokeAll();
        this._renderMessagesEmpty();
    }

    _resetSession() {
        this._clearSession();
        this._toast('已新建视觉助手会话', 'info');
    }

    _renderMessagesEmpty() {
        if (!this.els.messages) return;
        const quickPromptButtons = QUICK_PROMPTS.map((item, idx) => `
            <button type="button" class="aiv2-quick-chip" data-quick-index="${idx}">
                ${escapeHtml(item.label)}
            </button>
        `).join('');
        this.els.messages.innerHTML = `
            <div class="aiv2-empty-state" id="aiv2-empty-state">
                <div class="aiv2-empty-icon" aria-hidden="true">
                    <svg viewBox="0 0 24 24" width="28" height="28" fill="none" stroke="currentColor" stroke-width="1.7">
                        <rect x="3" y="4" width="18" height="14" rx="2.5"></rect>
                        <circle cx="8.5" cy="9.5" r="1.5"></circle>
                        <path d="M21 15l-4.5-4.5a1.5 1.5 0 0 0-2.1 0L9 16"></path>
                        <path d="M7 21h10"></path>
                    </svg>
                </div>
                <h3>给一张样本图，告诉我想测什么</h3>
                <p>支持点击「选择样本图」、直接拖入图片到窗口，或在输入框按 <code>Ctrl+V</code> 粘贴截图。</p>
                <div class="aiv2-quick-chips">${quickPromptButtons}</div>
            </div>
        `;
        this.els.emptyState = this.els.messages.querySelector('#aiv2-empty-state');
    }

    _revokeActiveImagePreview() {
        if (this.activeImage?.localObjectUrl) {
            try {
                URL.revokeObjectURL(this.activeImage.localObjectUrl);
            } catch {
                // ignore
            }
        }
    }

    _clearActiveImage() {
        this.imageSelection += 1;
        this.pendingFilePicker = null;
        this._revokeActiveImagePreview();
        this.activeImage = null;
        this._renderAttachmentBar();
    }

    _attachBrowserFile(file, selection = ++this.imageSelection) {
        return this._attachImage({ file, selection });
    }

    _attachLocalFilePath(filePath, selection) {
        return this._attachImage({ filePath, selection });
    }

    async _attachImage({ file, filePath, selection }) {
        const isCurrent = () => !this.disposed && selection === this.imageSelection;
        try {
            const sessionId = await this._ensureSession();
            if (!sessionId || !isCurrent()) return;
            const uploaded = file
                ? await uploadV2ImageFile(sessionId, file)
                : await registerV2ImagePath(sessionId, filePath);
            if (!isCurrent()) return;
            const localObjectUrl = file ? URL.createObjectURL(file) : '';
            const previewUrl = localObjectUrl || (uploaded.imageUrl ? await this.imageCache.load(uploaded.imageUrl) : '');
            if (!isCurrent()) {
                this.imageCache.revoke(uploaded.imageUrl);
                return;
            }
            this._revokeActiveImagePreview();
            this.activeImage = {
                imageId: uploaded.imageId,
                fileName: uploaded.fileName || file?.name || filePath?.split(/[\\/]/).pop() || 'sample.png',
                filePath: uploaded.filePath || filePath || '',
                width: uploaded.width || 0,
                height: uploaded.height || 0,
                imageUrl: uploaded.imageUrl || '',
                previewUrl,
                localObjectUrl
            };
            this._renderAttachmentBar();
            this._toast(`已选择样本图：${this.activeImage.fileName} (${this.activeImage.width}×${this.activeImage.height})`, 'success');
        } catch (error) {
            if (!isCurrent()) return;
            console.error('[AiV2Panel] 加载样本图失败:', error);
            this._toast(`加载本地样本图失败: ${error?.message || error}`, 'error');
        }
    }

    _renderAttachmentBar() {
        const bar = this.els.attachmentBar;
        if (!bar) return;

        if (!this.activeImage) {
            bar.classList.add('hidden');
            bar.innerHTML = '';
            return;
        }

        const img = this.activeImage;
        bar.classList.remove('hidden');
        bar.innerHTML = `
            <div class="aiv2-attachment-card">
                <button
                    type="button"
                    class="aiv2-attachment-thumb-btn"
                    id="aiv2-active-thumb-btn"
                    title="点击放大查看样本图"
                >
                    <img src="${escapeHtml(img.previewUrl)}" alt="${escapeHtml(img.fileName)}" />
                </button>
                <div class="aiv2-attachment-info">
                    <div class="aiv2-attachment-name">${escapeHtml(img.fileName)}</div>
                    <div class="aiv2-attachment-meta">${img.width} × ${img.height} · 本轮及后续试跑将默认使用此样本图</div>
                </div>
                <button type="button" class="aiv2-btn aiv2-btn-ghost aiv2-btn-xs" id="aiv2-btn-remove-image">移除</button>
            </div>
        `;

        bar.querySelector('#aiv2-btn-remove-image')?.addEventListener('click', () => {
            if (!this.isStreaming) {
                this._clearActiveImage();
            }
        });
        bar.querySelector('#aiv2-active-thumb-btn')?.addEventListener('click', () => {
            if (img.previewUrl) {
                this._openLightbox(img.previewUrl, img.fileName, `样本原图 · ${img.width}×${img.height}`);
            }
        });
    }

    _setStreamingUi(streaming) {
        this.isStreaming = streaming;
        this.els.btnSend?.classList.toggle('hidden', streaming);
        this.els.btnStop?.classList.toggle('hidden', !streaming);
        if (this.els.btnPickImage) {
            this.els.btnPickImage.disabled = streaming;
        }
        if (this.els.modelSelect) {
            this.els.modelSelect.disabled = streaming;
        }
        if (this.els.input) {
            this.els.input.disabled = streaming;
        }
    }

    async _handleStop() {
        if (!this.isStreaming) return;
        this.abortController?.abort?.();
        if (this.sessionId) {
            await cancelV2Turn(this.sessionId);
        }
    }

    async _handleSend() {
        if (this.isStreaming) return;
        const message = String(this.els.input?.value || '').trim();
        if (!message) {
            this._toast('请先输入你的视觉检测或调参需求', 'warning');
            this.els.input?.focus?.();
            return;
        }

        if (!this.selectedModelId) {
            this._toast('请先选择可用的 OpenAI 兼容模型（设置 -> AI 模型）', 'warning');
            return;
        }

        this.els.emptyState?.remove?.();
        this.els.emptyState = null;

        const generation = this.sessionGeneration;
        let sessionId;
        try {
            sessionId = await this._ensureSession();
        } catch (error) {
            if (generation === this.sessionGeneration) {
                this._toast(`初始化会话失败: ${error?.message || error}`, 'error');
            }
            return;
        }
        if (!sessionId || generation !== this.sessionGeneration || this.isStreaming) return;

        const baseline = this._captureCanvasBaseline();
        const turnImage = this.activeImage ? { ...this.activeImage } : null;

        this.els.input.value = '';
        this._autoResizeInput();

        // 渲染用户消息
        this._appendUserTurn(message, turnImage);

        // 准备助手流式卡片
        const assistantTurn = this._appendAssistantTurn(baseline);
        this.activeAssistantTurn = assistantTurn;
        this.abortController = new AbortController();
        this._setStreamingUi(true);

        try {
            await streamV2Chat(
                sessionId,
                {
                    message,
                    imageId: turnImage?.imageId || null,
                    projectId: baseline.projectId,
                    currentFlow: baseline.flow,
                    canvasFlowHash: baseline.canonicalFlowHash,
                    modelId: this.selectedModelId
                },
                {
                    signal: this.abortController.signal,
                    onEvent: (kind, payload) => {
                        if (this.activeAssistantTurn === assistantTurn) this._handleSseEvent(assistantTurn, kind, payload);
                    }
                }
            );
        } catch (error) {
            if (this.activeAssistantTurn !== assistantTurn) return;
            if (error?.name === 'AbortError') {
                assistantTurn.status = 'cancelled';
                this._appendStep(assistantTurn, 'cancelled', '已主动停止当前生成。');
            } else {
                console.error('[AiV2Panel] SSE 流异常:', error);
                assistantTurn.status = 'error';
                assistantTurn.errorMessage = error?.message || String(error);
                this._appendStep(assistantTurn, 'error', assistantTurn.errorMessage);
            }
            this._renderAssistantTurn(assistantTurn);
        } finally {
            if (this.activeAssistantTurn === assistantTurn) {
                if (assistantTurn.status === 'streaming') {
                    assistantTurn.status = 'done';
                    this._renderAssistantTurn(assistantTurn);
                }
                this.activeAssistantTurn = null;
                this.abortController = null;
                this._setStreamingUi(false);
                this.els.input?.focus?.();
            }
        }
    }

    _appendUserTurn(text, image) {
        const turn = {
            id: `u_${Date.now()}_${Math.random().toString(36).slice(2, 7)}`,
            role: 'user',
            text,
            image
        };
        this.turns.push(turn);

        const el = document.createElement('article');
        el.className = 'aiv2-turn aiv2-turn-user';
        el.innerHTML = `
            <div class="aiv2-user-bubble">
                ${image?.previewUrl ? `
                    <button
                        type="button"
                        class="aiv2-user-image-chip"
                        data-lightbox-src="${escapeHtml(image.previewUrl)}"
                        data-lightbox-title="${escapeHtml(image.fileName)}"
                        data-lightbox-meta="样本原图 · ${image.width}×${image.height}"
                    >
                        <img src="${escapeHtml(image.previewUrl)}" alt="${escapeHtml(image.fileName)}" />
                        <span>${escapeHtml(image.fileName)} (${image.width}×${image.height})</span>
                    </button>
                ` : ''}
                <div class="aiv2-user-text">${escapeHtml(text).replace(/\n/g, '<br>')}</div>
            </div>
        `;
        this.els.messages.appendChild(el);
        this._scrollToBottom();
    }

    _appendAssistantTurn(baseline) {
        const turn = {
            id: `a_${Date.now()}_${Math.random().toString(36).slice(2, 7)}`,
            role: 'assistant',
            status: 'streaming', // streaming | done | cancelled | error
            baseline,
            steps: [],
            parameterChanges: [],
            runs: [],
            images: [], // deduplicated by imageId
            visionSentIds: new Set(),
            text: '',
            errorMessage: '',
            modelName: '',
            commitId: null,
            flow: null,
            applied: false,
            element: null
        };
        this.turns.push(turn);

        const el = document.createElement('article');
        el.className = 'aiv2-turn aiv2-turn-assistant';
        el.dataset.turnId = turn.id;
        turn.element = el;
        this.els.messages.appendChild(el);
        this._renderAssistantTurn(turn);
        this._scrollToBottom();
        return turn;
    }

    _appendStep(turn, kind, message) {
        if (!message) return;
        turn.steps.push({ kind, message, ts: new Date().toLocaleTimeString() });
    }

    _upsertTurnImage(turn, imgDto, markVisionSent = false) {
        if (!imgDto?.imageId) return;
        if (markVisionSent) {
            turn.visionSentIds.add(imgDto.imageId);
        }
        const existing = turn.images.find(item => item.imageId === imgDto.imageId);
        if (existing) {
            Object.assign(existing, imgDto);
            if (markVisionSent) {
                existing.sentToModel = true;
            }
            return;
        }
        const record = {
            ...imgDto,
            sentToModel: markVisionSent || turn.visionSentIds.has(imgDto.imageId),
            objectUrl: '',
            loading: true,
            loadError: false
        };
        turn.images.push(record);
        if (imgDto.imageUrl) {
            void this.imageCache.load(imgDto.imageUrl)
                .then((url) => {
                    record.objectUrl = url;
                    record.loading = false;
                    this._updateImageCardInDom(turn, record);
                })
                .catch(() => {
                    record.loading = false;
                    record.loadError = true;
                    this._updateImageCardInDom(turn, record);
                });
        }
    }

    _handleSseEvent(turn, kind, payload) {
        switch (kind) {
            case 'canvas_synced':
            case 'user_image_attached':
            case 'tool_call':
            case 'flow_draft_updated':
                this._appendStep(turn, kind, payload?.message || '');
                break;

            case 'parameter_changed':
                if (payload?.change) {
                    turn.parameterChanges.push(payload.change);
                }
                this._appendStep(turn, kind, payload?.message || '已调整节点参数');
                break;

            case 'sandbox_run_completed':
                if (payload?.run) {
                    turn.runs.push(payload.run);
                    const images = Array.isArray(payload.run.images) ? payload.run.images : [];
                    for (const img of images) {
                        this._upsertTurnImage(turn, img, false);
                    }
                }
                this._appendStep(turn, kind, payload?.message || '沙盒试跑完成');
                break;

            case 'vision_image_sent':
                if (payload?.image) {
                    this._upsertTurnImage(turn, payload.image, true);
                }
                this._appendStep(turn, kind, payload?.message || '已将结果图回传给视觉模型审阅');
                break;

            case 'text_delta':
                turn.text += String(payload?.message || '');
                break;

            case 'done': {
                turn.status = 'done';
                const data = payload?.data || {};
                turn.modelName = data.model || '';
                turn.commitId = data.commitId || null;
                turn.flow = data.flow || null;
                if (!turn.text && data.assistantText) {
                    turn.text = data.assistantText;
                }
                break;
            }

            case 'cancelled':
                turn.status = 'cancelled';
                this._appendStep(turn, kind, payload?.message || '已停止当前生成。');
                break;

            case 'error':
                turn.status = 'error';
                turn.errorMessage = payload?.message || '发生未知错误';
                this._appendStep(turn, kind, turn.errorMessage);
                break;

            default:
                if (payload?.message) {
                    this._appendStep(turn, kind, payload.message);
                }
                break;
        }

        this._renderAssistantTurn(turn);
        this._scrollToBottom();
    }

    _renderAssistantTurn(turn) {
        const el = turn.element;
        if (!el) return;

        const isStreaming = turn.status === 'streaming';
        const statusText = isStreaming
            ? 'Agent 正在思考与执行工具...'
            : (turn.status === 'error'
                ? '运行中断'
                : (turn.status === 'cancelled' ? '已停止' : (turn.modelName ? `已完成 · ${turn.modelName}` : '已完成')));

        const summaryParts = [];
        if (turn.steps.length > 0) summaryParts.push(`步骤 ${turn.steps.length}`);
        if (turn.runs.length > 0) summaryParts.push(`沙盒试跑 ${turn.runs.length} 次`);
        if (turn.parameterChanges.length > 0) summaryParts.push(`调参 ${turn.parameterChanges.length} 项`);
        if (turn.images.length > 0) summaryParts.push(`结果图 ${turn.images.length} 张`);
        const progressSummary = summaryParts.length > 0 ? summaryParts.join(' · ') : '准备中';

        const stepsHtml = turn.steps.map(step => `
            <li class="aiv2-step-item aiv2-step-${escapeHtml(step.kind)}">
                <span class="aiv2-step-dot" aria-hidden="true"></span>
                <span class="aiv2-step-text">${escapeHtml(step.message)}</span>
                <span class="aiv2-step-time">${escapeHtml(step.ts)}</span>
            </li>
        `).join('');

        const paramDiffHtml = turn.parameterChanges.length > 0 ? `
            <div class="aiv2-diff-strip">
                <div class="aiv2-sub-title">参数调整记录</div>
                <div class="aiv2-diff-list">
                    ${turn.parameterChanges.map(ch => `
                        <span class="aiv2-diff-pill">
                            <strong>${escapeHtml(ch.nodeAlias)}.${escapeHtml(ch.parameterName)}</strong>
                            <span class="aiv2-diff-old">${escapeHtml(ch.oldValue)}</span>
                            <span class="aiv2-diff-arrow">→</span>
                            <span class="aiv2-diff-new">${escapeHtml(ch.newValue)}</span>
                        </span>
                    `).join('')}
                </div>
            </div>
        ` : '';

        const runsHtml = turn.runs.length > 0 ? `
            <div class="aiv2-runs-strip">
                <div class="aiv2-sub-title">沙盒试跑记录</div>
                <div class="aiv2-run-cards">
                    ${turn.runs.map(run => {
                        const nodeSummaries = (run.nodes || [])
                            .map(n => {
                                const outStr = formatOutputsSummary(n.outputs);
                                return outStr ? `${n.nodeAlias}(${outStr})` : '';
                            })
                            .filter(Boolean)
                            .join(' | ');
                        return `
                            <div class="aiv2-run-card ${run.isSuccess ? 'is-ok' : 'is-fail'}">
                                <span class="aiv2-run-badge">#${run.runIndex} ${run.isSuccess ? '成功' : '失败'}</span>
                                <span class="aiv2-run-time">${run.executionTimeMs} ms</span>
                                <span class="aiv2-run-metrics">${escapeHtml(nodeSummaries || run.errorMessage || '无数值输出')}</span>
                            </div>
                        `;
                    }).join('')}
                </div>
            </div>
        ` : '';

        const galleryHtml = turn.images.length > 0 ? `
            <div class="aiv2-gallery">
                <div class="aiv2-sub-title">沙盒结果图（点击可放大查看）</div>
                <div class="aiv2-gallery-grid">
                    ${turn.images.map(img => this._renderImageCardHtml(img)).join('')}
                </div>
            </div>
        ` : '';

        const bodyHtml = turn.text
            ? `<div class="aiv2-markdown ${isStreaming ? 'is-streaming' : ''}">${renderSafeMarkdown(turn.text)}</div>`
            : (isStreaming ? '<div class="aiv2-thinking-line">正在分析图像并调用算子工具...</div>' : '');

        const errorHtml = turn.errorMessage
            ? `<div class="aiv2-error-banner">${escapeHtml(turn.errorMessage)}</div>`
            : '';

        const commitBarHtml = this._renderCommitBarHtml(turn);

        // 保留用户是否手动折叠了详情的状态
        const existingDetails = el.querySelector('details.aiv2-trace');
        const shouldOpenTrace = existingDetails ? existingDetails.open : (isStreaming || turn.steps.length <= 6);

        el.innerHTML = `
            <div class="aiv2-assistant-card">
                <div class="aiv2-assistant-meta">
                    <span class="aiv2-status-dot status-${escapeHtml(turn.status)}"></span>
                    <span class="aiv2-status-text">${escapeHtml(statusText)}</span>
                </div>

                ${turn.steps.length > 0 ? `
                    <details class="aiv2-trace" ${shouldOpenTrace ? 'open' : ''}>
                        <summary class="aiv2-trace-summary">
                            <span>执行过程</span>
                            <span class="aiv2-trace-meta">${escapeHtml(progressSummary)}</span>
                        </summary>
                        <ul class="aiv2-step-list">${stepsHtml}</ul>
                    </details>
                ` : ''}

                ${paramDiffHtml}
                ${runsHtml}
                ${galleryHtml}
                ${bodyHtml}
                ${errorHtml}
                ${commitBarHtml}
            </div>
        `;
    }

    _renderImageCardHtml(img) {
        const badge = roleLabel(img.role);
        const title = `#${img.runIndex} ${img.nodeName || img.nodeAlias} (${img.operatorType})`;
        const meta = `${badge.text} · ${img.width}×${img.height}${img.note ? ` · ${img.note}` : ''}`;
        const thumbBody = img.objectUrl
            ? `<img src="${escapeHtml(img.objectUrl)}" alt="${escapeHtml(title)}" />`
            : `<div class="aiv2-img-placeholder">${img.loadError ? '加载失败' : '加载图像中...'}</div>`;

        return `
            <button
                type="button"
                class="aiv2-image-card"
                data-image-id="${escapeHtml(img.imageId)}"
                data-lightbox-src="${escapeHtml(img.objectUrl || '')}"
                data-lightbox-title="${escapeHtml(title)}"
                data-lightbox-meta="${escapeHtml(meta)}"
            >
                <div class="aiv2-image-frame">${thumbBody}</div>
                <div class="aiv2-image-caption">
                    <div class="aiv2-image-badges">
                        <span class="aiv2-role-badge ${badge.cls}">${badge.text}</span>
                        ${img.sentToModel ? '<span class="aiv2-seen-badge">模型已看</span>' : ''}
                    </div>
                    <div class="aiv2-image-title" title="${escapeHtml(title)}">${escapeHtml(title)}</div>
                    <div class="aiv2-image-size">${img.width}×${img.height}</div>
                </div>
            </button>
        `;
    }

    _updateImageCardInDom(turn, img) {
        const card = turn.element?.querySelector?.(`[data-image-id="${CSS.escape(img.imageId)}"]`);
        if (!card) return;
        card.dataset.lightboxSrc = img.objectUrl || '';
        const frame = card.querySelector('.aiv2-image-frame');
        if (frame) {
            frame.innerHTML = img.objectUrl
                ? `<img src="${escapeHtml(img.objectUrl)}" alt="${escapeHtml(img.nodeName || img.nodeAlias)}" />`
                : `<div class="aiv2-img-placeholder">${img.loadError ? '加载失败' : '加载图像中...'}</div>`;
        }
    }

    _renderCommitBarHtml(turn) {
        if (turn.status !== 'done' || !turn.flow || !turn.commitId) {
            return '';
        }

        const opCount = Array.isArray(turn.flow.operators) ? turn.flow.operators.length : 0;
        const connCount = Array.isArray(turn.flow.connections) ? turn.flow.connections.length : 0;
        if (opCount === 0) {
            return '';
        }

        const interaction = this._getFlowEditorInteraction();
        const canUndoThisCommit = Boolean(turn.applied && interaction?.canUndoCommit?.(turn.commitId));
        const applyLabel = turn.applied ? '已应用到画布' : '应用到画布';

        return `
            <div class="aiv2-commit-bar" data-commit-bar-turn="${escapeHtml(turn.id)}">
                <div class="aiv2-commit-info">
                    <strong>可应用流程草稿</strong>
                    <span>${opCount} 个算子 · ${connCount} 条连线${turn.parameterChanges.length ? ` · 调参 ${turn.parameterChanges.length} 处` : ''}</span>
                </div>
                <div class="aiv2-commit-actions">
                    <button
                        type="button"
                        class="aiv2-btn ${turn.applied ? 'aiv2-btn-secondary' : 'aiv2-btn-primary'}"
                        data-action="apply-flow"
                        data-turn-id="${escapeHtml(turn.id)}"
                        ${turn.applied ? 'disabled' : ''}
                    >${applyLabel}</button>
                    ${turn.applied ? `
                        <button
                            type="button"
                            class="aiv2-btn aiv2-btn-secondary"
                            data-action="undo-flow"
                            data-turn-id="${escapeHtml(turn.id)}"
                            ${canUndoThisCommit ? '' : 'disabled title="画布已有后续编辑，请切换到画布使用 Ctrl+Z"'}
                        >撤销本次应用</button>
                        <button
                            type="button"
                            class="aiv2-btn aiv2-btn-ghost"
                            data-action="goto-canvas"
                        >去画布查看</button>
                    ` : ''}
                </div>
            </div>
        `;
    }

    _refreshAllCommitActions() {
        for (const turn of this.turns) {
            if (turn.role !== 'assistant' || !turn.commitId || !turn.element) {
                continue;
            }
            const interaction = this._getFlowEditorInteraction();
            // 如果用户已在画布按 Ctrl+Z 撤销了这次提交，自动恢复按钮为可再次应用
            if (turn.applied && interaction && !interaction._appliedCommitIds?.has?.(turn.commitId)) {
                turn.applied = false;
            }
            const oldBar = turn.element.querySelector(`[data-commit-bar-turn="${CSS.escape(turn.id)}"]`);
            if (oldBar) {
                oldBar.outerHTML = this._renderCommitBarHtml(turn);
            }
        }
    }

    async _handleApplyTurnFlow(turnId) {
        const turn = this.turns.find(t => t.id === turnId);
        if (!turn || !turn.flow || !turn.commitId) {
            return;
        }

        const interaction = this._getFlowEditorInteraction();
        if (!interaction || typeof interaction.applyFlowTransaction !== 'function') {
            this._toast('画布编辑器未就绪，无法应用流程', 'error');
            return;
        }

        // 1. 冲突与工程切换校验
        const current = this._captureCanvasBaseline();
        const baseline = turn.baseline || {};

        if (baseline.projectId && current.projectId !== baseline.projectId) {
            const targetLabel = current.projectName || '当前未命名画布';
            const confirmed = window.confirm(
                `该流程在工程「${baseline.projectName || baseline.projectId}」期间生成，当前已切换到「${targetLabel}」。\n是否仍要覆盖应用到当前画布？（应用后可一键撤销）`
            );
            if (!confirmed) {
                this._toast('已取消应用：工程已切换', 'info');
                return;
            }
        } else if (!baseline.projectId && current.projectId) {
            const confirmed = window.confirm(
                `当前已打开工程「${current.projectName || current.projectId}」，而该流程是在未打开工程时生成的。\n是否覆盖应用到当前工程画布？（应用后可一键撤销）`
            );
            if (!confirmed) {
                this._toast('已取消应用', 'info');
                return;
            }
        } else if (
            baseline.canonicalFlowHash &&
            current.canonicalFlowHash !== baseline.canonicalFlowHash
        ) {
            const confirmed = window.confirm(
                '生成期间画布内容已被手动修改。\n是否用此 AI 流程覆盖当前画布？（应用后可点击「撤销本次应用」或按 Ctrl+Z 一次还原）'
            );
            if (!confirmed) {
                this._toast('已保留当前画布修改', 'info');
                return;
            }
        }

        // 2. 单次事务应用到画布
        try {
            const result = interaction.applyFlowTransaction(turn.flow, {
                commitId: turn.commitId,
                source: 'ai-v2'
            });

            if (result.duplicate) {
                turn.applied = true;
                this._refreshAllCommitActions();
                this._toast('该版本流程已应用到当前画布，无需重复提交', 'info');
                return;
            }

            turn.applied = true;
            this._refreshAllCommitActions();
            this._toast('流程已应用到画布（支持一次撤销还原）', 'success');

            // 3. 若尚未绑定工程，自动在后台建工程保存（保留撤销历史且不强行切离 AI 面板）
            if (!current.projectId && typeof this.options.ensureProjectForAppliedFlow === 'function') {
                this._bindingSelfCreatedProject = true;
                try {
                    const createdProject = await this.options.ensureProjectForAppliedFlow(result.flow || turn.flow, {
                        projectName: `AI流程_${new Date().toISOString().slice(0, 19).replace(/[:T]/g, '-')}`,
                        description: '由 Vision Agent V2 生成并验证。'
                    });
                    if (createdProject?.id) {
                        this.boundProjectId = createdProject.id;
                    }
                } finally {
                    this._bindingSelfCreatedProject = false;
                }
                this._updateProjectContextBadge();
                this._refreshAllCommitActions();
            }
        } catch (error) {
            console.error('[AiV2Panel] 应用流程到画布失败:', error);
            this._toast(`应用到画布失败: ${error?.message || error}`, 'error');
        }
    }

    _handleUndoTurnFlow(turnId) {
        const turn = this.turns.find(t => t.id === turnId);
        if (!turn || !turn.commitId) return;

        const interaction = this._getFlowEditorInteraction();
        if (!interaction?.undoCommit?.(turn.commitId)) {
            this._toast('画布在本次应用后已有新编辑，请切换到画布使用 Ctrl+Z 逐步撤销', 'warning');
            this._refreshAllCommitActions();
            return;
        }

        turn.applied = false;
        this._refreshAllCommitActions();
    }

    async _handleGotoCanvas() {
        await this.options.switchView?.('flow');
        const canvas = this._getRawCanvas();
        if (!canvas || !canvas.nodes || canvas.nodes.size === 0) {
            return;
        }

        // 等两帧确保画布容器显隐切换与 Resize 完成，再将全部生成节点居中适配到可视区域
        requestAnimationFrame(() => {
            canvas.resize?.();
            requestAnimationFrame(() => {
                const viewW = canvas._logicalWidth || canvas.canvas?.clientWidth || 0;
                const viewH = canvas._logicalHeight || canvas.canvas?.clientHeight || 0;
                if (viewW <= 0 || viewH <= 0 || !canvas.nodes?.size) {
                    return;
                }

                let minX = Infinity;
                let minY = Infinity;
                let maxX = -Infinity;
                let maxY = -Infinity;
                for (const node of canvas.nodes.values()) {
                    const nx = Number(node.x) || 0;
                    const ny = Number(node.y) || 0;
                    const nw = Number(node.width) || 140;
                    const nh = Number(node.height) || 80;
                    minX = Math.min(minX, nx);
                    minY = Math.min(minY, ny);
                    maxX = Math.max(maxX, nx + nw);
                    maxY = Math.max(maxY, ny + nh);
                }

                const contentW = Math.max(1, maxX - minX);
                const contentH = Math.max(1, maxY - minY);
                const padding = 48;
                const scaleX = (viewW - padding * 2) / contentW;
                const scaleY = (viewH - padding * 2) / contentH;
                const nextScale = Math.max(0.45, Math.min(1, Math.min(scaleX, scaleY)));

                canvas.scale = nextScale;
                canvas.offset = {
                    x: Math.round((viewW - contentW * nextScale) / 2 - minX * nextScale),
                    y: Math.round((viewH - contentH * nextScale) / 2 - minY * nextScale)
                };
                canvas.invalidate?.();
                canvas.notifyViewStateChanged?.();
            });
        });
    }

    _openLightbox(src, title, meta) {
        this.lightboxState = { open: true, src, title, meta, scale: 1 };
        if (this.els.lightboxTitle) this.els.lightboxTitle.textContent = title || '结果图预览';
        if (this.els.lightboxMeta) this.els.lightboxMeta.textContent = meta || '';
        if (this.els.lightboxImg) {
            this.els.lightboxImg.src = src;
            this.els.lightboxImg.style.transform = 'scale(1)';
        }
        this.els.lightbox?.classList.remove('hidden');
    }

    _closeLightbox() {
        this.lightboxState.open = false;
        this.els.lightbox?.classList.add('hidden');
        if (this.els.lightboxImg) {
            this.els.lightboxImg.src = '';
        }
    }

    _setLightboxScale(nextScale) {
        const clamped = Math.min(4, Math.max(0.25, Number(nextScale) || 1));
        this.lightboxState.scale = clamped;
        if (this.els.lightboxImg) {
            this.els.lightboxImg.style.transform = `scale(${clamped})`;
        }
        if (this.els.lbZoomReset) {
            this.els.lbZoomReset.textContent = `${Math.round(clamped * 100)}%`;
        }
    }

    _scrollToBottom() {
        const container = this.els.messages;
        if (!container) return;
        requestAnimationFrame(() => {
            container.scrollTop = container.scrollHeight;
        });
    }
}

export default AiV2Panel;
