import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import OrdersPage from '../OrdersPage'
import type { OrderDetailContextDto, OrderSummaryDto } from '../types'
import {
  computeFilteredOrdersTotals,
  createDesktopOrdersService,
  createHttpOrdersService,
  createUnavailableOrdersService,
  mapOrdersError,
  normalizeOrderFilter,
  resolveBrowserOrdersSession,
} from './ordersService'

const SAMPLE_ORDER: OrderSummaryDto = {
  id: 'sale-101',
  invoiceNumber: 'WP-0012',
  customerId: 'c1',
  customerName: 'Ananya Rao',
  subtotal: 150,
  discount: 15,
  taxTotal: 0,
  grandTotal: 135,
  paymentMethod: 'cash',
  status: 'completed',
  businessDate: '2026-12-09',
  createdAt: '2026-12-09T11:20:00.000Z',
  lineCount: 1,
  returnCount: 1,
  totalRefunded: 45,
  netCollected: 90,
}

const SAMPLE_DETAIL: OrderDetailContextDto = {
  sale: {
    id: 'sale-101',
    invoiceNumber: 'WP-0012',
    idempotencyKey: 'pos-abc',
    customerId: 'c1',
    customerName: 'Ananya Rao',
    discountPercent: 10,
    subtotal: 150,
    discount: 15,
    taxTotal: 0,
    grandTotal: 135,
    paymentMethod: 'cash',
    receivedAmount: 200,
    changeAmount: 65,
    status: 'completed',
    businessDate: '2026-12-09',
    createdAt: '2026-12-09T11:20:00.000Z',
    payment: {
      id: 'pay-101',
      method: 'cash',
      amount: 135,
      receivedAmount: 200,
      changeAmount: 65,
      status: 'recorded',
      createdAt: '2026-12-09T11:20:00.000Z',
    },
    lines: [
      {
        id: 'sline-101',
        lineIndex: 0,
        productId: 'p-1',
        productName: 'Fresh Tomato',
        sku: 'VEG001',
        unit: 'kg',
        quantity: 2.5,
        unitPrice: 60,
        pricingBaseQty: 1,
        lineTotal: 150,
      },
    ],
    allocations: [
      {
        id: 'alloc-101',
        saleLineId: 'sline-101',
        productId: 'p-1',
        batchNumber: 'LOT-TOM-1',
        expiryDate: '2026-12-20',
        deductedQty: 2.5,
        unitCost: 35,
        totalCostValue: 87.5,
      },
    ],
  },
  returns: [
    {
      id: 'ret-1',
      returnNumber: 'RET-0003',
      saleId: 'sale-101',
      invoiceNumber: 'WP-0012',
      customerName: 'Ananya Rao',
      idempotencyKey: 'retreq-1',
      refundMethod: 'cash',
      totalRefund: 45,
      businessDate: '2026-12-09',
      createdAt: '2026-12-09T12:00:00.000Z',
      lines: [
        {
          id: 'rline-1',
          lineIndex: 0,
          saleLineId: 'sline-101',
          productId: 'p-1',
          productName: 'Fresh Tomato',
          sku: 'VEG001',
          unit: 'kg',
          quantity: 0.5,
          unitPrice: 60,
          refundAmount: 45,
          condition: 'damaged',
          disposition: 'waste',
          reason: 'Crushed bag',
        },
      ],
    },
  ],
  totalRefunded: 45,
  remainingRefundable: 90,
}

