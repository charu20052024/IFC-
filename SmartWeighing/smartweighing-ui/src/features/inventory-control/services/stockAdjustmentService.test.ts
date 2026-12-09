import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { afterEach, describe, expect, it, vi } from 'vitest'
import ProductDetails from '../../../shell/products/ProductDetails'
import ProductTable from '../../../shell/products/ProductTable'
import type { Product } from '../../../shell/products/types'
import WastageAdjustmentPanel from '../WastageAdjustmentPanel'
import type { OpeningStockProductInfo } from '../types/openingStock'
import {
  createDesktopStockAdjustmentService,
  createHttpStockAdjustmentService,
  createUnavailableStockAdjustmentService,
  mapAdjustmentBridgeError,
  resolveBrowserStockAdjustmentSession,
  validateStockAdjustmentInput,
  type StockBalanceLotDto,
} from './stockAdjustmentService'

const CURD_PRODUCT: OpeningStockProductInfo = {
  id: 'p-curd',
  nameEn: 'Fresh Curd',
  sku: 'DAI001',
  unit: 'kg',
  purchaseCost: 40,
  currentStock: 5,
  sellableStock: 2,
  expiredStock: 3,
  batchTracking: true,
  expiryTracking: true,
}

const LOTS: StockBalanceLotDto[] = [
  {
    productId: 'p-curd',
    batchNumber: 'LOT-EXP',
    expiryDate: '2026-12-01',
    quantity: 3,
    avgUnitCost: 40,
    isExpired: true,
    updatedAt: '2026-12-01T00:00:00Z',
  },
  {
    productId: 'p-curd',
    batchNumber: 'LOT-OK',
    expiryDate: '2026-12-20',
    quantity: 2,
    avgUnitCost: 45,
    isExpired: false,
    updatedAt: '2026-12-05T00:00:00Z',
  },
]

const TABLE_PRODUCT: Product = {
  id: 'p-curd',
  internalId: 'INT-0001',
  nameEn: 'Fresh Curd',
  shortLabel: 'CURD',
  sku: 'DAI001',
  plu: '5001',
  brand: 'DailyNeed',
  category: 'Dairy',
  isFavorite: false,
  isActive: true,
  images: [],
  barcodes: [],
  sellMode: 'weight',
  unit: 'kg',
  pricingBaseQty: 1,
  minSaleQty: 0.1,
  purchaseCost: 40,
  sellingPrice: 80,
  taxCategory: 'inclusive',
  reorderThreshold: 5,
  minStockAlert: 3,
  batchTracking: true,
  expiryTracking: true,
  currentStock: 5,
  sellableStock: 2,
  expiredStock: 3,
  createdAt: '2026-12-01T00:00:00Z',
  updatedAt: '2026-12-09T00:00:00Z',
}

