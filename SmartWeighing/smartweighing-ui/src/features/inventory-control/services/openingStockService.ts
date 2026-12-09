/* ==========================================================================
   Growth Enzyme WeighPOS — Opening Stock Service
   Pure validation + trusted WebView2 desktop bridge client for
   PurchaseStore.PostOpeningStock.
   ========================================================================== */

import {
  DesktopHttpDomainError,
  type DesktopHttpOptions,
  fetchDesktopApiJson,
  normalizeDesktopBaseUrl,
} from '../../../shell/desktopApi'
import { callDotnet, isDesktop } from '../../../webview'
import type {
  OpeningStockDraftInput,
  OpeningStockMovementDto,
  OpeningStockPostResult,
  OpeningStockProductInfo,
  OpeningStockValidation,
} from '../types/openingStock'

export function createOpeningRequestId(): string {
  const ts = Date.now().toString(36)
  const rand = Math.random().toString(36).slice(2, 8)
  return `open-${ts}-${rand}`
}

export function todayLocalIsoDate(now: Date = new Date()): string {
  const year = now.getFullYear()
  const month = String(now.getMonth() + 1).padStart(2, '0')
  const day = String(now.getDate()).padStart(2, '0')
  return `${year}-${month}-${day}`
}

export function isValidIsoDate(raw: string): boolean {
  const trimmed = raw.trim()
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(trimmed)
  if (!match) return false

  const year = Number(match[1])
  const month = Number(match[2])
  const day = Number(match[3])
  const probe = new Date(Date.UTC(year, month - 1, day))
  return (
    probe.getUTCFullYear() === year &&
    probe.getUTCMonth() === month - 1 &&
    probe.getUTCDate() === day
  )
}

export function isExpiredDate(expiryDate: string, todayIso = todayLocalIsoDate()): boolean {
  const trimmed = expiryDate.trim()
  return Boolean(trimmed) && isValidIsoDate(trimmed) && trimmed < todayIso
}

export function normalizeOpeningStockPayload(
  input: OpeningStockDraftInput,
  product: OpeningStockProductInfo
): OpeningStockDraftInput {
  const sourceDoc = input.sourceDocumentId?.trim()
  return {
    requestId: input.requestId.trim(),
    productId: product.id,
    quantity: input.quantity,
    unitCost: input.unitCost,
    reason: input.reason.trim(),
    batchNumber: product.batchTracking ? input.batchNumber.trim() : '',
    expiryDate: product.expiryTracking ? input.expiryDate.trim() : '',
    ...(sourceDoc ? { sourceDocumentId: sourceDoc } : {}),
  }
}

export function validateOpeningStockInput(
  input: OpeningStockDraftInput,
  product: OpeningStockProductInfo | undefined
): OpeningStockValidation {
  const fieldErrors: Record<string, string> = {}

  if (!input.requestId || !input.requestId.trim()) {
    fieldErrors.requestId = 'Request ID is required before posting'
  }

  if (!input.productId.trim() || !product) {
    fieldErrors.productId = 'Select an existing product'
  }

  if (!Number.isFinite(input.quantity) || input.quantity <= 0) {
    fieldErrors.quantity = 'Enter an opening quantity greater than 0'
  }

  if (!Number.isFinite(input.unitCost) || input.unitCost < 0) {
    fieldErrors.unitCost = 'Unit cost cannot be negative'
  }

  if (!input.reason.trim()) {
    fieldErrors.reason = 'Enter a reason for this opening balance entry'
  }

  if (product) {
    if (product.batchTracking && !input.batchNumber.trim()) {
      fieldErrors.batchNumber = 'Batch number is required for batch-tracked products'
    }

    if (product.expiryTracking) {
      const expiry = input.expiryDate.trim()
      if (!expiry) {
        fieldErrors.expiryDate = 'Expiry date is required for expiry-tracked products'
      } else if (!isValidIsoDate(expiry)) {
        fieldErrors.expiryDate = 'Enter a valid expiry date (YYYY-MM-DD)'
      }
    }
  }

  const summary = Object.values(fieldErrors)
  return {
    valid: summary.length === 0,
    fieldErrors,
    summary,
  }
}

export interface MappedOpeningBridgeError {
  kind: 'conflict' | 'validation' | 'bridge'
  message: string
  fieldErrors: Record<string, string>
}