describe('ordersService', () => {
  it('normalizes filters and computes integer-paise filtered totals cleanly', () => {
    expect(
      normalizeOrderFilter({
        search: '  WP-0012 ',
        businessDate: ' 2026-12-09 ',
        paymentMethod: 'all',
        limit: 500,
      })
    ).toEqual({
      search: 'WP-0012',
      businessDate: '2026-12-09',
      paymentMethod: '',
      limit: 200,
    })

    const summary = computeFilteredOrdersTotals([
      SAMPLE_ORDER,
      {
        ...SAMPLE_ORDER,
        id: 'sale-102',
        invoiceNumber: 'WP-0013',
        grandTotal: 19.99,
        totalRefunded: 0,
        netCollected: 19.99,
      },
    ])
    expect(summary.count).toBe(2)
    expect(summary.grossTotal).toBe(154.99)
    expect(summary.totalRefunded).toBe(45)
    expect(summary.netCollected).toBe(109.99)
  })

  it('forwards filters over WebView2 bridge and loads detail read-only', async () => {
    const calls: { type: string; payload: Record<string, unknown> }[] = []
    const originalWindow = (globalThis as unknown as { window?: unknown }).window
    ;(globalThis as unknown as { window: unknown }).window = {
      chrome: {
        webview: {
          addEventListener: (_ev: string, listener: (e: MessageEvent) => void) => {
            ;(globalThis as unknown as { __ordersWv?: (e: MessageEvent) => void }).__ordersWv =
              listener
          },
          postMessage: (raw: string) => {
            const parsed = JSON.parse(raw) as {
              type: string
              payload: Record<string, unknown>
            }
            calls.push(parsed)
            const listener = (
              globalThis as unknown as { __ordersWv?: (e: MessageEvent) => void }
            ).__ordersWv!
            listener({
              data: JSON.stringify({
                type: 'bridge.result',
                payload: {
                  requestId: parsed.payload.requestId,
                  ok: true,
                  data:
                    parsed.type === 'pos.listSales'
                      ? { sales: [SAMPLE_ORDER] }
                      : { context: SAMPLE_DETAIL },
                },
              }),
            } as MessageEvent)
          },
        },
      },
    }

    try {
      const svc = createDesktopOrdersService()
      const listed = await svc.listOrders({
        search: 'Ananya',
        businessDate: '2026-12-09',
        paymentMethod: 'cash',
      })
      expect(listed).toHaveLength(1)
      expect(calls[0].type).toBe('pos.listSales')
      expect(calls[0].payload.businessDate).toBe('2026-12-09')
      expect(calls[0].payload.paymentMethod).toBe('cash')

      const detail = await svc.getOrderDetail('sale-101')
      expect(detail.sale.invoiceNumber).toBe('WP-0012')
      expect(detail.sale.allocations[0].batchNumber).toBe('LOT-TOM-1')
    } finally {
      if (originalWindow === undefined) {
        delete (globalThis as unknown as { window?: unknown }).window
      } else {
        ;(globalThis as unknown as { window?: unknown }).window = originalWindow
      }
      delete (globalThis as unknown as { __ordersWv?: unknown }).__ordersWv
    }
  })

  it('handles HTTP filter query params, 404 not-found, and unavailable desktop state', async () => {
    const requestedUrls: string[] = []
    const fetchMock = vi.fn(async (url: string) => {
      requestedUrls.push(url)
      if (url.includes('/api/pos/sales?')) {
        return new Response(JSON.stringify({ sales: [SAMPLE_ORDER] }), { status: 200 })
      }
      if (url.endsWith('/api/pos/sales/missing-inv')) {
        return new Response(
          JSON.stringify({ ok: false, error: 'SALE_NOT_FOUND' }),
          { status: 404 }
        )
      }
      if (url.endsWith('/api/pos/sales/sale-101')) {
        return new Response(JSON.stringify({ context: SAMPLE_DETAIL }), { status: 200 })
      }
      return new Response('{}', { status: 404 })
    }) as unknown as typeof fetch

    const http = createHttpOrdersService({ fetchFn: fetchMock })
    const rows = await http.listOrders({
      search: 'WP-0012',
      businessDate: '2026-12-09',
      paymentMethod: 'cash',
      limit: 25,
    })
    expect(rows).toHaveLength(1)
    expect(requestedUrls[0]).toContain('search=WP-0012')
    expect(requestedUrls[0]).toContain('businessDate=2026-12-09')
    expect(requestedUrls[0]).toContain('paymentMethod=cash')

    const loaded = await http.getOrderDetail('sale-101')
    expect(loaded.returns[0].returnNumber).toBe('RET-0003')

    await expect(http.getOrderDetail('missing-inv')).rejects.toThrow('SALE_NOT_FOUND')
    expect(mapOrdersError(new Error('SALE_NOT_FOUND'))).toBe(
      'Invoice was not found in SQLite.'
    )

    const down = await resolveBrowserOrdersSession({
      fetchFn: vi.fn(async () => {
        throw new Error('Connection refused')
      }) as unknown as typeof fetch,
    })
    expect(down.mode).toBe('desktop-unavailable')
    expect(down.service.isDesktopAvailable).toBe(false)
    await expect(down.service.listOrders()).rejects.toThrow('Connection refused')
  })

  it('renders OrdersPage detail, linked returns, REPRINT · COPY sheet, and disconnected alert cleanly', () => {
    const unavailableHtml = renderToStaticMarkup(
      createElement(OrdersPage, {
        initialOrders: [],
        service: createUnavailableOrdersService('Desktop closed'),
        desktopMode: false,
        apiError: 'Desktop closed',
        onReconnectDesktop: () => undefined,
      })
    )
    expect(unavailableHtml).toContain('Desktop required')
    expect(unavailableHtml).toContain('Reconnect desktop')
    expect(unavailableHtml).toContain('Desktop closed')

    const detailHtml = renderToStaticMarkup(
      createElement(OrdersPage, {
        initialOrders: [SAMPLE_ORDER],
        initialDetail: SAMPLE_DETAIL,
        initialReprintOpen: true,
        service: createDesktopOrdersService(),
        desktopMode: true,
      })
    )
    expect(detailHtml).toContain('WP-0012')
    expect(detailHtml).toContain('LOT-TOM-1')
    expect(detailHtml).toContain('RET-0003')
    expect(detailHtml).toContain('REPRINT · COPY')
    expect(detailHtml).toContain('Reprint receipt')
  })
})
