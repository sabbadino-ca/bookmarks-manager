import { Button, Group, Modal, Select, Stack, TextInput } from '@mantine/core'
import { useState } from 'react'
import type { TreeFolder } from '../api'
import { folderOptions } from '../tree'

export type DialogState =
  | { kind: 'none' }
  | { kind: 'text'; title: string; label: string; initial: string; confirm: string; onSubmit: (value: string) => void }
  | { kind: 'addUrl'; parentId: string | null }
  | { kind: 'move'; nodeId: string; nodeName: string; isFolder: boolean; currentParentId: string | null }

/** One text field (new folder, rename, change URL). */
export function TextDialog({ state, onClose }: { state: Extract<DialogState, { kind: 'text' }>; onClose: () => void }) {
  const [value, setValue] = useState(state.initial)
  return (
    <Modal opened onClose={onClose} title={state.title} centered>
      <form onSubmit={(e) => { e.preventDefault(); if (value.trim()) { state.onSubmit(value.trim()); onClose() } }}>
        <Stack>
          <TextInput label={state.label} value={value} onChange={(e) => setValue(e.currentTarget.value)} data-autofocus required />
          <Group justify="flex-end">
            <Button variant="default" onClick={onClose}>Cancel</Button>
            <Button type="submit" disabled={!value.trim()}>{state.confirm}</Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  )
}

/** Folder picker. A folder cannot go into itself or a sub-folder; a bookmark must go into a folder. */
export function MoveDialog({ state, folders, onMove, onClose }: {
  state: Extract<DialogState, { kind: 'move' }>
  folders: TreeFolder[]
  onMove: (parentId: string | null) => void
  onClose: () => void
}) {
  const options = folderOptions(folders, state.isFolder ? state.nodeId : undefined)
  const ROOT = '__root__'
  const data = state.isFolder ? [{ value: ROOT, label: '(top level)' }, ...options] : options
  const [target, setTarget] = useState<string | null>(state.currentParentId ?? (state.isFolder ? ROOT : null))
  return (
    <Modal opened onClose={onClose} title={`Move "${state.nodeName}"`} centered>
      <Stack>
        <Select label="Move to folder" data={data} value={target} onChange={setTarget} searchable data-autofocus comboboxProps={{ withinPortal: true }} />
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>Cancel</Button>
          <Button disabled={!target} onClick={() => { onMove(target === ROOT ? null : target); onClose() }}>Move</Button>
        </Group>
      </Stack>
    </Modal>
  )
}
