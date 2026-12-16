import axios from 'axios'
import type { AiJobStatus } from '@/types'

/**
 * A background generation that finished with an error. Its message was written
 * by the server for the user, so pages show it as is.
 */
export class GenerationError extends Error {
  constructor(message: string) {
    super(message)
    this.name = 'GenerationError'
  }
}

export interface PollOptions {
  /** Delay between reads. */
  intervalMs?: number
  /**
   * How many reads in a row may fail to reach the server before giving up. A
   * phone that locks or changes network drops a read or two; the job carries
   * on regardless, so a blip should not end the wait.
   */
  maxUnreachable?: number
}

const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms))

/**
 * Reads `read` until the job `jobOf` picks out has stopped running, then
 * returns the last state, or throws a GenerationError if the job failed.
 *
 * Generation runs on the server independent of any request, so these reads are
 * short and a proxy timeout or dropped connection cannot cost the result.
 */
export async function waitForJob<T>(
  initial: T,
  read: () => Promise<T>,
  jobOf: (state: T) => AiJobStatus | null | undefined,
  { intervalMs = 2500, maxUnreachable = 12 }: PollOptions = {},
): Promise<T> {
  let state = initial
  let unreachable = 0
  while (jobOf(state)?.running) {
    await sleep(intervalMs)
    try {
      state = await read()
      unreachable = 0
    } catch (error: unknown) {
      if (!axios.isAxiosError(error) || error.response || ++unreachable > maxUnreachable) throw error
    }
  }
  const failure = jobOf(state)?.error
  if (failure) throw new GenerationError(failure)
  return state
}
