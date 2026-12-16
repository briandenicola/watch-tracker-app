import { api } from './api'
import { awaitJob } from './jobs'
import { GenerationError } from '@/utils/backgroundJob'
import type {
  AdvisorChatState,
  AdvisorFeedbackKind,
  AdvisorRecommendationFeedback,
  AdvisorWishlistActionResult,
} from '@/types'

export async function getAdvisorChat(): Promise<AdvisorChatState> {
  const { data } = await api.get<AdvisorChatState>('/api/advisor')
  return data
}

export async function startAdvisorSession(): Promise<AdvisorChatState> {
  const { data } = await api.post<AdvisorChatState>('/api/advisor/sessions')
  return data
}

export async function getAdvisorSession(sessionId: number): Promise<AdvisorChatState> {
  const { data } = await api.get<AdvisorChatState>(`/api/advisor/sessions/${sessionId}`)
  return data
}

/**
 * Waits out a reply being written in the background, such as one started before
 * a reload, then reads the conversation with it finished. A reply that failed or
 * was stopped is saved in the conversation saying why, so that is not an error
 * here; only failing to reach the server is.
 */
export async function waitForAdvisorReply(state: AdvisorChatState): Promise<AdvisorChatState> {
  if (!state.pendingReply?.running) return state
  try {
    await awaitJob(state.pendingReply)
  } catch (error: unknown) {
    if (!(error instanceof GenerationError)) throw error
  }
  return getAdvisorSession(state.session.id)
}

/**
 * Sends a message. The server saves it with a running reply and answers at once:
 * the conversation it returns shows both, and `pendingReply` is the job writing
 * the reply, so a slow model cannot outlast the connection and lose the answer.
 */
export async function postAdvisorMessage(
  sessionId: number,
  message: string,
): Promise<AdvisorChatState> {
  const { data } = await api.post<AdvisorChatState>(
    `/api/advisor/sessions/${sessionId}/messages`,
    { message },
  )
  return data
}

/** Sends a message and resolves once its reply is finished, done or failed. */
export async function sendAdvisorMessage(
  sessionId: number,
  message: string,
): Promise<AdvisorChatState> {
  return waitForAdvisorReply(await postAdvisorMessage(sessionId, message))
}

export async function saveAdvisorFeedback(
  messageId: number,
  provider: string,
  providerItemId: string,
  kind: AdvisorFeedbackKind,
  notes?: string,
): Promise<AdvisorRecommendationFeedback> {
  const { data } = await api.put<AdvisorRecommendationFeedback>(
    `/api/advisor/messages/${messageId}/feedback`,
    { provider, providerItemId, kind, notes: notes || null },
  )
  return data
}

export async function removeAdvisorFeedback(feedbackId: number): Promise<void> {
  await api.delete(`/api/advisor/feedback/${feedbackId}`)
}

export async function addAdvisorRecommendationToWishlist(
  messageId: number,
  provider: string,
  providerItemId: string,
): Promise<AdvisorWishlistActionResult> {
  const { data } = await api.post<AdvisorWishlistActionResult>(
    `/api/advisor/messages/${messageId}/wishlist`,
    { provider, providerItemId },
  )
  return data
}
