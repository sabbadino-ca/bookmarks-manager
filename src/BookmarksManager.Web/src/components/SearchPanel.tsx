import { ActionIcon, Alert, Badge, Button, CloseButton, Group, Loader, Paper, ScrollArea, Stack, Text, TextInput } from '@mantine/core'
import { IconFolder, IconSearch, IconSparkles } from '@tabler/icons-react'
import { useEffect, useRef, useState } from 'react'
import { api, ApiError, type SearchHit } from '../api'

interface Props {
  scopeFolderId: string | null
  scopeLabel: string
  onClearScope: () => void
  onOpenResult: (hit: SearchHit) => void
}

type SearchState =
  | { kind: 'idle' }
  | { kind: 'running'; searchId: string; startedAt: number }
  | { kind: 'done'; query: string; results: SearchHit[] }
  | { kind: 'error'; message: string }

/** AI search: a Claude agent searches the bookmark files of the selected folder (and its sub-folders). */
export function SearchPanel({ scopeFolderId, scopeLabel, onClearScope, onOpenResult }: Props) {
  const [query, setQuery] = useState('')
  const [state, setState] = useState<SearchState>({ kind: 'idle' })
  const [elapsed, setElapsed] = useState(0)
  const abortRef = useRef<AbortController | null>(null)

  useEffect(() => {
    if (state.kind !== 'running') return
    const timer = setInterval(() => setElapsed(Math.round((Date.now() - state.startedAt) / 1000)), 500)
    return () => clearInterval(timer)
  }, [state])

  const run = async () => {
    const text = query.trim()
    if (!text || state.kind === 'running') return
    const searchId = crypto.randomUUID().replaceAll('-', '')
    const abort = new AbortController()
    abortRef.current = abort
    setElapsed(0)
    setState({ kind: 'running', searchId, startedAt: Date.now() })
    try {
      const response = await api.search(text, scopeFolderId, searchId, abort.signal)
      setState({ kind: 'done', query: text, results: response.results })
    } catch (err) {
      if (abort.signal.aborted || (err instanceof ApiError && err.status === 499)) setState({ kind: 'idle' })
      else setState({ kind: 'error', message: (err as Error).message })
    }
  }

  const cancel = async () => {
    if (state.kind !== 'running') return
    try { await api.cancelSearch(state.searchId) } catch { /* the search may be already over */ }
    abortRef.current?.abort()
    setState({ kind: 'idle' })
  }

  return (
    <Stack gap="xs">
      <form onSubmit={(e) => { e.preventDefault(); void run() }}>
        <Group gap="xs" wrap="nowrap">
          <TextInput
            style={{ flex: 1 }}
            placeholder="Ask the AI: e.g. 'articles about minimal APIs'"
            leftSection={<IconSparkles size={16} />}
            value={query}
            onChange={(e) => setQuery(e.currentTarget.value)}
            disabled={state.kind === 'running'}
            maxLength={500}
          />
          <ActionIcon type="submit" size="lg" disabled={!query.trim() || state.kind === 'running'} aria-label="Search">
            <IconSearch size={18} />
          </ActionIcon>
        </Group>
      </form>
      <Group gap={6}>
        <Text size="xs" c="dimmed">Search in:</Text>
        <Badge
          variant="light"
          leftSection={<IconFolder size={12} />}
          rightSection={scopeFolderId ? <CloseButton size="xs" onClick={onClearScope} aria-label="Search in all folders" /> : undefined}
        >
          {scopeLabel}
        </Badge>
      </Group>

      {state.kind === 'running' && (
        <Paper withBorder p="sm">
          <Group justify="space-between">
            <Group gap="xs"><Loader size="sm" /><Text size="sm">Searching… {elapsed} s</Text></Group>
            <Button size="xs" variant="default" onClick={cancel}>Cancel</Button>
          </Group>
          <Text size="xs" c="dimmed" mt={4}>The AI agent reads your bookmark files. This can take up to one minute.</Text>
        </Paper>
      )}
      {state.kind === 'error' && (
        <Alert color="red" withCloseButton onClose={() => setState({ kind: 'idle' })} title="Search failed">{state.message}</Alert>
      )}
      {state.kind === 'done' && (
        <Paper withBorder p="xs">
          <Group justify="space-between" mb={4}>
            <Text size="sm" fw={500}>{state.results.length} result{state.results.length === 1 ? '' : 's'} for “{state.query}”</Text>
            <CloseButton size="sm" onClick={() => setState({ kind: 'idle' })} aria-label="Close results" />
          </Group>
          <ScrollArea.Autosize mah={260}>
            <Stack gap={6}>
              {state.results.length === 0 && <Text size="sm" c="dimmed">No bookmark matches.</Text>}
              {state.results.map((hit) => (
                <Paper key={hit.id} p={6} radius="sm" style={{ cursor: 'pointer' }} bg="var(--mantine-color-default-hover)" onClick={() => onOpenResult(hit)}>
                  <Text size="sm" fw={500} truncate="end">{hit.title}</Text>
                  <Text size="xs" c="dimmed" truncate="end">{hit.folderPath} · {hit.url}</Text>
                  {hit.reason && <Text size="xs" mt={2}>{hit.reason}</Text>}
                </Paper>
              ))}
            </Stack>
          </ScrollArea.Autosize>
        </Paper>
      )}
    </Stack>
  )
}
