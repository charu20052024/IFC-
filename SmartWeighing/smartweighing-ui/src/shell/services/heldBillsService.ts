/* ==========================================================================
   Growth Enzyme WeighPOS — Held Bills Service
   Durable held carts (carts / cart_lines) via WebView2 bridge or desktop
   loopback HTTP API (127.0.0.1:5174). Zero localStorage fallback.
   ========================================================================== */

import {
  DesktopHttpDomainError,
  type DesktopHttpOptions,
  fetchDesktopApiJson,
  normalizeDesktopBaseUrl,
} from '../desktopApi'
import { callDotnet, isDesktop } from '../../webview'
import type { CartItem, PaymentMethod } from '../components/BillingPanel'
import type { Product } from '../components/productTypes'
import {
  type PosStorageMode,
  qtyToMicros,
  rupeesToPaise,
} from './posCheckoutService'

export type HeldBillStorageMode = PosStorageMode

export interface HeldBillLineDto {
  id: string
  lineIndex: number
  productId: string
  productName: string
  sku: string
  unit: string
  sellMode: 'weight' | 'count' | 'prepack'
  quantity: number
  unitPrice: number
  pricingBaseQty: number
  lineTotal: number
  productExists: boolean
  productActive: boolean
  currentUnitPrice: number
  currentPricingBaseQty: number
  priceChanged: boolean
  currentSellableStock: number
  stockInsufficient: boolean
}

export interface HeldBillDto {
  id: string
  holdNumber: string
  idempotencyKey: string
  customerId: string
  customerName: string
  discountPercent: number
  paymentMethod: PaymentMethod
  note: string
  status: 'held' | 'completed' | 'discarded'
  version: number
  convertedSaleId: string | null
  subtotal: number
  discount: number
  taxTotal: number
  grandTotal: number
  hasPriceChanges: boolean
  hasStockIssues: boolean
  hasInactiveProducts: boolean
  businessDate: string
  createdAt: string
  updatedAt: string
  lines: HeldBillLineDto[]
}

export interface HoldBillLineInput {
  productId: string
  quantity: number
  sourceCartLineId?: string
}

export interface HoldBillRequest {
  id?: string
  expectedVersion?: number
  idempotencyKey: string
  customerId: string
  customerName: string
  discountPercent: number
  paymentMethod: PaymentMethod
  note: string
  repriceToCurrent?: boolean
  lines: HoldBillLineInput[]
}

export interface HoldBillResult {
  alreadyCommitted: boolean
  heldBill: HeldBillDto
}

export interface HeldBillPriceDiff {
  lineId: string
  productId: string
  productName: string
  heldUnitPrice: number
  heldPricingBaseQty: number
  currentUnitPrice: number
  currentPricingBaseQty: number
  unit: string
}

export interface ResumedBillAssessment {
  hasPriceChanges: boolean
  priceDiffs: HeldBillPriceDiff[]
  hasInactiveOrMissing: boolean
  inactiveLineNames: string[]
  hasStockIssues: boolean
  stockWarningsByProduct: Record<string, string>
}

export interface MappedHeldBillError {
  kind:
    | 'conflict-version'
    | 'not-active'
    | 'conflict-request'
    | 'not-found'
    | 'validation'
    | 'bridge'
  message: string
}

export interface HeldBillsService {
  readonly mode: HeldBillStorageMode
  readonly isDesktopAvailable: boolean
  listHeldBills(search?: string, limit?: number): Promise<HeldBillDto[]>
  getHeldBill(idOrHoldNumber: string): Promise<HeldBillDto>
  holdBill(input: HoldBillRequest): Promise<HoldBillResult>
  discardHeldBill(id: string, expectedVersion?: number): Promise<HeldBillDto>
}

export function createHoldRequestId(): string {
  const ts = Date.now().toString(36)
  const rand = Math.random().toString(36).slice(2, 8)
  return `hld-${ts}-${rand}`
}

export function needsActiveCartCollisionPrompt(currentCart: readonly CartItem[]): boolean {
  return currentCart.length > 0
}

/**
 * Converts a committed SQLite HeldBillDto into POS Billing CartItem rows while
 * preserving the held price snapshot on each line so resume never silently reprices.
 */
export function heldBillToCartItems(bill: HeldBillDto): CartItem[] {
  return bill.lines.map((line) => ({
    lineId: `held-${line.id}`,
    productId: line.productId,
    weightKg: line.quantity,
    heldLineId: line.id,
    heldUnitPrice: line.unitPrice,
    heldPricingBaseQty: line.pricingBaseQty,
    heldSellMode: line.sellMode,
  }))
}

/**
 * Inspects a held bill against current POS catalogue products (or SQLite snapshot metadata
 * embedded on the DTO) to surface non-silent price changes, inactive/deleted products,
 * and insufficient non-expired sellable stock.
 */
