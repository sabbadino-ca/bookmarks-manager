import { Alert, Anchor, Badge, Button, Code, CopyButton, Group, Loader, ScrollArea, Stack, Text, Title } from '@mantine/core'
import { IconAlertTriangle, IconCheck, IconCopy, IconExternalLink, IconRefresh } from '@tabler/icons-react'
import type { Tree } from '../api'
import { useRecap } from '../hooks'
import { folderPath, type ViewNode } from '../tree'

export function DetailPanel({ node, tree, onRecapAgain }: { node: ViewNode | null; tree: Tree | undefined; onRecapAgain: (id: string) => void }) {
  if (!node) {
    return <Text c="dimmed" size="sm">Select a bookmark to see its AI recap.</Text>
  }
  if (node.kind === 'folder') {
    const count = tree?.bookmarks.filter((b) => b.parentId === node.id).length ?? 0
    return (
      <Stack gap="xs">
        <Title order={4}>{node.name}</Title>
        <Text size="sm" c="dimmed">{folderPath(tree?.folders ?? [], node.id)}</Text>
        <Text size="sm">{count} bookmark{count === 1 ? '' : 's'} in this folder.</Text>
        <Text size="sm" c="dimmed">The AI search looks in this folder and its sub-folders.</Text>
      </Stack>
    )
  }
  return <BookmarkDetail node={node} tree={tree} onRecapAgain={onRecapAgain} />
}

function BookmarkDetail({ node, tree, onRecapAgain }: { node: ViewNode; tree: Tree | undefined; onRecapAgain: (id: string) => void }) {
  const { data: recap, isLoading } = useRecap(node.id, node.recapStatus)
  return (
    <Stack gap="sm">
      <Title order={4} style={{ wordBreak: 'break-word' }}>{node.name}</Title>
      <Anchor href={node.url} target="_blank" rel="noopener" size="sm" style={{ wordBreak: 'break-all' }}>
        <Group gap={4} wrap="nowrap" component="span"><IconExternalLink size={14} style={{ flexShrink: 0 }} />{node.url}</Group>
      </Anchor>
      <Text size="xs" c="dimmed">Folder: {folderPath(tree?.folders ?? [], node.parentId)}</Text>

      <Title order={6} mt="sm">AI recap</Title>
      {isLoading && <Loader size="sm" />}
      {recap?.status === 'pending' && (
        <Group gap="xs"><Loader size="xs" /><Text size="sm" c="dimmed">The AI recap is in progress…</Text></Group>
      )}
      {recap?.status === 'failed' && (
        <>
          <Alert color="red" icon={<IconAlertTriangle size={16} />} title="The AI recap failed">
            <Text size="sm" style={{ whiteSpace: 'pre-wrap', wordBreak: 'break-word' }}>{recap.error}</Text>
            <Text size="xs" c="dimmed" mt={4}>
              {recap.failedStep === 'page' ? 'Step: page download' : recap.failedStep === 'claude' ? 'Step: Claude run' : recap.failedStep ? `Step: ${recap.failedStep}` : ''}
              {recap.failedStep ? ' · ' : ''}{new Date(recap.updatedAt).toLocaleString()}
            </Text>
          </Alert>
          {recap.errorDetails && (
            <Stack gap={4}>
              <Group justify="space-between">
                <Text size="xs" fw={500}>Error details</Text>
                <CopyButton value={recap.errorDetails}>
                  {({ copied, copy }) => (
                    <Button size="compact-xs" variant="subtle" color={copied ? 'teal' : 'gray'}
                      leftSection={copied ? <IconCheck size={12} /> : <IconCopy size={12} />} onClick={copy}>
                      {copied ? 'Copied' : 'Copy'}
                    </Button>
                  )}
                </CopyButton>
              </Group>
              <ScrollArea.Autosize mah={320} type="auto">
                <Code block style={{ whiteSpace: 'pre', fontSize: 11 }}>{recap.errorDetails}</Code>
              </ScrollArea.Autosize>
            </Stack>
          )}
        </>
      )}
      {recap?.status === 'done' && (
        <>
          {recap.source === 'title' && (
            <Alert color="yellow" icon={<IconAlertTriangle size={16} />} p="xs">
              Low confidence: the page could not be read, so the recap comes only from the title and the URL.
            </Alert>
          )}
          <Text size="sm" style={{ whiteSpace: 'pre-wrap' }}>{recap.summary}</Text>
          {recap.tags.length > 0 && (
            <Group gap={4}>{recap.tags.map((t) => <Badge key={t} variant="light" size="sm">{t}</Badge>)}</Group>
          )}
          <Text size="xs" c="dimmed">
            {recap.source === 'web_fetch' ? 'Page read by Claude web_fetch' : recap.source === 'page' ? 'Page read by the server' : 'From title'}
            {recap.truncated ? ' · long page, cut' : ''} · {new Date(recap.updatedAt).toLocaleString()}
          </Text>
        </>
      )}
      <Group>
        <Button size="xs" variant="light" leftSection={<IconRefresh size={14} />} disabled={recap?.status === 'pending'} onClick={() => onRecapAgain(node.id)}>
          Make the recap again
        </Button>
      </Group>
    </Stack>
  )
}