export function mapOpeningBridgeError(rawMessage: string): MappedOpeningBridgeError {
  const trimmed = rawMessage.trim()
  const colonIdx = trimmed.indexOf(':')
  const code = colonIdx > 0 ? trimmed.slice(0, colonIdx) : ''
  const detail = colonIdx > 0 ? trimmed.slice(colonIdx + 1).trim() : trimmed

  if (code === 'CONFLICT_REQUEST_ID') {
    return {
      kind: 'conflict',
      message:
        'This request ID was already committed with different opening stock data. Stock was not modified. Generate a new request ID if you intend to post a separate opening entry.',
      fieldErrors: { requestId: detail || 'Request ID conflict' },
    }
  }

  const fieldByCode: Record<string, string> = {
    INVALID_REQUEST_ID: 'requestId',
    INVALID_PRODUCT: 'productId',
    PRODUCT_NOT_FOUND: 'productId',
    INVALID_QUANTITY: 'quantity',
    INVALID_COST: 'unitCost',
    INVALID_REASON: 'reason',
    INVALID_BATCH_NUMBER: 'batchNumber',
    INVALID_EXPIRY_DATE: 'expiryDate',
  }

  const field = fieldByCode[code]
  if (field) {
    return {
      kind: 'validation',
      message: detail || trimmed,
      fieldErrors: { [field]: detail || trimmed },
    }
  }

  return {
    kind: 'bridge',
    message: trimmed || 'Desktop bridge call failed',
    fieldErrors: {},
  }
}

export type OpeningPostOutcome =
  | { ok: true; result: OpeningStockPostResult }
  | { ok: false; error: MappedOpeningBridgeError }

export type OpeningStorageMode =
  | 'desktop-webview'
  | 'browser-http'
  | 'desktop-unavailable'

export interface OpeningStockService {
  readonly mode: OpeningStorageMode
  readonly isDesktopAvailable: boolean
  listOpeningMovements: (productId?: string) => Promise<OpeningStockMovementDto[]>
  postOpeningStock: (
    input: OpeningStockDraftInput,
    product: OpeningStockProductInfo
  ) => Promise<OpeningPostOutcome>
}

export interface DesktopOpeningStockServiceOptions {
  invokeDotnet?: typeof callDotnet
  desktopCheck?: () => boolean
}

export function createDesktopOpeningStockService(
  options: DesktopOpeningStockServiceOptions = {}
): OpeningStockService {
  const invoke = options.invokeDotnet ?? callDotnet
  const checkDesktop = options.desktopCheck ?? isDesktop

  return {
    get mode(): OpeningStorageMode {
      return checkDesktop() ? 'desktop-webview' : 'desktop-unavailable'
    },

    get isDesktopAvailable() {
      return checkDesktop()
    },

    listOpeningMovements: async (productId?: string) => {
      if (!checkDesktop()) {
        throw new Error('Opening stock ledger requires the SmartWeighing desktop application.')
      }
      const res = await invoke<{ movements?: OpeningStockMovementDto[] }>(
        'inventory.listOpeningMovements',
        productId ? { productId, limit: 25 } : { limit: 25 }
      )
      return Array.isArray(res?.movements) ? res.movements : []
    },

    postOpeningStock: async (input, product) => {
      if (!checkDesktop()) {
        return {
          ok: false,
          error: {
            kind: 'bridge',
            message:
              'Opening stock ledger posting is only available inside SmartWeighing.Desktop.',
            fieldErrors: {},
          },
        }
      }

      const normalized = normalizeOpeningStockPayload(input, product)
      try {
        const result = await invoke<OpeningStockPostResult>(
          'inventory.postOpeningStock',
          { openingStock: normalized }
        )
        return { ok: true, result }
      } catch (err) {
        const raw = err instanceof Error ? err.message : 'Desktop bridge call failed'
        return { ok: false, error: mapOpeningBridgeError(raw) }
      }
    },
  }
}

/** Reads active SQLite products (including tracking & ledger stock) from the desktop HTTP API. */
export async function fetchDesktopOpeningProducts(
  options: DesktopHttpOptions = {}
): Promise<OpeningStockProductInfo[]> {
  const baseUrl = normalizeDesktopBaseUrl(options.baseUrl)
  const fetchFn = options.fetchFn ?? fetch
  const timeoutMs = options.timeoutMs ?? 2000

  const { data } = await fetchDesktopApiJson<{
    products?: {
      id: string
      nameEn: string
      sku: string
      unit?: string
      purchaseCost?: number
      currentStock?: number
      sellableStock?: number
      expiredStock?: number
      batchTracking?: boolean
      expiryTracking?: boolean
    }[]
  }>(
    baseUrl,
    '/api/products?status=active',
    {
      method: 'GET',
      headers: { Accept: 'application/json' },
    },
    { fetchFn, timeoutMs }
  )

  return Array.isArray(data?.products)
    ? data.products.map((p) => {
        const currentStock =
          typeof p.currentStock === 'number' && Number.isFinite(p.currentStock)
            ? p.currentStock
            : 0
        const sellableStock =
          typeof p.sellableStock === 'number' && Number.isFinite(p.sellableStock)
            ? p.sellableStock
            : currentStock
        const expiredStock =
          typeof p.expiredStock === 'number' && Number.isFinite(p.expiredStock)
            ? p.expiredStock
            : 0
        return {
          id: p.id,
          nameEn: p.nameEn,
          sku: p.sku,
          unit: p.unit || 'kg',
          purchaseCost:
            typeof p.purchaseCost === 'number' && Number.isFinite(p.purchaseCost)
              ? p.purchaseCost
              : 0,
          currentStock,
          sellableStock,
          expiredStock,
          batchTracking: Boolean(p.batchTracking),
          expiryTracking: Boolean(p.expiryTracking),
        }
      })
    : []
}

