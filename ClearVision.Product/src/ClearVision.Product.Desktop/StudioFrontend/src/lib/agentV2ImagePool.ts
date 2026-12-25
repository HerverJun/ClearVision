import { fetchAgentV2ImageBlobUrl } from '@/lib/agentV2Client';

const safeRevoke = (url: string): void => {
  try {
    URL.revokeObjectURL(url);
  } catch {
    /* ignore */
  }
};

/** 管理 Agent V2 认证结果图与本地上传预览图的 ObjectURL 生命周期，避免内存泄漏与会话切换串图。 */
export function createAgentV2ImagePool() {
  let generation = 0;
  const objectUrlCache = new Map<string, string>();
  const localObjectUrls = new Set<string>();
  const inFlightLoads = new Map<string, Promise<string>>();

  function trackLocalUrl(url: string): void {
    if (url) localObjectUrls.add(url);
  }

  async function createLocalPreviewUrl(file: Blob): Promise<string> {
    let source: Blob = file;
    if (typeof file.arrayBuffer === 'function') {
      try {
        const buffer = await file.arrayBuffer();
        source = new Blob([buffer], { type: file.type || 'image/png' });
      } catch {
        source = file;
      }
    }
    const url = URL.createObjectURL(source);
    trackLocalUrl(url);
    return url;
  }

  function revokeLocalUrl(url?: string): void {
    if (!url) return;
    localObjectUrls.delete(url);
    safeRevoke(url);
  }

  function releaseUnreferencedLocal(url: string | undefined, isReferenced: (u: string) => boolean): void {
    if (!url || !localObjectUrls.has(url) || isReferenced(url)) return;
    localObjectUrls.delete(url);
    safeRevoke(url);
  }

  function revokeAll(): void {
    generation += 1;
    objectUrlCache.forEach(safeRevoke);
    localObjectUrls.forEach(safeRevoke);
    objectUrlCache.clear();
    localObjectUrls.clear();
    inFlightLoads.clear();
  }

  async function loadAuthenticatedImage(imageUrl: string): Promise<string> {
    const key = String(imageUrl ?? '').trim();
    if (!key) return '';
    if (objectUrlCache.has(key)) return objectUrlCache.get(key)!;
    if (inFlightLoads.has(key)) return await inFlightLoads.get(key)!;
    const gen = generation;
    const flight = fetchAgentV2ImageBlobUrl(key)
      .then((url) => {
        if (!url) return '';
        if (gen !== generation) {
          safeRevoke(url);
          return '';
        }
        objectUrlCache.set(key, url);
        return url;
      })
      .finally(() => {
        if (inFlightLoads.get(key) === flight) inFlightLoads.delete(key);
      });
    inFlightLoads.set(key, flight);
    return await flight;
  }

  return { trackLocalUrl, createLocalPreviewUrl, revokeLocalUrl, releaseUnreferencedLocal, revokeAll, loadAuthenticatedImage };
}
