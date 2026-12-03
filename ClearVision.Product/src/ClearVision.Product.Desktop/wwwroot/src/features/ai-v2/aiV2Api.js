/**
 * Vision Agent V2 前端 API 客户端
 * 负责 /api/ai-v2/* 模型列表、会话、选图上传、Fetch SSE 流式对话、取消与鉴权结果图缓存。
 */

import httpClient from '../../core/messaging/httpClient.js';
import { getStoredToken } from '../auth/authStorage.js';

function getApiBaseUrl() {
    return String(httpClient.baseUrl || 'http://localhost:5000/api').replace(/\/+$/, '');
}

function getApiOrigin() {
    const baseUrl = getApiBaseUrl();
    return baseUrl.replace(/\/api$/i, '');
}

function buildAuthHeaders(extraHeaders = {}) {
    const headers = { ...extraHeaders };
    const token = getStoredToken();
    if (token) {
        headers['Authorization'] = `Bearer ${token}`;
    }
    return headers;
}

export function resolveApiUrl(pathOrUrl) {
    if (!pathOrUrl) {
        return '';
    }
    if (/^https?:\/\//i.test(pathOrUrl) || /^blob:/i.test(pathOrUrl) || /^data:/i.test(pathOrUrl)) {
        return pathOrUrl;
    }
    const origin = getApiOrigin();
    if (pathOrUrl.startsWith('/')) {
        return `${origin}${pathOrUrl}`;
    }
    return `${getApiBaseUrl()}/${pathOrUrl}`;
}

async function parseErrorMessage(response) {
    try {
        const text = await response.text();
        if (!text) {
            return `请求失败 (HTTP ${response.status})`;
        }
        try {
            const json = JSON.parse(text);
            return json.error || json.message || json.title || text;
        } catch {
            return text.slice(0, 300);
        }
    } catch {
        return `请求失败 (HTTP ${response.status})`;
    }
}

export async function listV2Models() {
    const data = await httpClient.get('/ai-v2/models');
    return Array.isArray(data?.models) ? data.models : [];
}

export async function createV2Session({ projectId = null, currentFlow = null, canvasFlowHash = null, sampleImagePath = null } = {}) {
    return await httpClient.post('/ai-v2/sessions', {
        projectId,
        currentFlow,
        canvasFlowHash,
        sampleImagePath
    });
}

export async function uploadV2ImageFile(sessionId, file) {
    const formData = new FormData();
    formData.append('file', file, file.name || 'sample.png');

    const response = await fetch(
        `${getApiBaseUrl()}/ai-v2/sessions/${encodeURIComponent(sessionId)}/attachments`,
        {
            method: 'POST',
            headers: buildAuthHeaders(),
            body: formData
        }
    );

    if (!response.ok) {
        throw new Error(await parseErrorMessage(response));
    }

    return await response.json();
}

export async function registerV2ImagePath(sessionId, filePath, fileName = null) {
    return await httpClient.post(`/ai-v2/sessions/${encodeURIComponent(sessionId)}/attachments`, {
        filePath,
        fileName
    });
}

export async function uploadV2ImageBase64(sessionId, dataBase64, fileName = 'paste.png') {
    return await httpClient.post(`/ai-v2/sessions/${encodeURIComponent(sessionId)}/attachments`, {
        dataBase64,
        fileName
    });
}

export async function cancelV2Turn(sessionId) {
    if (!sessionId) {
        return { cancelled: false };
    }
    try {
        return await httpClient.post(`/ai-v2/sessions/${encodeURIComponent(sessionId)}/cancel`, {});
    } catch {
        return { cancelled: false };
    }
}

/**
 * 解析并消费 Fetch SSE 流（支持标准 Authorization 请求头）。
 */
