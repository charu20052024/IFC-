/* ==========================================================================
   Growth Enzyme WeighPOS — POS Checkout & Stock Validation Service
   Integer-paise totals, cumulative non-expired stock validation, and
   WebView2 / Desktop loopback API checkout client. Never stores sales or
   deducts stock in browser localStorage.
   ========================================================================== */

import { callDotnet, isDesktop } from '../../webview'
import {
  DEFAULT_DESKTOP_API_BASE_URL,
  DesktopHttpDomainError,
  type DesktopHttpOptions,
  fetchDesktopApiJson,
  normalizeDesktopBaseUrl,
} from '../desktopApi'
import {
  invalidateDesktopProductCache,
  refreshDesktopProductStock,
} from '../products/mock-data'
import type { CartItem, PaymentMethod } from '../components/BillingPanel'
import { toPosProduct, type Product } from '../components/productTypes'
import type { Product as CatalogueProduct } from '../products/types'
import { rupeesToPaise } from '../formatCurrency'

export type PosStorageMode = 'desktop-webview' | 'browser-http' | 'desktop-unavailable'

export interface PosCheckoutLineRequest {
  productId: string
  quantity: number
  sourceCartLineId?: string
}

export interface PosCheckoutRequest {
  idempotencyKey: string
  customerId: string
  customerName: string
  discountPercent: number
  paymentMethod: PaymentMethod
  receivedAmount: number
  items: PosCheckoutLineRequest[]
  heldBillId?: string
  expectedHeldBillVersion?: number
}

export interface PosSaleLineDto {
  id: string
  lineIndex: number
  productId: string
  productName: string
  sku: string
  unit: string
  quantity: number
  unitPrice: number
  pricingBaseQty: number
  lineTotal: number
}

export interface PosSaleAllocationDto {
  id: string
  saleLineId: string
  productId: string
  batchNumber: string
  expiryDate: string
  deductedQty: number
  unitCost: number
  totalCostValue: number
}

export interface PosSaleDto {
  id: string
  invoiceNumber: string
  idempotencyKey: string
  customerId: string
  customerName: string
  discountPercent: number
  subtotal: number
  discount: number
  taxTotal: number
  grandTotal: number
  paymentMethod: PaymentMethod
  receivedAmount: number
  changeAmount: number
  status: 'completed'
  businessDate: string
  createdAt: string
  lines: PosSaleLineDto[]
  allocations: PosSaleAllocationDto[]
}

export interface PosUpdatedStockDto {
  productId: string
  currentStock: number
  sellableStock: number
  expiredStock: number
}

export interface PosCheckoutResult {
  alreadyCommitted: boolean
  sale: PosSaleDto
  updatedStocks: PosUpdatedStockDto[]
}

export interface PosCheckoutService {
  readonly mode: PosStorageMode
  readonly supportsCheckout: boolean
  finalizeSale(input: PosCheckoutRequest): Promise<PosCheckoutResult>
}

export interface PosSessionResolution {
  mode: PosStorageMode
  service: PosCheckoutService
  products: Product[]
  apiError?: string
}

const QTY_MICROS_PER_UNIT = 1_000_000n

export function createSaleRequestId(): string {
  const ts = Date.now().toString(36)
  const rand = Math.random().toString(36).slice(2, 8)
  return `pos-${ts}-${rand}`
}

function roundDivHalfAwayFromZero(numerator: bigint, denominator: bigint): number {
  if (denominator <= 0n) {
    throw new RangeError('Denominator must be positive')
  }
  const neg = numerator < 0n
  const absNum = neg ? -numerator : numerator
  const quot = absNum / denominator
  const rem = absNum % denominator
  const rounded = rem * 2n >= denominator ? quot + 1n : quot
  return Number(neg ? -rounded : rounded)
}

export { rupeesToPaise } from '../formatCurrency'

export function paiseToRupees(paise: number): number {
  return paise / 100
}

export function qtyToMicros(qty: number): number {
  if (!Number.isFinite(qty)) return 0
  return Math.round((qty + Number.EPSILON) * 1_000_000)
}

