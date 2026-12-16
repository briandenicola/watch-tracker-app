import { AxiosError } from 'axios'
import { describe, expect, it, vi } from 'vitest'
import { GenerationError, waitForJob } from './backgroundJob'
import type { AiJobStatus } from '@/types'

type State = { job?: AiJobStatus | null; value: string }

const running: AiJobStatus = { running: true, startedAt: '2026-12-16T00:00:00Z' }
const done = (error?: string): AiJobStatus => ({
  running: false,
  error: error ?? null,
  startedAt: '2026-12-16T00:00:00Z',
  finishedAt: '2026-12-16T00:01:00Z',
})
const fast = { intervalMs: 0 }

describe('waitForJob', () => {
  it('returns at once when nothing is running', async () => {
    const read = vi.fn()
    const result = await waitForJob<State>({ value: 'a' }, read, (s) => s.job, fast)
    expect(result.value).toBe('a')
    expect(read).not.toHaveBeenCalled()
  })

  it('reads until the job stops and returns the final state', async () => {
    const read = vi.fn<() => Promise<State>>()
      .mockResolvedValueOnce({ job: running, value: 'b' })
      .mockResolvedValueOnce({ job: done(), value: 'c' })
    const result = await waitForJob<State>({ job: running, value: 'a' }, read, (s) => s.job, fast)
    expect(result.value).toBe('c')
    expect(read).toHaveBeenCalledTimes(2)
  })

  it('throws the server message when the job failed', async () => {
    const read = vi.fn<() => Promise<State>>().mockResolvedValue({ job: done('Too slow.'), value: 'b' })
    const wait = waitForJob<State>({ job: running, value: 'a' }, read, (s) => s.job, fast)
    await expect(wait).rejects.toBeInstanceOf(GenerationError)
    await expect(wait).rejects.toThrow('Too slow.')
  })

  it('rides out a few unreachable reads, since the job keeps going on the server', async () => {
    const read = vi.fn<() => Promise<State>>()
      .mockRejectedValueOnce(new AxiosError('Network Error'))
      .mockRejectedValueOnce(new AxiosError('Network Error'))
      .mockResolvedValueOnce({ job: done(), value: 'c' })
    const result = await waitForJob<State>({ job: running, value: 'a' }, read, (s) => s.job, fast)
    expect(result.value).toBe('c')
  })

  it('gives up once the server stays unreachable', async () => {
    const read = vi.fn<() => Promise<State>>().mockRejectedValue(new AxiosError('Network Error'))
    const wait = waitForJob<State>(
      { job: running, value: 'a' },
      read,
      (s) => s.job,
      { intervalMs: 0, maxUnreachable: 2 },
    )
    await expect(wait).rejects.toThrow('Network Error')
    expect(read).toHaveBeenCalledTimes(3)
  })
})
