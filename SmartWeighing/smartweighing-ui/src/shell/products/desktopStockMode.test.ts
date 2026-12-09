import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  buildCsvImportDraft,
  DESKTOP_OPENING_STOCK_NOTE,
  getCsvImportStockNotice,
  isDesktopProductMode,
  resolveProductFormStock,
} from './desktopStockMode'
import type { Product } from './types'

const SAMPLE_PRODUCT: Product = {
  id: 'p-1',
  internalId: 'INT-0001',
  nameEn: 'Tomato',
  shortLabel: 'TOMATO',
  sku: 'VEG001',
  plu: '1001',
  brand: 'FreshFarm',
  category: 'Vegetables',
  isFavorite: false,
  isActive: true,
  images: [{ id: 'img-1', url: null, alt: 'Tomato', isPrimary: true }],
  barcodes: [{ id: 'b-1', type: 'plu', value: '1001', isPrimary: true }],
  sellMode: 'weight',
  unit: 'kg',
  pricingBaseQty: 1,
  minSaleQty: 0.1,
  purchaseCost: 40,
  sellingPrice: 60,
  taxCategory: 'inclusive',
  reorderThreshold: 20,
  batchTracking: false,
  expiryTracking: false,
  currentStock: 12.5,
  createdAt: '2026-12-09T00:00:00Z',
  updatedAt: '2026-12-09T00:00:00Z',
}

describe('desktopStockMode', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it('detects WebView2 desktop mode vs standalone browser', () => {
    vi.stubGlobal('window', { chrome: { webview: {} } })
    expect(isDesktopProductMode()).toBe(true)

    vi.stubGlobal('window', {})
    expect(isDesktopProductMode()).toBe(false)
    expect(isDesktopProductMode(true)).toBe(true)
  })

  it('disables Opening stock and omits currentStock on desktop ProductForm while preserving browser behavior', () => {
    const desktopCreate = resolveProductFormStock({
      desktopMode: true,
      existingProduct: null,
      openingStockInput: 50,
    })
    expect(desktopCreate.openingStockDisabled).toBe(true)
    expect(desktopCreate.openingStock).toBeUndefined()
    expect(desktopCreate.currentStock).toBeUndefined()
    expect(desktopCreate.note).toBe(DESKTOP_OPENING_STOCK_NOTE)

    const desktopEdit = resolveProductFormStock({
      desktopMode: true,
      existingProduct: SAMPLE_PRODUCT,
      openingStockInput: 99,
    })
    expect(desktopEdit.openingStockDisabled).toBe(true)
    expect(desktopEdit.currentStock).toBeUndefined()
    expect(desktopEdit.placeholder).toBe('12.5 in ledger')

    const browserCreate = resolveProductFormStock({
      desktopMode: false,
      existingProduct: null,
      openingStockInput: 50,
    })
    expect(browserCreate.openingStockDisabled).toBe(false)
    expect(browserCreate.openingStock).toBe(50)
    expect(browserCreate.currentStock).toBe(50)
    expect(browserCreate.note).toBeNull()

    const browserEdit = resolveProductFormStock({
      desktopMode: false,
      existingProduct: SAMPLE_PRODUCT,
      openingStockInput: 50,
    })
    expect(browserEdit.openingStockDisabled).toBe(true)
    expect(browserEdit.currentStock).toBe(12.5)
  })

  it('ignores CSV currentStock column in desktop mode and preserves browser import behavior', () => {
    const csvRow = {
      nameEn: 'Carrot',
      sku: 'VEG004',
      plu: '1004',
      category: 'Vegetables',
      sellMode: 'weight',
      unit: 'kg',
      purchaseCost: '28',
      sellingPrice: '42',
      currentStock: '60',
    }

    const desktopDraft = buildCsvImportDraft(csvRow, 2, { desktopMode: true })
    expect(desktopDraft.openingStock).toBeUndefined()
    expect('currentStock' in desktopDraft).toBe(false)

    const browserDraft = buildCsvImportDraft(csvRow, 2, { desktopMode: false })
    expect(browserDraft.openingStock).toBe(60)
    expect(browserDraft.currentStock).toBe(60)
  })

  it('produces clear CSV stock notices only in desktop mode', () => {
    expect(
      getCsvImportStockNotice({
        desktopMode: false,
        mappedCurrentStockHeader: 'currentStock',
        rows: [{ values: { currentStock: '60' } }],
      })
    ).toBeNull()

    const mappedNotice = getCsvImportStockNotice({
      desktopMode: true,
      mappedCurrentStockHeader: 'currentStock',
      rows: [{ values: { currentStock: '60' } }, { values: { currentStock: '' } }],
    })
    expect(mappedNotice).toContain('"currentStock"')
    expect(mappedNotice).toContain('1 row')
    expect(mappedNotice).toContain('0 ledger stock')

    const unmappedNotice = getCsvImportStockNotice({
      desktopMode: true,
      mappedCurrentStockHeader: '',
      rows: [],
    })
    expect(unmappedNotice).toContain('0 ledger stock')
  })
})