export function computePosTotalsPaise(
  lines: readonly {
    price: number
    sellingPricePaise?: number
    quantity: number
    pricingBaseQty?: number
    sellMode?: 'weight' | 'count' | 'prepack'
  }[],
  discountPercent: number
): {
  lineTotalsPaise: number[]
  subtotalPaise: number
  discountPaise: number
  taxTotalPaise: number
  grandTotalPaise: number
  subtotal: number
  discount: number
  tax: number
  grandTotal: number
} {
  const lineTotalsPaise: number[] = []
  let subtotalPaise = 0

  for (const line of lines) {
    const qtyMicros = BigInt(Math.max(0, qtyToMicros(line.quantity)))
    const unitPricePaise = BigInt(
      line.sellingPricePaise != null && Number.isSafeInteger(line.sellingPricePaise)
        ? Math.max(0, line.sellingPricePaise)
        : rupeesToPaise(line.price))
    const baseMicros =
      line.sellMode !== 'prepack' && line.pricingBaseQty && line.pricingBaseQty > 0
        ? BigInt(Math.max(1, qtyToMicros(line.pricingBaseQty)))
        : QTY_MICROS_PER_UNIT

    const linePaise = roundDivHalfAwayFromZero(qtyMicros * unitPricePaise, baseMicros)
    lineTotalsPaise.push(linePaise)
    subtotalPaise += linePaise
  }

  const clampedPct = Number.isFinite(discountPercent)
    ? Math.min(100, Math.max(0, discountPercent))
    : 0
  const discBps = BigInt(Math.round(clampedPct * 100))
  const discountPaise = Math.min(
    subtotalPaise,
    roundDivHalfAwayFromZero(BigInt(subtotalPaise) * discBps, 10_000n)
  )
  const taxTotalPaise = 0
  const grandTotalPaise = subtotalPaise - discountPaise + taxTotalPaise

  return {
    lineTotalsPaise,
    subtotalPaise,
    discountPaise,
    taxTotalPaise,
    grandTotalPaise,
    subtotal: paiseToRupees(subtotalPaise),
    discount: paiseToRupees(discountPaise),
    tax: paiseToRupees(taxTotalPaise),
    grandTotal: paiseToRupees(grandTotalPaise),
  }
}

export function aggregateCartByProduct(cart: readonly CartItem[]): Map<string, number> {
  const microsMap = new Map<string, number>()
  for (const item of cart) {
    if (!Number.isFinite(item.weightKg) || item.weightKg <= 0) continue
    const prev = microsMap.get(item.productId) ?? 0
    microsMap.set(item.productId, prev + qtyToMicros(item.weightKg))
  }
  const result = new Map<string, number>()
  for (const [pid, micros] of microsMap.entries()) {
    result.set(pid, micros / 1_000_000)
  }
  return result
}

export function validatePosCartStock(
  cart: readonly CartItem[],
  products: readonly Product[]
): {
  valid: boolean
  errorsByProduct: Record<string, string>
  firstError: string | null
} {
  const errorsByProduct: Record<string, string> = {}
  const byProduct = new Map<string, Product>()
  for (const p of products) byProduct.set(p.id, p)

  const totals = aggregateCartByProduct(cart)

  for (const item of cart) {
    if (!Number.isFinite(item.weightKg) || item.weightKg <= 0) {
      errorsByProduct[item.productId] = 'Quantity must be greater than 0'
    }
  }

  for (const [productId, requestedQty] of totals.entries()) {
    const product = byProduct.get(productId)
    if (!product) {
      errorsByProduct[productId] = 'Product is no longer available in active catalogue'
      continue
    }

    const sellable = product.sellableStock ?? product.currentStock ?? 0
    const expired = product.expiredStock ?? 0
    const reqMicros = qtyToMicros(requestedQty)
    const sellableMicros = qtyToMicros(Math.max(0, sellable))

    if (sellableMicros <= 0) {
      errorsByProduct[productId] =
        expired > 0
          ? `No sellable stock (${expired.toFixed(3)} ${product.unit} expired excluded)`
          : `Out of stock (0 ${product.unit} sellable)`
    } else if (reqMicros > sellableMicros) {
      errorsByProduct[productId] =
        `Requested ${requestedQty.toFixed(3)} ${product.unit} exceeds sellable stock (${sellable.toFixed(3)} ${product.unit})` +
        (expired > 0 ? `; ${expired.toFixed(3)} ${product.unit} expired` : '')
    }
  }

  const firstError = Object.values(errorsByProduct)[0] ?? null
  return {
    valid: firstError === null,
    errorsByProduct,
    firstError,
  }
}

export function formatPosBridgeError(rawMessage: string): string {
  const colonIdx = rawMessage.indexOf(':')
  if (colonIdx > 0) {
    const code = rawMessage.slice(0, colonIdx).trim()
    const detail = rawMessage.slice(colonIdx + 1).trim()
    if (
      code === 'INSUFFICIENT_STOCK' ||
      code === 'PRODUCT_INACTIVE' ||
      code === 'CONFLICT_REQUEST_ID' ||
      code === 'CONFLICT_VERSION' ||
      code === 'HELD_BILL_NOT_ACTIVE' ||
      code === 'HELD_BILL_NOT_FOUND' ||
      code === 'PAYMENT_MISMATCH' ||
      code === 'INVALID_QUANTITY' ||
      code === 'INVALID_DISCOUNT' ||
      code === 'INVALID_PAYMENT' ||
      code === 'INVALID_REQUEST_ID' ||
      code === 'EMPTY_CART' ||
      code === 'PRODUCT_NOT_FOUND'
    ) {
      return detail || rawMessage
    }
  }
  return rawMessage
}

