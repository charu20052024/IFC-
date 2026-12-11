/* ==========================================================================
   Growth Enzyme WeighPOS — Desktop vs. Browser Stock Input Rules
   Keeps desktop product creation and CSV import from implying ledger stock
   is created, while preserving browser-only localStorage preview behavior.
   ========================================================================== */

import { isDesktop } from '../../webview'
import type { Product, ProductDraft, SellMode, TaxCategory } from './types'

export const DESKTOP_OPENING_STOCK_NOTE =
  'New products start at 0 ledger stock. Product details do not add stock — use the opening-stock workflow or purchase receipts.'

export const parseCsvNumber = (raw: string): number | undefined => {
  if (!raw || !raw.trim()) return undefined
  const n = Number(raw.replace(/[₹,\s]/g, ''))
  return Number.isFinite(n) ? n : undefined
}

export const parseCsvPaise = (raw: string): number | undefined => {
  const normalized = raw?.replace(/[₹,\s]/g, '').trim()
  if (!normalized) return undefined
  if (!/^\d+(?:\.\d+)?$/.test(normalized)) return undefined
  const [wholeText, fractionText = ''] = normalized.split('.')
  const whole = BigInt(wholeText)
  const fraction = (fractionText + '00').slice(0, 2)
  const tenths = fraction.length >= 1 ? Number(fraction[0]) : 0
  const hundredths = fraction.length >= 2 ? Number(fraction[1]) : 0
  let paise = whole * 100n + BigInt(tenths * 10 + hundredths)
  if (fractionText.length > 2) {
    const thirdDigit = Number(fractionText[2])
    if (thirdDigit >= 5) paise += 1n
  }
  if (paise > BigInt(Number.MAX_SAFE_INTEGER)) return undefined
  return Number(paise)
}

export function isDesktopProductMode(override?: boolean): boolean {
  return override ?? isDesktop()
}

export interface ResolvedProductFormStock {
  openingStockDisabled: boolean
  openingStock: number | undefined
  currentStock: number | undefined
  placeholder: string
  note: string | null
}

export function resolveProductFormStock(params: {
  desktopMode: boolean
  existingProduct?: Product | null
  openingStockInput: number | undefined
}): ResolvedProductFormStock {
  const { desktopMode, existingProduct, openingStockInput } = params
  if (desktopMode) {
    return {
      openingStockDisabled: true,
      openingStock: existingProduct?.openingStock,
      currentStock: undefined,
      placeholder: existingProduct
        ? `${existingProduct.currentStock ?? 0} in ledger`
        : '0 (ledger starts at zero)',
      note: DESKTOP_OPENING_STOCK_NOTE,
    }
  }

  const isEdit = existingProduct != null
  return {
    openingStockDisabled: isEdit,
    openingStock: openingStockInput,
    currentStock: existingProduct?.currentStock ?? openingStockInput ?? 0,
    placeholder: isEdit ? 'Unchanged' : '0',
    note: null,
  }
}

export function buildCsvImportDraft(
  values: Record<string, string>,
  rowNumber: number,
  options: { desktopMode: boolean }
): ProductDraft {
  const sellMode = (values.sellMode?.toLowerCase() as SellMode) || 'count'
  const unit = values.unit || (sellMode === 'weight' ? 'kg' : 'pack')
  const price = parseCsvNumber(values.sellingPrice) ?? 0
  const sellingPricePaise = parseCsvPaise(values.sellingPrice)
  const parsedCurrentStock = parseCsvNumber(values.currentStock)

  return {
    nameEn: values.nameEn,
    nameTamil: values.nameTamil || undefined,
    shortLabel: values.shortLabel || values.nameEn.slice(0, 12).toUpperCase(),
    sku: values.sku,
    plu: values.plu,
    brand: values.brand || '',
    category: values.category,
    isFavorite: false,
    isActive: (values.isActive ?? 'true').toLowerCase() !== 'false',
    images: [{ id: `img-${rowNumber}`, url: null, alt: values.nameEn, isPrimary: true }],
    barcodes: [{ id: `bc-${rowNumber}`, type: 'plu', value: values.plu, isPrimary: true }],
    sellMode,
    unit,
    pricingBaseQty: parseCsvNumber(values.pricingBaseQty) ?? 1,
    minSaleQty: sellMode === 'weight' ? 0.1 : 1,
    purchaseCost: parseCsvNumber(values.purchaseCost) ?? 0,
    sellingPrice: price,
    sellingPricePaise,
    mrp: parseCsvNumber(values.mrp),
    taxCategory: (values.taxCategory?.toLowerCase() as TaxCategory) || 'inclusive',
    hsnCode: values.hsnCode || undefined,
    reorderThreshold: parseCsvNumber(values.reorderThreshold) ?? 0,
    openingStock: options.desktopMode ? undefined : parsedCurrentStock,
    batchTracking: false,
    expiryTracking: false,
    ...(options.desktopMode ? {} : { currentStock: parsedCurrentStock ?? 0 }),
  }
}

export function getCsvImportStockNotice(params: {
  desktopMode: boolean
  mappedCurrentStockHeader?: string
  rows?: { values: Record<string, string> }[]
}): string | null {
  if (!params.desktopMode) return null
  const header = params.mappedCurrentStockHeader?.trim()
  if (header) {
    const nonEmptyCount = (params.rows ?? []).filter(
      (r) => (r.values.currentStock ?? '').trim() !== ''
    ).length
    if (nonEmptyCount > 0) {
      return `Desktop SQLite mode: column "${header}" (${nonEmptyCount} ${nonEmptyCount === 1 ? 'row' : 'rows'}) will be ignored — CSV import creates products with 0 ledger stock. Add real stock via the opening-stock workflow or purchase receipts.`
    }
    return `Desktop SQLite mode: mapped column "${header}" will be ignored — CSV import creates products with 0 ledger stock. Add real stock via the opening-stock workflow or purchase receipts.`
  }
  return 'Desktop SQLite mode: imported products start with 0 ledger stock. Add real stock via the opening-stock workflow or purchase receipts.'
}
