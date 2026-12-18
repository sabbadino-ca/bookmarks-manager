import { Alert, Button, Center, Group, Loader, Paper, Select, Stack, Text, TextInput, Title } from '@mantine/core'
import { IconCheck } from '@tabler/icons-react'
import { useEffect, useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router'
import { api } from '../api'
import { useTree } from '../hooks'
import { firstUrl, folderOptions, folderPath, INBOX_ID } from '../tree'

/**
 * Target of the bookmarklet (desktop popup) and of the Android share sheet (Web Share Target).
 * /add?url=...&title=...&text=...  Android apps often put the URL in `text`.
 */
export function AddPage() {
  const [params] = useSearchParams()
  const navigate = useNavigate()
  const { data: tree, isLoading } = useTree()
  const sharedText = params.get('text')
  const initialUrl = firstUrl(params.get('url'), sharedText) ?? ''
  // Title: the shared title, else the shared text without the URL (some apps send "Title https://…").
  const initialTitle = params.get('title') || (sharedText ? sharedText.replace(initialUrl, '').trim() : '')

  const [url, setUrl] = useState(initialUrl)
  const [title, setTitle] = useState(initialTitle)
  const [folderId, setFolderId] = useState<string | null>(INBOX_ID)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [saved, setSaved] = useState<{ duplicate: boolean; path: string } | null>(null)
  const isPopup = !!window.opener

  useEffect(() => {
    if (!saved) return
    // Bookmarklet popup: close by itself. Installed app / tab: go to the tree.
    const timer = setTimeout(() => (isPopup ? window.close() : navigate('/', { replace: true })), saved.duplicate ? 2500 : 1200)
    return () => clearTimeout(timer)
  }, [saved, isPopup, navigate])

  const save = async (e: React.FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      const r = await api.addBookmark(url.trim(), title.trim() || null, folderId)
      setSaved({ duplicate: r.duplicate, path: folderPath(tree?.folders ?? [], r.bookmark.parentId) })
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Center mih="100%" p="md">
      <Paper withBorder shadow="sm" p="lg" radius="md" w="100%" maw={480}>
        {saved ? (
          <Stack align="center" py="md">
            <IconCheck size={40} color="var(--mantine-color-green-6)" />
            <Text fw={500}>{saved.duplicate ? 'This URL is already saved' : 'Saved'}</Text>
            <Text size="sm" c="dimmed">in {saved.path}{saved.duplicate ? '' : ' · the AI recap starts now'}</Text>
          </Stack>
        ) : (
          <form onSubmit={save}>
            <Stack>
              <Title order={3}>Save bookmark</Title>
              <TextInput label="URL" value={url} onChange={(e) => setUrl(e.currentTarget.value)} required type="url" />
              <TextInput label="Title" placeholder="(from the page)" value={title} onChange={(e) => setTitle(e.currentTarget.value)} />
              {isLoading ? <Loader size="sm" /> : (
                <Select label="Folder" data={tree ? folderOptions(tree.folders) : []} value={folderId} onChange={setFolderId} searchable allowDeselect={false} />
              )}
              {error && <Alert color="red">{error}</Alert>}
              <Group justify="flex-end">
                <Button variant="default" onClick={() => (isPopup ? window.close() : navigate('/'))}>Cancel</Button>
                <Button type="submit" loading={busy} disabled={!url.trim()}>Save</Button>
              </Group>
            </Stack>
          </form>
        )}
      </Paper>
    </Center>
  )
}