describe('stockAdjustmentService & Products sellable/expired UI', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it('validates wastage deductions, positive/negative adjustments, lot limits, and maps conflicts', () => {
    const validWastage = validateStockAdjustmentInput(
      {
        requestId: 'wast-1',
        movementType: 'wastage',
        productId: 'p-curd',
        quantity: -2.5,
        unitCost: 0,
        reason: 'Expired lot write-off',
        batchNumber: 'LOT-EXP',
        expiryDate: '2026-12-01',
      },
      CURD_PRODUCT,
      LOTS
    )
    expect(validWastage.valid).toBe(true)

    const positiveWastage = validateStockAdjustmentInput(
      {
        requestId: 'wast-bad',
        movementType: 'wastage',
        productId: 'p-curd',
        quantity: 1,
        unitCost: 40,
        reason: 'Invalid',
        batchNumber: 'LOT-EXP',
        expiryDate: '2026-12-01',
      },
      CURD_PRODUCT,
      LOTS
    )
    expect(positiveWastage.valid).toBe(false)
    expect(positiveWastage.fieldErrors.quantity).toMatch(/deduct stock/i)

    const overLot = validateStockAdjustmentInput(
      {
        requestId: 'adj-over',
        movementType: 'adjustment',
        productId: 'p-curd',
        quantity: -4,
        unitCost: 0,
        reason: 'Count variance',
        batchNumber: 'LOT-EXP',
        expiryDate: '2026-12-01',
      },
      CURD_PRODUCT,
      LOTS
    )
    expect(overLot.valid).toBe(false)
    expect(overLot.fieldErrors.quantity).toMatch(/exceeds lot balance/i)

    const missingReason = validateStockAdjustmentInput(
      {
        requestId: 'adj-ok',
        movementType: 'adjustment',
        productId: 'p-curd',
        quantity: 1,
        unitCost: 45,
        reason: '   ',
        batchNumber: 'LOT-OK',
        expiryDate: '2026-12-20',
      },
      CURD_PRODUCT,
      LOTS
    )
    expect(missingReason.valid).toBe(false)
    expect(missingReason.fieldErrors.reason).toBeTruthy()

    const mappedConflict = mapAdjustmentBridgeError('CONFLICT_REQUEST_ID:Already used')
    expect(mappedConflict.kind).toBe('conflict')
    expect(mappedConflict.fieldErrors.requestId).toBeTruthy()
  })

  it('desktop service invokes inventory bridge and HTTP service shares adjustments without localStorage fallback', async () => {
    const invokeMock = vi.fn(async (type: string) => {
      if (type === 'inventory.listBalances') return { balances: LOTS }
      if (type === 'inventory.listMovements') return { movements: [] }
      if (type === 'inventory.postAdjustment') {
        return {
          alreadyPosted: false,
          productCurrentStock: 2,
          productSellableStock: 2,
          productExpiredStock: 0,
          movement: {
            id: 'mov-1',
            movementType: 'wastage',
            productId: 'p-curd',
            productName: 'Fresh Curd',
            sku: 'DAI001',
            unit: 'kg',
            quantity: -3,
            batchNumber: 'LOT-EXP',
            expiryDate: '2026-12-01',
            unitCost: 40,
            totalValue: -120,
            sourceType: 'stock_adjustment',
            sourceDocumentId: 'wast-desk-1',
            sourceLineId: 'wast-desk-1',
            reason: 'Expired',
            createdAt: '2026-12-09T12:00:00Z',
          },
          balance: {
            productId: 'p-curd',
            batchNumber: 'LOT-EXP',
            expiryDate: '2026-12-01',
            quantity: 0,
            avgUnitCost: 40,
            updatedAt: '2026-12-09T12:00:00Z',
          },
        }
      }
      throw new Error(`Unexpected ${type}`)
    })

    const desktopSvc = createDesktopStockAdjustmentService({
      invokeDotnet: invokeMock as never,
      desktopCheck: () => true,
    })
    const lots = await desktopSvc.listBalances('p-curd')
    expect(lots).toHaveLength(2)

    const deskRes = await desktopSvc.postAdjustment(
      {
        requestId: 'wast-desk-1',
        movementType: 'wastage',
        productId: 'p-curd',
        quantity: -3,
        unitCost: 0,
        reason: 'Expired',
        batchNumber: 'LOT-EXP',
        expiryDate: '2026-12-01',
      },
      CURD_PRODUCT
    )
    expect(deskRes.ok).toBe(true)
    if (deskRes.ok) {
      expect(deskRes.result.productExpiredStock).toBe(0)
      expect(deskRes.result.productSellableStock).toBe(2)
    }

    // HTTP connected + error mapping + offline unavailable
    const mockFetch: typeof fetch = vi.fn(async (input, init) => {
      const url = new URL(String(input))
      const method = (init?.method ?? 'GET').toUpperCase()
      const jsonRes = (status: number, body: unknown) =>
        new Response(JSON.stringify(body), {
          status,
          headers: { 'Content-Type': 'application/json' },
        })
      if (url.pathname === '/api/products' && method === 'GET') {
        return jsonRes(200, { products: [CURD_PRODUCT] })
      }
      if (url.pathname === '/api/inventory/balances' && method === 'GET') {
        return jsonRes(200, { balances: LOTS })
      }
      if (url.pathname === '/api/inventory/movements' && method === 'GET') {
        return jsonRes(200, { movements: [] })
      }
      if (url.pathname === '/api/inventory/adjustments' && method === 'POST') {
        return jsonRes(409, {
          ok: false,
          error: 'INSUFFICIENT_STOCK:Insufficient stock in selected lot',
        })
      }
      return jsonRes(404, { ok: false, error: 'NOT_FOUND' })
    })

    const session = await resolveBrowserStockAdjustmentSession({
      baseUrl: 'http://127.0.0.1:5174',
      fetchFn: mockFetch,
    })
    expect(session.mode).toBe('browser-http')
    expect(session.products[0]?.expiredStock).toBe(3)
    expect(session.products[0]?.sellableStock).toBe(2)

    const httpSvc = createHttpStockAdjustmentService({
      baseUrl: 'http://127.0.0.1:5174',
      fetchFn: mockFetch,
    })
    const errRes = await httpSvc.postAdjustment(
      {
        requestId: 'wast-http-1',
        movementType: 'wastage',
        productId: 'p-curd',
        quantity: -9,
        unitCost: 0,
        reason: 'Over',
        batchNumber: 'LOT-EXP',
        expiryDate: '2026-12-01',
      },
      CURD_PRODUCT
    )
    expect(errRes.ok).toBe(false)
    if (!errRes.ok) expect(errRes.error.fieldErrors.quantity).toMatch(/Insufficient stock/)

    const offlineFetch: typeof fetch = vi.fn().mockRejectedValue(new TypeError('Failed to fetch'))
    const offlineSession = await resolveBrowserStockAdjustmentSession({
      baseUrl: 'http://127.0.0.1:5174',
      fetchFn: offlineFetch,
    })
    expect(offlineSession.mode).toBe('desktop-unavailable')
  })

  it('displays separate sellable and expired stock in ProductTable and ProductDetails, and renders WastageAdjustmentPanel', () => {
    const tableHtml = renderToStaticMarkup(
      createElement(ProductTable, {
        products: [TABLE_PRODUCT],
        total: 1,
        filter: {
          search: '',
          category: 'all',
          brand: 'all',
          sellMode: 'all',
          status: 'all',
          favorite: 'all',
        },
        sort: { field: 'name', direction: 'asc' },
        pagination: { page: 1, pageSize: 15, total: 1 },
        categories: ['Dairy'],
        brands: ['DailyNeed'],
        onFilterChange: () => {},
        onSortChange: () => {},
        onPageChange: () => {},
        onPageSizeChange: () => {},
        onProductSelect: () => {},
        onEdit: () => {},
        onDelete: () => {},
        onToggleFavorite: () => {},
        selectedIds: [],
        onSelectionChange: () => {},
      })
    )
    expect(tableHtml).toContain('Sellable')
    expect(tableHtml).toContain('Expired')
    expect(tableHtml).toContain('On-hand: 5')
    expect(tableHtml).toContain('>2<')
    expect(tableHtml).toContain('>3<')

    const detailsHtml = renderToStaticMarkup(
      createElement(ProductDetails, {
        product: TABLE_PRODUCT,
        onEdit: () => {},
        onClose: () => {},
      })
    )
    expect(detailsHtml).toContain('Sellable stock')
    expect(detailsHtml).toContain('2 kg')
    expect(detailsHtml).toContain('Expired stock')
    expect(detailsHtml).toContain('3 kg')
    expect(detailsHtml).toContain('Total on-hand')
    expect(detailsHtml).toContain('5 kg')

    const offlineAdjHtml = renderToStaticMarkup(
      createElement(WastageAdjustmentPanel, {
        products: [CURD_PRODUCT],
        service: createUnavailableStockAdjustmentService('Desktop host offline'),
        desktopMode: false,
        apiError: 'Desktop host offline',
      })
    )
    expect(offlineAdjHtml).toContain('Wastage &amp; stock adjustments')
    expect(offlineAdjHtml).toContain('Desktop required')
    expect(offlineAdjHtml).toContain('Desktop host required for stock adjustments')
  })
})