export async function streamV2Chat(sessionId, payload, { signal, onEvent } = {}) {
    const response = await fetch(
        `${getApiBaseUrl()}/ai-v2/sessions/${encodeURIComponent(sessionId)}/chat/stream`,
        {
            method: 'POST',
            headers: buildAuthHeaders({
                'Content-Type': 'application/json',
                'Accept': 'text/event-stream'
            }),
            body: JSON.stringify(payload || {}),
            signal
        }
    );

    if (!response.ok) {
        const err = new Error(await parseErrorMessage(response));
        err.status = response.status;
        throw err;
    }

    if (!response.body) {
        throw new Error('后端未返回流式响应体。');
    }

    const reader = response.body.getReader();
    const decoder = new TextDecoder('utf-8');
    let buffer = '';

    const dispatchBlock = (block) => {
        if (!block || !block.trim()) {
            return;
        }
        let eventName = 'message';
        const dataLines = [];

        const lines = block.split(/\r?\n/);
        for (const line of lines) {
            if (!line || line.startsWith(':')) {
                continue;
            }
            if (line.startsWith('event:')) {
                eventName = line.slice(6).trim();
            } else if (line.startsWith('data:')) {
                dataLines.push(line.slice(5).trimStart());
            }
        }

        if (dataLines.length === 0) {
            return;
        }

        const rawData = dataLines.join('\n');
        let parsed = null;
        try {
            parsed = JSON.parse(rawData);
        } catch {
            parsed = { kind: eventName, message: rawData };
        }

        const kind = parsed?.kind || eventName;
        onEvent?.(kind, parsed);
    };

    try {
        while (true) {
            const { value, done } = await reader.read();
            if (done) {
                break;
            }
            buffer += decoder.decode(value, { stream: true });

            // SSE 事件以空行分隔（\n\n 或 \r\n\r\n）
            const parts = buffer.split(/\r?\n\r?\n/);
            buffer = parts.pop() || '';
            for (const part of parts) {
                dispatchBlock(part);
            }
        }

        const remaining = buffer + decoder.decode();
        if (remaining.trim()) {
            dispatchBlock(remaining);
        }
    } finally {
        try {
            reader.releaseLock();
        } catch {
            // ignore
        }
    }
}

/**
 * 鉴权结果图 Blob ObjectURL 缓存（AuthMiddleware 仅识别 Header Token，不支持 <img> 直接直链）。
 */
export class AuthImageCache {
    constructor() {
        this._objectUrls = new Map();
        this._inFlight = new Map();
        this._disposed = false;
    }

    async load(imageUrl) {
        if (!imageUrl || this._disposed) {
            return '';
        }

        const resolved = resolveApiUrl(imageUrl);
        if (resolved.startsWith('blob:') || resolved.startsWith('data:')) {
            return resolved;
        }

        if (this._objectUrls.has(resolved)) {
            return this._objectUrls.get(resolved);
        }

        if (this._inFlight.has(resolved)) {
            return await this._inFlight.get(resolved);
        }

        const promise = (async () => {
            const response = await fetch(resolved, {
                method: 'GET',
                headers: buildAuthHeaders()
            });
            if (!response.ok) {
                throw new Error(`加载结果图失败 (HTTP ${response.status})`);
            }
            const blob = await response.blob();
            if (this._inFlight.get(resolved) !== promise) {
                return '';
            }
            const objectUrl = URL.createObjectURL(blob);
            this._objectUrls.set(resolved, objectUrl);
            return objectUrl;
        })();

        this._inFlight.set(resolved, promise);
        try {
            return await promise;
        } finally {
            if (this._inFlight.get(resolved) === promise) this._inFlight.delete(resolved);
        }
    }

    revoke(imageUrl) {
        const resolved = resolveApiUrl(imageUrl);
        const objectUrl = this._objectUrls.get(resolved);
        if (!objectUrl) return;
        URL.revokeObjectURL(objectUrl);
        this._objectUrls.delete(resolved);
    }

    revokeAll() {
        for (const url of this._objectUrls.values()) {
            try {
                URL.revokeObjectURL(url);
            } catch {
                // ignore
            }
        }
        this._objectUrls.clear();
        this._inFlight.clear();
    }

    dispose() {
        this._disposed = true;
        this.revokeAll();
    }
}
