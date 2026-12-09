import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import SalesReturnsPage from '../SalesReturnsPage'
import type {
  PostSaleReturnResult,
  SaleLineStateDto,
  SaleReturnContextDto,
  SaleSummaryDto,
} from '../types'
import {
  computeReturnRefundPreview,
  createDesktopSalesReturnService,
  createHttpSalesReturnService,
  createUnavailableSalesReturnService,
  mapReturnBridgeError,
  resolveBrowserSalesReturnSession,
  validateReturnDraft,
} from './salesReturnService'

const SAMPLE_SALE: SaleSummaryDto = {
  id: 'sale-1',
  invoiceNumber: 'WP-0001',
  customerId: 'c1',
  customerName: 'Meera Nair',
  subtotal: 135.53,
  discount: 20.33,
  taxTotal: 0,
  grandTotal: 115.2,
  paymentMethod: 'upi',
  businessDate: '2026-12-09',
  createdAt: '2026-12-09T10:15:00.000Z',
  lineCount: 2,
  returnCount: 0,
  totalRefunded: 0,
}

const SAMPLE_LINE_STATES: SaleLineStateDto[] = [
  {
    saleLineId: 'sline-1',
    productId: 'p-1',
    productName: 'Turmeric Powder',
    sku: 'SPC001',
    unit: 'kg',
    soldQty: 3,
    unitPrice: 33.33,
    pricingBaseQty: 1,
    grossLineTotal: 99.99,
    netPaidLineTotal: 84.99,
    returnedQty: 0,
    returnableQty: 3,
    refundedAmount: 0,
    remainingRefundable: 84.99,
  },
  {
    saleLineId: 'sline-2',
    productId: 'p-2',
    productName: 'Black Pepper',
    sku: 'SPC002',
    unit: 'kg',
    soldQty: 2,
    unitPrice: 17.77,
    pricingBaseQty: 1,
    grossLineTotal: 35.54,
    netPaidLineTotal: 30.21,
    returnedQty: 0,
    returnableQty: 2,
    refundedAmount: 0,
    remainingRefundable: 30.21,
  },
]

const SAMPLE_CONTEXT: SaleReturnContextDto = {
  sale: SAMPLE_SALE,
  lineStates: SAMPLE_LINE_STATES,
  returns: [],
  totalRefunded: 0,
  remainingRefundable: 115.2,
}

const SAMPLE_RESULT: PostSaleReturnResult = {
  alreadyCommitted: false,
  returnRecord: {
    id: 'ret-1',
    returnNumber: 'RET-0001',
    saleId: 'sale-1',
    invoiceNumber: 'WP-0001',
    customerName: 'Meera Nair',
    idempotencyKey: 'retreq-1',
    refundMethod: 'upi',
    totalRefund: 28.33,
    businessDate: '2026-12-09',
    createdAt: '2026-12-09T10:30:00.000Z',
    lines: [
      {
        id: 'rline-1',
        lineIndex: 0,
        saleLineId: 'sline-1',
        productId: 'p-1',
        productName: 'Turmeric Powder',
        sku: 'SPC001',
        unit: 'kg',
        quantity: 1,
        unitPrice: 33.33,
        refundAmount: 28.33,
        condition: 'resellable',
        disposition: 'sellable',
        reason: 'Extra pack',
      },
    ],
  },
  restockedAllocations: [
    {
      saleLineId: 'sline-1',
      batchNumber: 'LOT-A',
      expiryDate: '2026-12-25',
      quantity: 1,
      unitCost: 20,
      lineValue: 20,
    },
  ],
  context: SAMPLE_CONTEXT,
  updatedStocks: [
    {
      productId: 'p-1',
      currentStock: 4,
      sellableStock: 4,
      expiredStock: 0,
    },
  ],
}

