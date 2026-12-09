/* ==========================================================================
   Growth Enzyme WeighPOS — Sales Returns Service
   Pure validation, integer-paise proportional refund preview, and trusted
   desktop WebView2 / localhost HTTP SQLite bridge (zero localStorage fallback).
   ========================================================================== */

import {
  DesktopHttpDomainError,
  type DesktopHttpOptions,
  fetchDesktopApiJson,
  normalizeDesktopBaseUrl,
} from '../../../shell/desktopApi'
import {
  invalidateDesktopProductCache,
  refreshDesktopProductStock,
} from '../../../shell/products/mock-data'
import { callDotnet } from '../../../webview'
import type {
  MappedReturnBridgeError,
  PostSaleReturnInput,
  PostSaleReturnOutcome,
  PostSaleReturnResult,
  RefundMethod,
  ReturnCondition,
  ReturnRefundPreview,
  SaleLineStateDto,
  SaleReturnContextDto,
  SaleReturnLineInput,
  SaleReturnValidation,
  SalesReturnStorageMode,
  SaleSummaryDto,
} from '../types'

const QTY_MICROS_PER_UNIT = 1_000_000n
const PAISE_PER_RUPEE = 100

const VALID_CONDITIONS = new Set<ReturnCondition>([
  'resellable',
  'spoiled',
  'damaged',
  'expired',
])
const VALID_REFUND_METHODS = new Set<RefundMethod>(['original', 'cash', 'upi', 'card'])

export function createReturnRequestId(): string {
  const ts = Date.now().toString(36)
  const rand = Math.random().toString(36).slice(2, 8)
  return `retreq-${ts}-${rand}`
}

export function qtyToMicrosBigInt(qty: number): bigint {
  if (!Number.isFinite(qty) || qty <= 0) return 0n
  return BigInt(Math.round(qty * 1_000_000))
}

export function rupeesToPaiseInt(rupees: number): number {
  if (!Number.isFinite(rupees) || rupees <= 0) return 0
  return Math.round(rupees * PAISE_PER_RUPEE)
}

export function paiseToRupees(paise: number): number {
  return paise / PAISE_PER_RUPEE
}

function roundDivHalfAwayFromZero(numerator: bigint, denominator: bigint): bigint {
  if (denominator === 0n) return 0n
  const q = numerator / denominator
  const r = numerator % denominator
  if (r === 0n) return q
  const absR = r < 0n ? -r : r
  const absD = denominator < 0n ? -denominator : denominator
  if (absR * 2n >= absD) {
    return numerator >= 0n ? q + 1n : q - 1n
  }
  return q
}

/**
 * Computes proportional integer-paise refund preview matching SaleStore.PostReturn:
 * final return of remaining line qty reconciles exact net-paid remainder with zero drift.
 */
