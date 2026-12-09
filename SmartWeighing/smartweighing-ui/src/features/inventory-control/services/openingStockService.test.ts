import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import OpeningStockPage from '../OpeningStockPage'
import type { OpeningStockProductInfo } from '../types/openingStock'
import {
  createDesktopOpeningStockService,
  isExpiredDate,
  mapOpeningBridgeError,
  normalizeOpeningStockPayload,
  validateOpeningStockInput,
  type OpeningStockService,
} from './openingStockService'

const PLAIN_PRODUCT: OpeningStockProductInfo = {
  id: 'p-plain',
  nameEn: 'Tomato',
  sku: 'VEG001',
  unit: 'kg',
  purchaseCost: 40,
  currentStock: 0,
  batchTracking: false,
  expiryTracking: false,
}

const BATCH_ONLY_PRODUCT: OpeningStockProductInfo = {
  id: 'p-batch',
  nameEn: 'Turmeric Powder',
  sku: 'SPC001',
  unit: 'kg',
  purchaseCost: 120,
  currentStock: 5,
  batchTracking: true,
  expiryTracking: false,
}

const EXPIRY_ONLY_PRODUCT: OpeningStockProductInfo = {
  id: 'p-expiry',
  nameEn: 'Fresh Milk',
  sku: 'DAI001',
  unit: 'litre',
  purchaseCost: 45,
  currentStock: 10,
  batchTracking: false,
  expiryTracking: true,
}