describe('salesReturnService', () => {
  it('computes proportional integer-paise refunds and reconciles exact full-line remainder', () => {
    const partial = computeReturnRefundPreview(SAMPLE_LINE_STATES, [
      { saleLineId: 'sline-1', quantity: 1 },
      { saleLineId: 'sline-2', quantity: 0.75 },
    ])
    // 1/3 * 8499 = 2833 paise (₹28.33), 0.75/2 * 3021 = 1132.875 -> 1133 paise (₹11.33)
    expect(partial.byLineId['sline-1']?.refundPaise).toBe(2833)
    expect(partial.byLineId['sline-2']?.refundPaise).toBe(1133)
    expect(partial.totalRefundPaise).toBe(3966)

    // Returning remaining quantities after partial return reconciles exact grand total (₹115.20 = 11520 paise)
    const afterPartialStates: SaleLineStateDto[] = [
      {
        ...SAMPLE_LINE_STATES[0],
        returnedQty: 1,
        returnableQty: 2,
        refundedAmount: 28.33,
        remainingRefundable: 56.66,
      },
      {
        ...SAMPLE_LINE_STATES[1],
        returnedQty: 0.75,
        returnableQty: 1.25,
        refundedAmount: 11.33,
        remainingRefundable: 18.88,
      },
    ]
    const remainder = computeReturnRefundPreview(afterPartialStates, [
      { saleLineId: 'sline-1', quantity: 2 },
      { saleLineId: 'sline-2', quantity: 1.25 },
    ])
    expect(partial.totalRefundPaise + remainder.totalRefundPaise).toBe(11520)
  })

  it('validates quantities, cumulative limits, reasons, and conditions', () => {
    const ok = validateReturnDraft(
      {
        idempotencyKey: 'retreq-ok',
        saleId: 'sale-1',
        refundMethod: 'original',
        lines: [
          {
            saleLineId: 'sline-1',
            quantity: 1.5,
            condition: 'damaged',
            reason: 'Torn pouch',
          },
        ],
      },
      SAMPLE_LINE_STATES
    )
    expect(ok.valid).toBe(true)

    const overReturn = validateReturnDraft(
      {
        idempotencyKey: 'retreq-over',
        saleId: 'sale-1',
        refundMethod: 'cash',
        lines: [
          { saleLineId: 'sline-2', quantity: 1.25, condition: 'resellable', reason: 'A' },
          { saleLineId: 'sline-2', quantity: 1.0, condition: 'resellable', reason: 'B' },
        ],
      },
      SAMPLE_LINE_STATES
    )
    expect(overReturn.valid).toBe(false)
    expect(overReturn.lineErrors['sline-2']).toContain('Cannot exceed remaining')

    const missingReason = validateReturnDraft(
      {
        idempotencyKey: 'retreq-reason',
        saleId: 'sale-1',
        refundMethod: 'cash',
        lines: [
          { saleLineId: 'sline-1', quantity: 1, condition: 'spoiled', reason: '   ' },
        ],
      },
      SAMPLE_LINE_STATES
    )
    expect(missingReason.valid).toBe(false)
    expect(missingReason.lineErrors['sline-1']).toContain('reason')
  })

  it('maps domain error prefixes cleanly', () => {
    expect(
      mapReturnBridgeError('CONFLICT_REQUEST_ID:Already committed with different items')
        .kind
    ).toBe('conflict')
    expect(mapReturnBridgeError('OVER_RETURN:Too high').kind).toBe('over-return')
    expect(mapReturnBridgeError('SALE_NOT_FOUND').kind).toBe('not-found')
    expect(
      mapReturnBridgeError('INVALID_CONDITION:Cannot restock expired lot').kind
    ).toBe('validation')
  })

  it('uses desktop WebView2 bridge via createDesktopSalesReturnService', async () => {
    const postedPayloads: unknown[] = []
    const originalWindow = (globalThis as unknown as { window?: unknown }).window
    ;(globalThis as unknown as { window: unknown }).window = {
      chrome: {
        webview: {
          addEventListener: (_event: string, listener: (ev: MessageEvent) => void) => {
            // Capture listener via closure on global mock
            ;(globalThis as unknown as { __wvListener?: (ev: MessageEvent) => void }).__wvListener =
              listener
          },
          postMessage: (raw: string) => {
            const parsed = JSON.parse(raw) as {
              type: string
              payload: Record<string, unknown>
            }
            postedPayloads.push(parsed)
            const requestId = String(parsed.payload.requestId)
            const listener = (
              globalThis as unknown as { __wvListener?: (ev: MessageEvent) => void }
            ).__wvListener!
            listener({
              data: JSON.stringify({
                type: 'bridge.result',
                payload: {
                  requestId,
                  ok: true,
                  data:
                    parsed.type === 'pos.listSales'
                      ? { sales: [SAMPLE_SALE] }
                      : parsed.type === 'pos.getSale'
                        ? { context: SAMPLE_CONTEXT }
                        : SAMPLE_RESULT,
                },
              }),
            } as MessageEvent)
          },
        },
      },
    }

    try {
      const svc = createDesktopSalesReturnService()
      const sales = await svc.listSales('WP-0001')
      expect(sales).toHaveLength(1)
      const ctx = await svc.getSale('sale-1')
      expect(ctx.sale.invoiceNumber).toBe('WP-0001')

      const outcome = await svc.postReturn({
        idempotencyKey: 'retreq-1',
        saleId: 'sale-1',
        refundMethod: 'original',
        lines: [
          {
            saleLineId: 'sline-1',
            quantity: 1,
            condition: 'resellable',
            reason: '  Extra pack  ',
          },
        ],
      })
      expect(outcome.ok).toBe(true)
      if (outcome.ok) {
        expect(outcome.result.returnRecord.returnNumber).toBe('RET-0001')
      }
      expect(postedPayloads).toHaveLength(3)
    } finally {
      if (originalWindow === undefined) {
        delete (globalThis as unknown as { window?: unknown }).window
      } else {
        ;(globalThis as unknown as { window?: unknown }).window = originalWindow
      }
      delete (globalThis as unknown as { __wvListener?: unknown }).__wvListener
    }
  })

  it('connects localhost browser to loopback API and fails explicitly when unavailable', async () => {
    const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
      if (url.endsWith('/api/pos/sales?limit=50')) {
        return new Response(JSON.stringify({ sales: [SAMPLE_SALE] }), { status: 200 })
      }
      if (url.endsWith('/api/pos/sales/sale-1')) {
        return new Response(JSON.stringify({ context: SAMPLE_CONTEXT }), { status: 200 })
      }
      if (url.endsWith('/api/pos/returns') && init?.method === 'POST') {
        return new Response(
          JSON.stringify({ ok: false, error: 'OVER_RETURN:Quantity exceeds limit' }),
          { status: 409 }
        )
      }
      return new Response(JSON.stringify({ ok: false, error: 'Not found' }), {
        status: 404,
      })
    }) as unknown as typeof fetch

    const session = await resolveBrowserSalesReturnSession({ fetchFn: fetchMock })
    expect(session.mode).toBe('browser-http')
    expect(session.initialSales).toHaveLength(1)

    const http = createHttpSalesReturnService({ fetchFn: fetchMock })
    const loaded = await http.getSale('sale-1')
    expect(loaded.sale.invoiceNumber).toBe('WP-0001')

    const failed = await http.postReturn({
      idempotencyKey: 'ret-k',
      saleId: 'sale-1',
      refundMethod: 'cash',
      lines: [
        { saleLineId: 'sline-1', quantity: 10, condition: 'resellable', reason: 'test' },
      ],
    })
    expect(failed.ok).toBe(false)
    if (!failed.ok) {
      expect(failed.error.kind).toBe('over-return')
    }

    const downSession = await resolveBrowserSalesReturnSession({
      fetchFn: vi.fn(async () => {
        throw new Error('ECONNREFUSED')
      }) as unknown as typeof fetch,
    })
    expect(downSession.mode).toBe('desktop-unavailable')
    expect(downSession.service.isDesktopAvailable).toBe(false)
    const blocked = await downSession.service.postReturn({
      idempotencyKey: 'k',
      saleId: 's',
      refundMethod: 'cash',
      lines: [],
    })
    expect(blocked.ok).toBe(false)
  })

  it('renders SalesReturnsPage cleanly in connected and desktop-unavailable states', () => {
    const unavailableHtml = renderToStaticMarkup(
      createElement(SalesReturnsPage, {
        initialSales: [],
        service: createUnavailableSalesReturnService('Loopback unreachable'),
        desktopMode: false,
        apiError: 'Loopback unreachable',
        onReconnectDesktop: () => undefined,
      })
    )
    expect(unavailableHtml).toContain('Desktop required')
    expect(unavailableHtml).toContain('Reconnect desktop')
    expect(unavailableHtml).toContain('Loopback unreachable')

    const connectedHtml = renderToStaticMarkup(
      createElement(SalesReturnsPage, {
        initialSales: [SAMPLE_SALE],
        service: createDesktopSalesReturnService(),
        desktopMode: true,
      })
    )
    expect(connectedHtml).toContain('WP-0001')
    expect(connectedHtml).toContain('Meera Nair')
    expect(connectedHtml).toContain('Desktop SQLite')
  })
})
