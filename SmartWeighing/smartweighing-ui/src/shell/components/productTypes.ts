/* ==========================================================================
   Growth Enzyme WeighPOS — POS Product Type
   Lightweight catalogue product used by billing and the weighing scale.
   ========================================================================== */

export interface Product {
  id: string
  name: string
  category: string
  price: number
  unit: string
  plu?: string
  barcode?: string
}

/** Map a full catalogue product into the lightweight POS shape. */
export function toPosProduct(p: {
  id: string
  nameEn: string
  shortLabel: string
  category: string
  sellingPrice: number
  unit: string
  plu: string
  barcodes: { type: string; value: string; isPrimary: boolean }[]
  sellMode: 'weight' | 'count' | 'prepack'
  prepackWeight?: number
  prepackUnit?: string
  pricePerPack?: number
}): Product {
  const primaryPlu = p.barcodes.find((b) => b.type === 'plu')?.value || p.plu
  const primaryBarcode =
    p.barcodes.find((b) => b.isPrimary && b.type !== 'plu')?.value ||
    p.barcodes.find((b) => b.type === 'ean' || b.type === 'upc')?.value

  // Prepack sells at pack price for one pack unit; weight items use ₹/unit.
  const price =
    p.sellMode === 'prepack' && p.pricePerPack != null
      ? p.pricePerPack
      : p.sellingPrice

  const unit =
    p.sellMode === 'prepack' && p.prepackWeight != null && p.prepackUnit
      ? `${p.prepackWeight} ${p.prepackUnit}`
      : p.unit

  return {
    id: p.id,
    name: p.nameEn,
    category: p.category,
    price,
    unit,
    plu: primaryPlu,
    barcode: primaryBarcode,
  }
}