export function computeReturnRefundPreview(
  lineStates: readonly SaleLineStateDto[],
  draftLines: readonly Pick<SaleReturnLineInput, 'saleLineId' | 'quantity'>[]
): ReturnRefundPreview {
  const byId = new Map<string, SaleLineStateDto>()
  for (const state of lineStates) {
    byId.set(state.saleLineId, state)
  }

  const runningReturned = new Map<string, bigint>()
  const runningRefunded = new Map<string, bigint>()
  for (const state of lineStates) {
    runningReturned.set(state.saleLineId, qtyToMicrosBigInt(state.returnedQty))
    runningRefunded.set(
      state.saleLineId,
      BigInt(rupeesToPaiseInt(state.refundedAmount))
    )
  }

  const byLineId: ReturnRefundPreview['byLineId'] = {}
  let totalRefundPaise = 0

  for (const draft of draftLines) {
    const state = byId.get(draft.saleLineId)
    if (!state) continue
    const reqMicros = qtyToMicrosBigInt(draft.quantity)
    if (reqMicros <= 0n) continue

    const soldMicros = qtyToMicrosBigInt(state.soldQty)
    if (soldMicros <= 0n) continue

    const prevQty = runningReturned.get(state.saleLineId) ?? 0n
    const remainingQty = soldMicros > prevQty ? soldMicros - prevQty : 0n
    const clampedQty = reqMicros > remainingQty ? remainingQty : reqMicros
    if (clampedQty <= 0n) continue

    const netPaidPaise = BigInt(rupeesToPaiseInt(state.netPaidLineTotal))
    const prevRefund = runningRefunded.get(state.saleLineId) ?? 0n
    const remainingRefund = netPaidPaise > prevRefund ? netPaidPaise - prevRefund : 0n

    let lineRefundPaiseBig: bigint
    if (clampedQty === remainingQty) {
      lineRefundPaiseBig = remainingRefund
    } else {
      const raw = roundDivHalfAwayFromZero(clampedQty * netPaidPaise, soldMicros)
      lineRefundPaiseBig = raw > remainingRefund ? remainingRefund : raw < 0n ? 0n : raw
    }

    const lineRefundPaise = Number(lineRefundPaiseBig)
    runningReturned.set(state.saleLineId, prevQty + clampedQty)
    runningRefunded.set(state.saleLineId, prevRefund + lineRefundPaiseBig)

    const existing = byLineId[state.saleLineId]
    const accumulatedPaise = (existing?.refundPaise ?? 0) + lineRefundPaise
    byLineId[state.saleLineId] = {
      saleLineId: state.saleLineId,
      refundPaise: accumulatedPaise,
      refundRupees: paiseToRupees(accumulatedPaise),
    }
    totalRefundPaise += lineRefundPaise
  }

  return {
    totalRefundPaise,
    totalRefundRupees: paiseToRupees(totalRefundPaise),
    byLineId,
  }
}

export function validateReturnDraft(
  input: PostSaleReturnInput,
  lineStates: readonly SaleLineStateDto[]
): SaleReturnValidation {
  const errors: string[] = []
  const lineErrors: Record<string, string> = {}

  if (!input.idempotencyKey || !input.idempotencyKey.trim()) {
    errors.push('Return request ID is missing.')
  }
  if (!input.saleId || !input.saleId.trim()) {
    errors.push('Select an invoice before posting a return.')
  }
  if (!VALID_REFUND_METHODS.has(input.refundMethod)) {
    errors.push('Select a valid refund method.')
  }

  if (!Array.isArray(input.lines) || input.lines.length === 0) {
    errors.push('Enter a return quantity greater than 0 on at least one sold line.')
    return { valid: false, errors, lineErrors }
  }

  const byId = new Map<string, SaleLineStateDto>()
  for (const state of lineStates) {
    byId.set(state.saleLineId, state)
  }

  const accumulatedMicros = new Map<string, bigint>()
  for (const line of input.lines) {
    const state = byId.get(line.saleLineId)
    if (!state) {
      lineErrors[line.saleLineId] = 'Line does not belong to the selected invoice.'
      continue
    }

    const micros = qtyToMicrosBigInt(line.quantity)
    if (micros <= 0n) {
      lineErrors[line.saleLineId] = 'Return quantity must be greater than 0.'
      continue
    }

    const nextTotal = (accumulatedMicros.get(line.saleLineId) ?? 0n) + micros
    accumulatedMicros.set(line.saleLineId, nextTotal)

    const returnableMicros = qtyToMicrosBigInt(state.returnableQty)
    if (nextTotal > returnableMicros) {
      lineErrors[line.saleLineId] =
        `Cannot exceed remaining ${state.returnableQty} ${state.unit}.`
      continue
    }

    if (!VALID_CONDITIONS.has(line.condition)) {
      lineErrors[line.saleLineId] = 'Select a valid return condition.'
      continue
    }

    if (!line.reason || !line.reason.trim()) {
      lineErrors[line.saleLineId] = 'Enter a short return reason.'
    }
  }

  // Ensure at least one valid line exists when no global errors fired yet.
  if (Object.keys(lineErrors).length > 0 && errors.length === 0) {
    errors.push('Fix highlighted line issues before posting the return.')
  }

  return {
    valid: errors.length === 0 && Object.keys(lineErrors).length === 0,
    errors,
    lineErrors,
  }
}

