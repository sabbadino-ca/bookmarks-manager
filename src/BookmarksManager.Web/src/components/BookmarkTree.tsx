import { ActionIcon, Box, Group, Loader, Menu, Text, Tooltip } from '@mantine/core'
import { useElementSize } from '@mantine/hooks'
import {
  IconAlertTriangle, IconChevronDown, IconChevronRight, IconDots, IconExternalLink, IconFolder, IconFolderOpen,
  IconFolderPlus, IconLink, IconPencil, IconPlus, IconTrash, IconArrowsMove, IconWorld,
} from '@tabler/icons-react'
import { Tree, type NodeApi, type NodeRendererProps, type TreeApi } from 'react-arborist'
import type { ViewNode } from '../tree'
import { INBOX_ID } from '../tree'

export interface TreeActions {
  onSelect: (node: ViewNode | null) => void
  onMove: (id: string, parentId: string | null, beforeId: string | null) => void
  onRename: (node: ViewNode) => void
  onChangeUrl: (node: ViewNode) => void
  onDelete: (node: ViewNode) => void
  onNewFolder: (parentId: string | null) => void
  onAddUrl: (parentId: string | null) => void
  onMoveTo: (node: ViewNode) => void
}

interface Props extends TreeActions {
  data: ViewNode[]
  treeRef: React.RefObject<TreeApi<ViewNode> | null>
  selectedId: string | null
  touch: boolean
}

export function BookmarkTree(props: Props) {
  const { ref: sizeRef, width, height } = useElementSize()
  const { data, onMove, onSelect, treeRef } = props

  return (
    <Box ref={sizeRef} h="100%" style={{ overflow: 'hidden' }}>
      {width > 0 && height > 0 && (
        <Tree<ViewNode>
          ref={(api) => { treeRef.current = api ?? null }}
          data={data}
          width={width}
          height={height}
          rowHeight={34}
          indent={18}
          openByDefault={false}
          selection={props.selectedId ?? undefined}
          disableMultiSelection
          disableEdit
          disableDrag={props.touch}
          disableDrop={({ parentNode, dragNodes }) =>
            (parentNode.isRoot && dragNodes.some((n) => n.data.kind === 'bookmark')) ||
            (!parentNode.isRoot && parentNode.data.kind !== 'folder')}
          onMove={({ dragIds, parentId, index, parentNode }) => {
            // react-arborist gives the insert index in the target's current children.
            // The API wants the id of the item that will come after the moved item.
            const siblings = (parentNode ?? treeRef.current?.root)?.children ?? []
            const before = siblings.slice(index).find((s) => !dragIds.includes(s.id))
            for (const id of dragIds) onMove(id, parentId, before?.id ?? null)
          }}
          onSelect={(nodes) => onSelect(nodes[0]?.data ?? null)}
        >
          {(rendererProps) => <Row {...rendererProps} actions={props} />}
        </Tree>
      )}
    </Box>
  )
}

function Row({ node, style, dragHandle, actions }: NodeRendererProps<ViewNode> & { actions: TreeActions }) {
  const n = node.data
  const isFolder = n.kind === 'folder'
  return (
    <Group
      ref={dragHandle}
      style={{
        ...style,
        borderRadius: 6,
        background: node.isSelected ? 'var(--mantine-color-blue-light)' : node.willReceiveDrop ? 'var(--mantine-color-gray-light)' : undefined,
        cursor: 'pointer',
        paddingRight: 4,
        // The library gives the row container min-width: max-content. Without this, a long title or recap error
        // makes the row wider than the panel (no ellipsis, menu out of view).
        width: '100%',
        contain: 'inline-size',
      }}
      gap={6}
      wrap="nowrap"
      onClick={() => { if (isFolder) node.toggle() }}
      onDoubleClick={() => { if (!isFolder && n.url) window.open(n.url, '_blank', 'noopener') }}
    >
      <Box w={16} c="dimmed" style={{ display: 'flex', flexShrink: 0 }}>
        {isFolder && (node.isOpen ? <IconChevronDown size={14} /> : <IconChevronRight size={14} />)}
      </Box>
      <Box style={{ display: 'flex', flexShrink: 0 }} c={isFolder ? 'yellow.7' : 'blue.6'}>
        {isFolder ? (node.isOpen ? <IconFolderOpen size={18} /> : <IconFolder size={18} />) : <IconWorld size={18} />}
      </Box>
      <Text size="sm" truncate="end" style={{ flex: 1, minWidth: 0 }} title={n.url ?? n.name}>{n.name}</Text>
      {n.kind === 'bookmark' && <RecapIndicator node={n} />}
      <NodeMenu node={node} actions={actions} />
    </Group>
  )
}

function RecapIndicator({ node }: { node: ViewNode }) {
  if (node.recapStatus === 'pending') return <Tooltip label="AI recap in progress"><Loader size={12} /></Tooltip>
  if (node.recapStatus === 'failed') {
    const text = node.recapError ? `Recap failed: ${node.recapError}` : 'Recap failed'
    return (
      <Tooltip label={text} multiline maw={360} withinPortal>
        <Group gap={4} wrap="nowrap" style={{ flexShrink: 1, minWidth: 0, maxWidth: '45%' }}>
          <IconAlertTriangle size={14} color="var(--mantine-color-red-6)" style={{ flexShrink: 0 }} />
          <Text size="xs" c="red.6" truncate="end">{text}</Text>
        </Group>
      </Tooltip>
    )
  }
  if (node.recapSource === 'title')
    return <Tooltip label="Low-confidence recap (from title only)"><IconAlertTriangle size={14} color="var(--mantine-color-yellow-6)" /></Tooltip>
  return null
}

function NodeMenu({ node, actions }: { node: NodeApi<ViewNode>; actions: TreeActions }) {
  const n = node.data
  const isFolder = n.kind === 'folder'
  return (
    <Menu position="bottom-end" withinPortal shadow="md">
      <Menu.Target>
        <ActionIcon variant="subtle" color="gray" size="sm" onClick={(e) => e.stopPropagation()} aria-label="Actions">
          <IconDots size={16} />
        </ActionIcon>
      </Menu.Target>
      <Menu.Dropdown onClick={(e) => e.stopPropagation()}>
        {!isFolder && n.url && (
          <Menu.Item leftSection={<IconExternalLink size={14} />} component="a" href={n.url} target="_blank" rel="noopener">Open</Menu.Item>
        )}
        {isFolder && (
          <>
            <Menu.Item leftSection={<IconPlus size={14} />} onClick={() => actions.onAddUrl(n.id)}>Add URL here</Menu.Item>
            <Menu.Item leftSection={<IconFolderPlus size={14} />} onClick={() => actions.onNewFolder(n.id)}>New sub-folder</Menu.Item>
          </>
        )}
        <Menu.Item leftSection={<IconPencil size={14} />} onClick={() => actions.onRename(n)}>Rename</Menu.Item>
        {!isFolder && <Menu.Item leftSection={<IconLink size={14} />} onClick={() => actions.onChangeUrl(n)}>Change URL</Menu.Item>}
        <Menu.Item leftSection={<IconArrowsMove size={14} />} onClick={() => actions.onMoveTo(n)}>Move to…</Menu.Item>
        {n.id !== INBOX_ID && (
          <>
            <Menu.Divider />
            <Menu.Item color="red" leftSection={<IconTrash size={14} />} onClick={() => actions.onDelete(n)}>Delete</Menu.Item>
          </>
        )}
      </Menu.Dropdown>
    </Menu>
  )
}
