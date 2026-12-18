import { Anchor, Button, Code, Container, CopyButton, Group, List, Paper, Stack, Text, Title } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { IconArrowLeft, IconBookmark, IconDownload, IconLogout } from '@tabler/icons-react'
import { useEffect, useRef } from 'react'
import { useNavigate } from 'react-router'
import { api, clearApiKey } from '../api'

/** Code of the bookmarklet. It only opens /add of this app with the URL and title of the current page. */
function bookmarkletCode(origin: string) {
  return `javascript:(()=>{window.open('${origin}/add?url='+encodeURIComponent(location.href)+'&title='+encodeURIComponent(document.title),'bm','width=480,height=640')})()`
}

export function SetupPage() {
  const navigate = useNavigate()
  const linkRef = useRef<HTMLAnchorElement>(null)
  const code = bookmarkletCode(window.location.origin)

  // React blocks "javascript:" URLs in href. Set it directly on the element.
  useEffect(() => { linkRef.current?.setAttribute('href', code) }, [code])

  const exportBackup = async () => {
    try {
      const { blob, name } = await api.exportBlob()
      const a = document.createElement('a')
      a.href = URL.createObjectURL(blob)
      a.download = name
      a.click()
      URL.revokeObjectURL(a.href)
    } catch (err) {
      notifications.show({ color: 'red', message: (err as Error).message })
    }
  }

  return (
    <Container size="sm" py="md">
      <Stack>
        <Group>
          <Button variant="subtle" leftSection={<IconArrowLeft size={16} />} onClick={() => navigate('/')}>Back</Button>
        </Group>

        <Paper withBorder p="lg">
          <Stack>
            <Title order={3}>Desktop: bookmarklet</Title>
            <List type="ordered" spacing="xs" size="sm">
              <List.Item>Show the favourites bar (Edge: Ctrl+Shift+B, Chrome: Ctrl+Shift+B).</List.Item>
              <List.Item>Drag this button to the favourites bar:</List.Item>
            </List>
            <Group>
              <Anchor
                ref={linkRef}
                onClick={(e) => { e.preventDefault(); notifications.show({ message: 'Drag this button to the favourites bar. Do not click it here.' }) }}
                style={{ display: 'inline-flex', alignItems: 'center', gap: 6, padding: '6px 12px', borderRadius: 6, background: 'var(--mantine-color-blue-filled)', color: 'white', textDecoration: 'none' }}
              >
                <IconBookmark size={16} /> + Save to Bookmarks
              </Anchor>
            </Group>
            <Text size="sm">
              Then, on any page, click <b>+ Save to Bookmarks</b>. A small window opens with the URL and the title. Click <b>Save</b>.
              Do this setup one time in each browser profile (Edge and Chrome, work and personal), and log in one time in each profile.
            </Text>
            <Text size="sm" c="dimmed">
              If you cannot drag: make a new favourite by hand, and paste this code as its URL.
            </Text>
            <Group gap="xs" wrap="nowrap" align="flex-start">
              <Code block style={{ flex: 1, wordBreak: 'break-all', whiteSpace: 'pre-wrap' }}>{code}</Code>
              <CopyButton value={code}>
                {({ copied, copy }) => <Button size="xs" variant="light" onClick={copy}>{copied ? 'Copied' : 'Copy'}</Button>}
              </CopyButton>
            </Group>
            <Text size="xs" c="dimmed">
              The bookmarklet does not work on browser pages (edge://, chrome://, new tab, PDF viewer), and a company policy can block it.
              Then use "Add URL" in the app.
            </Text>
          </Stack>
        </Paper>

        <Paper withBorder p="lg">
          <Stack gap="xs">
            <Title order={3}>Android: share menu</Title>
            <List type="ordered" spacing="xs" size="sm">
              <List.Item>Open this app in Chrome on Android and log in.</List.Item>
              <List.Item>Chrome menu (⋮) → <b>Add to home screen</b> → <b>Install</b>.</List.Item>
              <List.Item>In any app or page: <b>Share</b> → <b>Bookmarks</b>. The save screen opens with the URL.</List.Item>
            </List>
          </Stack>
        </Paper>

        <Paper withBorder p="lg">
          <Stack gap="xs">
            <Title order={3}>Backup</Title>
            <Text size="sm">Download all your folders, bookmarks and AI recaps as one JSON file.</Text>
            <Group>
              <Button leftSection={<IconDownload size={16} />} variant="light" onClick={exportBackup}>Export backup</Button>
            </Group>
          </Stack>
        </Paper>

        <Group justify="flex-end">
          <Button color="red" variant="subtle" leftSection={<IconLogout size={16} />} onClick={() => { clearApiKey(); navigate('/login') }}>
            Log out on this browser
          </Button>
        </Group>
      </Stack>
    </Container>
  )
}