export function normalizeReturnInput(input: PostSaleReturnInput): PostSaleReturnInput {
  return {
    idempotencyKey: input.idempotencyKey.trim(),
    saleId: input.saleId.trim(),
    refundMethod: input.refundMethod,
    lines: input.lines.map((line) => ({
      saleLineId: line.saleLineId.trim(),
      quantity:
        Number(qtyToMicrosBigInt(line.quantity)) / Number(QTY_MICROS_PER_UNIT),
      condition: line.condition,
      reason: line.reason.trim(),
    })),
  }
}

export function mapReturnBridgeError(raw: string): MappedReturnBridgeError {
  const trimmed = (raw || '').trim()
  const idx = trimmed.indexOf(':')
  const code = idx >= 0 ? trimmed.slice(0, idx).trim() : trimmed
  const detail = idx >= 0 ? trimmed.slice(idx + 1).trim() : trimmed

  switch (code) {
    case 'CONFLICT_REQUEST_ID':
      return {
        kind: 'conflict',
        message:
          detail ||
          'This return request ID was already used for different items. Reset the form to start a new return.',
      }
    case 'OVER_RETURN':
      return {
        kind: 'over-return',
        message:
          detail ||
          'Return quantity exceeds the remaining returnable quantity for this invoice.',
      }
    case 'SALE_NOT_FOUND':
      return {
        kind: 'not-found',
        message: 'Invoice was not found in SQLite.',
      }
    case 'INVALID_CONDITION':
    case 'INVALID_LINE':
    case 'INVALID_QTY':
    case 'INVALID_REASON':
    case 'INVALID_METHOD':
    case 'INVALID_REQUEST_ID':
    case 'INVALID_SALE':
    case 'EMPTY_RETURN_LINES':
      return {
        kind: 'validation',
        message: detail || 'Return details failed validation.',
      }
    default:
      return {
        kind: 'bridge',
        message: trimmed || 'Desktop SQLite return request failed.',
      }
  }
}

function applyCommittedStockUpdates(result: PostSaleReturnResult): void {
  if (!Array.isArray(result.updatedStocks) || result.updatedStocks.length === 0) {
    return
  }
  for (const s of result.updatedStocks) {
    refreshDesktopProductStock(
      s.productId,
      s.currentStock,
      s.sellableStock,
      s.expiredStock
    )
  }
  invalidateDesktopProductCache()
}

export interface SalesReturnService {
  readonly mode: SalesReturnStorageMode
  readonly isDesktopAvailable: boolean
  listSales(search?: string, limit?: number): Promise<SaleSummaryDto[]>
  getSale(saleIdOrInvoice: string): Promise<SaleReturnContextDto>
  postReturn(input: PostSaleReturnInput): Promise<PostSaleReturnOutcome>
}

export function createDesktopSalesReturnService(): SalesReturnService {
  return {
    mode: 'desktop-webview',
    isDesktopAvailable: true,

    listSales: async (search?: string, limit = 50) => {
      const res = await callDotnet<{ sales: SaleSummaryDto[] }>('pos.listSales', {
        search: search?.trim() || '',
        limit,
      })
      return Array.isArray(res?.sales) ? res.sales : []
    },

    getSale: async (saleIdOrInvoice: string) => {
      const res = await callDotnet<{ context: SaleReturnContextDto }>('pos.getSale', {
        id: saleIdOrInvoice.trim(),
      })
      if (!res?.context) {
        throw new Error('SALE_NOT_FOUND')
      }
      return res.context
    },

    postReturn: async (input: PostSaleReturnInput) => {
      const normalized = normalizeReturnInput(input)
      try {
        const result = await callDotnet<PostSaleReturnResult>('pos.postReturn', {
          saleReturn: normalized,
        })
        if (Array.isArray(result.restockedAllocations) && result.restockedAllocations.length > 0) {
          applyCommittedStockUpdates(result)
        }
        return { ok: true, result }
      } catch (err) {
        const raw = err instanceof Error ? err.message : 'Desktop bridge error'
        return { ok: false, error: mapReturnBridgeError(raw) }
      }
    },
  }
}

