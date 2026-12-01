export type LaunchUse = { projectId: string; itemId: string; lastUsed: number; weight: number };
const halfLife = 14 * 24 * 60 * 60 * 1000;
const limit = 64;
const storeName = 'entries';
const changed = 'luma:frequent-entries';

export function rankLaunches(entries: LaunchUse[], at: number): LaunchUse[] {
  const score = (entry: LaunchUse) => entry.weight * 2 ** (-Math.max(0, at - entry.lastUsed) / halfLife);
  return [...entries].sort((a, b) => score(b) - score(a) || b.lastUsed - a.lastUsed);
}

function database(): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const request = indexedDB.open('luma.launch-use', 1);
    request.onupgradeneeded = () => request.result.createObjectStore(storeName, { keyPath: ['projectId', 'itemId'] });
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error);
  });
}

export async function recordLaunch(projectId: string, itemId: string): Promise<void> {
  try {
    const db = await database();
    const transaction = db.transaction(storeName, 'readwrite');
    const store = transaction.objectStore(storeName);
    const read = store.getAll();
    read.onsuccess = () => {
      const old = read.result as LaunchUse[];
      const at = Date.now();
      const previous = old.find(row => row.projectId === projectId && row.itemId === itemId);
      const weight = previous ? 1 + previous.weight * 2 ** (-Math.max(0, at - previous.lastUsed) / halfLife) : 1;
      store.put({ projectId, itemId, lastUsed: at, weight });
      if (!previous && old.length >= limit) {
        for (const discarded of rankLaunches(old, at).slice(limit - 1)) store.delete([discarded.projectId, discarded.itemId]);
      }
    };
    transaction.oncomplete = () => { db.close(); window.dispatchEvent(new Event(changed)); };
    transaction.onabort = () => db.close();
  } catch { /* Optional ranking never blocks launching. */ }
}

export async function frequentEntries(): Promise<LaunchUse[]> {
  try {
    const db = await database();
    return await new Promise<LaunchUse[]>((resolve, reject) => {
      const tx = db.transaction(storeName);
      const req = tx.objectStore(storeName).getAll();
      req.onsuccess = () => resolve(rankLaunches(req.result as LaunchUse[], Date.now()));
      req.onerror = () => reject(req.error);
      tx.oncomplete = tx.onabort = () => db.close();
    });
  } catch { return []; }
}

export function subscribeLaunches(listener: () => void) {
  window.addEventListener(changed, listener);
  return () => window.removeEventListener(changed, listener);
}
