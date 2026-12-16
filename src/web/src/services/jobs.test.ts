import { AxiosError } from 'axios'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { AiJobStatus } from '@/types'

const hub = vi.hoisted(() => {
  const state = {
    handlers: new Map<string, (job: unknown) => void>(),
    reconnected: [] as Array<() => void>,
    status: 'Disconnected' as string,
    startFails: false,
    builtWith: undefined as undefined | { accessTokenFactory: () => Promise<string> },
  }
  const connection = {
    get state() { return state.status },
    on: (name: string, fn: (job: unknown) => void) => state.handlers.set(name, fn),
    onreconnected: (fn: () => void) => state.reconnected.push(fn),
    start: vi.fn(async () => {
      if (state.startFails) throw new Error('no websocket')
      state.status = 'Connected'
    }),
    stop: vi.fn(async () => { state.status = 'Disconnected' }),
  }
  class HubConnectionBuilder {
    withUrl(_url: string, options: { accessTokenFactory: () => Promise<string> }) {
      state.builtWith = options
      return this
    }
    withAutomaticReconnect() { return this }
    configureLogging() { return this }
    build() { return connection }
  }
  return { state, connection, HubConnectionBuilder }
})

vi.mock('@microsoft/signalr', () => ({
  HubConnectionBuilder: hub.HubConnectionBuilder,
  HubConnectionState: { Connected: 'Connected', Disconnected: 'Disconnected' },
  LogLevel: { Warning: 3 },
}))

const apiMock = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }))
vi.mock('./api', () => ({ api: apiMock }))
vi.mock('@/stores/auth', () => ({ useAuthStore: () => ({ user: { username: 'brian' } }) }))

const { awaitJob, stopJob, stopJobUpdates, waitingJobs } = await import('./jobs')
const { GenerationError } = await import('@/utils/backgroundJob')

const running: AiJobStatus = { id: 'j1', kind: 'test', running: true, startedAt: '2026-12-16T00:00:00Z' }
const finished = (patch: Partial<AiJobStatus>): AiJobStatus => ({
  ...running,
  running: false,
  finishedAt: '2026-12-16T00:01:00Z',
  ...patch,
})
const flush = () => new Promise((resolve) => setTimeout(resolve, 0))

