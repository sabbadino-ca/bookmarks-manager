// Client for the Bookmarks Manager API. The API key is kept in localStorage of this origin.

const KEY_STORAGE = 'bm.apiKey'

export const getApiKey = () => localStorage.getItem(KEY_STORAGE)
export const setApiKey = (key: string) => localStorage.setItem(KEY_STORAGE, key.trim())
export const clearApiKey = () => localStorage.removeItem(KEY_STORAGE)

export type RecapStatus = 'pending' | 'done' | 'failed'
export type RecapSource = 'page' | 'web_fetch' | 'title'

export interface TreeFolder { id: string; parentId: string | null; title: string; order: number }
export interface TreeBookmark {
  id: string; parentId: string; title: string; url: string; order: number
  recapStatus: RecapStatus | null; recapSource: RecapSource | null; recapError: string | null
}
export interface Tree { folders: TreeFolder[]; bookmarks: TreeBookmark[] }

export interface Recap {
  bookmarkId: string; status: RecapStatus; summary: string | null; tags: string[]
  language: string | null; source: RecapSource | null; truncated: boolean; error: string | null
  failedStep: 'page' | 'claude' | 'other' | null; errorDetails: string | null
  model: string | null; updatedAt: string
}

export interface BookmarkDoc { id: string; parentId: string; title: string; url: string }
export interface SearchHit { id: string; title: string; url: string; folderId: string; folderPath: string; reason: string }
export interface SearchResponse { searchId: string; sessionId: string | null; results: SearchHit[] }

export class ApiError extends Error {
  readonly status: number
  constructor(status: number, message: string) {
    super(message)
    this.status = status
  }
}

/** Called when the server answers 401: the UI goes back to the login page. */
let onUnauthorized: () => void = () => {}
export const setUnauthorizedHandler = (handler: () => void) => { onUnauthorized = handler }

async function request<T>(method: string, path: string, body?: unknown, init?: RequestInit, key = getApiKey(), notifyUnauthorized = true): Promise<T> {
  const response = await fetch(path, {
    ...init,
    method,
    headers: {
      'X-Api-Key': key ?? '',
      ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}),
    },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  })
  if (response.status === 401) {
    if (notifyUnauthorized) onUnauthorized()
    throw new ApiError(401, 'Invalid API key.')
  }
  if (!response.ok) {
    let message = `${response.status} ${response.statusText}`
    try {
      const problem = await response.json()
      if (problem?.title) message = problem.title
    } catch { /* not JSON */ }
    throw new ApiError(response.status, message)
  }
  if (response.status === 204 || response.status === 202) return undefined as T
  return (await response.json()) as T
}

export const api = {
  // Used by the login page to test a key: a 401 must not redirect.
  me: (key: string) => request<{ id: string }>('GET', '/api/me', undefined, undefined, key, false),
  tree: () => request<Tree>('GET', '/api/tree'),
  addBookmark: (url: string, title: string | null, parentId: string | null) =>
    request<{ bookmark: BookmarkDoc; duplicate: boolean }>('POST', '/api/bookmarks', { url, title, parentId }),
  addFolder: (title: string, parentId: string | null) => request<TreeFolder>('POST', '/api/folders', { title, parentId }),
  update: (id: string, change: { title?: string; url?: string }) => request<void>('PATCH', `/api/nodes/${id}`, change),
  move: (id: string, parentId: string | null, beforeId: string | null) =>
    request<void>('POST', `/api/nodes/${id}/move`, { parentId, beforeId }),
  remove: (id: string) => request<void>('DELETE', `/api/nodes/${id}`),
  recap: (id: string) => request<Recap>('GET', `/api/bookmarks/${id}/recap`),
  recapAgain: (id: string) => request<void>('POST', `/api/bookmarks/${id}/recap`),
  search: (query: string, folderId: string | null, searchId: string, signal?: AbortSignal) =>
    request<SearchResponse>('POST', '/api/search', { query, folderId, searchId }, { signal }),
  cancelSearch: (searchId: string) => request<void>('POST', `/api/search/${searchId}/cancel`),
  exportBlob: async () => {
    const response = await fetch('/api/export', { headers: { 'X-Api-Key': getApiKey() ?? '' } })
    if (!response.ok) throw new ApiError(response.status, 'Export failed.')
    const name = /filename="?([^";]+)"?/.exec(response.headers.get('Content-Disposition') ?? '')?.[1] ?? 'bookmarks.json'
    return { blob: await response.blob(), name }
  },
}