/** Standalone browser OpeningStockService backed by the running desktop loopback HTTP API. */
export function createHttpOpeningStockService(
  options: DesktopHttpOptions = {}
): OpeningStockService {
  const baseUrl = normalizeDesktopBaseUrl(options.baseUrl)
  const fetchFn = options.fetchFn ?? fetch
  const timeoutMs = options.timeoutMs ?? 8000

  return {
    mode: 'browser-http',
    isDesktopAvailable: true,

    listOpeningMovements: async (productId?: string) => {
      const params = new URLSearchParams({ limit: '25' })
      if (productId) params.set('productId', productId)
      const { data } = await fetchDesktopApiJson<{ movements?: OpeningStockMovementDto[] }>(
        baseUrl,
        `/api/inventory/opening-movements?${params.toString()}`,
        {
          method: 'GET',
          headers: { Accept: 'application/json' },
        },
        { fetchFn, timeoutMs }
      )
      return Array.isArray(data?.movements) ? data.movements : []
    },

    postOpeningStock: async (input, product) => {
      const normalized = normalizeOpeningStockPayload(input, product)
      try {
        const { data } = await fetchDesktopApiJson<OpeningStockPostResult>(
          baseUrl,
          '/api/inventory/opening-stock',
          {
            method: 'POST',
            headers: {
              Accept: 'application/json',
              'Content-Type': 'application/json',
            },
            body: JSON.stringify({ openingStock: normalized }),
          },
          { fetchFn, timeoutMs }
        )
        return { ok: true, result: data }
      } catch (err) {
        if (err instanceof DesktopHttpDomainError) {
          return { ok: false, error: mapOpeningBridgeError(err.message) }
        }
        const raw = err instanceof Error ? err.message : 'Desktop SQLite API call failed'
        return { ok: false, error: mapOpeningBridgeError(raw) }
      }
    },
  }
}

export function createUnavailableOpeningStockService(
  apiError?: string | null
): OpeningStockService {
  const reason =
    apiError?.trim() ||
    'SmartWeighing.Desktop must be running on this machine to post opening stock to SQLite.'

  return {
    mode: 'desktop-unavailable',
    isDesktopAvailable: false,

    listOpeningMovements: async () => {
      throw new Error(reason)
    },

    postOpeningStock: async () => ({
      ok: false,
      error: {
        kind: 'bridge',
        message: reason,
        fieldErrors: {},
      },
    }),
  }
}

export interface BrowserOpeningStockSession {
  mode: Extract<OpeningStorageMode, 'browser-http' | 'desktop-unavailable'>
  products: OpeningStockProductInfo[]
  service: OpeningStockService
  apiError: string | null
}

/**
 * Connects localhost browser Inventory/Opening Stock to the running desktop SQLite
 * loopback API, or explicitly returns a read-only disabled state when unavailable.
 * Never falls back to browser localStorage or product JSON.
 */
export async function resolveBrowserOpeningStockSession(
  options: DesktopHttpOptions = {}
): Promise<BrowserOpeningStockSession> {
  try {
    const products = await fetchDesktopOpeningProducts({
      ...options,
      timeoutMs: options.timeoutMs ?? 2000,
    })
    return {
      mode: 'browser-http',
      products,
      service: createHttpOpeningStockService({
        baseUrl: options.baseUrl,
        fetchFn: options.fetchFn,
      }),
      apiError: null,
    }
  } catch (err) {
    const message =
      err instanceof Error ? err.message : 'Desktop SQLite API unavailable'
    return {
      mode: 'desktop-unavailable',
      products: [],
      service: createUnavailableOpeningStockService(message),
      apiError: message,
    }
  }
}
