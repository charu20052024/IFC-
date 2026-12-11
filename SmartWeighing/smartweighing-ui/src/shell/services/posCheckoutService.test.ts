import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import BillingPanel from '../components/BillingPanel'
import CheckoutDialog from '../components/CheckoutDialog'
import ProductCard from '../components/ProductCard'
import type { Product } from '../components/productTypes'
import PosBilling from '../pages/pos-billing'
import { rupeesToPaise } from '../formatCurrency'
import {
  aggregateCartByProduct,
  computePosTotalsPaise,
  createHttpPosCheckoutService,
  createUnavailablePosCheckoutService,
  formatPosBridgeError,
  resolvePosSession,
  validatePosCartStock,
  type PosSaleDto,
} from './posCheckoutService'

const TOMATO: Product = {
  id: 'p-tom',
  name: 'Tomato',
  category: 'Vegetables',
  price: 60.5,
  unit: 'kg',
  plu: '1001',
  sellMode: 'weight',
  pricingBaseQty: 1,
  currentStock: 3,
  sellableStock: 3,
  expiredStock: 0,
}

const CURD_MIXED: Product = {
  id: 'p-curd',
  name: 'Fresh Curd',
  category: 'Dairy',
  price: 80,
  unit: 'kg',
  plu: '5001',
  sellMode: 'weight',
  pricingBaseQty: 1,
  currentStock: 5,
  sellableStock: 1.5,
  expiredStock: 3.5,
}

const EXPIRED_ONLY: Product = {
  id: 'p-exp',
  name: 'Old Yogurt',
  category: 'Dairy',
  price: 90,
  unit: 'kg',
  plu: '5002',
  sellMode: 'weight',
  pricingBaseQty: 1,
  currentStock: 4,
  sellableStock: 0,
  expiredStock: 4,
}

