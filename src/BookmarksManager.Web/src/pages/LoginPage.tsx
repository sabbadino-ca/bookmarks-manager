import { Button, Center, Paper, PasswordInput, Stack, Text, Title } from '@mantine/core'
import { useState } from 'react'
import { useNavigate, useSearchParams } from 'react-router'
import { api, ApiError, setApiKey } from '../api'

export function LoginPage() {
  const [key, setKey] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const navigate = useNavigate()
  const [params] = useSearchParams()

  const submit = async (e: React.FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      await api.me(key.trim())
      setApiKey(key)
      const next = params.get('next')
      navigate(next && next.startsWith('/') && !next.startsWith('//') ? next : '/', { replace: true })
    } catch (err) {
      setError(err instanceof ApiError && err.status === 401 ? 'This API key is not valid.' : String((err as Error).message))
    } finally {
      setBusy(false)
    }
  }

  return (
    <Center h="100%" p="md">
      <Paper withBorder shadow="sm" p="xl" radius="md" w="100%" maw={420}>
        <form onSubmit={submit}>
          <Stack>
            <Title order={2}>Bookmarks</Title>
            <Text size="sm" c="dimmed">
              Type your API key. This browser keeps it, so you type it only one time on each browser profile.
            </Text>
            <PasswordInput label="API key" value={key} onChange={(e) => setKey(e.currentTarget.value)} autoFocus required error={error} />
            <Button type="submit" loading={busy} disabled={!key.trim()}>Log in</Button>
          </Stack>
        </form>
      </Paper>
    </Center>
  )
}
