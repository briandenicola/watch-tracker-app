import { api } from './api'
import { awaitJob } from './jobs'
import { GenerationError } from '@/utils/backgroundJob'
import type { SendStyleMessage, StyleChatState, StyleRecommendation } from '@/types'

export async function getStyleChat(watchId: number): Promise<StyleChatState> {
  const { data } = await api.get<StyleChatState>(`/api/watches/${watchId}/style`)
  return data
}

/**
 * Waits out a reply being written in the background, such as one started before
 * the modal was reopened, then reads the conversation with it finished. A reply
 * that failed or was stopped is saved in the conversation saying why, so that is
 * not an error here; only failing to reach the server is.
 */
export async function waitForStyleReply(watchId: number, state: StyleChatState): Promise<StyleChatState> {
  if (!state.pendingReply?.running) return state
  try {
    await awaitJob(state.pendingReply)
  } catch (error: unknown) {
    if (!(error instanceof GenerationError)) throw error
  }
  return getStyleChat(watchId)
}

/**
 * Sends a turn. The server saves it with a running reply and answers at once
 * with both; `pendingReply` is the background job writing the reply.
 */
export async function postStyleMessage(watchId: number, payload: SendStyleMessage): Promise<StyleChatState> {
  const { data } = await api.post<StyleChatState>(`/api/watches/${watchId}/style/messages`, payload)
  return data
}

/** Sends a turn and resolves once its reply is finished, done or failed. */
export async function sendStyleMessage(watchId: number, payload: SendStyleMessage): Promise<StyleChatState> {
  return waitForStyleReply(watchId, await postStyleMessage(watchId, payload))
}

/** Clears the transcript and starts over. Remembered outfits are kept. */
export async function startStyleSession(watchId: number): Promise<StyleChatState> {
  const { data } = await api.post<StyleChatState>(`/api/watches/${watchId}/style/sessions`)
  return data
}

export async function rateStyleRecommendation(
  watchId: number,
  recommendationId: number,
  wasHelpful: boolean,
  notes?: string,
): Promise<StyleRecommendation> {
  const { data } = await api.post<StyleRecommendation>(
    `/api/watches/${watchId}/style/recommendations/${recommendationId}/feedback`,
    { wasHelpful, notes },
  )
  return data
}

export async function forgetStyleRecommendation(watchId: number, recommendationId: number): Promise<void> {
  await api.delete(`/api/watches/${watchId}/style/recommendations/${recommendationId}`)
}