describe('awaitJob', () => {
  beforeEach(() => {
    hub.state.handlers.clear()
    hub.state.reconnected = []
    hub.state.status = 'Disconnected'
    hub.state.startFails = false
    apiMock.get.mockReset()
    apiMock.post.mockReset()
    apiMock.post.mockResolvedValue({ data: { ticket: 't' } })
  })

  afterEach(async () => {
    await stopJobUpdates()
  })

  it('settles at once for a job that already finished', async () => {
    await expect(awaitJob(finished({ result: 5 }))).resolves.toBe(5)
    await expect(awaitJob(finished({ error: 'Too slow.' }))).rejects.toBeInstanceOf(GenerationError)
    expect(apiMock.get).not.toHaveBeenCalled()
  })

  it('resolves with the result pushed over the hub', async () => {
    apiMock.get.mockResolvedValue({ data: running })
    const wait = awaitJob<string>(running, { intervalMs: 60_000 })
    await flush()

    hub.state.handlers.get('jobUpdated')!(finished({ result: 'review' }))

    await expect(wait).resolves.toBe('review')
  })

  it('rejects with the server message pushed for a failure', async () => {
    apiMock.get.mockResolvedValue({ data: running })
    const wait = awaitJob(running, { intervalMs: 60_000 })
    await flush()

    hub.state.handlers.get('jobUpdated')!(finished({ error: 'Ollama is unreachable.' }))

    await expect(wait).rejects.toThrow('Ollama is unreachable.')
  })

  it('ignores pushes for other jobs', async () => {
    apiMock.get.mockResolvedValue({ data: running })
    const wait = awaitJob<string>(running, { intervalMs: 60_000 })
    await flush()

    hub.state.handlers.get('jobUpdated')!(finished({ id: 'other', result: 'not mine' }))
    hub.state.handlers.get('jobUpdated')!(finished({ result: 'mine' }))

    await expect(wait).resolves.toBe('mine')
  })

  it('opens the hub with a ticket, never the session token', async () => {
    apiMock.get.mockResolvedValue({ data: running })
    const wait = awaitJob(running, { intervalMs: 60_000 })
    await flush()

    await expect(hub.state.builtWith!.accessTokenFactory()).resolves.toBe('t')
    expect(apiMock.post).toHaveBeenCalledWith('/api/jobs/hub-ticket')

    hub.state.handlers.get('jobUpdated')!(finished({}))
    await wait
  })

  it('catches a job that finished before the hub was listening', async () => {
    apiMock.get.mockResolvedValue({ data: finished({ result: 'early' }) })

    await expect(awaitJob(running, { intervalMs: 60_000 })).resolves.toBe('early')
    expect(apiMock.get).toHaveBeenCalledWith('/api/jobs/j1')
  })

  it('falls back to reading the job when the hub cannot connect', async () => {
    hub.state.startFails = true
    apiMock.get
      .mockResolvedValueOnce({ data: running })
      .mockResolvedValueOnce({ data: running })
      .mockResolvedValueOnce({ data: finished({ result: 'polled' }) })

    await expect(awaitJob(running, { intervalMs: 1 })).resolves.toBe('polled')
  })

  it('reads the job again when the hub reconnects', async () => {
    apiMock.get.mockResolvedValueOnce({ data: running })
    const wait = awaitJob<string>(running, { intervalMs: 60_000 })
    await flush()

    apiMock.get.mockResolvedValueOnce({ data: finished({ result: 'missed push' }) })
    hub.state.reconnected.forEach((fn) => fn())

    await expect(wait).resolves.toBe('missed push')
  })

  it('rides out a few unreachable reads, then gives up', async () => {
    hub.state.startFails = true
    apiMock.get.mockRejectedValue(new AxiosError('Network Error'))

    await expect(awaitJob(running, { intervalMs: 1, maxUnreachable: 2 })).rejects.toThrow('Network Error')
    expect(apiMock.get.mock.calls.length).toBe(3)
  })

  it('reports a job the server no longer knows about', async () => {
    apiMock.get.mockRejectedValue(
      new AxiosError('Not Found', '404', undefined, undefined, {
        status: 404, data: {}, statusText: 'Not Found', headers: {}, config: {} as never,
      }),
    )

    await expect(awaitJob(running, { intervalMs: 60_000 })).rejects.toThrow('no longer available')
  })
})

describe('stopping a job', () => {
  beforeEach(() => {
    hub.state.handlers.clear()
    hub.state.status = 'Disconnected'
    apiMock.get.mockReset()
    apiMock.post.mockReset()
    apiMock.post.mockResolvedValue({ data: { ticket: 't' } })
  })

  afterEach(async () => {
    await stopJobUpdates()
  })

  it('lists a job as stoppable only while the page waits on it', async () => {
    apiMock.get.mockResolvedValue({ data: running })
    const wait = awaitJob(running, { intervalMs: 60_000 })
    await flush()

    expect(waitingJobs('test').map((job) => job.id)).toEqual(['j1'])
    expect(waitingJobs(['other'])).toEqual([])

    hub.state.handlers.get('jobUpdated')!(finished({ error: 'Stopped before it finished.' }))
    await expect(wait).rejects.toThrow('Stopped before it finished.')
    expect(waitingJobs('test')).toEqual([])
  })

  it('asks the server to stop, and treats a job already gone as stopped', async () => {
    apiMock.post.mockResolvedValueOnce({ data: running })
    await stopJob('j1')
    expect(apiMock.post).toHaveBeenCalledWith('/api/jobs/j1/stop')

    apiMock.post.mockRejectedValueOnce(
      new AxiosError('gone', '404', undefined, undefined, {
        status: 404, data: {}, statusText: '', headers: {}, config: {} as never,
      }),
    )
    await expect(stopJob('j1')).resolves.toBeUndefined()
  })
})
