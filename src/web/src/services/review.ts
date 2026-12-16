import { api } from './api'
import { waitForJob, type PollOptions } from '@/utils/backgroundJob'
import type { AdvisorWishlistActionResult, CollectionReviewState } from '@/types'

export async function getCollectionReview(): Promise<CollectionReviewState> {
  const { data } = await api.get<CollectionReviewState>('/api/collection/review')
  return data
}

/** Waits out a review already generating, such as one started before a reload. */
export function waitForCollectionReview(
  state: CollectionReviewState,
  options?: PollOptions,
): Promise<CollectionReviewState> {
  return waitForJob(state, getCollectionReview, (s) => s.reviewJob, options)
}

/** Waits out a candidate search already running. */
export function waitForCandidates(
  state: CollectionReviewState,
  options?: PollOptions,
): Promise<CollectionReviewState> {
  return waitForJob(state, getCollectionReview, (s) => s.candidatesJob, options)
}

/**
 * Starts a review on the server and resolves once it is stored. The POST
 * answers at once; the review itself can take minutes, so this polls rather
 * than holding a request open that a proxy or phone would cut.
 */
export async function generateCollectionReview(): Promise<CollectionReviewState> {
  const { data } = await api.post<CollectionReviewState>('/api/collection/review')
  return waitForCollectionReview(data)
}

/** Starts a candidate search and resolves with the review state holding its results. */
export async function generateCandidates(
  budget?: number,
  currency?: string,
): Promise<CollectionReviewState> {
  const { data } = await api.post<CollectionReviewState>(
    '/api/collection/review/candidates',
    { budget: budget ?? null, currency: currency ?? null },
  )
  return waitForCandidates(data)
}

export async function addCandidateToWishlist(
  provider: string,
  providerItemId: string,
): Promise<AdvisorWishlistActionResult> {
  const { data } = await api.post<AdvisorWishlistActionResult>(
    '/api/collection/review/candidates/wishlist',
    { provider, providerItemId },
  )
  return data
}
