/* ==========================================================================
   Growth Enzyme WeighPOS — Purchase Calculations
   Pure business logic: totals, tax, quantity comparison and validation.
   No React, no side effects — safe to reuse from any service or component.
   ========================================================================== */

import type {
  PurchaseReceipt,
  ReceiptDraftInput,
  ReceiptValidation,
  ReturnableLine,
  TaxMode,
  QuantityStatus,
} from '../types'

export const round2 = (value: number): number => Math.round(value * 100) / 100

/** Parses a raw input string. Returns null when empty or not a finite number. */
export const parseNumber = (raw: string): number | null => {
  const trimmed = raw.trim()
  if (trimmed === '') return null
  const value = Number(trimmed)
  return Number.isFinite(value) ? value : null
}

/** Safe accessor for computations — invalid or empty inputs count as zero. */
export const amountOf = (raw: string): number => parseNumber(raw) ?? 0

export interface LineTotals {
  lineTotal: number
  taxAmount: number
}

export interface ReceiptTotals {
  subtotal: number
  discount: number
  taxable: number
  taxTotal: number
  grandTotal: number
}

/**
 * Computes per-line totals and receipt totals.
 * Discount is allocated across lines proportionally to their net value,
 * then tax is applied per line at that line's rate.
 * - exclusive: tax is added on top of the discounted base
 * - inclusive: tax is already inside the discounted base and extracted
 */
export const computeReceiptTotals = (
  items: { receivedQty: number; unitCost: number; taxRate: number }[],
  discount: number,
  taxMode: TaxMode
): { totals: ReceiptTotals; lines: LineTotals[] } => {
  const gross = items.map((item) => item.receivedQty * item.unitCost)
  const subtotal = round2(gross.reduce((sum, value) => sum + value, 0))
  const safeDiscount = round2(Math.min(Math.max(discount, 0), subtotal))
  const taxable = round2(subtotal - safeDiscount)

  let taxTotal = 0
  const lines: LineTotals[] = items.map((item, index) => {
    const share = subtotal > 0 ? gross[index] / subtotal : 0
    const base = round2(gross[index] - safeDiscount * share)
    const rate = Math.max(item.taxRate, 0)
    const tax =
      taxMode === 'inclusive'
        ? round2((base * rate) / (100 + rate))
        : round2((base * rate) / 100)
    taxTotal += tax
    const lineTotal = taxMode === 'inclusive' ? base : round2(base + tax)
    return { lineTotal, taxAmount: tax }
  })

  taxTotal = round2(taxTotal)
  const grandTotal =
    taxMode === 'inclusive' ? taxable : round2(taxable + taxTotal)

  return {
    totals: { subtotal, discount: safeDiscount, taxable, taxTotal, grandTotal },
    lines,
  }
}

/** Compares received quantity against ordered quantity. */
export const quantityStatus = (
  orderedQty: number,
  receivedQty: number
): QuantityStatus => {
  if (orderedQty <= 0) return 'none'
  const diff = receivedQty - orderedQty
  if (Math.abs(diff) < 0.0001) return 'exact'
  return diff < 0 ? 'short' : 'excess'
}

export const quantityDiff = (orderedQty: number, receivedQty: number): number =>
  round2(receivedQty - orderedQty)

export const formatQtyDiff = (diff: number): string => {
  if (diff === 0) return '0'
  return diff > 0 ? `+${diff}` : `${diff}`
}

export interface ValidationContext {
  mode: 'draft' | 'confirm'
  productsById: Map<string, { expiryTracking: boolean }>
}

/**
 * Validates a receipt draft.
 * draft  → supplier, dates, at least one line, non-negative numbers
 * confirm → draft rules plus received quantities, expiry for tracked
 *           products and a valid discount.
 */
