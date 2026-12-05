import { ApiError, captureApiSessionSnapshot, resolveApiBaseUrl } from '@/lib/apiClient';
import { translatePermissionErrorCode } from '@/lib/permissions';

export async function fetchCameraBlob(
  method: 'GET' | 'POST',
  path: string,
  body?: unknown,
  signal?: AbortSignal
): Promise<{ blob: Blob; headers: Headers }> {
  const { authToken } = captureApiSessionSnapshot();
  const headers: Record<string, string> = {
    ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}),
    ...(authToken ? { Authorization: `Bearer ${authToken}` } : {}),
  };

  let response: Response;
  try {
    response = await fetch(`${resolveApiBaseUrl()}${path}`, {
      method,
      headers,
      body: body !== undefined ? JSON.stringify(body) : undefined,
      signal,
    });
  } catch (err) {
    if (err instanceof DOMException && err.name === 'AbortError') throw err;
    throw new ApiError(err instanceof Error ? err.message : '网络请求失败，请检查本地服务状态');
  }

  if (!response.ok) {
    const rawText = await response.text();
    let parsed: Record<string, unknown> | null = null;
    try {
      parsed = rawText ? (JSON.parse(rawText) as Record<string, unknown>) : null;
    } catch {
      parsed = null;
    }
    const code = String(parsed?.code ?? parsed?.Code ?? parsed?.errorCode ?? '');
    const rawMsg = String(
      parsed?.error ?? parsed?.Error ?? parsed?.message ?? parsed?.Message ?? `请求失败 (HTTP ${response.status})`
    );
    const msg = response.status === 403 ? translatePermissionErrorCode(code, rawMsg) : rawMsg;
    throw new ApiError(msg, { status: response.status, code, payload: parsed });
  }

  const blob = await response.blob();
  if (!blob || blob.size === 0) throw new ApiError('相机预览接口未返回图像数据');
  return { blob, headers: response.headers };
}
