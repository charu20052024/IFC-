/* ==========================================================================
   Growth Enzyme WeighPOS — Wastage & Stock Adjustment Service
   Append-only 'wastage' and 'adjustment' stock movements via WebView2 bridge
   or Desktop loopback HTTP API. Never falls back to browser localStorage.
   ========================================================================== */

import {
  DesktopHttpDomainError,
  type DesktopHttpOptions,
  fetchDesktopApiJson,
  normalizeDesktopBaseUrl,
} from '../../../shell/desktopApi'
import { callDotnet, isDesktop } from '../../../webview'
import type {
  OpeningStockBalanceDto,
  OpeningStockMovementDto,
  OpeningStockProductInfo,
  OpeningStockValidation,
} from '../types/openingStock'
import {
  fetchDesktopOpeningProducts,
  isValidIsoDate,
  type MappedOpeningBridgeError,
  type OpeningStorageMode,
} from './openingStockService'

export type AdjustmentMovementType = 'wastage' | 'adjustment'

export interface StockBalanceLotDto extends OpeningStockBalanceDto {
  isExpired: boolean
}

export interface StockAdjustmentDraftInput {
  requestId: string
  movementType: AdjustmentMovementType
  productId: string
  /** Signed change in product units: negative for deduction/wastage, positive for increase. */
  quantity: number
  unitCost: number
  reason: string
  batchNumber: string
  expiryDate: string
  sourceDocumentId?: string
}

export interface StockAdjustmentPostResult {
  movement: OpeningStockMovementDto
  balance: OpeningStockBalanceDto
  alreadyPosted: boolean
  productCurrentStock: number
  productSellableStock: number
  productExpiredStock: number
}

export type StockAdjustmentOutcome =
  | { ok: true; result: StockAdjustmentPostResult }
  | { ok: false; error: MappedOpeningBridgeError }

export interface StockAdjustmentService {
  readonly mode: OpeningStorageMode
  readonly isDesktopAvailable: boolean
  listBalances: (productId?: string) => Promise<StockBalanceLotDto[]>
  listAdjustmentMovements: (productId?: string) => Promise<OpeningStockMovementDto[]>
  postAdjustment: (
    input: StockAdjustmentDraftInput,
    product: OpeningStockProductInfo
  ) => Promise<StockAdjustmentOutcome>
}

export function createAdjustmentRequestId(movementType: AdjustmentMovementType): string {
  const prefix = movementType === 'wastage' ? 'wast' : 'adj'
  const ts = Date.now().toString(36)
  const rand = Math.random().toString(36).slice(2, 8)
  return `${prefix}-${ts}-${rand}`
}

function toMicros(qty: number): number {
  return Math.round((qty + Number.EPSILON) * 1_000_000)
}

export function normalizeAdjustmentPayload(
  input: StockAdjustmentDraftInput,
  product: OpeningStockProductInfo
): StockAdjustmentDraftInput {
  const sourceDoc = input.sourceDocumentId?.trim()
  return {
    requestId: input.requestId.trim(),
    movementType: input.movementType,
    productId: product.id,
    quantity: Math.round((input.quantity + Number.EPSILON) * 1_000_000) / 1_000_000,
    unitCost: input.quantity < 0 ? 0 : input.unitCost,
    reason: input.reason.trim(),
    batchNumber: product.batchTracking ? input.batchNumber.trim() : '',
    expiryDate: input.expiryDate.trim(),
    ...(sourceDoc ? { sourceDocumentId: sourceDoc } : {}),
  }
}

