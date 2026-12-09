/* ==========================================================================
   Growth Enzyme WeighPOS — Orders & Invoices Service
   Read-only WebView2 / Desktop loopback SQLite bridge (zero localStorage).
   ========================================================================== */

import {
  DesktopHttpDomainError,
  type DesktopHttpOptions,
  fetchDesktopApiJson,
  normalizeDesktopBaseUrl,
} from '../../../shell/desktopApi'
import { callDotnet } from '../../../webview'
import type {
  OrderDetailContextDto,
  OrderListFilter,
  OrderSummaryDto,
  OrdersFilteredTotals,
  OrdersStorageMode,
} from '../types'

const PAISE_PER_RUPEE = 100

function rupeesToPaise(amount: number): number {
  if (!Number.isFinite(amount)) return 0
  return Math.round((amount + Number.EPSILON) * PAISE_PER_RUPEE)
}

export function normalizeOrderFilter(filter: OrderListFilter = {}): {
  search: string
  businessDate: string
  paymentMethod: '' | 'cash' | 'upi' | 'card'
  limit: number
} {
  const pm = filter.paymentMethod
  const normalizedPm =
    pm === 'cash' || pm === 'upi' || pm === 'card' ? pm : ''
  const rawLimit = typeof filter.limit === 'number' && Number.isFinite(filter.limit)
    ? Math.trunc(filter.limit)
    : 50
  return {
    search: filter.search?.trim() ?? '',
    businessDate: filter.businessDate?.trim() ?? '',
    paymentMethod: normalizedPm,
    limit: Math.min(200, Math.max(1, rawLimit)),
  }
}

export function computeFilteredOrdersTotals(
  orders: readonly OrderSummaryDto[]
): OrdersFilteredTotals {
  let grossPaise = 0
  let refundedPaise = 0

  for (const order of orders) {
    grossPaise += rupeesToPaise(order.grandTotal)
    refundedPaise += rupeesToPaise(order.totalRefunded)
  }

  const netPaise = Math.max(0, grossPaise - refundedPaise)
  return {
    count: orders.length,
    grossTotal: grossPaise / PAISE_PER_RUPEE,
    totalRefunded: refundedPaise / PAISE_PER_RUPEE,
    netCollected: netPaise / PAISE_PER_RUPEE,
  }
}

export function mapOrdersError(err: unknown): string {
  const raw =
    err instanceof DesktopHttpDomainError
      ? err.message
      : err instanceof Error
        ? err.message
        : ''
  const trimmed = raw.trim()
  if (trimmed === 'SALE_NOT_FOUND' || trimmed.startsWith('SALE_NOT_FOUND:')) {
    return 'Invoice was not found in SQLite.'
  }
  return trimmed || 'Could not load invoice data from SQLite.'
}

export interface OrdersService {
  readonly mode: OrdersStorageMode
  readonly isDesktopAvailable: boolean
  listOrders(filter?: OrderListFilter): Promise<OrderSummaryDto[]>
  getOrderDetail(saleIdOrInvoice: string): Promise<OrderDetailContextDto>
}

export function createDesktopOrdersService(): OrdersService {
  return {
    mode: 'desktop-webview',
    isDesktopAvailable: true,

    listOrders: async (filter?: OrderListFilter) => {
      const normalized = normalizeOrderFilter(filter)
      const res = await callDotnet<{ sales: OrderSummaryDto[] }>('pos.listSales', {
        search: normalized.search,
        businessDate: normalized.businessDate,
        paymentMethod: normalized.paymentMethod,
        limit: normalized.limit,
      })
      return Array.isArray(res?.sales) ? res.sales : []
    },

    getOrderDetail: async (saleIdOrInvoice: string) => {
      const res = await callDotnet<{ context?: OrderDetailContextDto }>('pos.getSale', {
        id: saleIdOrInvoice.trim(),
      })
      if (!res?.context) {
        throw new Error('SALE_NOT_FOUND')
      }
      return res.context
    },
  }
}

export function createHttpOrdersService(
  options: DesktopHttpOptions = {}
): OrdersService {
  const baseUrl = normalizeDesktopBaseUrl(options.baseUrl)
  const fetchFn = options.fetchFn ?? fetch
  const timeoutMs = options.timeoutMs ?? 8000

  return {
    mode: 'browser-http',
    isDesktopAvailable: true,

    listOrders: async (filter?: OrderListFilter) => {
      const normalized = normalizeOrderFilter(filter)
      const params = new URLSearchParams({ limit: String(normalized.limit) })
      if (normalized.search) params.set('search', normalized.search)
      if (normalized.businessDate) params.set('businessDate', normalized.businessDate)
      if (normalized.paymentMethod) params.set('paymentMethod', normalized.paymentMethod)

      const { data } = await fetchDesktopApiJson<{ sales?: OrderSummaryDto[] }>(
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

    getOrderDetail: async (saleIdOrInvoice: string) => {
      const encoded = encodeURIComponent(saleIdOrInvoice.trim())
      const { data } = await fetchDesktopApiJson<{ context?: OrderDetailContextDto }>(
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
  }
}

export function createUnavailableOrdersService(apiError?: string | null): OrdersService {
  const reason =
    apiError?.trim() ||
    'SmartWeighing.Desktop must be running on this machine to view committed invoices and reprint receipts.'

  return {
    mode: 'desktop-unavailable',
    isDesktopAvailable: false,

    listOrders: async () => {
      throw new Error(reason)
    },

    getOrderDetail: async () => {
      throw new Error(reason)
    },
  }
}

export interface BrowserOrdersSession {
  mode: Extract<OrdersStorageMode, 'browser-http' | 'desktop-unavailable'>
  initialOrders: OrderSummaryDto[]
  service: OrdersService
  apiError: string | null
}

/**
 * Connects localhost browser Orders & Invoices to the running desktop SQLite
 * loopback API, or explicitly returns a disconnected state when unavailable.
 * Never reads or falls back to browser localStorage.
 */
export async function resolveBrowserOrdersSession(
  options: DesktopHttpOptions = {}
): Promise<BrowserOrdersSession> {
  const probeService = createHttpOrdersService({
    baseUrl: options.baseUrl,
    fetchFn: options.fetchFn,
    timeoutMs: options.timeoutMs ?? 2000,
  })
  try {
    const initialOrders = await probeService.listOrders({ limit: 50 })
    return {
      mode: 'browser-http',
      initialOrders,
      service: createHttpOrdersService({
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
      initialOrders: [],
      service: createUnavailableOrdersService(message),
      apiError: message,
    }
  }
}
