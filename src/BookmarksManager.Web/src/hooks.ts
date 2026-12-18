import { notifications } from '@mantine/notifications'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { api } from './api'

export const TREE_KEY = ['tree'] as const

/** The full tree. While some recaps are pending, it is read again every 5 seconds. */
export function useTree() {
  return useQuery({
    queryKey: TREE_KEY,
    queryFn: api.tree,
    refetchInterval: (query) =>
      query.state.data?.bookmarks.some((b) => b.recapStatus === 'pending') ? 5000 : false,
  })
}

export function useRecap(bookmarkId: string | null, recapStatus: string | null | undefined) {
  return useQuery({
    queryKey: ['recap', bookmarkId, recapStatus],
    queryFn: () => api.recap(bookmarkId!),
    enabled: !!bookmarkId,
    retry: false,
  })
}

/** A mutation that reloads the tree after success and shows errors as notifications. */
export function useTreeMutation<TArgs, TResult = void>(fn: (args: TArgs) => Promise<TResult>, successMessage?: string) {
  const queryClient = useQueryClient()
  return useMutation({
    mutationFn: fn,
    onSuccess: () => {
      if (successMessage) notifications.show({ message: successMessage, color: 'green' })
    },
    onError: (error: Error) => notifications.show({ title: 'Error', message: error.message, color: 'red' }),
    onSettled: () => queryClient.invalidateQueries({ queryKey: TREE_KEY }),
  })
}
