import { describe, expect, it } from 'vitest'
import {
  computeReceiptTotals,
  computeReceiptTotalsPaise,
  computeReturnableLines,
  formatQtyDiff,
  paiseToRupees,
  quantityDiff,
  quantityStatus,
  round2,
  rupeesToPaise,
  validateReceipt,
  validateReturn,
} from './calculations'
import type { PurchaseReceipt, ReceiptDraftInput } from '../types'

const makeDraft = (overrides: Partial<ReceiptDraftInput> = {}): ReceiptDraftInput => ({
  supplierId: 's001',
  supplierInvoiceNo: 'INV-2026-001',
  invoiceDate: '2026-12-08',
  receivedDate: '2026-12-08',
  purchaseOrderRef: 'PO-101',
  notes: '',
  taxMode: 'exclusive',
  discount: 0,
  items: [
    {
      productId: 'p001',
      orderedQty: 10,
      receivedQty: 10,
      unitCost: 50,
      taxRate: 5,
      batchNumber: 'B-01',
      expiryDate: '2027-06-30',
    },
  ],
  ...overrides,
})

const makeReceipt = (overrides: Partial<PurchaseReceipt> = {}): PurchaseReceipt => ({
  id: 'rcpt-1',
  receiptNumber: 'GRN-0001',
  supplierId: 's001',
  supplierName: 'Green Valley Farms',
  supplierInvoiceNo: 'INV-2026-001',
  invoiceDate: '2026-12-08',
  receivedDate: '2026-12-08',
  purchaseOrderRef: '',
  notes: '',
  taxMode: 'exclusive',
  discount: 0,
  status: 'received',
  items: [
    {
      id: 'item-1',
      productId: 'p001',
      productName: 'Tomato',
      sku: 'VEG001',
      unit: 'kg',
      orderedQty: 10,
      receivedQty: 10,
      unitCost: 50,
      taxRate: 5,
      batchNumber: 'B-01',
      expiryDate: '2027-06-30',
      lineTotal: 525,
      taxAmount: 25,
    },
  ],
  totalItems: 1,
  totalOrderedQty: 10,
  totalReceivedQty: 10,
  subtotal: 500,
  taxTotal: 25,
  grandTotal: 525,
  createdAt: '2026-12-08T10:00:00Z',
  updatedAt: '2026-12-08T10:00:00Z',
  ...overrides,
})

describe('integer paise conversion and midpoint rounding', () => {
  it('avoids binary floating-point rounding bugs like 1.005 and 0.1 + 0.2', () => {
    expect(rupeesToPaise(1.005)).toBe(101)
    expect(round2(1.005)).toBe(1.01)
    expect(rupeesToPaise(0.1 + 0.2)).toBe(30)
    expect(round2(0.1 + 0.2)).toBe(0.3)
    expect(rupeesToPaise(19.995)).toBe(2000)
    expect(paiseToRupees(101)).toBe(1.01)
  })
})

