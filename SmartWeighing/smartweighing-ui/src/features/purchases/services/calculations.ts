/* ==========================================================================
   Growth Enzyme WeighPOS — Purchase Calculations
   Pure business logic: totals, tax, quantity comparison and validation.
   All money calculations use exact integer paise (BigInt) and midpoint-
   away-from-zero rounding — never binary floating-point for financial totals.
   ========================================================================== */

import type {
  PurchaseReceipt,
  ReceiptDraftInput,
  ReceiptValidation,
  ReturnableLine,
  TaxMode,
  QuantityStatus,
} from '../types'

const PAISE_PER_RUPEE = 100n
const QTY_SCALE_DECIMALS = 6
const QTY_SCALE = 1_000_000n
const RATE_SCALE_DECIMALS = 4
const RATE_SCALE = 1_000_000n // 100% * 10^4

/** Divides `numerator / denominator` (`denominator > 0n`) rounding midpoint away from zero. */
const roundDivHalfAwayFromZero = (numerator: bigint, denominator: bigint): bigint => {
  if (denominator <= 0n) return 0n
  const neg = numerator < 0n
  const absNum = neg ? -numerator : numerator
  const quot = absNum / denominator
  const rem = absNum % denominator
  const rounded = rem * 2n >= denominator ? quot + 1n : quot
  return neg ? -rounded : rounded
}

/**
 * Parses a finite JS number into an integer scaled by `10^decimals`,
 * rounding midpoint away from zero from decimal digits rather than binary float.
 */
const toScaledBigInt = (value: number, decimals: number): bigint => {
  if (!Number.isFinite(value) || value === 0) return 0n
  const str = value.toString().trim()
  const match = /^([+-]?)(\d+)(?:\.(\d+))?(?:[eE]([+-]?\d+))?$/.exec(str)
  if (!match) return 0n

  const sign = match[1] === '-' ? -1n : 1n
  const intPart = match[2]
  const fracPart = match[3] ?? ''
  const exp = match[4] ? Number.parseInt(match[4], 10) : 0

  const rawDigits = `${intPart}${fracPart}`
  // Shift decimal point so target unit has `decimals` fractional places.
  const shift = exp - fracPart.length + decimals

  if (shift >= 0) {
    const scaled = BigInt(rawDigits) * 10n ** BigInt(shift)
    return sign * scaled
  }

  const divisor = 10n ** BigInt(-shift)
  const scaled = roundDivHalfAwayFromZero(BigInt(rawDigits), divisor)
  return sign * scaled
}

/** Converts a rupee amount into integer paise (midpoint away from zero). */
export const rupeesToPaise = (rupees: number): number =>
  Number(toScaledBigInt(rupees, 2))

/** Converts integer paise into a rupee amount with 2-decimal precision. */
export const paiseToRupees = (paise: number): number => {
  if (!Number.isFinite(paise)) return 0
  return Math.trunc(paise) / 100
}

export const round2 = (value: number): number =>
  Number(toScaledBigInt(value, 2)) / Number(PAISE_PER_RUPEE)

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

export interface LineTotalsPaise {
  grossPaise: number
  discountPaise: number
  basePaise: number
  taxPaise: number
  lineTotalPaise: number
}

export interface ReceiptTotalsPaise {
  subtotalPaise: number
  discountPaise: number
  taxablePaise: number
  taxTotalPaise: number
  grandTotalPaise: number
}

/**
 * Exact integer-paise calculation for per-line and receipt totals.
 * - Uses BigInt scaled integer arithmetic and midpoint-away-from-zero rounding.
 * - Allocates invoice discount across lines via largest-remainder (Hamilton)
 *   method so sum(lineDiscount) === discount and sum(lineBase) === taxable.
 * - Computes grandTotal as exact sum of line totals so lines and grand total
 *   always reconcile to the exact paisa.
 */