describe('posCheckoutService & POS stock validation', () => {
  it('converts decimal rupees to integer paise', () => {
    expect(rupeesToPaise(60.5)).toBe(6050)
    expect(rupeesToPaise(12.345)).toBe(1235)
    expect(rupeesToPaise(60.505)).toBe(6051)
    expect(rupeesToPaise(1000)).toBe(100000)
  })

  beforeEach(() => {
    vi.stubEnv('DEV', true)
  })

  afterEach(() => {
    vi.unstubAllGlobals()
    vi.unstubAllEnvs()
    vi.doUnmock('../../webview')
    vi.resetModules()
  })

  it('computes exact integer-paise totals and aggregates cumulative cart quantities safely', () => {
    // 2.5 * 60.50 = 151.25 (15125 paise); 5% of 15125 = 756.25 -> 756 paise; grand = 14369 paise
    const totals = computePosTotalsPaise([{ price: 60.5, quantity: 2.5 }], 5)
    expect(totals.subtotalPaise).toBe(15125)
    expect(totals.discountPaise).toBe(756)
    expect(totals.taxTotalPaise).toBe(0)
    expect(totals.grandTotalPaise).toBe(14369)
    expect(totals.grandTotal).toBe(143.69)

    // Midpoint half-away-from-zero: 0.150 * 60.50 = 9.075 -> 9.08
    const half = computePosTotalsPaise([{ price: 60.5, quantity: 0.15 }], 0)
    expect(half.subtotalPaise).toBe(908)
    expect(half.grandTotal).toBe(9.08)

    // Float trap 0.1 + 0.2 = 0.300 aggregated in micros
    const agg = aggregateCartByProduct([
      { lineId: 'l1', productId: 'p-tom', weightKg: 0.1 },
      { lineId: 'l2', productId: 'p-tom', weightKg: 0.2 },
    ])
    expect(agg.get('p-tom')).toBe(0.3)
  })

  it('validates cumulative cart stock against sellableStock and excludes expired lots', () => {
    // Cumulative Tomato (1.8 + 1.5 = 3.3 > 3.0 sellable) -> rejected
    const overCumulative = validatePosCartStock(
      [
        { lineId: 'l1', productId: 'p-tom', weightKg: 1.8 },
        { lineId: 'l2', productId: 'p-tom', weightKg: 1.5 },
      ],
      [TOMATO, CURD_MIXED, EXPIRED_ONLY]
    )
    expect(overCumulative.valid).toBe(false)
    expect(overCumulative.errorsByProduct['p-tom']).toMatch(/3\.300 kg exceeds sellable stock \(3\.000 kg\)/)

    // Expired-only product (physical=4, sellable=0) -> rejected with expired notice
    const expiredOnlyCheck = validatePosCartStock(
      [{ lineId: 'l3', productId: 'p-exp', weightKg: 0.5 }],
      [TOMATO, CURD_MIXED, EXPIRED_ONLY]
    )
    expect(expiredOnlyCheck.valid).toBe(false)
    expect(expiredOnlyCheck.errorsByProduct['p-exp']).toMatch(/4\.000 kg expired excluded/)

    // Valid mixed cart within sellable bounds
    const okCheck = validatePosCartStock(
      [
        { lineId: 'l1', productId: 'p-tom', weightKg: 1.5 },
        { lineId: 'l2', productId: 'p-curd', weightKg: 1.5 },
      ],
      [TOMATO, CURD_MIXED, EXPIRED_ONLY]
    )
    expect(okCheck.valid).toBe(true)
    expect(formatPosBridgeError('INSUFFICIENT_STOCK:Only 1.500 kg available')).toBe(
      'Only 1.500 kg available'
    )
  })

  it('desktop mode finalizes checkout over WebView2, refreshes product stock cache, and maps errors', async () => {
    const refreshMock = vi.fn()
    const invalidateMock = vi.fn()
    const callDotnetMock = vi.fn(async (type: string) => {
      if (type === 'pos.checkout') {
        return {
          alreadyCommitted: false,
          sale: {
            id: 'sale-1',
            invoiceNumber: 'WP-0001',
            idempotencyKey: 'pos-desk-1',
            customerId: 'walk-in',
            customerName: 'Walk-in customer',
            discountPercent: 0,
            subtotal: 120,
            discount: 0,
            taxTotal: 0,
            grandTotal: 120,
            paymentMethod: 'cash',
            receivedAmount: 150,
            changeAmount: 30,
            status: 'completed',
            businessDate: '2026-12-09',
            createdAt: '2026-12-09T12:00:00Z',
            lines: [],
            allocations: [],
          },
          updatedStocks: [
            { productId: 'p-tom', currentStock: 1, sellableStock: 1, expiredStock: 0 },
          ],
        }
      }
      throw new Error(`Unexpected ${type}`)
    })

    vi.doMock('../../webview', () => ({
      isDesktop: () => true,
      callDotnet: callDotnetMock,
    }))
    vi.doMock('../products/mock-data', () => ({
      refreshDesktopProductStock: refreshMock,
      invalidateDesktopProductCache: invalidateMock,
    }))

    const { createDesktopPosCheckoutService } = await import('./posCheckoutService')
    const svc = createDesktopPosCheckoutService()
    const res = await svc.finalizeSale({
      idempotencyKey: 'pos-desk-1',
      customerId: 'walk-in',
      customerName: 'Walk-in customer',
      discountPercent: 0,
      paymentMethod: 'cash',
      receivedAmount: 150,
      items: [{ productId: 'p-tom', quantity: 2 }],
    })

    expect(res.sale.invoiceNumber).toBe('WP-0001')
    expect(callDotnetMock).toHaveBeenCalledWith('pos.checkout', expect.any(Object))
    expect(refreshMock).toHaveBeenCalledWith('p-tom', 1)
    expect(invalidateMock).toHaveBeenCalledTimes(1)

    callDotnetMock.mockRejectedValueOnce(
      new Error('INSUFFICIENT_STOCK:Insufficient sellable stock for Tomato')
    )
    await expect(
      svc.finalizeSale({
        idempotencyKey: 'pos-desk-2',
        customerId: 'walk-in',
        customerName: 'Walk-in customer',
        discountPercent: 0,
        paymentMethod: 'upi',
        receivedAmount: 0,
        items: [{ productId: 'p-tom', quantity: 5 }],
      })
    ).rejects.toThrow(/Insufficient sellable stock for Tomato/)

    vi.doUnmock('../products/mock-data')
  })

  it('HTTP loopback mode loads SQLite products, supports checkout + retry, and blocks offline fallback', async () => {
    vi.stubGlobal('window', {})
    const dbProduct = {
      id: 'p-sql-1',
      nameEn: 'Fresh Milk',
      shortLabel: 'MILK',
      category: 'Dairy',
      sku: 'DAI001',
      plu: '5001',
      sellMode: 'weight',
      unit: 'kg',
      pricingBaseQty: 1,
      barcodes: [],
      sellingPrice: 60,
      purchaseCost: 40,
      currentStock: 6,
      sellableStock: 2,
      expiredStock: 4,
      batchTracking: false,
      expiryTracking: true,
      isActive: true,
    }
    const seenKeys = new Map<string, PosSaleDto>()

    const mockFetch: typeof fetch = vi.fn(async (input, init) => {
      const url = new URL(String(input))
      const method = (init?.method ?? 'GET').toUpperCase()
      const jsonRes = (status: number, body: unknown) =>
        new Response(JSON.stringify(body), {
          status,
          headers: { 'Content-Type': 'application/json' },
        })

      if (url.pathname === '/api/health' && method === 'GET') {
        return jsonRes(200, { ok: true, mode: 'desktop-sqlite' })
      }
      if (url.pathname === '/api/products' && method === 'GET') {
        return jsonRes(200, { products: [dbProduct] })
      }
      if (url.pathname === '/api/pos/checkout' && method === 'POST') {
        const body = JSON.parse(String(init?.body ?? '{}')).checkout as {
          idempotencyKey: string
          items: { productId: string; quantity: number }[]
          paymentMethod: 'cash' | 'upi' | 'card'
          receivedAmount: number
        }
        const existing = seenKeys.get(body.idempotencyKey)
        if (existing) {
          return jsonRes(200, {
            alreadyCommitted: true,
            sale: existing,
            updatedStocks: [
              {
                productId: dbProduct.id,
                currentStock: dbProduct.currentStock,
                sellableStock: dbProduct.sellableStock,
                expiredStock: dbProduct.expiredStock,
              },
            ],
          })
        }
        const requested = body.items[0]?.quantity ?? 0
        if (requested > dbProduct.sellableStock) {
          return jsonRes(409, {
            ok: false,
            error: 'INSUFFICIENT_STOCK:Insufficient sellable stock for Fresh Milk',
          })
        }
        dbProduct.sellableStock -= requested
        dbProduct.currentStock -= requested
        const sale: PosSaleDto = {
          id: 'sale-http-1',
          invoiceNumber: 'WP-0001',
          idempotencyKey: body.idempotencyKey,
          customerId: 'walk-in',
          customerName: 'Walk-in customer',
          discountPercent: 0,
          subtotal: 60,
          discount: 0,
          taxTotal: 0,
          grandTotal: 60,
          paymentMethod: body.paymentMethod,
          receivedAmount: 60,
          changeAmount: 0,
          status: 'completed',
          businessDate: '2026-12-09',
          createdAt: '2026-12-09T12:00:00Z',
          lines: [
            {
              id: 'sl-1',
              lineIndex: 0,
              productId: dbProduct.id,
              productName: dbProduct.nameEn,
              sku: dbProduct.sku,
              unit: dbProduct.unit,
              quantity: requested,
              unitPrice: 60,
              pricingBaseQty: 1,
              lineTotal: 60,
            },
          ],
          allocations: [
            {
              id: 'mov-1',
              saleLineId: 'sl-1',
              productId: dbProduct.id,
              batchNumber: 'LOT-SOON',
              expiryDate: '2026-12-10',
              deductedQty: requested,
              unitCost: 40,
              totalCostValue: 40,
            },
          ],
        }
        seenKeys.set(body.idempotencyKey, sale)
        return jsonRes(201, {
          alreadyCommitted: false,
          sale,
          updatedStocks: [
            {
              productId: dbProduct.id,
              currentStock: dbProduct.currentStock,
              sellableStock: dbProduct.sellableStock,
              expiredStock: dbProduct.expiredStock,
            },
          ],
        })
      }
      return jsonRes(404, { ok: false, error: 'NOT_FOUND' })
    })

    const session = await resolvePosSession({
      baseUrl: 'http://127.0.0.1:5174',
      fetchFn: mockFetch,
    })
    expect(session.mode).toBe('browser-http')
    expect(session.service.supportsCheckout).toBe(true)
    expect(session.products[0]?.sellableStock).toBe(2)

    // Exceeds non-expired sellable stock (3 > 2, even though physical currentStock = 6)
    await expect(
      session.service.finalizeSale({
        idempotencyKey: 'http-fail-exp',
        customerId: 'walk-in',
        customerName: 'Walk-in customer',
        discountPercent: 0,
        paymentMethod: 'upi',
        receivedAmount: 0,
        items: [{ productId: 'p-sql-1', quantity: 3 }],
      })
    ).rejects.toThrow(/Insufficient sellable stock/i)
    expect(dbProduct.sellableStock).toBe(2)

    // Valid checkout + retry
    const committed = await session.service.finalizeSale({
      idempotencyKey: 'http-ok-1',
      customerId: 'walk-in',
      customerName: 'Walk-in customer',
      discountPercent: 0,
      paymentMethod: 'upi',
      receivedAmount: 0,
      items: [{ productId: 'p-sql-1', quantity: 1 }],
    })
    expect(committed.sale.invoiceNumber).toBe('WP-0001')
    expect(committed.updatedStocks[0]?.sellableStock).toBe(1)

    const retry = await session.service.finalizeSale({
      idempotencyKey: 'http-ok-1',
      customerId: 'walk-in',
      customerName: 'Walk-in customer',
      discountPercent: 0,
      paymentMethod: 'upi',
      receivedAmount: 0,
      items: [{ productId: 'p-sql-1', quantity: 1 }],
    })
    expect(retry.alreadyCommitted).toBe(true)
    expect(dbProduct.sellableStock).toBe(1)

    // Offline host must disable POS without localStorage fallback
    const offlineFetch: typeof fetch = vi.fn().mockRejectedValue(new TypeError('Failed to fetch'))
    const offlineSession = await resolvePosSession({
      baseUrl: 'http://127.0.0.1:5174',
      fetchFn: offlineFetch,
    })
    expect(offlineSession.mode).toBe('desktop-unavailable')
    expect(offlineSession.service.supportsCheckout).toBe(false)
    await expect(
      offlineSession.service.finalizeSale({
        idempotencyKey: 'offline-1',
        customerId: 'walk-in',
        customerName: 'Walk-in customer',
        discountPercent: 0,
        paymentMethod: 'cash',
        receivedAmount: 100,
        items: [{ productId: 'p-sql-1', quantity: 1 }],
      })
    ).rejects.toThrow(/Desktop SQLite API unavailable/i)

    // Disconnected HTTP client throws without local fallback
    const disconnectedHttp = createHttpPosCheckoutService({
      baseUrl: 'http://127.0.0.1:5174',
      fetchFn: offlineFetch,
    })
    await expect(
      disconnectedHttp.finalizeSale({
        idempotencyKey: 'drop-1',
        customerId: 'walk-in',
        customerName: 'Walk-in customer',
        discountPercent: 0,
        paymentMethod: 'upi',
        receivedAmount: 0,
        items: [{ productId: 'p-sql-1', quantity: 1 }],
      })
    ).rejects.toThrow(/Desktop SQLite API unavailable/i)
  })

  it('does not access the loopback API outside Vite development mode', async () => {
    vi.stubEnv('DEV', false)
    vi.stubGlobal('window', {})
    const fetchFn: typeof fetch = vi.fn()

    const session = await resolvePosSession({
      baseUrl: 'http://127.0.0.1:5174',
      fetchFn,
    })

    expect(session.mode).toBe('desktop-unavailable')
    expect(session.service.supportsCheckout).toBe(false)
    expect(fetchFn).not.toHaveBeenCalled()
  })

  it('renders POS stock status, unavailable host state, and committed FEFO receipt breakdown', () => {
    const expiredCardHtml = renderToStaticMarkup(
      createElement(ProductCard, { product: EXPIRED_ONLY, onSelect: () => {} })
    )
    expect(expiredCardHtml).toContain('Out of sellable stock (4.000 kg expired)')

    const billingHtml = renderToStaticMarkup(
      createElement(BillingPanel, {
        cart: [{ lineId: 'l1', productId: 'p-curd', weightKg: 2.0 }],
        products: [CURD_MIXED],
        customers: [{ id: 'walk-in', name: 'Walk-in customer' }],
        customerId: 'walk-in',
        onCustomerChange: () => {},
        onWeightChange: () => {},
        onRemove: () => {},
        onPaymentChange: () => {},
        onCheckout: () => {},
        onClearBill: () => {},
        paymentMethod: 'cash',
        discountPercent: 0,
        onDiscountChange: () => {},
        subtotal: 160,
        tax: 0,
        discount: 0,
        grandTotal: 160,
        hostUnavailable: false,
        stockErrorsByProduct: {
          'p-curd': 'Requested 2.000 kg exceeds sellable stock (1.500 kg)',
        },
      })
    )
    expect(billingHtml).toContain('Sellable: 1.500 kg')
    expect(billingHtml).toContain('Requested 2.000 kg exceeds sellable stock (1.500 kg)')

    const offlinePageHtml = renderToStaticMarkup(
      createElement(PosBilling, {
        initialService: createUnavailablePosCheckoutService('Desktop host not reachable'),
        initialProducts: [],
        initialApiError: 'Desktop host not reachable',
      })
    )
    expect(offlinePageHtml).toContain('Desktop required')
    expect(offlinePageHtml).toContain('Desktop SQLite connection is required')

    const committedSale: PosSaleDto = {
      id: 'sale-ui-1',
      invoiceNumber: 'WP-0001',
      idempotencyKey: 'ui-k1',
      customerId: 'walk-in',
      customerName: 'Walk-in customer',
      discountPercent: 0,
      subtotal: 120,
      discount: 0,
      taxTotal: 0,
      grandTotal: 120,
      paymentMethod: 'cash',
      receivedAmount: 150,
      changeAmount: 30,
      status: 'completed',
      businessDate: '2026-12-09',
      createdAt: '2026-12-09T12:00:00Z',
      lines: [
        {
          id: 'sl-ui-1',
          lineIndex: 0,
          productId: 'p-curd',
          productName: 'Fresh Curd',
          sku: 'DAI001',
          unit: 'kg',
          quantity: 1.5,
          unitPrice: 80,
          pricingBaseQty: 1,
          lineTotal: 120,
        },
      ],
      allocations: [
        {
          id: 'mov-ui-1',
          saleLineId: 'sl-ui-1',
          productId: 'p-curd',
          batchNumber: 'B-FEFO-1',
          expiryDate: '2026-12-10',
          deductedQty: 1.5,
          unitCost: 50,
          totalCostValue: 75,
        },
      ],
    }

    const receiptHtml = renderToStaticMarkup(
      createElement(CheckoutDialog, {
        open: true,
        lines: [],
        subtotal: 0,
        tax: 0,
        discount: 0,
        grandTotal: 0,
        paymentMethod: 'cash',
        customerName: 'Walk-in customer',
        saleResult: committedSale,
        onClose: () => {},
        onFinalizeSale: async () => {},
      })
    )
    expect(receiptHtml).toContain('Receipt saved · SQLite stock deducted via FEFO')
    expect(receiptHtml).toContain('WP-0001')
    expect(receiptHtml).toContain('Batch B-FEFO-1 · exp 2026-12-10 (1.500 kg)')
  })
})