describe('computeReceiptTotals & reconciliation', () => {
  it('computes exclusive tax and reconciles grandTotal with line totals', () => {
    const res = computeReceiptTotals(
      [
        { receivedQty: 1.25, unitCost: 60, taxRate: 5 },
        { receivedQty: 2, unitCost: 45.5, taxRate: 12 },
      ],
      0,
      'exclusive'
    )

    expect(res.totals).toEqual({
      subtotal: 166,
      discount: 0,
      taxable: 166,
      taxTotal: 14.67,
      grandTotal: 180.67,
    })
    expect(res.lines).toEqual([
      { lineTotal: 78.75, taxAmount: 3.75 },
      { lineTotal: 101.92, taxAmount: 10.92 },
    ])
    const sumLines = res.lines.reduce((s, l) => s + rupeesToPaise(l.lineTotal), 0)
    expect(sumLines).toBe(rupeesToPaise(res.totals.grandTotal))
  })

  it('extracts inclusive tax and keeps grandTotal equal to discounted base', () => {
    const res = computeReceiptTotals(
      [
        { receivedQty: 1, unitCost: 105, taxRate: 5 },
        { receivedQty: 2, unitCost: 56, taxRate: 12 },
      ],
      0,
      'inclusive'
    )

    expect(res.totals).toEqual({
      subtotal: 217,
      discount: 0,
      taxable: 217,
      taxTotal: 17,
      grandTotal: 217,
    })
    expect(res.lines).toEqual([
      { lineTotal: 105, taxAmount: 5 },
      { lineTotal: 112, taxAmount: 12 },
    ])
  })

  it('allocates indivisible discounts cleanly without losing a paisa', () => {
    const res = computeReceiptTotalsPaise(
      [
        { receivedQty: 1, unitCost: 10, taxRate: 5 },
        { receivedQty: 1, unitCost: 10, taxRate: 5 },
        { receivedQty: 1, unitCost: 10, taxRate: 5 },
      ],
      1,
      'exclusive'
    )

    expect(res.totals.subtotalPaise).toBe(3000)
    expect(res.totals.discountPaise).toBe(100)
    expect(res.totals.taxablePaise).toBe(2900)

    const sumDiscount = res.lines.reduce((s, l) => s + l.discountPaise, 0)
    const sumBase = res.lines.reduce((s, l) => s + l.basePaise, 0)
    const sumLineTotals = res.lines.reduce((s, l) => s + l.lineTotalPaise, 0)

    expect(sumDiscount).toBe(100)
    expect(sumBase).toBe(2900)
    expect(sumLineTotals).toBe(res.totals.grandTotalPaise)
    expect(res.totals.grandTotalPaise).toBe(res.totals.taxablePaise + res.totals.taxTotalPaise)
  })

  it('reconciles multi-line rounding edge cases in both inclusive and exclusive modes', () => {
    const items = [
      { receivedQty: 0.333, unitCost: 10.01, taxRate: 18 },
      { receivedQty: 0.333, unitCost: 10.01, taxRate: 18 },
      { receivedQty: 0.333, unitCost: 10.01, taxRate: 18 },
      { receivedQty: 1.111, unitCost: 33.33, taxRate: 5 },
      { receivedQty: 2.222, unitCost: 12.34, taxRate: 12 },
    ]

    for (const mode of ['exclusive', 'inclusive'] as const) {
      const { totals, lines } = computeReceiptTotalsPaise(items, 3.17, mode)
      const sumLineTotals = lines.reduce((s, l) => s + l.lineTotalPaise, 0)
      const sumTax = lines.reduce((s, l) => s + l.taxPaise, 0)

      expect(sumLineTotals).toBe(totals.grandTotalPaise)
      expect(sumTax).toBe(totals.taxTotalPaise)
      if (mode === 'exclusive') {
        expect(totals.grandTotalPaise).toBe(totals.taxablePaise + totals.taxTotalPaise)
      } else {
        expect(totals.grandTotalPaise).toBe(totals.taxablePaise)
      }
    }
  })

  it('clamps discount to subtotal when discount exceeds subtotal', () => {
    const res = computeReceiptTotals(
      [{ receivedQty: 2, unitCost: 25, taxRate: 18 }],
      999,
      'exclusive'
    )
    expect(res.totals).toEqual({
      subtotal: 50,
      discount: 50,
      taxable: 0,
      taxTotal: 0,
      grandTotal: 0,
    })
  })
})

describe('quantityStatus and quantityDiff', () => {
  it('classifies none, exact, short, and excess quantities accurately', () => {
    expect(quantityStatus(0, 5)).toBe('none')
    expect(quantityStatus(-1, 5)).toBe('none')
    expect(quantityStatus(10, 10)).toBe('exact')
    expect(quantityStatus(10, 9.5)).toBe('short')
    expect(quantityStatus(10, 10.25)).toBe('excess')

    expect(quantityDiff(1.0, 1.255)).toBe(0.255)
    expect(quantityDiff(1.3, 1.2)).toBe(-0.1)
    expect(formatQtyDiff(0)).toBe('0')
    expect(formatQtyDiff(0.255)).toBe('+0.255')
    expect(formatQtyDiff(-0.1)).toBe('-0.1')
  })
})