export const computeReceiptTotalsPaise = (
  items: { receivedQty: number; unitCost: number; taxRate: number }[],
  discount: number,
  taxMode: TaxMode
): { totals: ReceiptTotalsPaise; lines: LineTotalsPaise[] } => {
  const grossList = items.map((item) => {
    const qty = item.receivedQty > 0 ? toScaledBigInt(item.receivedQty, QTY_SCALE_DECIMALS) : 0n
    const cost = item.unitCost > 0 ? toScaledBigInt(item.unitCost, 2) : 0n
    return roundDivHalfAwayFromZero(qty * cost, QTY_SCALE)
  })

  const subtotalPaise = grossList.reduce((sum, g) => sum + g, 0n)
  const rawDiscount = discount > 0 ? toScaledBigInt(discount, 2) : 0n
  const discountPaise = rawDiscount > subtotalPaise ? subtotalPaise : rawDiscount
  const taxablePaise = subtotalPaise - discountPaise

  // Exact integer discount allocation across lines (largest remainder).
  const lineDiscounts: bigint[] = new Array<bigint>(items.length).fill(0n)
  if (subtotalPaise > 0n && discountPaise > 0n) {
    const remainders = grossList.map((gross, index) => {
      const exact = discountPaise * gross
      lineDiscounts[index] = exact / subtotalPaise
      return { index, rem: exact % subtotalPaise }
    })
    const allocated = lineDiscounts.reduce((sum, d) => sum + d, 0n)
    let leftover = discountPaise - allocated
    remainders.sort((a, b) => {
      if (a.rem !== b.rem) return a.rem > b.rem ? -1 : 1
      return a.index - b.index
    })
    for (let i = 0; i < remainders.length && leftover > 0n; i += 1) {
      lineDiscounts[remainders[i].index] += 1n
      leftover -= 1n
    }
  }

  let taxTotalPaise = 0n
  let grandTotalPaise = 0n

  const lines: LineTotalsPaise[] = items.map((item, index) => {
    const grossPaise = grossList[index]
    const lineDiscountPaise = lineDiscounts[index]
    const basePaise = grossPaise - lineDiscountPaise
    const rateScaled = item.taxRate > 0 ? toScaledBigInt(item.taxRate, RATE_SCALE_DECIMALS) : 0n

    const taxPaise =
      taxMode === 'inclusive'
        ? roundDivHalfAwayFromZero(basePaise * rateScaled, RATE_SCALE + rateScaled)
        : roundDivHalfAwayFromZero(basePaise * rateScaled, RATE_SCALE)

    const lineTotalPaise = taxMode === 'inclusive' ? basePaise : basePaise + taxPaise

    taxTotalPaise += taxPaise
    grandTotalPaise += lineTotalPaise

    return {
      grossPaise: Number(grossPaise),
      discountPaise: Number(lineDiscountPaise),
      basePaise: Number(basePaise),
      taxPaise: Number(taxPaise),
      lineTotalPaise: Number(lineTotalPaise),
    }
  })

  return {
    totals: {
      subtotalPaise: Number(subtotalPaise),
      discountPaise: Number(discountPaise),
      taxablePaise: Number(taxablePaise),
      taxTotalPaise: Number(taxTotalPaise),
      grandTotalPaise: Number(grandTotalPaise),
    },
    lines,
  }
}

/**
 * Computes per-line totals and receipt totals (in rupees, backed by exact
 * integer-paise arithmetic).
 * - exclusive: tax is added on top of the discounted base
 * - inclusive: tax is already inside the discounted base and extracted
 */