function syncDesktopStockCaches(updatedStocks: readonly PosUpdatedStockDto[]): void {
  if (!isDesktop()) return
  for (const entry of updatedStocks) {
    refreshDesktopProductStock(entry.productId, entry.currentStock)
  }
  invalidateDesktopProductCache()
}

export function mapCatalogueToPosProducts(
  items: readonly (CatalogueProduct & { sellableStock?: number; expiredStock?: number })[]
): Product[] {
  return items
    .filter((p) => p.isActive !== false)
    .map((p) => toPosProduct(p))
}

export async function fetchDesktopPosProducts(
  options: DesktopHttpOptions = {}
): Promise<Product[]> {
  if (isDesktop()) {
    const res = await callDotnet<{
      products: (CatalogueProduct & { sellableStock?: number; expiredStock?: number })[]
    }>('product.list')
    const raw = Array.isArray(res?.products) ? res.products : []
    return mapCatalogueToPosProducts(raw)
  }

  const baseUrl = normalizeDesktopBaseUrl(options.baseUrl)
  const fetchFn = options.fetchFn ?? fetch
  const timeoutMs = options.timeoutMs ?? 2500

  const { data } = await fetchDesktopApiJson<{
    products: (CatalogueProduct & { sellableStock?: number; expiredStock?: number })[]
  }>(baseUrl, '/api/products?status=active', { method: 'GET' }, { fetchFn, timeoutMs })

  const raw = Array.isArray(data?.products) ? data.products : []
  return mapCatalogueToPosProducts(raw)
}

export function createDesktopPosCheckoutService(): PosCheckoutService {
  return {
    mode: 'desktop-webview',
    supportsCheckout: true,

    async finalizeSale(input: PosCheckoutRequest): Promise<PosCheckoutResult> {
      try {
        const result = await callDotnet<PosCheckoutResult>('pos.checkout', {
          checkout: input,
        })
        syncDesktopStockCaches(result.updatedStocks ?? [])
        return result
      } catch (err) {
        if (err instanceof Error && err.message !== 'NOT_DESKTOP') {
          throw new Error(formatPosBridgeError(err.message))
        }
        throw err
      }
    },
  }
}

export function createHttpPosCheckoutService(
  options: DesktopHttpOptions = {}
): PosCheckoutService {
  const baseUrl = normalizeDesktopBaseUrl(options.baseUrl)
  const fetchFn = options.fetchFn ?? fetch
  const timeoutMs = options.timeoutMs ?? 5000

  return {
    mode: 'browser-http',
    supportsCheckout: true,

    async finalizeSale(input: PosCheckoutRequest): Promise<PosCheckoutResult> {
      try {
        const { data } = await fetchDesktopApiJson<PosCheckoutResult>(
          baseUrl,
          '/api/pos/checkout',
          {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ checkout: input }),
          },
          { fetchFn, timeoutMs }
        )
        return data
      } catch (err) {
        if (err instanceof DesktopHttpDomainError) {
          throw new Error(formatPosBridgeError(err.message))
        }
        throw err
      }
    },
  }
}

export function createUnavailablePosCheckoutService(reason?: string): PosCheckoutService {
  const message =
    reason ||
    'SmartWeighing.Desktop must be running to validate stock and complete POS sales.'

  return {
    mode: 'desktop-unavailable',
    supportsCheckout: false,

    async finalizeSale(): Promise<PosCheckoutResult> {
      throw new Error(message)
    },
  }
}

export async function resolvePosSession(
  options: DesktopHttpOptions = {}
): Promise<PosSessionResolution> {
  if (isDesktop()) {
    const products = await fetchDesktopPosProducts(options)
    return {
      mode: 'desktop-webview',
      service: createDesktopPosCheckoutService(),
      products,
    }
  }

  const baseUrl = normalizeDesktopBaseUrl(options.baseUrl ?? DEFAULT_DESKTOP_API_BASE_URL)
  const fetchFn = options.fetchFn ?? fetch
  const timeoutMs = options.timeoutMs ?? 2000

  try {
    await fetchDesktopApiJson<{ ok: boolean }>(
      baseUrl,
      '/api/health',
      { method: 'GET' },
      { fetchFn, timeoutMs }
    )
    const products = await fetchDesktopPosProducts({ baseUrl, fetchFn, timeoutMs })
    return {
      mode: 'browser-http',
      service: createHttpPosCheckoutService({ baseUrl, fetchFn, timeoutMs: 5000 }),
      products,
    }
  } catch (err) {
    const apiError =
      err instanceof Error
        ? err.message
        : `Desktop SQLite API unavailable at ${baseUrl}.`
    return {
      mode: 'desktop-unavailable',
      service: createUnavailablePosCheckoutService(apiError),
      products: [],
      apiError,
    }
  }
}