describe('openingStockService', () => {
  it('validates product tracking flags, positive quantity, nonnegative cost, and expired dates', () => {
    const validPlain = validateOpeningStockInput(
      {
        requestId: 'open-1',
        productId: PLAIN_PRODUCT.id,
        quantity: 2.5,
        unitCost: 0,
        reason: 'Opening count',
        batchNumber: 'IGNORED',
        expiryDate: '2026-12-31',
      },
      PLAIN_PRODUCT
    )
    expect(validPlain.valid).toBe(true)

    const normalized = normalizeOpeningStockPayload(
      {
        requestId: '  open-1  ',
        productId: PLAIN_PRODUCT.id,
        quantity: 2.5,
        unitCost: 0,
        reason: '  Opening count  ',
        batchNumber: 'IGNORED',
        expiryDate: '2026-12-31',
        sourceDocumentId: '  SHEET-1  ',
      },
      PLAIN_PRODUCT
    )
    expect(normalized.requestId).toBe('open-1')
    expect(normalized.batchNumber).toBe('')
    expect(normalized.expiryDate).toBe('')
    expect(normalized.sourceDocumentId).toBe('SHEET-1')

    const missingBatch = validateOpeningStockInput(
      {
        requestId: 'open-2',
        productId: BATCH_ONLY_PRODUCT.id,
        quantity: 1,
        unitCost: 120,
        reason: 'Count',
        batchNumber: '  ',
        expiryDate: '',
      },
      BATCH_ONLY_PRODUCT
    )
    expect(missingBatch.valid).toBe(false)
    expect(missingBatch.fieldErrors.batchNumber).toContain('Batch number')

    const badExpiry = validateOpeningStockInput(
      {
        requestId: 'open-3',
        productId: EXPIRY_ONLY_PRODUCT.id,
        quantity: 1,
        unitCost: 45,
        reason: 'Count',
        batchNumber: '',
        expiryDate: '2026-02-30',
      },
      EXPIRY_ONLY_PRODUCT
    )
    expect(badExpiry.valid).toBe(false)
    expect(badExpiry.fieldErrors.expiryDate).toContain('valid expiry date')

    const expiredAllowed = validateOpeningStockInput(
      {
        requestId: 'open-4',
        productId: EXPIRY_ONLY_PRODUCT.id,
        quantity: 3,
        unitCost: 45,
        reason: 'Expired lot count',
        batchNumber: '',
        expiryDate: '2020-01-15',
      },
      EXPIRY_ONLY_PRODUCT
    )
    expect(expiredAllowed.valid).toBe(true)
    expect(isExpiredDate('2020-01-15', '2026-12-09')).toBe(true)
    expect(isExpiredDate('2026-12-09', '2026-12-09')).toBe(false)

    const badNumbers = validateOpeningStockInput(
      {
        requestId: 'open-5',
        productId: PLAIN_PRODUCT.id,
        quantity: 0,
        unitCost: -1,
        reason: '  ',
        batchNumber: '',
        expiryDate: '',
      },
      PLAIN_PRODUCT
    )
    expect(badNumbers.valid).toBe(false)
    expect(badNumbers.fieldErrors.quantity).toBeDefined()
    expect(badNumbers.fieldErrors.unitCost).toBeDefined()
    expect(badNumbers.fieldErrors.reason).toBeDefined()
  })

  it('calls desktop WebView bridge cleanly, rejects outside desktop, and maps conflicts/errors', async () => {
    const invokeMock = vi.fn()
    const browserSvc = createDesktopOpeningStockService({
      desktopCheck: () => false,
      invokeDotnet: invokeMock as never,
    })

    const browserOutcome = await browserSvc.postOpeningStock(
      {
        requestId: 'open-b1',
        productId: PLAIN_PRODUCT.id,
        quantity: 2,
        unitCost: 40,
        reason: 'Count',
        batchNumber: '',
        expiryDate: '',
      },
      PLAIN_PRODUCT
    )
    expect(browserOutcome.ok).toBe(false)
    if (!browserOutcome.ok) {
      expect(browserOutcome.error.kind).toBe('bridge')
      expect(browserOutcome.error.message).toContain('SmartWeighing.Desktop')
    }
    expect(invokeMock).not.toHaveBeenCalled()

    invokeMock.mockResolvedValueOnce({
      alreadyPosted: false,
      productCurrentStock: 12,
      movement: {
        id: 'mov-1',
        movementType: 'opening',
        productId: BATCH_ONLY_PRODUCT.id,
        productName: BATCH_ONLY_PRODUCT.nameEn,
        sku: BATCH_ONLY_PRODUCT.sku,
        unit: 'kg',
        quantity: 7,
        batchNumber: 'LOT-7',
        expiryDate: '',
        unitCost: 120,
        totalValue: 840,
        sourceType: 'opening_stock',
        sourceDocumentId: 'DOC-1',
        sourceLineId: 'open-req-7',
        reason: 'Count',
        createdAt: '2026-12-09T10:00:00Z',
      },
      balance: {
        productId: BATCH_ONLY_PRODUCT.id,
        batchNumber: 'LOT-7',
        expiryDate: '',
        quantity: 7,
        avgUnitCost: 120,
        updatedAt: '2026-12-09T10:00:00Z',
      },
    })

    const desktopSvc = createDesktopOpeningStockService({
      desktopCheck: () => true,
      invokeDotnet: invokeMock as never,
    })

    const okRes = await desktopSvc.postOpeningStock(
      {
        requestId: 'open-req-7',
        productId: BATCH_ONLY_PRODUCT.id,
        quantity: 7,
        unitCost: 120,
        reason: 'Count',
        batchNumber: '  LOT-7 ',
        expiryDate: '2099-01-01',
        sourceDocumentId: 'DOC-1',
      },
      BATCH_ONLY_PRODUCT
    )
    expect(okRes.ok).toBe(true)
    expect(invokeMock).toHaveBeenCalledWith('inventory.postOpeningStock', {
      openingStock: {
        requestId: 'open-req-7',
        productId: BATCH_ONLY_PRODUCT.id,
        quantity: 7,
        unitCost: 120,
        reason: 'Count',
        batchNumber: 'LOT-7',
        expiryDate: '',
        sourceDocumentId: 'DOC-1',
      },
    })

    const conflictErr = mapOpeningBridgeError(
      "CONFLICT_REQUEST_ID:Request ID 'open-req-7' was already posted with different opening stock data"
    )
    expect(conflictErr.kind).toBe('conflict')
    expect(conflictErr.fieldErrors.requestId).toBeDefined()

    const valErr = mapOpeningBridgeError('INVALID_BATCH_NUMBER:Batch number is required for this product')
    expect(valErr.kind).toBe('validation')
    expect(valErr.fieldErrors.batchNumber).toContain('Batch number')
  })

  it('renders only relevant tracking fields, pre-fills neutral unit cost, and disables browser writes', () => {
    const stubService: OpeningStockService = {
      isDesktopAvailable: true,
      listOpeningMovements: async () => [],
      postOpeningStock: async () => {
        throw new Error('unused')
      },
    }

    const plainHtml = renderToStaticMarkup(
      createElement(OpeningStockPage, {
        products: [PLAIN_PRODUCT],
        service: stubService,
        desktopMode: true,
      })
    )
    expect(plainHtml).not.toContain('id="opening-batch"')
    expect(plainHtml).not.toContain('id="opening-expiry"')
    expect(plainHtml).toContain('value="40"')
    expect(plainHtml).toContain('stored as entered without tax conversion')
    expect(plainHtml).not.toContain('Tax inclusive')
    expect(plainHtml).not.toContain('Tax exclusive')

    const batchHtml = renderToStaticMarkup(
      createElement(OpeningStockPage, {
        products: [BATCH_ONLY_PRODUCT],
        service: stubService,
        desktopMode: true,
      })
    )
    expect(batchHtml).toContain('id="opening-batch"')
    expect(batchHtml).not.toContain('id="opening-expiry"')

    const expiryHtml = renderToStaticMarkup(
      createElement(OpeningStockPage, {
        products: [EXPIRY_ONLY_PRODUCT],
        service: stubService,
        desktopMode: true,
      })
    )
    expect(expiryHtml).not.toContain('id="opening-batch"')
    expect(expiryHtml).toContain('id="opening-expiry"')

    const browserHtml = renderToStaticMarkup(
      createElement(OpeningStockPage, {
        products: [PLAIN_PRODUCT],
        service: stubService,
        desktopMode: false,
      })
    )
    expect(browserHtml).toContain('Desktop host required for opening stock')
    expect(browserHtml).toContain('disabled=""')
  })
})
