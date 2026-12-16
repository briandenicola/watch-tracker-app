import { api } from './api'
import { awaitJob } from './jobs'
import type {
  AiJobStatus, ResaleRefreshSummary,
  Watch, CreateWatch, UpdateWatch, WearLog, ResaleValueEntry, CreateResaleValueEntry,
  UpdateWatchDisposition, WatchAnalysisResult, ApplyAnalysisResult,
  WishlistExtractionResult, RecordWearOptions, PriceAlert, PriceMonitoring,
  PriceObservation, PriceScanResult, UpdatePriceMonitoring,
} from '@/types'

const BASE_URL = window.location.origin

export function imageUrl(path: string): string {
  if (path.startsWith('http')) return path
  return `${BASE_URL}${path.startsWith('/') ? '' : '/'}${path}`
}

export async function getWatches(includeDisposed = false): Promise<Watch[]> {
  const { data } = await api.get<Watch[]>('/api/watches', {
    params: includeDisposed ? { includeDisposed: true } : undefined,
  })
  return data
}

export async function getWatch(id: number): Promise<Watch> {
  const { data } = await api.get<Watch>(`/api/watches/${id}`)
  return data
}

export async function createWatch(watch: CreateWatch): Promise<Watch> {
  const { data } = await api.post<Watch>('/api/watches', watch)
  return data
}

/** Reads a product page as a background job and resolves with what it found. */
export async function extractWishlistUrl(url: string): Promise<WishlistExtractionResult> {
  const { data } = await api.post<AiJobStatus>('/api/watches/wishlist/extract', { url })
  return awaitJob<WishlistExtractionResult>(data)
}

// Every field PUT /api/watches/{id} accepts. Typed as a record over UpdateWatch's
// keys, so adding a field to UpdateWatch fails the build until it is listed here.
// The endpoint replaces the whole watch, and anything missing from the payload is
// written back as null — which is how eight fields were silently wiped on save
// before this list existed.
const UPDATE_FIELDS: Record<keyof UpdateWatch, true> = {
  brand: true,
  model: true,
  movementType: true,
  category: true,
  caseSizeMm: true,
  caseThicknessMm: true,
  caseMaterial: true,
  bandType: true,
  bandColor: true,
  purchaseDate: true,
  purchasePrice: true,
  acquisitionType: true,
  acquiredFrom: true,
  acquisitionSourceUrl: true,
  notes: true,
  crystalType: true,
  caseShape: true,
  crownType: true,
  calendarType: true,
  dateComplication: true,
  countryOfOrigin: true,
  waterResistance: true,
  lugWidthMm: true,
  lugToLugMm: true,
  dialColor: true,
  bezelType: true,
  powerReserveHours: true,
  sku: true,
  serialNumber: true,
  productionYear: true,
  batteryType: true,
  lastBatteryChangedDate: true,
  warrantyExpiryDate: true,
  lastServicedDate: true,
  winderTpd: true,
  winderDirection: true,
  linkUrl: true,
  linkText: true,
  storageLocation: true,
  isWishList: true,
}

/**
 * Build a complete update payload from a loaded watch, so a change to one field
 * does not blank every other one. Pass `overrides` for the fields being changed.
 */
export function toUpdatePayload(watch: Watch, overrides: Partial<UpdateWatch> = {}): UpdateWatch {
  const payload: Record<string, unknown> = {}
  for (const field of Object.keys(UPDATE_FIELDS)) {
    const value = (watch as unknown as Record<string, unknown>)[field]
    // An empty string fails the server's [Url] check and means "not set" anyway.
    payload[field] = value === '' ? undefined : value
  }
  return { ...payload, ...overrides } as UpdateWatch
}

export async function updateWatch(id: number, watch: UpdateWatch): Promise<Watch> {
  const { data } = await api.put<Watch>(`/api/watches/${id}`, watch)
  return data
}

export async function deleteWatch(id: number): Promise<void> {
  await api.delete(`/api/watches/${id}`)
}

/**
 * Records a wear. With no options the server stamps it "now"; pass a date to
 * log a wear for a past day, as the wear log calendar does.
 */
export async function recordWear(id: number, worn?: RecordWearOptions): Promise<void> {
  await api.post(`/api/watches/${id}/wear`, worn)
}

export async function retireWatch(id: number): Promise<void> {
  await api.put(`/api/watches/${id}/retire`)
}

export async function unretireWatch(id: number): Promise<void> {
  await api.put(`/api/watches/${id}/unretire`)
}

export async function setWatchDisposition(id: number, disposition: UpdateWatchDisposition): Promise<Watch> {
  const { data } = await api.put<Watch>(`/api/watches/${id}/disposition`, disposition)
  return data
}