export const computeReceiptTotals = (
  items: { receivedQty: number; unitCost: number; taxRate: number }[],
  discount: number,
  taxMode: TaxMode
): { totals: ReceiptTotals; lines: LineTotals[] } => {
  const { totals, lines } = computeReceiptTotalsPaise(items, discount, taxMode)
  return {
    totals: {
      subtotal: paiseToRupees(totals.subtotalPaise),
      discount: paiseToRupees(totals.discountPaise),
      taxable: paiseToRupees(totals.taxablePaise),
      taxTotal: paiseToRupees(totals.taxTotalPaise),
      grandTotal: paiseToRupees(totals.grandTotalPaise),
    },
    lines: lines.map((line) => ({
      lineTotal: paiseToRupees(line.lineTotalPaise),
      taxAmount: paiseToRupees(line.taxPaise),
    })),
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

export const quantityDiff = (orderedQty: number, receivedQty: number): number => {
  const diff = toScaledBigInt(receivedQty, 3) - toScaledBigInt(orderedQty, 3)
  return Number(diff) / 1000
}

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

  if (!Number.isFinite(input.discount) || input.discount < 0) {
    fieldErrors.discount = 'Discount cannot be negative'
    summary.push('Discount cannot be negative')
  }

  input.items.forEach((line, index) => {
    const label = `Line ${index + 1}`
    const productId = typeof line.productId === 'string' ? line.productId.trim() : ''
    if (!productId) {
      fieldErrors[`items.${index}.productId`] = `${label}: select a product`
      summary.push(`${label}: select a product`)
    } else if (ctx.productsById.size > 0 && !ctx.productsById.has(productId)) {
      fieldErrors[`items.${index}.productId`] = `${label}: selected product does not exist`
      summary.push(`${label}: selected product does not exist`)
    }

    if (!Number.isFinite(line.orderedQty) || line.orderedQty < 0) {
      fieldErrors[`items.${index}.orderedQty`] = `${label}: ordered quantity cannot be negative`
      summary.push(`${label}: ordered quantity cannot be negative`)
    }
    if (!Number.isFinite(line.receivedQty) || line.receivedQty < 0) {
      fieldErrors[`items.${index}.receivedQty`] = `${label}: received quantity cannot be negative`
      summary.push(`${label}: received quantity cannot be negative`)
    }
    if (!Number.isFinite(line.unitCost) || line.unitCost < 0) {
      fieldErrors[`items.${index}.unitCost`] = `${label}: unit cost cannot be negative`
      summary.push(`${label}: unit cost cannot be negative`)
    }
    if (!Number.isFinite(line.taxRate) || line.taxRate < 0 || line.taxRate > 100) {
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
      if (!Number.isFinite(line.receivedQty) || line.receivedQty <= 0) {
        fieldErrors[`items.${index}.receivedQty`] = `${label}: received quantity must be greater than 0`
        summary.push(`${label}: received quantity must be greater than 0`)
      }
      const product = productId ? ctx.productsById.get(productId) : undefined
      if (product?.expiryTracking && !line.expiryDate) {
        fieldErrors[`items.${index}.expiryDate`] = `${label}: expiry date is required for this product`
        summary.push(`${label}: expiry date is required for this product`)
      }
    }
  })

  if (Number.isFinite(input.discount) && input.discount > 0 && ctx.mode === 'confirm') {
    const netPaise = input.items.reduce((sum, line) => {
      const qty = line.receivedQty > 0 ? toScaledBigInt(line.receivedQty, QTY_SCALE_DECIMALS) : 0n
      const cost = line.unitCost > 0 ? toScaledBigInt(line.unitCost, 2) : 0n
      return sum + roundDivHalfAwayFromZero(qty * cost, QTY_SCALE)
    }, 0n)
    if (toScaledBigInt(input.discount, 2) > netPaise) {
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
    const remaining = toScaledBigInt(item.receivedQty, 3) - toScaledBigInt(returnedQty, 3)
    return {
      item,
      returnedQty,
      returnableQty: remaining > 0n ? Number(remaining) / 1000 : 0,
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

  const hasInvalidOrNegative = lines.some(
    (line) => !Number.isFinite(line.quantity) || line.quantity < 0
  )
  if (hasInvalidOrNegative) {
    fieldErrors.lines = 'Return quantities cannot be negative'
    summary.push('Return quantities cannot be negative')
  }

  const selected = lines.filter((line) => Number.isFinite(line.quantity) && line.quantity > 0)
  if (selected.length === 0 && !hasInvalidOrNegative) {
    fieldErrors.lines = 'Enter a return quantity for at least one product'
    summary.push('Enter a return quantity for at least one product')
  }

  const byId = new Map(returnable.map((entry) => [entry.item.id, entry]))
  selected.forEach((line) => {
    const entry = byId.get(line.receiptItemId)
    if (!entry) return
    if (toScaledBigInt(line.quantity, 3) > toScaledBigInt(entry.returnableQty, 3)) {
      fieldErrors[`line.${line.receiptItemId}`] =
        `${entry.item.productName}: return quantity exceeds the returnable ${entry.returnableQty} ${entry.item.unit}`
      summary.push(
        `${entry.item.productName}: return quantity exceeds the returnable ${entry.returnableQty} ${entry.item.unit}`
      )
    }
  })

  return { valid: summary.length === 0, fieldErrors, summary }
}
