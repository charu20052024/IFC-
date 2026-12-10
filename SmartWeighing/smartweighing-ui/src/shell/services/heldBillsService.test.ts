import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import BillingPanel from '../components/BillingPanel'
import HeldBillsDialog from '../components/HeldBillsDialog'
import type { Product } from '../components/productTypes'
import {
  assessHeldBillAgainstCatalogue,
  createDesktopHeldBillsService,
  createHeldBillsServiceForMode,
  createHttpHeldBillsService,
  createUnavailableHeldBillsService,
  heldBillToCartItems,
  mapHeldBillError,
  needsActiveCartCollisionPrompt,
  type HeldBillDto,
} from './heldBillsService'

const TOMATO: Product = {
  id: 'p-tom',
  name: 'Tomato',
  category: 'Vegetables',
  price: 85,
  unit: 'kg',
  plu: '1001',
  sellMode: 'weight',
  pricingBaseQty: 1,
  currentStock: 1.5,
  sellableStock: 1.5,
  expiredStock: 0,
}

const SAMPLE_HELD_BILL: HeldBillDto = {
  id: 'cart-1',
  holdNumber: 'HLD-0001',
  idempotencyKey: 'hld-key-1',
  customerId: 'c1',
  customerName: 'Priya Sharma',
  discountPercent: 5,
  paymentMethod: 'upi',
  note: 'Counter 1 hold',
  status: 'held',
  version: 2,
  convertedSaleId: null,
  subtotal: 120,
  discount: 6,
  taxTotal: 0,
  grandTotal: 114,
  hasPriceChanges: true,
  hasStockIssues: true,
  hasInactiveProducts: false,
  businessDate: '2026-12-10',
  createdAt: '2026-12-10T10:00:00.000Z',
  updatedAt: '2026-12-10T10:05:00.000Z',
  lines: [
    {
      id: 'cline-1',
      lineIndex: 0,
      productId: 'p-tom',
      productName: 'Tomato',
      sku: 'VEG001',
      unit: 'kg',
      sellMode: 'weight',
      quantity: 2,
      unitPrice: 60,
      pricingBaseQty: 1,
      lineTotal: 120,
      productExists: true,
      productActive: true,
      currentUnitPrice: 85,
      currentPricingBaseQty: 1,
      priceChanged: true,
      currentSellableStock: 1.5,
      stockInsufficient: true,
    },
  ],
}