export function assessHeldBillAgainstCatalogue(
  bill: HeldBillDto,
  catalogueProducts: readonly Product[]
): ResumedBillAssessment {
  const byId = new Map<string, Product>()
  for (const p of catalogueProducts) byId.set(p.id, p)

  const qtyByProductMicros = new Map<string, number>()
  for (const line of bill.lines) {
    qtyByProductMicros.set(
      line.productId,
      (qtyByProductMicros.get(line.productId) ?? 0) + qtyToMicros(line.quantity)
    )
  }

  const priceDiffs: HeldBillPriceDiff[] = []
  const inactiveLineNames: string[] = []
  const stockWarningsByProduct: Record<string, string> = {}

  for (const line of bill.lines) {
    const live = byId.get(line.productId)
    const active = line.productExists && line.productActive && Boolean(live)
    if (!active) {
      if (!inactiveLineNames.includes(line.productName)) {
        inactiveLineNames.push(line.productName)
      }
      stockWarningsByProduct[line.productId] = !line.productExists
        ? `${line.productName} was deleted from catalogue`
        : `${line.productName} is inactive and cannot be checked out`
      continue
    }

    const livePricePaise = rupeesToPaise(live!.price)
    const liveBaseMicros = qtyToMicros(live!.pricingBaseQty ?? 1)
    const heldPricePaise = rupeesToPaise(line.unitPrice)
    const heldBaseMicros = qtyToMicros(line.pricingBaseQty)

    if (livePricePaise !== heldPricePaise || liveBaseMicros !== heldBaseMicros) {
      priceDiffs.push({
        lineId: line.id,
        productId: line.productId,
        productName: line.productName,
        heldUnitPrice: line.unitPrice,
        heldPricingBaseQty: line.pricingBaseQty,
        currentUnitPrice: live!.price,
        currentPricingBaseQty: live!.pricingBaseQty ?? 1,
        unit: line.unit,
      })
    }

    const reqMicros = qtyByProductMicros.get(line.productId) ?? qtyToMicros(line.quantity)
    const sellable = live!.sellableStock ?? line.currentSellableStock
    const sellableMicros = qtyToMicros(Math.max(0, sellable))
    if (reqMicros > sellableMicros) {
      const reqUnits = reqMicros / 1_000_000
      stockWarningsByProduct[line.productId] =
        `Held ${reqUnits.toFixed(3)} ${line.unit} exceeds sellable ${sellable.toFixed(3)} ${line.unit}`
    }
  }

  return {
    hasPriceChanges: priceDiffs.length > 0,
    priceDiffs,
    hasInactiveOrMissing: inactiveLineNames.length > 0,
    inactiveLineNames,
    hasStockIssues: Object.keys(stockWarningsByProduct).length > 0,
    stockWarningsByProduct,
  }
}

export function mapHeldBillError(err: unknown): MappedHeldBillError {
  const raw =
    err instanceof DesktopHttpDomainError
      ? err.message
      : err instanceof Error
        ? err.message
        : ''
  const trimmed = raw.trim()
  const idx = trimmed.indexOf(':')
  const code = idx >= 0 ? trimmed.slice(0, idx).trim() : trimmed
  const detail = idx >= 0 ? trimmed.slice(idx + 1).trim() : trimmed

  switch (code) {
    case 'CONFLICT_VERSION':
      return {
        kind: 'conflict-version',
        message:
          detail ||
          'This held bill was updated in another window. Reload held bills before modifying or completing it.',
      }
    case 'HELD_BILL_NOT_ACTIVE':
      return {
        kind: 'not-active',
        message:
          detail ||
          'This held bill is no longer active (it was already completed or discarded).',
      }
    case 'CONFLICT_REQUEST_ID':
      return {
        kind: 'conflict-request',
        message: detail || 'This hold request ID was already used for a different cart.',
      }
    case 'HELD_BILL_NOT_FOUND':
      return {
        kind: 'not-found',
        message: 'Held bill was not found in SQLite.',
      }
    case 'EMPTY_CART':
    case 'PRODUCT_INACTIVE':
    case 'PRODUCT_NOT_FOUND':
    case 'INVALID_QUANTITY':
    case 'INVALID_DISCOUNT':
    case 'INVALID_PAYMENT':
    case 'INVALID_PRODUCT':
    case 'INVALID_LINE':
    case 'INVALID_REQUEST_ID':
      return {
        kind: 'validation',
        message: detail || trimmed || 'Held bill details failed validation.',
      }
    default:
      return {
        kind: 'bridge',
        message: trimmed || 'Desktop SQLite held bills operation failed.',
      }
  }
}

