import { describe, expect, it, vi } from 'vitest'
import {
  createDashboardServiceForMode,
  createDesktopDashboardService,
  createHttpDashboardService,
  createUnavailableDashboardService,
  normalizeDashboardSummary,
  type DashboardSummaryDto,
} from './dashboardService'

const SUMMARY: DashboardSummaryDto = {
  businessDate: '2026-12-09',
  sales: { count: 2, grossPaise: 24_000, refundsPaise: 6_000, netPaise: 18_000 },
  items: {
    soldQuantityMicros: 4_000_000,
    returnedQuantityMicros: 1_000_000,
    netQuantityMicros: 3_000_000,
    lineCount: 2,
    productCount: 1,
  },
  lowStock: { count: 1, trackedCount: 3 },
  grossMargin: {
    available: true,
    reason: null,
    revenuePaise: 18_000,
    costPaise: 12_000,
    marginPaise: 6_000,
    marginBps: 3_333,
  },
  recentActivity: [
    {
      id: 'ret-1',
      type: 'return',
      title: 'Return RET-0001',
      detail: 'Cash refund for WP-0001',
      amountPaise: -6_000,
      occurredAt: '2026-12-09T10:30:00.000Z',
    },
  ],
}

describe('dashboardService', () => {
  it('normalizes integer paise, quantities, and activity safely', () => {
    const normalized = normalizeDashboardSummary(SUMMARY)
    expect(normalized.sales.netPaise).toBe(18_000)
    expect(normalized.items.netQuantityMicros).toBe(3_000_000)
    expect(normalized.grossMargin.marginBps).toBe(3_333)
    expect(normalized.recentActivity).toHaveLength(1)
    expect(normalized.recentActivity[0].amountPaise).toBe(-6_000)

    const malformed = normalizeDashboardSummary({
      ...SUMMARY,
      sales: { ...SUMMARY.sales, grossPaise: Number.NaN },
      recentActivity: null as unknown as DashboardSummaryDto['recentActivity'],
    })
    expect(malformed.sales.grossPaise).toBe(0)
    expect(malformed.recentActivity).toEqual([])
  })

  it('dispatches dashboard.get through the desktop WebView2 bridge', async () => {
    const sent: string[] = []
    const originalWindow = (globalThis as unknown as { window?: unknown }).window
    ;(globalThis as unknown as { window: unknown }).window = {
      chrome: {
        webview: {
          addEventListener: (_ev: string, listener: (e: MessageEvent) => void) => {
            ;(globalThis as unknown as { __dashWv?: (e: MessageEvent) => void }).__dashWv = listener
          },
          postMessage: (raw: string) => {
            const parsed = JSON.parse(raw) as { type: string; payload: { requestId: string } }
            sent.push(parsed.type)
            const listener = (globalThis as unknown as { __dashWv?: (e: MessageEvent) => void }).__dashWv!
            listener({
              data: JSON.stringify({
                type: 'bridge.result',
                payload: {
                  requestId: parsed.payload.requestId,
                  ok: true,
                  data: SUMMARY,
                },
              }),
            } as MessageEvent)
          },
        },
      },
    }

    try {
      const service = createDesktopDashboardService()
      const summary = await service.getSummary()
      expect(sent).toEqual(['dashboard.get'])
      expect(summary.sales.count).toBe(2)
      expect(summary.lowStock.count).toBe(1)
    } finally {
      if (originalWindow === undefined) {
        delete (globalThis as unknown as { window?: unknown }).window
      } else {
        ;(globalThis as unknown as { window?: unknown }).window = originalWindow
      }
      delete (globalThis as unknown as { __dashWv?: unknown }).__dashWv
    }
  })

  it('loads GET /api/dashboard over loopback HTTP', async () => {
    const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
      expect(url).toBe('http://127.0.0.1:5174/api/dashboard')
      expect(init?.method).toBe('GET')
      return new Response(JSON.stringify(SUMMARY), { status: 200 })
    }) as unknown as typeof fetch

    const service = createHttpDashboardService({ fetchFn: fetchMock })
    const summary = await service.getSummary()
    expect(summary.businessDate).toBe('2026-12-09')
    expect(summary.items.netQuantityMicros).toBe(3_000_000)
  })

  it('fails clearly when the desktop host is unavailable', async () => {
    const unavailable = createUnavailableDashboardService('Desktop offline')
    expect(unavailable.isDesktopAvailable).toBe(false)
    await expect(unavailable.getSummary()).rejects.toThrow('Desktop offline')

    const fromMode = createDashboardServiceForMode('desktop-unavailable', 'No host')
    expect(fromMode.mode).toBe('desktop-unavailable')
    await expect(fromMode.getSummary()).rejects.toThrow('No host')
  })
})