export function createHttpSalesReturnService(
  options: DesktopHttpOptions = {}
): SalesReturnService {
  const baseUrl = normalizeDesktopBaseUrl(options.baseUrl)
  const fetchFn = options.fetchFn ?? fetch
  const timeoutMs = options.timeoutMs ?? 8000

  return {
    mode: 'browser-http',
    isDesktopAvailable: true,

    listSales: async (search?: string, limit = 50) => {
      const params = new URLSearchParams({ limit: String(limit) })
      if (search && search.trim()) params.set('search', search.trim())
      const { data } = await fetchDesktopApiJson<{ sales?: SaleSummaryDto[] }>(
        baseUrl,
        `/api/pos/sales?${params.toString()}`,
        {
          method: 'GET',
          headers: { Accept: 'application/json' },
        },
        { fetchFn, timeoutMs }
      )
      return Array.isArray(data?.sales) ? data.sales : []
    },

    getSale: async (saleIdOrInvoice: string) => {
      const encoded = encodeURIComponent(saleIdOrInvoice.trim())
      const { data } = await fetchDesktopApiJson<{ context?: SaleReturnContextDto }>(
        baseUrl,
        `/api/pos/sales/${encoded}`,
        {
          method: 'GET',
          headers: { Accept: 'application/json' },
        },
        { fetchFn, timeoutMs }
      )
      if (!data?.context) {
        throw new Error('SALE_NOT_FOUND')
      }
      return data.context
    },

    postReturn: async (input: PostSaleReturnInput) => {
      const normalized = normalizeReturnInput(input)
      try {
        const { data } = await fetchDesktopApiJson<PostSaleReturnResult>(
          baseUrl,
          '/api/pos/returns',
          {
            method: 'POST',
            headers: {
              Accept: 'application/json',
              'Content-Type': 'application/json',
            },
            body: JSON.stringify({ saleReturn: normalized }),
          },
          { fetchFn, timeoutMs }
        )
        if (Array.isArray(data.restockedAllocations) && data.restockedAllocations.length > 0) {
          applyCommittedStockUpdates(data)
        }
        return { ok: true, result: data }
      } catch (err) {
        if (err instanceof DesktopHttpDomainError) {
          return { ok: false, error: mapReturnBridgeError(err.message) }
        }
        const raw = err instanceof Error ? err.message : 'Desktop SQLite API call failed'
        return { ok: false, error: mapReturnBridgeError(raw) }
      }
    },
  }
}

export function createUnavailableSalesReturnService(
  apiError?: string | null
): SalesReturnService {
  const reason =
    apiError?.trim() ||
    'SmartWeighing.Desktop must be running on this machine to process sales returns and refunds.'

  return {
    mode: 'desktop-unavailable',
    isDesktopAvailable: false,

    listSales: async () => {
      throw new Error(reason)
    },

    getSale: async () => {
      throw new Error(reason)
    },

    postReturn: async () => ({
      ok: false,
      error: {
        kind: 'bridge',
        message: reason,
      },
    }),
  }
}

export interface BrowserSalesReturnSession {
  mode: Extract<SalesReturnStorageMode, 'browser-http' | 'desktop-unavailable'>
  initialSales: SaleSummaryDto[]
  service: SalesReturnService
  apiError: string | null
}

/**
 * Connects localhost browser Sales Returns to the running desktop SQLite
 * loopback API, or explicitly returns a disabled state when unavailable.
 * Never falls back to localStorage for returns, refunds, or stock.
 */
export async function resolveBrowserSalesReturnSession(
  options: DesktopHttpOptions = {}
): Promise<BrowserSalesReturnSession> {
  const httpService = createHttpSalesReturnService({
    baseUrl: options.baseUrl,
    fetchFn: options.fetchFn,
    timeoutMs: options.timeoutMs ?? 2000,
  })
  try {
    const initialSales = await httpService.listSales('', 50)
    return {
      mode: 'browser-http',
      initialSales,
      service: createHttpSalesReturnService({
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
      initialSales: [],
      service: createUnavailableSalesReturnService(message),
      apiError: message,
    }
  }
}
