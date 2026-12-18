import type { Tree, TreeBookmark, TreeFolder } from './api'

export const INBOX_ID = 'inbox'

/** Node of the tree view (react-arborist). Folders have `children`, bookmarks do not. */
export interface ViewNode {
  id: string
  name: string
  kind: 'folder' | 'bookmark'
  parentId: string | null
  order: number
  url?: string
  recapStatus?: TreeBookmark['recapStatus']
  recapSource?: TreeBookmark['recapSource']
  recapError?: TreeBookmark['recapError']
  children?: ViewNode[]
}

export function buildViewTree(tree: Tree): ViewNode[] {
  const byParent = new Map<string | null, ViewNode[]>()
  const add = (node: ViewNode) => byParent.set(node.parentId, [...(byParent.get(node.parentId) ?? []), node])
  for (const f of tree.folders) add({ id: f.id, name: f.title, kind: 'folder', parentId: f.parentId, order: f.order })
  for (const b of tree.bookmarks)
    add({
      id: b.id, name: b.title, kind: 'bookmark', parentId: b.parentId, order: b.order, url: b.url,
      recapStatus: b.recapStatus, recapSource: b.recapSource, recapError: b.recapError,
    })
  const sorted = (parentId: string | null): ViewNode[] =>
    (byParent.get(parentId) ?? [])
      .sort((a, b) => a.order - b.order)
      .map((n) => (n.kind === 'folder' ? { ...n, children: sorted(n.id) } : n))
  return sorted(null)
}

/** "Dev / C#" for a folder id. */
export function folderPath(folders: TreeFolder[], folderId: string | null): string {
  const byId = new Map(folders.map((f) => [f.id, f]))
  const parts: string[] = []
  let current = folderId ? byId.get(folderId) : undefined
  let guard = 0
  while (current && guard++ < 1000) {
    parts.unshift(current.title)
    current = current.parentId ? byId.get(current.parentId) : undefined
  }
  return parts.length ? parts.join(' / ') : 'All folders'
}

/** All folders with their path, sorted by path. Folders in `excludeSubtreeOf` (and the folder itself) are left out. */
export function folderOptions(folders: TreeFolder[], excludeSubtreeOf?: string) {
  const byId = new Map(folders.map((f) => [f.id, f]))
  const isInside = (id: string | null, ancestor: string) => {
    let guard = 0
    while (id && guard++ < 1000) {
      if (id === ancestor) return true
      id = byId.get(id)?.parentId ?? null
    }
    return false
  }
  return folders
    .filter((f) => !excludeSubtreeOf || !isInside(f.id, excludeSubtreeOf))
    .map((f) => ({ value: f.id, label: folderPath(folders, f.id) }))
    .sort((a, b) => a.label.localeCompare(b.label))
}

/** Android apps often put the shared URL inside `text`. Returns the first http(s) URL found. */
export function firstUrl(...values: (string | null | undefined)[]): string | null {
  for (const v of values) {
    if (!v) continue
    const match = /https?:\/\/[^\s<>"']+/i.exec(v)
    if (match) return match[0].replace(/[).,;!?]+$/, '')
  }
  return null
}
