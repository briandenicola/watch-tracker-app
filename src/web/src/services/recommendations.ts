import { api } from './api'
import { awaitJob } from './jobs'
import type { AiJobStatus, WatchRecommendation, WatchRecommendationRequest } from '@/types'

/** Starts a recommendation as a background job and resolves with it. */
export async function recommendWatch(
  outfit: WatchRecommendationRequest,
): Promise<WatchRecommendation> {
  const { data } = await api.post<AiJobStatus>('/api/recommendations/outfit', outfit)
  return awaitJob<WatchRecommendation>(data)
}
