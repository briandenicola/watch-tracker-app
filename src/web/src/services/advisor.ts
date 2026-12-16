import { api } from './api'
import { waitForJob, type PollOptions } from '@/utils/backgroundJob'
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

/** Waits out a reply already being generated, such as one started before a reload. */
export function waitForAdvisorReply(
  state: AdvisorChatState,
  options?: PollOptions,
): Promise<AdvisorChatState> {
  return waitForJob(
    state,
    () => getAdvisorSession(state.session.id),
    (s) => s.pendingReply,
    options,
  )
}

/**
 * Sends a message and resolves once the reply is stored. The server answers the
 * POST at once and generates the reply in the background; this polls for it,
 * so a slow model cannot outlast the connection and lose the answer.
 */
export async function sendAdvisorMessage(
  sessionId: number,
  message: string,
): Promise<AdvisorChatState> {
  const { data } = await api.post<AdvisorChatState>(
    `/api/advisor/sessions/${sessionId}/messages`,
    { message },
  )
  return waitForAdvisorReply(data)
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
