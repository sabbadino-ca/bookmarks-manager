import { ActionIcon, AppShell, Box, Button, Drawer, Group, Loader, Menu, Paper, Stack, Text, Title } from '@mantine/core'
import { useMediaQuery } from '@mantine/hooks'
import { modals } from '@mantine/modals'
import { notifications } from '@mantine/notifications'
import { IconFolderPlus, IconMenu2, IconPlus, IconSettings } from '@tabler/icons-react'
import { useMemo, useRef, useState } from 'react'
import { useNavigate } from 'react-router'
import type { TreeApi } from 'react-arborist'
import { api, type SearchHit } from '../api'
import { BookmarkTree } from '../components/BookmarkTree'
import { DetailPanel } from '../components/DetailPanel'
import { MoveDialog, TextDialog, type DialogState } from '../components/Dialogs'
import { SearchPanel } from '../components/SearchPanel'
import { useTree, useTreeMutation } from '../hooks'
import { buildViewTree, folderPath, INBOX_ID, type ViewNode } from '../tree'

export function HomePage() {
  const navigate = useNavigate()
  const isMobile = useMediaQuery('(max-width: 48em)') ?? false
  const isTouch = useMediaQuery('(pointer: coarse)') ?? false
  const { data: tree, isLoading, error } = useTree()
  const treeRef = useRef<TreeApi<ViewNode> | null>(null)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [scopeFolderId, setScopeFolderId] = useState<string | null>(null)
  const [dialog, setDialog] = useState<DialogState>({ kind: 'none' })
  const [detailOpen, setDetailOpen] = useState(false)

  const viewTree = useMemo(() => (tree ? buildViewTree(tree) : []), [tree])
  const selected = useMemo(() => findNode(viewTree, selectedId), [viewTree, selectedId])

  const addFolder = useTreeMutation((a: { title: string; parentId: string | null }) => api.addFolder(a.title, a.parentId))
  const update = useTreeMutation((a: { id: string; title?: string; url?: string }) => api.update(a.id, { title: a.title, url: a.url }))
  const move = useTreeMutation((a: { id: string; parentId: string | null; beforeId: string | null }) => api.move(a.id, a.parentId, a.beforeId))
  const remove = useTreeMutation((id: string) => api.remove(id))
  const recapAgain = useTreeMutation((id: string) => api.recapAgain(id), 'A new AI recap is in progress.')
  const addUrl = useTreeMutation(async (a: { url: string; parentId: string | null }) => {
    const r = await api.addBookmark(a.url, null, a.parentId)
    if (r.duplicate) notifications.show({ message: 'This URL is already saved.', color: 'yellow' })
    setSelectedId(r.bookmark.id)
    return r
  })

  const select = (node: ViewNode | null) => {
    setSelectedId(node?.id ?? null)
    if (node?.kind === 'folder') setScopeFolderId(node.id)
    if (node && isMobile) setDetailOpen(node.kind === 'bookmark')
  }

  const openResult = (hit: SearchHit) => {
    setSelectedId(hit.id)
    const api = treeRef.current
    api?.openParents(hit.id)
    api?.select(hit.id)
    api?.scrollTo(hit.id)
    if (isMobile) setDetailOpen(true)
  }

  const confirmDelete = (node: ViewNode) =>
    modals.openConfirmModal({
      title: `Delete "${node.name}"?`,
      children: (
        <Text size="sm">
          {node.kind === 'folder' ? 'The folder, its sub-folders and all their bookmarks will be deleted.' : 'The bookmark and its AI recap will be deleted.'}
        </Text>
      ),
      labels: { confirm: 'Delete', cancel: 'Cancel' },
      confirmProps: { color: 'red' },
      onConfirm: () => {
        remove.mutate(node.id)
        if (selectedId === node.id) setSelectedId(null)
        if (scopeFolderId === node.id) setScopeFolderId(null)
      },
    })

  const actions = {
    onSelect: select,
    onMove: (id: string, parentId: string | null, beforeId: string | null) => move.mutate({ id, parentId, beforeId }),
    onRename: (node: ViewNode) => setDialog({
      kind: 'text', title: node.kind === 'folder' ? 'Rename folder' : 'Rename bookmark', label: 'Name', initial: node.name, confirm: 'Save',
      onSubmit: (title) => update.mutate({ id: node.id, title }),
    }),
    onChangeUrl: (node: ViewNode) => setDialog({
      kind: 'text', title: 'Change URL', label: 'URL', initial: node.url ?? '', confirm: 'Save',
      onSubmit: (url) => update.mutate({ id: node.id, url }),
    }),
    onDelete: confirmDelete,
    onNewFolder: (parentId: string | null) => setDialog({
      kind: 'text', title: 'New folder', label: 'Name', initial: '', confirm: 'Create',
      onSubmit: (title) => addFolder.mutate({ title, parentId }),
    }),
    onAddUrl: (parentId: string | null) => setDialog({ kind: 'addUrl', parentId }),
    onMoveTo: (node: ViewNode) => setDialog({
      kind: 'move', nodeId: node.id, nodeName: node.name, isFolder: node.kind === 'folder', currentParentId: node.parentId,
    }),
  }

  const detail = <DetailPanel node={selected} tree={tree} onRecapAgain={(id) => recapAgain.mutate(id)} />

  return (
    <AppShell header={{ height: 52 }} padding="sm">
      <AppShell.Header>
        <Group h="100%" px="sm" justify="space-between" wrap="nowrap">
          <Title order={4}>Bookmarks</Title>
          <Group gap="xs" wrap="nowrap">
            <Button size="xs" leftSection={<IconPlus size={14} />} onClick={() => actions.onAddUrl(scopeFolderId ?? INBOX_ID)}>Add URL</Button>
            <Menu position="bottom-end" withinPortal>
              <Menu.Target><ActionIcon variant="default" size="lg" aria-label="Menu"><IconMenu2 size={18} /></ActionIcon></Menu.Target>
              <Menu.Dropdown>
                <Menu.Item leftSection={<IconFolderPlus size={14} />} onClick={() => actions.onNewFolder(null)}>New top-level folder</Menu.Item>
                <Menu.Item leftSection={<IconSettings size={14} />} onClick={() => navigate('/setup')}>Setup, bookmarklet, backup</Menu.Item>
              </Menu.Dropdown>
            </Menu>
          </Group>
        </Group>
      </AppShell.Header>

      <AppShell.Main style={{ height: '100dvh', display: 'flex', flexDirection: 'column' }}>
        <Stack gap="sm" style={{ flex: 1, minHeight: 0 }}>
          <SearchPanel
            scopeFolderId={scopeFolderId}
            scopeLabel={tree ? folderPath(tree.folders, scopeFolderId) : '…'}
            onClearScope={() => setScopeFolderId(null)}
            onOpenResult={openResult}
          />
          <Group align="stretch" gap="sm" wrap="nowrap" style={{ flex: 1, minHeight: 0 }}>
            <Paper withBorder p={4} style={{ flex: isMobile ? 1 : '0 0 45%', minWidth: 0, display: 'flex', flexDirection: 'column' }}>
              {isLoading && <Loader m="md" />}
              {error && <Text c="red" p="sm">{(error as Error).message}</Text>}
              {tree && (
                <Box style={{ flex: 1, minHeight: 0 }}>
                  <BookmarkTree data={viewTree} selectedId={selectedId} touch={isTouch} treeRef={treeRef} {...actions} />
                </Box>
              )}
            </Paper>
            {!isMobile && <Paper withBorder p="md" style={{ flex: 1, minWidth: 0, overflow: 'auto' }}>{detail}</Paper>}
          </Group>
        </Stack>
      </AppShell.Main>

      {isMobile && (
        <Drawer opened={detailOpen} onClose={() => setDetailOpen(false)} position="bottom" size="75%" title="Bookmark">
          {detail}
        </Drawer>
      )}

      {dialog.kind === 'text' && <TextDialog state={dialog} onClose={() => setDialog({ kind: 'none' })} />}
      {dialog.kind === 'addUrl' && (
        <TextDialog
          state={{
            kind: 'text', title: `Add URL to ${tree ? folderPath(tree.folders, dialog.parentId) : ''}`, label: 'URL', initial: '', confirm: 'Add',
            onSubmit: (url) => addUrl.mutate({ url, parentId: dialog.parentId }),
          }}
          onClose={() => setDialog({ kind: 'none' })}
        />
      )}
      {dialog.kind === 'move' && tree && (
        <MoveDialog
          state={dialog}
          folders={tree.folders}
          onMove={(parentId) => move.mutate({ id: dialog.nodeId, parentId, beforeId: null })}
          onClose={() => setDialog({ kind: 'none' })}
        />
      )}
    </AppShell>
  )
}

function findNode(nodes: ViewNode[], id: string | null): ViewNode | null {
  if (!id) return null
  for (const n of nodes) {
    if (n.id === id) return n
    const found = n.children ? findNode(n.children, id) : null
    if (found) return found
  }
  return null
}