export async function clearWatchDisposition(id: number): Promise<Watch> {
  const { data } = await api.delete<Watch>(`/api/watches/${id}/disposition`)
  return data
}

export async function reorderWishlist(watchIds: number[]): Promise<void> {
  await api.put('/api/watches/wishlist/order', { watchIds })
}

export async function updateStorageSlots(
  location: string,
  placements: { watchId: number; slot: number }[],
): Promise<void> {
  await api.put('/api/watches/storage-slots', { location, placements })
}

export async function uploadImage(watchId: number, file: File): Promise<void> {
  const form = new FormData()
  form.append('files', file)
  await api.post(`/api/watches/${watchId}/images`, form)
}

export async function importImageFromUrl(watchId: number, url: string): Promise<void> {
  await api.post(`/api/watches/${watchId}/images/import-url`, { url })
}

export async function deleteImage(watchId: number, imageId: number): Promise<void> {
  await api.delete(`/api/watches/${watchId}/images/${imageId}`)
}

export async function removeBackground(watchId: number, imageId: number): Promise<void> {
  await api.post(`/api/watches/${watchId}/images/${imageId}/remove-background`)
}

/** Describes the watch and proposes values for its empty fields. Writes only the description. */
export async function analyzeWatch(watchId: number): Promise<WatchAnalysisResult> {
  const { data } = await api.post<AiJobStatus>(`/api/watches/${watchId}/analyze`)
  return awaitJob<WatchAnalysisResult>(data)
}

/** Writes the suggested values the owner ticked. */
export async function applyAnalysisSuggestions(
  watchId: number,
  values: Record<string, string>,
): Promise<ApplyAnalysisResult> {
  const { data } = await api.post<ApplyAnalysisResult>(`/api/watches/${watchId}/analyze/apply`, { values })
  return data
}

export async function getWearLogs(): Promise<WearLog[]> {
  const { data } = await api.get<WearLog[]>('/api/watches/wear-logs')
  return data
}

export async function deleteWearLog(logId: number): Promise<void> {
  await api.delete(`/api/watches/wear-logs/${logId}`)
}

export async function updateWearLogDate(logId: number, wornDate: string, startedAt?: string, endedAt?: string): Promise<void> {
  await api.put(`/api/watches/wear-logs/${logId}`, { wornDate, startedAt, endedAt })
}

export async function getResaleHistory(watchId: number): Promise<ResaleValueEntry[]> {
  const { data } = await api.get<ResaleValueEntry[]>(`/api/watches/${watchId}/resale-history`)
  return data
}

export async function addManualResaleValue(watchId: number, entry: CreateResaleValueEntry): Promise<Watch> {
  const { data } = await api.post<Watch>(`/api/watches/${watchId}/resale-value`, entry)
  return data
}

export async function deleteResaleValueEntry(entryId: number): Promise<void> {
  await api.delete(`/api/watches/resale-history/${entryId}`)
}

/** Refreshes the resale value as a background job; resolves with the updated watch. */
export async function refreshResaleValue(watchId: number): Promise<Watch | null> {
  const { data } = await api.post<AiJobStatus>(`/api/watches/${watchId}/resale-value/refresh`)
  return awaitJob<Watch | null>(data)
}

/** Refreshes every watch due one, as a background job; resolves with the tally. */
export async function refreshAllResaleValues(): Promise<ResaleRefreshSummary> {
  const { data } = await api.post<AiJobStatus>('/api/admin/resale-values/refresh-all')
  return awaitJob<ResaleRefreshSummary>(data)
}

export async function updatePriceMonitoring(
  watchId: number,
  monitoring: UpdatePriceMonitoring,
): Promise<PriceMonitoring> {
  const { data } = await api.put<PriceMonitoring>(`/api/watches/${watchId}/price-monitoring`, monitoring)
  return data
}

export async function scanWishlistPrice(watchId: number): Promise<PriceScanResult> {
  const { data } = await api.post<PriceScanResult>(`/api/watches/${watchId}/price-scan`)
  return data
}

export async function getPriceObservations(watchId: number): Promise<PriceObservation[]> {
  const { data } = await api.get<PriceObservation[]>(`/api/watches/${watchId}/price-observations`)
  return data
}

export async function getPriceAlerts(unreadOnly = false): Promise<PriceAlert[]> {
  const { data } = await api.get<PriceAlert[]>('/api/watches/price-alerts', {
    params: unreadOnly ? { unreadOnly: true } : undefined,
  })
  return data
}

export async function markPriceAlertRead(alertId: number): Promise<void> {
  await api.put(`/api/watches/price-alerts/${alertId}/read`)
}

export async function markAllPriceAlertsRead(): Promise<void> {
  await api.put('/api/watches/price-alerts/read-all')
}
