/* ==========================================================================
   Growth Enzyme WeighPOS - Dashboard Service
   Desktop WebView2 / Loopback HTTP SQLite bridge for real dashboard metrics.
   All money values stay as integer paise.
   ========================================================================== */

import {
  fetchDesktopApiJson,
  normalizeDesktopBaseUrl,
  type DesktopHttpOptions,
} from '../desktopApi'
import { callDotnet, isDesktop } from '../../webview'

export type DashboardStorageMode =
  | 'desktop-webview'
  | 'browser-http'
  | 'desktop-unavailable'

export type DashboardActivityType = 'sale' | 'return' | 'purchase' | 'inventory'

export interface DashboardSalesDto {
  count: number
  grossPaise: number
  refundsPaise: number
  netPaise: number
}

export interface DashboardItemsDto {
  soldQuantityMicros: number
  returnedQuantityMicros: number
  netQuantityMicros: number
  lineCount: number
  productCount: number
}

export interface DashboardLowStockDto {
  count: number
  trackedCount: number
}

export interface DashboardMarginDto {
  available: boolean
  reason: string | null
  revenuePaise: number
  costPaise: number
  marginPaise: number
  marginBps: number
}

export interface DashboardActivityDto {
  id: string
  type: DashboardActivityType
  title: string
  detail: string
  amountPaise: number | null
  occurredAt: string
}

export interface DashboardSummaryDto {
  businessDate: string
  sales: DashboardSalesDto
  items: DashboardItemsDto
  lowStock: DashboardLowStockDto
  grossMargin: DashboardMarginDto
  recentActivity: DashboardActivityDto[]
}

export interface DashboardService {
  readonly mode: DashboardStorageMode
  readonly isDesktopAvailable: boolean
  getSummary(): Promise<DashboardSummaryDto>
}

function asNumber(value: unknown, fallback = 0): number {
  return typeof value === 'number' && Number.isFinite(value) ? value : fallback
}

function asCount(value: unknown): number {
  return Math.max(0, Math.trunc(asNumber(value)))
}

export function normalizeDashboardSummary(
  raw: DashboardSummaryDto | null | undefined
): DashboardSummaryDto {
  if (!raw) throw new Error('DASHBOARD_UNAVAILABLE:Dashboard data was not returned.')

  const activity = Array.isArray(raw.recentActivity)
    ? raw.recentActivity
        .filter(
          (item): item is DashboardActivityDto =>
            Boolean(item) &&
            typeof item.id === 'string' &&
            typeof item.title === 'string' &&
            typeof item.detail === 'string' &&
            typeof item.occurredAt === 'string'
        )
        .map((item) => ({
          ...item,
          type: item.type ?? 'sale',
          amountPaise:
            typeof item.amountPaise === 'number' && Number.isFinite(item.amountPaise)
              ? item.amountPaise
              : null,
        }))
    : []

  return {
    businessDate: typeof raw.businessDate === 'string' ? raw.businessDate : '',
    sales: {
      count: asCount(raw.sales?.count),
      grossPaise: asCount(raw.sales?.grossPaise),
      refundsPaise: asCount(raw.sales?.refundsPaise),
      netPaise: asCount(raw.sales?.netPaise),
    },
    items: {
      soldQuantityMicros: asCount(raw.items?.soldQuantityMicros),
      returnedQuantityMicros: asCount(raw.items?.returnedQuantityMicros),
      netQuantityMicros: asCount(raw.items?.netQuantityMicros),
      lineCount: asCount(raw.items?.lineCount),
      productCount: asCount(raw.items?.productCount),
    },
    lowStock: {
      count: asCount(raw.lowStock?.count),
      trackedCount: asCount(raw.lowStock?.trackedCount),
    },
    grossMargin: {
      available: Boolean(raw.grossMargin?.available),
      reason:
        typeof raw.grossMargin?.reason === 'string'
          ? raw.grossMargin.reason
          : null,
      revenuePaise: asCount(raw.grossMargin?.revenuePaise),
      costPaise: asCount(raw.grossMargin?.costPaise),
      marginPaise: asNumber(raw.grossMargin?.marginPaise),
      marginBps: asNumber(raw.grossMargin?.marginBps),
    },
    recentActivity: activity,
  }
}

export function createDesktopDashboardService(): DashboardService {
  return {
    mode: 'desktop-webview',
    isDesktopAvailable: true,

    getSummary: async () => {
      const res = await callDotnet<DashboardSummaryDto>('dashboard.get', {})
      return normalizeDashboardSummary(res)
    },
  }
}

export function createHttpDashboardService(
  options: DesktopHttpOptions = {}
): DashboardService {
  const baseUrl = normalizeDesktopBaseUrl(options.baseUrl)
  const fetchFn = options.fetchFn ?? fetch
  const timeoutMs = options.timeoutMs ?? 8000

  return {
    mode: 'browser-http',
    isDesktopAvailable: true,

    getSummary: async () => {
      const { data } = await fetchDesktopApiJson<DashboardSummaryDto>(
        baseUrl,
        '/api/dashboard',
        { method: 'GET', headers: { Accept: 'application/json' } },
        { fetchFn, timeoutMs }
      )
      return normalizeDashboardSummary(data)
    },
  }
}

export function createUnavailableDashboardService(
  apiError?: string | null
): DashboardService {
  const reason =
    apiError?.trim() ||
    'SmartWeighing.Desktop must be running on this machine to load live dashboard metrics from SQLite.'

  return {
    mode: 'desktop-unavailable',
    isDesktopAvailable: false,

    getSummary: async () => {
      throw new Error(reason)
    },
  }
}

export function createDashboardServiceForMode(
  mode: DashboardStorageMode,
  apiError?: string | null,
  options: DesktopHttpOptions = {}
): DashboardService {
  if (mode === 'desktop-webview' && isDesktop()) {
    return createDesktopDashboardService()
  }
  if (mode === 'desktop-webview') {
    return createDesktopDashboardService()
  }
  if (mode === 'browser-http') {
    return createHttpDashboardService(options)
  }
  return createUnavailableDashboardService(apiError)
}