export const validateReceipt = (
  input: ReceiptDraftInput,
  ctx: ValidationContext
): ReceiptValidation => {
  const fieldErrors: Record<string, string> = {}
  const summary: string[] = []

  if (!input.supplierId) {
    fieldErrors.supplierId = 'Select a supplier'
    summary.push('Select a supplier')
  }
  if (!input.invoiceDate) {
    fieldErrors.invoiceDate = 'Invoice date is required'
    summary.push('Invoice date is required')
  }
  if (!input.receivedDate) {
    fieldErrors.receivedDate = 'Received date is required'
    summary.push('Received date is required')
  }
  if (input.supplierInvoiceNo.trim() === '' && ctx.mode === 'confirm') {
    fieldErrors.supplierInvoiceNo = 'Supplier invoice number is required to confirm'
    summary.push('Supplier invoice number is required to confirm')
  }
  if (input.items.length === 0) {
    fieldErrors.items = 'Add at least one product line'
    summary.push('Add at least one product line')
  }

  if (input.discount < 0) {
    fieldErrors.discount = 'Discount cannot be negative'
    summary.push('Discount cannot be negative')
  }

  input.items.forEach((line, index) => {
    const label = `Line ${index + 1}`
    if (line.orderedQty < 0) {
      fieldErrors[`items.${index}.orderedQty`] = `${label}: ordered quantity cannot be negative`
      summary.push(`${label}: ordered quantity cannot be negative`)
    }
    if (line.receivedQty < 0) {
      fieldErrors[`items.${index}.receivedQty`] = `${label}: received quantity cannot be negative`
      summary.push(`${label}: received quantity cannot be negative`)
    }
    if (line.unitCost < 0) {
      fieldErrors[`items.${index}.unitCost`] = `${label}: unit cost cannot be negative`
      summary.push(`${label}: unit cost cannot be negative`)
    }
    if (line.taxRate < 0 || line.taxRate > 100) {
      fieldErrors[`items.${index}.taxRate`] = `${label}: tax must be between 0 and 100`
      summary.push(`${label}: tax must be between 0 and 100`)
    }
    if (line.expiryDate) {
      const parsed = Date.parse(line.expiryDate)
      if (Number.isNaN(parsed)) {
        fieldErrors[`items.${index}.expiryDate`] = `${label}: expiry date is invalid`
        summary.push(`${label}: expiry date is invalid`)
      }
    }

    if (ctx.mode === 'confirm') {
      if (line.receivedQty <= 0) {
        fieldErrors[`items.${index}.receivedQty`] = `${label}: received quantity must be greater than 0`
        summary.push(`${label}: received quantity must be greater than 0`)
      }
      const product = ctx.productsById.get(line.productId)
      if (product?.expiryTracking && !line.expiryDate) {
        fieldErrors[`items.${index}.expiryDate`] = `${label}: expiry date is required for this product`
        summary.push(`${label}: expiry date is required for this product`)
      }
    }
  })

  if (input.discount > 0 && ctx.mode === 'confirm') {
    const net = input.items.reduce(
      (sum, line) => sum + line.receivedQty * line.unitCost,
      0
    )
    if (input.discount > net) {
      fieldErrors.discount = 'Discount cannot exceed the receipt net amount'
      summary.push('Discount cannot exceed the receipt net amount')
    }
  }

  return { valid: summary.length === 0, fieldErrors, summary }
}

/** Computes returnable quantities per receipt line (received − already returned). */
export const computeReturnableLines = (
  receipt: PurchaseReceipt,
  returnedQtyByItem: Map<string, number>
): ReturnableLine[] =>
  receipt.items.map((item) => {
    const returnedQty = returnedQtyByItem.get(item.id) ?? 0
    return {
      item,
      returnedQty,
      returnableQty: Math.max(0, Math.round((item.receivedQty - returnedQty) * 1000) / 1000),
    }
  })

export const validateReturn = (
  lines: { receiptItemId: string; quantity: number }[],
  returnable: ReturnableLine[],
  reason: string
): ReceiptValidation => {
  const fieldErrors: Record<string, string> = {}
  const summary: string[] = []

  if (reason.trim() === '') {
    fieldErrors.reason = 'Enter a return reason'
    summary.push('Enter a return reason')
  }

  const selected = lines.filter((line) => line.quantity > 0)
  if (selected.length === 0) {
    fieldErrors.lines = 'Enter a return quantity for at least one product'
    summary.push('Enter a return quantity for at least one product')
  }

  const byId = new Map(returnable.map((entry) => [entry.item.id, entry]))
  selected.forEach((line) => {
    const entry = byId.get(line.receiptItemId)
    if (!entry) return
    if (line.quantity < 0) {
      fieldErrors.lines = 'Return quantities cannot be negative'
      summary.push('Return quantities cannot be negative')
      return
    }
    if (line.quantity > entry.returnableQty) {
      fieldErrors[`line.${line.receiptItemId}`] =
        `${entry.item.productName}: return quantity exceeds the returnable ${entry.returnableQty} ${entry.item.unit}`
      summary.push(
        `${entry.item.productName}: return quantity exceeds the returnable ${entry.returnableQty} ${entry.item.unit}`
      )
    }
  })

  return { valid: summary.length === 0, fieldErrors, summary }
}
