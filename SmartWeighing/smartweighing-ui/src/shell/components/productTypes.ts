/* ==========================================================================
   Growth Enzyme WeighPOS — POS Product Type
   Lightweight catalogue product used by billing and the weighing scale.
   ========================================================================== */

import { rupeesToPaise } from '../formatCurrency'

export interface Product {
  id: string
  name: string
  category: string
  price: number
  sellingPricePaise?: number
  unit: string
  plu?: string
  barcode?: string
  sellMode?: 'weight' | 'count' | 'prepack'
  pricingBaseQty?: number
  currentStock?: number
  sellableStock?: number
  expiredStock?: number
}

/** Map a full catalogue product into the lightweight POS shape. */
export function toPosProduct(p: {
  id: string
  nameEn: string
  shortLabel: string
  category: string
  sellingPrice: number
  sellingPricePaise?: number
  unit: string
  plu: string
  barcodes: { type: string; value: string; isPrimary: boolean }[]
  sellMode: 'weight' | 'count' | 'prepack'
  pricingBaseQty?: number
  prepackWeight?: number
  prepackUnit?: string
  pricePerPack?: number
  currentStock?: number
  sellableStock?: number
  expiredStock?: number
}): Product {
  const safeBarcodes = Array.isArray(p.barcodes) ? p.barcodes : []
  const primaryPlu = safeBarcodes.find((b) => b.type === 'plu')?.value || p.plu
  const primaryBarcode =
    safeBarcodes.find((b) => b.isPrimary && b.type !== 'plu')?.value ||
    safeBarcodes.find((b) => b.type === 'ean' || b.type === 'upc')?.value

  // Prepack sells at pack price for one pack unit; weight items use ₹/unit.
  const price =
    p.sellMode === 'prepack' && p.pricePerPack != null
      ? p.pricePerPack
      : p.sellingPrice

  const unit =
    p.sellMode === 'prepack' && p.prepackWeight != null && p.prepackUnit
      ? `${p.prepackWeight} ${p.prepackUnit}`
      : p.unit

  const currentStock = p.currentStock ?? 0
  const sellableStock = p.sellableStock ?? currentStock
  const expiredStock = p.expiredStock ?? 0

  return {
    id: p.id,
    name: p.nameEn,
    category: p.category,
    price,
    sellingPricePaise:
      p.sellMode === 'prepack' && p.pricePerPack != null
        ? rupeesToPaise(p.pricePerPack)
        : p.sellingPricePaise,
    unit,
    plu: primaryPlu,
    barcode: primaryBarcode,
    sellMode: p.sellMode,
    pricingBaseQty: p.pricingBaseQty,
    currentStock,
    sellableStock,
    expiredStock,
  }
}