describe('validateReceipt (draft vs. confirm & productId)', () => {
  const knownProducts = new Map([
    ['p001', { expiryTracking: false }],
    ['p-exp', { expiryTracking: true }],
  ])

  it('allows draft without supplier invoice number or positive receivedQty', () => {
    const result = validateReceipt(
      makeDraft({
        supplierInvoiceNo: '',
        items: [
          {
            productId: 'p001',
            orderedQty: 5,
            receivedQty: 0,
            unitCost: 40,
            taxRate: 5,
            batchNumber: '',
            expiryDate: '',
          },
        ],
      }),
      { mode: 'draft', productsById: knownProducts }
    )
    expect(result.valid).toBe(true)
  })

  it('requires supplier invoice, positive receivedQty, expiry for tracked products, and valid discount on confirm', () => {
    const result = validateReceipt(
      makeDraft({
        supplierInvoiceNo: '   ',
        discount: 200,
        items: [
          {
            productId: 'p-exp',
            orderedQty: 5,
            receivedQty: 0,
            unitCost: 20,
            taxRate: 5,
            batchNumber: 'B1',
            expiryDate: '',
          },
        ],
      }),
      { mode: 'confirm', productsById: knownProducts }
    )
    expect(result.valid).toBe(false)
    expect(result.fieldErrors.supplierInvoiceNo).toBeDefined()
    expect(result.fieldErrors['items.0.receivedQty']).toBeDefined()
    expect(result.fieldErrors['items.0.expiryDate']).toBeDefined()
    expect(result.fieldErrors.discount).toBeDefined()
  })

  it('rejects missing, blank, or unknown productId on receipt lines', () => {
    const missing = validateReceipt(
      makeDraft({
        items: [
          {
            productId: '   ',
            orderedQty: 1,
            receivedQty: 1,
            unitCost: 10,
            taxRate: 0,
            batchNumber: '',
            expiryDate: '',
          },
        ],
      }),
      { mode: 'draft', productsById: new Map() }
    )
    expect(missing.valid).toBe(false)
    expect(missing.fieldErrors['items.0.productId']).toMatch(/select a product/i)

    const unknown = validateReceipt(
      makeDraft({
        items: [
          {
            productId: 'missing-id',
            orderedQty: 1,
            receivedQty: 1,
            unitCost: 10,
            taxRate: 0,
            batchNumber: '',
            expiryDate: '',
          },
        ],
      }),
      { mode: 'confirm', productsById: knownProducts }
    )
    expect(unknown.valid).toBe(false)
    expect(unknown.fieldErrors['items.0.productId']).toMatch(/does not exist/i)
  })
})

describe('computeReturnableLines & validateReturn', () => {
  it('computes exact remaining returnable quantity without float drift', () => {
    const receipt = makeReceipt({
      items: [
        {
          ...makeReceipt().items[0],
          id: 'item-1',
          receivedQty: 1.3,
        },
      ],
    })
    const returnables = computeReturnableLines(receipt, new Map([['item-1', 0.05]]))
    expect(returnables[0].returnableQty).toBe(1.25)
  })

  it('catches negative return quantities (previously unreachable)', () => {
    const receipt = makeReceipt()
    const returnables = computeReturnableLines(receipt, new Map())

    const onlyNeg = validateReturn(
      [{ receiptItemId: 'item-1', quantity: -2 }],
      returnables,
      'Damaged'
    )
    expect(onlyNeg.valid).toBe(false)
    expect(onlyNeg.fieldErrors.lines).toBe('Return quantities cannot be negative')

    const mixedNeg = validateReturn(
      [
        { receiptItemId: 'item-1', quantity: 1 },
        { receiptItemId: 'item-2', quantity: -0.5 },
      ],
      returnables,
      'Damaged'
    )
    expect(mixedNeg.valid).toBe(false)
    expect(mixedNeg.fieldErrors.lines).toBe('Return quantities cannot be negative')
  })

  it('enforces returnable quantity limits and reason', () => {
    const receipt = makeReceipt({
      items: [{ ...makeReceipt().items[0], receivedQty: 0.3 }],
    })
    const returnables = computeReturnableLines(receipt, new Map())

    const over = validateReturn(
      [{ receiptItemId: 'item-1', quantity: 0.301 }],
      returnables,
      ''
    )
    expect(over.valid).toBe(false)
    expect(over.fieldErrors.reason).toBe('Enter a return reason')
    expect(over.fieldErrors['line.item-1']).toMatch(/exceeds the returnable 0.3 kg/)

    const exact = validateReturn(
      [{ receiptItemId: 'item-1', quantity: 0.1 + 0.2 }],
      returnables,
      'Quality issue'
    )
    expect(exact.valid).toBe(true)
  })
})
