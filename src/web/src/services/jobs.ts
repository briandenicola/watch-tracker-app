import axios from 'axios'
import { reactive } from 'vue'
import {
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
  type HubConnection,
} from '@microsoft/signalr'
import { api } from './api'
import { useAuthStore } from '@/stores/auth'
import { GenerationError } from '@/utils/backgroundJob'
import type { AiJobStatus } from '@/types'

/**
 * Background AI jobs.
 *
 * Every slow AI call starts a job on the server and answers at once; the job
 * keeps running however long the model takes, whatever happens to this page's
 * connection. Updates arrive over a SignalR hub (WebSockets where the proxy
 * allows them). Pushes can be missed — a phone locks, a socket drops — so a
 * waiting page also reads the job now and then, and straight away whenever the
 * socket reconnects or the page becomes visible again.
 */

const HUB_PATH = '/hubs/jobs'

/** How often a waiting job is read while the hub is down. */
const READ_INTERVAL_MS = 3000
/** While the hub is up it does the work; reads are only a backstop. */
const CONNECTED_READ_EVERY = 5

type Listener = (job: AiJobStatus) => void

let connection: HubConnection | null = null
let connectedAs: string | null = null
let starting: Promise<void> | null = null
const listeners = new Map<string, Set<Listener>>()
const resyncs = new Set<() => void>()
/** Jobs this page is waiting on, by id: what a Stop button can stop. */
const waiting = reactive(new Map<string, AiJobStatus>())

/**
 * The hub never sees the session token: SignalR would put it in the WebSocket
 * URL, which the request log records. It gets a one-minute ticket instead.
 */
async function hubTicket(): Promise<string> {
  const { data } = await api.post<{ ticket: string }>('/api/jobs/hub-ticket')
  return data.ticket
}

function dispatch(job: AiJobStatus) {
  listeners.get(job.id)?.forEach((listener) => listener(job))
}

function currentUser(): string | null {
  return useAuthStore().user?.username ?? null
}

/** Opens the hub if it is not open. Failure is fine: waiting falls back to reads. */
function connect(): Promise<void> {
  const user = currentUser()
  if (connection && connectedAs !== user) void stopJobUpdates()

  if (!connection) {
    connection = new HubConnectionBuilder()
      .withUrl(HUB_PATH, { accessTokenFactory: hubTicket, withCredentials: false })
      .withAutomaticReconnect([0, 2000, 5000, 10000, 30000])
      .configureLogging(LogLevel.Warning)
      .build()
    connection.on('jobUpdated', dispatch)
    // A push sent while disconnected is gone; read every waiting job again.
    connection.onreconnected(() => resyncs.forEach((resync) => resync()))
    connectedAs = user
  }

  if (connection.state === HubConnectionState.Disconnected) {
    starting = connection.start().catch(() => undefined)
  }
  return starting ?? Promise.resolve()
}

function hubConnected(): boolean {
  return connection?.state === HubConnectionState.Connected
}

/** Closes the hub, e.g. on sign-out, so it stops hearing about the old user's jobs. */
export async function stopJobUpdates(): Promise<void> {
  const closing = connection
  connection = null
  connectedAs = null
  starting = null
  await closing?.stop().catch(() => undefined)
}

export async function getJob(id: string): Promise<AiJobStatus> {
  const { data } = await api.get<AiJobStatus>(`/api/jobs/${id}`)
  return data
}

/** Running jobs of these kinds that this page is waiting on. */
export function waitingJobs(kinds: string | string[]): AiJobStatus[] {
  const wanted = Array.isArray(kinds) ? kinds : [kinds]
  return [...waiting.values()].filter((job) => wanted.includes(job.kind))
}

/**
 * Asks the server to stop a job. AI work has no time limit, so this is how one
 * that is taking too long ends. The job then finishes with an error saying it
 * was stopped, which reaches the waiting page like any other finish.
 */
export async function stopJob(id: string): Promise<void> {
  try {
    await api.post(`/api/jobs/${id}/stop`)
  } catch (error: unknown) {
    // Already gone: nothing left to stop.
    if (!(axios.isAxiosError(error) && error.response?.status === 404)) throw error
  }
}

export interface AwaitJobOptions {
  /** Override the read interval; for tests. */
  intervalMs?: number
  /**
   * How many reads in a row may fail to reach the server before giving up. The
   * job carries on regardless, so a short blip should not end the wait.
   */
  maxUnreachable?: number
}

/**
 * Resolves with the job's result once it finishes, or rejects with a
 * GenerationError carrying the server's reason if it failed.
 */
export function awaitJob<T>(job: AiJobStatus, options: AwaitJobOptions = {}): Promise<T> {
  const { intervalMs = READ_INTERVAL_MS, maxUnreachable = 20 } = options
  if (!job.running) return settle<T>(job)

  return new Promise<T>((resolve, reject) => {
    let done = false
    let unreachable = 0
    let tick = 0

    const finish = (latest: AiJobStatus) => {
      if (done || latest.running) return
      done = true
      cleanup()
      settle<T>(latest).then(resolve, reject)
    }

    const fail = (error: unknown) => {
      if (done) return
      done = true
      cleanup()
      reject(error)
    }

    const read = async () => {
      if (done) return
      try {
        finish(await getJob(job.id))
        unreachable = 0
      } catch (error: unknown) {
        if (axios.isAxiosError(error) && error.response?.status === 404) {
          fail(new GenerationError('This job is no longer available. Try again.'))
        } else if (axios.isAxiosError(error) && !error.response) {
          if (++unreachable > maxUnreachable) fail(error)
        } else {
          fail(error)
        }
      }
    }

    const onVisible = () => {
      if (document.visibilityState === 'visible') void read()
    }

    const timer = setInterval(() => {
      tick++
      if (!hubConnected() || tick % CONNECTED_READ_EVERY === 0) void read()
    }, intervalMs)

    let set = listeners.get(job.id)
    if (!set) listeners.set(job.id, (set = new Set()))
    set.add(finish)
    resyncs.add(read)
    waiting.set(job.id, job)
    document.addEventListener('visibilitychange', onVisible)

    function cleanup() {
      clearInterval(timer)
      set!.delete(finish)
      if (!set!.size) listeners.delete(job.id)
      resyncs.delete(read)
      if (!listeners.has(job.id)) waiting.delete(job.id)
      document.removeEventListener('visibilitychange', onVisible)
    }

    // The job may have finished before the hub was listening; read once
    // connected so that push is not the only way to learn about it.
    void connect().then(read)
  })
}

function settle<T>(job: AiJobStatus): Promise<T> {
  return job.error
    ? Promise.reject(new GenerationError(job.error))
    : Promise.resolve(job.result as T)
}