describe('heldBillsService', () => {
  it('preserves held price snapshots on resume and detects stale price & stock issues', () => {
    const cartItems = heldBillToCartItems(SAMPLE_HELD_BILL)
    expect(cartItems).toHaveLength(1)
    expect(cartItems[0].heldUnitPrice).toBe(60)
    expect(cartItems[0].heldLineId).toBe('cline-1')
    expect(cartItems[0].weightKg).toBe(2)

    const assessment = assessHeldBillAgainstCatalogue(SAMPLE_HELD_BILL, [TOMATO])
    expect(assessment.hasPriceChanges).toBe(true)
    expect(assessment.priceDiffs[0].heldUnitPrice).toBe(60)
    expect(assessment.priceDiffs[0].currentUnitPrice).toBe(85)
    expect(assessment.hasStockIssues).toBe(true)
    expect(assessment.stockWarningsByProduct['p-tom']).toContain('exceeds sellable 1.500 kg')

    expect(needsActiveCartCollisionPrompt([])).toBe(false)
    expect(needsActiveCartCollisionPrompt(cartItems)).toBe(true)
  })

  it('sends WebView2 bridge requests via createDesktopHeldBillsService', async () => {
    const sent: { type: string; payload: Record<string, unknown> }[] = []
    const originalWindow = (globalThis as unknown as { window?: unknown }).window
    ;(globalThis as unknown as { window: unknown }).window = {
      chrome: {
        webview: {
          addEventListener: (_ev: string, listener: (e: MessageEvent) => void) => {
            ;(globalThis as unknown as { __hldWv?: (e: MessageEvent) => void }).__hldWv = listener
          },
          postMessage: (raw: string) => {
            const parsed = JSON.parse(raw) as { type: string; payload: Record<string, unknown> }
            sent.push(parsed)
            const listener = (globalThis as unknown as { __hldWv?: (e: MessageEvent) => void }).__hldWv!
            listener({
              data: JSON.stringify({
                type: 'bridge.result',
                payload: {
                  requestId: parsed.payload.requestId,
                  ok: true,
                  data:
                    parsed.type === 'pos.listHeldBills'
                      ? { heldBills: [SAMPLE_HELD_BILL] }
                      : parsed.type === 'pos.holdBill'
                        ? { alreadyCommitted: false, heldBill: SAMPLE_HELD_BILL }
                        : { heldBill: SAMPLE_HELD_BILL },
                },
              }),
            } as MessageEvent)
          },
        },
      },
    }

    try {
      const svc = createDesktopHeldBillsService()
      expect(await svc.listHeldBills('HLD-0001')).toHaveLength(1)
      expect((await svc.getHeldBill('cart-1')).holdNumber).toBe('HLD-0001')

      const held = await svc.holdBill({
        id: 'cart-1',
        expectedVersion: 2,
        idempotencyKey: 'hld-reprice-1',
        customerId: 'c1',
        customerName: 'Priya Sharma',
        discountPercent: 5,
        paymentMethod: 'upi',
        note: 'Counter 1 hold',
        repriceToCurrent: true,
        lines: [{ productId: 'p-tom', quantity: 2, sourceCartLineId: 'cline-1' }],
      })
      expect(held.heldBill.id).toBe('cart-1')
      await svc.discardHeldBill('cart-1', 2)
      expect(sent.map((c) => c.type)).toEqual([
        'pos.listHeldBills',
        'pos.getHeldBill',
        'pos.holdBill',
        'pos.discardHeldBill',
      ])
    } finally {
      if (originalWindow === undefined) {
        delete (globalThis as unknown as { window?: unknown }).window
      } else {
        ;(globalThis as unknown as { window?: unknown }).window = originalWindow
      }
      delete (globalThis as unknown as { __hldWv?: unknown }).__hldWv
    }
  })

  it('uses HTTP loopback routes and handles optimistic conflict and unavailable state without localStorage', async () => {
    const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
      if (url.endsWith('/api/pos/held-bills?limit=50') && init?.method === 'GET') {
        return new Response(JSON.stringify({ heldBills: [SAMPLE_HELD_BILL] }), { status: 200 })
      }
      if (url.endsWith('/api/pos/held-bills') && init?.method === 'POST') {
        return new Response(
          JSON.stringify({ alreadyCommitted: false, heldBill: SAMPLE_HELD_BILL }),
          { status: 201 }
        )
      }
      if (url.endsWith('/api/pos/held-bills/cart-1') && init?.method === 'PUT') {
        return new Response(
          JSON.stringify({
            ok: false,
            error: 'CONFLICT_VERSION:Held bill HLD-0001 was modified elsewhere (version 3).',
          }),
          { status: 409 }
        )
      }
      if (url.endsWith('/api/pos/held-bills/cart-1/discard') && init?.method === 'POST') {
        return new Response(
          JSON.stringify({ heldBill: { ...SAMPLE_HELD_BILL, status: 'discarded' } }),
          { status: 200 }
        )
      }
      return new Response(JSON.stringify({ ok: false, error: 'HELD_BILL_NOT_FOUND' }), { status: 404 })
    }) as unknown as typeof fetch

    const http = createHttpHeldBillsService({ fetchFn: fetchMock })
    expect(await http.listHeldBills()).toHaveLength(1)

    const created = await http.holdBill({
      idempotencyKey: 'hld-new',
      customerId: 'c1',
      customerName: 'Priya Sharma',
      discountPercent: 5,
      paymentMethod: 'upi',
      note: 'New',
      lines: [{ productId: 'p-tom', quantity: 2 }],
    })
    expect(created.heldBill.holdNumber).toBe('HLD-0001')

    let caughtErr: unknown = null
    try {
      await http.holdBill({
        id: 'cart-1',
        expectedVersion: 1,
        idempotencyKey: 'hld-upd',
        customerId: 'c1',
        customerName: 'Priya Sharma',
        discountPercent: 5,
        paymentMethod: 'upi',
        note: 'Stale',
        repriceToCurrent: true,
        lines: [{ productId: 'p-tom', quantity: 2 }],
      })
    } catch (err) {
      caughtErr = err
    }
    expect(mapHeldBillError(caughtErr).kind).toBe('conflict-version')

    const discarded = await http.discardHeldBill('cart-1', 2)
    expect(discarded.status).toBe('discarded')

    const unavailable = createUnavailableHeldBillsService('Desktop closed')
    expect(unavailable.isDesktopAvailable).toBe(false)
    await expect(unavailable.listHeldBills()).rejects.toThrow('Desktop closed')
    await expect(
      unavailable.holdBill({
        idempotencyKey: 'x',
        customerId: 'walk-in',
        customerName: 'Walk-in',
        discountPercent: 0,
        paymentMethod: 'cash',
        note: '',
        lines: [],
      })
    ).rejects.toThrow('Desktop closed')

    const modeUnavailable = createHeldBillsServiceForMode('desktop-unavailable', 'No host')
    expect(modeUnavailable.isDesktopAvailable).toBe(false)
  })

  it('renders BillingPanel stale-price warning + Reprice CTA and HeldBillsDialog unavailable/collision UI cleanly', () => {
    const assessment = assessHeldBillAgainstCatalogue(SAMPLE_HELD_BILL, [TOMATO])
    const cartHtml = renderToStaticMarkup(
      createElement(BillingPanel, {
        cart: heldBillToCartItems(SAMPLE_HELD_BILL),
        products: [TOMATO],
        customers: [{ id: 'c1', name: 'Priya Sharma' }],
        customerId: 'c1',
        onCustomerChange: () => undefined,
        onWeightChange: () => undefined,
        onRemove: () => undefined,
        onPaymentChange: () => undefined,
        onCheckout: () => undefined,
        onClearBill: () => undefined,
        paymentMethod: 'upi',
        discountPercent: 5,
        onDiscountChange: () => undefined,
        subtotal: 120,
        tax: 0,
        discount: 6,
        grandTotal: 114,
        activeHoldNumber: 'HLD-0001',
        activeHoldVersion: 2,
        heldCount: 1,
        holdNote: 'Counter 1 hold',
        onHoldNoteChange: () => undefined,
        onHoldBill: () => undefined,
        onOpenHeldBills: () => undefined,
        priceDiffs: assessment.priceDiffs,
        onRepriceToCurrent: () => undefined,
      })
    )
    expect(cartHtml).toContain('HLD-0001 · v2')
    expect(cartHtml).toContain('Update HLD-0001')
    expect(cartHtml).toContain('Catalogue prices changed while held.')
    expect(cartHtml).toContain('Reprice to current price')
    expect(cartHtml).toContain('Held bills (1)')

    const dialogHtml = renderToStaticMarkup(
      createElement(HeldBillsDialog, {
        open: true,
        heldBills: [SAMPLE_HELD_BILL],
        hostUnavailable: true,
        currentCartCount: 2,
        onClose: () => undefined,
        onRefresh: () => undefined,
        onResumeDirect: async () => undefined,
        onHoldCurrentAndResume: async () => undefined,
        onDiscard: async () => undefined,
      })
    )
    expect(dialogHtml).toContain('HLD-0001')
    expect(dialogHtml).toContain('Desktop SQLite connection is required')
    expect(dialogHtml).toContain('Price changed')
  })
})