export function validateStockAdjustmentInput(
  input: StockAdjustmentDraftInput,
  product: OpeningStockProductInfo | undefined,
  lots: readonly StockBalanceLotDto[] = []
): OpeningStockValidation {
  const fieldErrors: Record<string, string> = {}

  if (!input.requestId || !input.requestId.trim()) {
    fieldErrors.requestId = 'Request ID is required before posting'
  }

  if (input.movementType !== 'wastage' && input.movementType !== 'adjustment') {
    fieldErrors.movementType = 'Movement type must be wastage or adjustment'
  }

  if (!input.productId.trim() || !product) {
    fieldErrors.productId = 'Select an existing product'
  }

  if (!Number.isFinite(input.quantity) || input.quantity === 0) {
    fieldErrors.quantity = 'Enter a non-zero quantity'
  } else if (input.movementType === 'wastage' && input.quantity > 0) {
    fieldErrors.quantity = 'Wastage must deduct stock (negative quantity)'
  }

  if (input.quantity > 0 && (!Number.isFinite(input.unitCost) || input.unitCost < 0)) {
    fieldErrors.unitCost = 'Unit cost cannot be negative'
  }

  if (!input.reason.trim()) {
    fieldErrors.reason = 'Enter a reason for this stock movement'
  }

  if (product) {
    const normalizedBatch = product.batchTracking ? input.batchNumber.trim() : ''
    const trimmedExpiry = input.expiryDate.trim()

    if (product.batchTracking && !normalizedBatch) {
      fieldErrors.batchNumber = 'Batch number is required for batch-tracked products'
    }

    if (product.expiryTracking) {
      if (!trimmedExpiry) {
        fieldErrors.expiryDate = 'Expiry date is required for expiry-tracked products'
      } else if (!isValidIsoDate(trimmedExpiry)) {
        fieldErrors.expiryDate = 'Enter a valid expiry date (YYYY-MM-DD)'
      }
    } else if (trimmedExpiry && !isValidIsoDate(trimmedExpiry)) {
      fieldErrors.expiryDate = 'Enter a valid expiry date (YYYY-MM-DD)'
    }

    if (
      !fieldErrors.quantity &&
      !fieldErrors.batchNumber &&
      !fieldErrors.expiryDate &&
      input.quantity < 0
    ) {
      const targetLot = lots.find(
        (l) =>
          l.productId === product.id &&
          l.batchNumber === normalizedBatch &&
          l.expiryDate === trimmedExpiry
      )
      const availableMicros = targetLot ? toMicros(Math.max(0, targetLot.quantity)) : 0
      const deductMicros = toMicros(Math.abs(input.quantity))
      if (!targetLot || deductMicros > availableMicros) {
        fieldErrors.quantity =
          availableMicros <= 0
            ? 'Selected lot has zero stock to deduct'
            : `Deduction (${Math.abs(input.quantity).toFixed(3)} ${product.unit}) exceeds lot balance (${(availableMicros / 1_000_000).toFixed(3)} ${product.unit})`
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

export function mapAdjustmentBridgeError(rawMessage: string): MappedOpeningBridgeError {
  const trimmed = rawMessage.trim()
  const colonIdx = trimmed.indexOf(':')
  const code = colonIdx > 0 ? trimmed.slice(0, colonIdx) : ''
  const detail = colonIdx > 0 ? trimmed.slice(colonIdx + 1).trim() : trimmed

  if (code === 'CONFLICT_REQUEST_ID') {
    return {
      kind: 'conflict',
      message:
        'This request ID was already committed with different movement data. Stock was not modified. Generate a new request ID if posting a separate entry.',
      fieldErrors: { requestId: detail || 'Request ID conflict' },
    }
  }

  const fieldByCode: Record<string, string> = {
    INVALID_REQUEST_ID: 'requestId',
    INVALID_MOVEMENT_TYPE: 'movementType',
    INVALID_PRODUCT: 'productId',
    PRODUCT_NOT_FOUND: 'productId',
    INVALID_QUANTITY: 'quantity',
    INSUFFICIENT_STOCK: 'quantity',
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

export interface DesktopStockAdjustmentServiceOptions {
  invokeDotnet?: typeof callDotnet
  desktopCheck?: () => boolean
}

export function createDesktopStockAdjustmentService(
  options: DesktopStockAdjustmentServiceOptions = {}
): StockAdjustmentService {
  const invoke = options.invokeDotnet ?? callDotnet
  const checkDesktop = options.desktopCheck ?? isDesktop

  return {
    get mode(): OpeningStorageMode {
      return checkDesktop() ? 'desktop-webview' : 'desktop-unavailable'
    },

    get isDesktopAvailable() {
      return checkDesktop()
    },

    listBalances: async (productId?: string) => {
      if (!checkDesktop()) {
        throw new Error('Stock balance lots require SmartWeighing.Desktop.')
      }
      const res = await invoke<{ balances?: StockBalanceLotDto[] }>(
        'inventory.listBalances',
        productId ? { productId } : {}
      )
      return Array.isArray(res?.balances) ? res.balances : []
    },

    listAdjustmentMovements: async (productId?: string) => {
      if (!checkDesktop()) {
        throw new Error('Stock adjustment ledger requires SmartWeighing.Desktop.')
      }
      const res = await invoke<{ movements?: OpeningStockMovementDto[] }>(
        'inventory.listMovements',
        {
          ...(productId ? { productId } : {}),
          movementTypes: ['wastage', 'adjustment'],
          limit: 30,
        }
      )
      return Array.isArray(res?.movements) ? res.movements : []
    },

    postAdjustment: async (input, product) => {
      if (!checkDesktop()) {
        return {
          ok: false,
          error: {
            kind: 'bridge',
            message:
              'Wastage and stock adjustment posting is only available inside SmartWeighing.Desktop.',
            fieldErrors: {},
          },
        }
      }

      const normalized = normalizeAdjustmentPayload(input, product)
      try {
        const result = await invoke<StockAdjustmentPostResult>(
          'inventory.postAdjustment',
          { adjustment: normalized }
        )
        return { ok: true, result }
      } catch (err) {
        const raw = err instanceof Error ? err.message : 'Desktop bridge call failed'
        return { ok: false, error: mapAdjustmentBridgeError(raw) }
      }
    },
  }
}

export function createHttpStockAdjustmentService(
  options: DesktopHttpOptions = {}
): StockAdjustmentService {
  const baseUrl = normalizeDesktopBaseUrl(options.baseUrl)
  const fetchFn = options.fetchFn ?? fetch
  const timeoutMs = options.timeoutMs ?? 8000

  return {
    mode: 'browser-http',
    isDesktopAvailable: true,

    listBalances: async (productId?: string) => {
      const params = new URLSearchParams()
      if (productId) params.set('productId', productId)
      const qs = params.toString()
      const { data } = await fetchDesktopApiJson<{ balances?: StockBalanceLotDto[] }>(
        baseUrl,
        `/api/inventory/balances${qs ? `?${qs}` : ''}`,
        { method: 'GET', headers: { Accept: 'application/json' } },
        { fetchFn, timeoutMs }
      )
      return Array.isArray(data?.balances) ? data.balances : []
    },

    listAdjustmentMovements: async (productId?: string) => {
      const params = new URLSearchParams({
        type: 'wastage,adjustment',
        limit: '30',
      })
      if (productId) params.set('productId', productId)
      const { data } = await fetchDesktopApiJson<{ movements?: OpeningStockMovementDto[] }>(
        baseUrl,
        `/api/inventory/movements?${params.toString()}`,
        { method: 'GET', headers: { Accept: 'application/json' } },
        { fetchFn, timeoutMs }
      )
      return Array.isArray(data?.movements) ? data.movements : []
    },

    postAdjustment: async (input, product) => {
      const normalized = normalizeAdjustmentPayload(input, product)
      try {
        const { data } = await fetchDesktopApiJson<StockAdjustmentPostResult>(
          baseUrl,
          '/api/inventory/adjustments',
          {
            method: 'POST',
            headers: {
              Accept: 'application/json',
              'Content-Type': 'application/json',
            },
            body: JSON.stringify({ adjustment: normalized }),
          },
          { fetchFn, timeoutMs }
        )
        return { ok: true, result: data }
      } catch (err) {
        if (err instanceof DesktopHttpDomainError) {
          return { ok: false, error: mapAdjustmentBridgeError(err.message) }
        }
        const raw = err instanceof Error ? err.message : 'Desktop SQLite API call failed'
        return { ok: false, error: mapAdjustmentBridgeError(raw) }
      }
    },
  }
}

export function createUnavailableStockAdjustmentService(
  apiError?: string | null
): StockAdjustmentService {
  const reason =
    apiError?.trim() ||
    'SmartWeighing.Desktop must be running on this machine to record wastage or stock adjustments.'

  return {
    mode: 'desktop-unavailable',
    isDesktopAvailable: false,

    listBalances: async () => {
      throw new Error(reason)
    },

    listAdjustmentMovements: async () => {
      throw new Error(reason)
    },

    postAdjustment: async () => ({
      ok: false,
      error: {
        kind: 'bridge',
        message: reason,
        fieldErrors: {},
      },
    }),
  }
}

export interface BrowserStockAdjustmentSession {
  mode: Extract<OpeningStorageMode, 'browser-http' | 'desktop-unavailable'>
  products: OpeningStockProductInfo[]
  service: StockAdjustmentService
  apiError: string | null
}

export async function resolveBrowserStockAdjustmentSession(
  options: DesktopHttpOptions = {}
): Promise<BrowserStockAdjustmentSession> {
  try {
    const products = await fetchDesktopOpeningProducts({
      ...options,
      timeoutMs: options.timeoutMs ?? 2000,
    })
    return {
      mode: 'browser-http',
      products,
      service: createHttpStockAdjustmentService({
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
      service: createUnavailableStockAdjustmentService(message),
      apiError: message,
    }
  }
}
