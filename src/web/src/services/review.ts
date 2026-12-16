import { api } from './api'
import { awaitJob } from './jobs'
import type { AdvisorWishlistActionResult, CollectionReviewState } from '@/types'

export async function getCollectionReview(): Promise<CollectionReviewState> {
  const { data } = await api.get<CollectionReviewState>('/api/collection/review')
  return data
}

/**
 * Waits out a review generating in the background, such as one started before
 * a reload, then reads the stored result.
 */
export async function waitForCollectionReview(
  state: CollectionReviewState,
): Promise<CollectionReviewState> {
  if (!state.reviewJob) return state
  await awaitJob(state.reviewJob)
  return getCollectionReview()
}

/** Waits out a candidate search running in the background, then reads the result. */
export async function waitForCandidates(
  state: CollectionReviewState,
): Promise<CollectionReviewState> {
  if (!state.candidatesJob) return state
  await awaitJob(state.candidatesJob)
  return getCollectionReview()
}

/**
 * Starts a review and resolves once it is stored. The POST answers at once;
 * the review itself can take minutes and runs as a background job.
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