export function createDesktopHeldBillsService(): HeldBillsService {
  return {
    mode: 'desktop-webview',
    isDesktopAvailable: true,

    listHeldBills: async (search?: string, limit = 50) => {
      const res = await callDotnet<{ heldBills: HeldBillDto[] }>('pos.listHeldBills', {
        search: search?.trim() || '',
        limit,
      })
      return Array.isArray(res?.heldBills) ? res.heldBills : []
    },

    getHeldBill: async (idOrHoldNumber: string) => {
      const res = await callDotnet<{ heldBill?: HeldBillDto }>('pos.getHeldBill', {
        id: idOrHoldNumber.trim(),
      })
      if (!res?.heldBill) {
        throw new Error('HELD_BILL_NOT_FOUND')
      }
      return res.heldBill
    },

    holdBill: async (input: HoldBillRequest) => {
      const result = await callDotnet<HoldBillResult>('pos.holdBill', {
        heldBill: input,
      })
      return result
    },

    discardHeldBill: async (id: string, expectedVersion?: number) => {
      const res = await callDotnet<{ heldBill: HeldBillDto }>('pos.discardHeldBill', {
        id: id.trim(),
        ...(expectedVersion !== undefined ? { expectedVersion } : {}),
      })
      return res.heldBill
    },
  }
}

export function createHttpHeldBillsService(
  options: DesktopHttpOptions = {}
): HeldBillsService {
  const baseUrl = normalizeDesktopBaseUrl(options.baseUrl)
  const fetchFn = options.fetchFn ?? fetch
  const timeoutMs = options.timeoutMs ?? 8000

  return {
    mode: 'browser-http',
    isDesktopAvailable: true,

    listHeldBills: async (search?: string, limit = 50) => {
      const params = new URLSearchParams({ limit: String(limit) })
      if (search && search.trim()) params.set('search', search.trim())
      const { data } = await fetchDesktopApiJson<{ heldBills?: HeldBillDto[] }>(
        baseUrl,
        `/api/pos/held-bills?${params.toString()}`,
        {
          method: 'GET',
          headers: { Accept: 'application/json' },
        },
        { fetchFn, timeoutMs }
      )
      return Array.isArray(data?.heldBills) ? data.heldBills : []
    },

    getHeldBill: async (idOrHoldNumber: string) => {
      const encoded = encodeURIComponent(idOrHoldNumber.trim())
      const { data } = await fetchDesktopApiJson<{ heldBill?: HeldBillDto }>(
        baseUrl,
        `/api/pos/held-bills/${encoded}`,
        {
          method: 'GET',
          headers: { Accept: 'application/json' },
        },
        { fetchFn, timeoutMs }
      )
      if (!data?.heldBill) {
        throw new Error('HELD_BILL_NOT_FOUND')
      }
      return data.heldBill
    },

    holdBill: async (input: HoldBillRequest) => {
      const isUpdate = Boolean(input.id && input.id.trim())
      const path = isUpdate
        ? `/api/pos/held-bills/${encodeURIComponent(input.id!.trim())}`
        : '/api/pos/held-bills'
      const method = isUpdate ? 'PUT' : 'POST'
      const { data } = await fetchDesktopApiJson<HoldBillResult>(
        baseUrl,
        path,
        {
          method,
          headers: {
            Accept: 'application/json',
            'Content-Type': 'application/json',
          },
          body: JSON.stringify({ heldBill: input }),
        },
        { fetchFn, timeoutMs }
      )
      return data
    },

    discardHeldBill: async (id: string, expectedVersion?: number) => {
      const encoded = encodeURIComponent(id.trim())
      const { data } = await fetchDesktopApiJson<{ heldBill: HeldBillDto }>(
        baseUrl,
        `/api/pos/held-bills/${encoded}/discard`,
        {
          method: 'POST',
          headers: {
            Accept: 'application/json',
            'Content-Type': 'application/json',
          },
          body: JSON.stringify(
            expectedVersion !== undefined ? { expectedVersion } : {}
          ),
        },
        { fetchFn, timeoutMs }
      )
      return data.heldBill
    },
  }
}

export function createUnavailableHeldBillsService(apiError?: string | null): HeldBillsService {
  const reason =
    apiError?.trim() ||
    'SmartWeighing.Desktop must be running on this machine to hold, resume, or discard bills in SQLite.'

  return {
    mode: 'desktop-unavailable',
    isDesktopAvailable: false,

    listHeldBills: async () => {
      throw new Error(reason)
    },

    getHeldBill: async () => {
      throw new Error(reason)
    },

    holdBill: async () => {
      throw new Error(reason)
    },

    discardHeldBill: async () => {
      throw new Error(reason)
    },
  }
}

export function createHeldBillsServiceForMode(
  mode: PosStorageMode,
  apiError?: string | null,
  options: DesktopHttpOptions = {}
): HeldBillsService {
  if (mode === 'desktop-webview' && isDesktop()) {
    return createDesktopHeldBillsService()
  }
  if (mode === 'desktop-webview') {
    // Handles SSR or unit-test Desktop service overrides when window.chrome.webview is mocked.
    return createDesktopHeldBillsService()
  }
  if (mode === 'browser-http') {
    return createHttpHeldBillsService(options)
  }
  return createUnavailableHeldBillsService(apiError)
}
