import { describe, expect, it } from 'vitest'
import type { ReceiptDraftInput } from '../types'
import {
  createPurchaseService,
  type PurchaseProductInfo,
} from './purchaseService'

const PRODUCTS: PurchaseProductInfo[] = [
  {
    id: 'p001',
    nameEn: 'Tomato',
    sku: 'VEG001',
    unit: 'kg',
    expiryTracking: false,
  },
  {
    id: 'p002',
    nameEn: 'Fresh Milk',
    sku: 'DAI001',
    unit: 'litre',
    expiryTracking: true,
  },
]

const createClock = () => {
  let tick = 0
  return () => {
    tick += 1
    return `2026-12-08T10:00:${String(tick).padStart(2, '0')}Z`
  }
}

const makeDraftInput = (
  overrides: Partial<ReceiptDraftInput> = {}
): ReceiptDraftInput => ({
  supplierId: 's001',
  supplierInvoiceNo: '',
  invoiceDate: '2026-12-08',
  receivedDate: '2026-12-08',
  purchaseOrderRef: 'PO-01',
  notes: 'Morning delivery',
  taxMode: 'exclusive',
  discount: 0,
  items: [
    {
      productId: 'p001',
      orderedQty: 10,
      receivedQty: 9.5,
      unitCost: 40,
      taxRate: 5,
      batchNumber: 'B-1',
      expiryDate: '',
    },
  ],
  ...overrides,
})

describe('purchaseService', () => {
  it('creates a receipt draft using calculation helpers and catalog metadata', () => {
    const service = createPurchaseService({
      products: PRODUCTS,
      now: createClock(),
    })

    const res = service.createDraft(makeDraftInput())
    expect(res.ok).toBe(true)
    if (!res.ok) return

    expect(res.receipt.id).toBe('grn-1')
    expect(res.receipt.receiptNumber).toBe('GRN-0001')
    expect(res.receipt.status).toBe('draft')
    expect(res.receipt.supplierName).toBe('Green Valley Farms')
    expect(res.receipt.totalItems).toBe(1)
    expect(res.receipt.totalOrderedQty).toBe(10)
    expect(res.receipt.totalReceivedQty).toBe(9.5)
    expect(res.receipt.subtotal).toBe(380)
    expect(res.receipt.taxTotal).toBe(19)
    expect(res.receipt.grandTotal).toBe(399)
    expect(res.receipt.items[0]).toMatchObject({
      productId: 'p001',
      productName: 'Tomato',
      sku: 'VEG001',
      unit: 'kg',
      lineTotal: 399,
      taxAmount: 19,
    })

    // Returned objects are defensive clones.
    res.receipt.grandTotal = 0
    expect(service.getReceipt('grn-1')?.grandTotal).toBe(399)
  })

  it('rejects invalid draft creation (unknown supplier, unknown product, empty items)', () => {
    const service = createPurchaseService({ products: PRODUCTS })

    const badSupplier = service.createDraft(
      makeDraftInput({ supplierId: 's999' })
    )
    expect(badSupplier.ok).toBe(false)
    if (!badSupplier.ok) {
      expect(badSupplier.error).toBe('VALIDATION_FAILED')
      expect(badSupplier.validation.fieldErrors.supplierId).toBeDefined()
    }

    const badProduct = service.createDraft(
      makeDraftInput({
        items: [
          {
            productId: 'missing-prod',
            orderedQty: 1,
            receivedQty: 1,
            unitCost: 10,
            taxRate: 0,
            batchNumber: '',
            expiryDate: '',
          },
        ],
      })
    )
    expect(badProduct.ok).toBe(false)
    if (!badProduct.ok) {
      expect(badProduct.validation.fieldErrors['items.0.productId']).toBeDefined()
    }

    const emptyItems = service.createDraft(makeDraftInput({ items: [] }))
    expect(emptyItems.ok).toBe(false)
    expect(service.listReceipts()).toHaveLength(0)
  })

  it('keeps draft validation distinct from confirmation validation', () => {
    const service = createPurchaseService({
      products: PRODUCTS,
      now: createClock(),
    })

    // Draft succeeds without invoice number, with receivedQty = 0, and without expiry on tracked item.
    const draftInput = makeDraftInput({
      supplierInvoiceNo: '',
      items: [
        {
          productId: 'p002',
          orderedQty: 5,
          receivedQty: 0,
          unitCost: 50,
          taxRate: 0,
          batchNumber: 'M1',
          expiryDate: '',
        },
      ],
    })
    expect(service.validateDraft(draftInput).valid).toBe(true)

    const created = service.createDraft(draftInput)
    expect(created.ok).toBe(true)
    if (!created.ok) return

    // Confirmation validation fails for the same draft.
    const confirmCheck = service.validateForConfirmation(created.receipt.id)
    expect(confirmCheck.valid).toBe(false)
    expect(confirmCheck.fieldErrors.supplierInvoiceNo).toBeDefined()
    expect(confirmCheck.fieldErrors['items.0.receivedQty']).toBeDefined()
    expect(confirmCheck.fieldErrors['items.0.expiryDate']).toBeDefined()

    // confirmReceipt refuses and leaves the receipt in draft status.
    const failedConfirm = service.confirmReceipt(created.receipt.id)
    expect(failedConfirm.ok).toBe(false)
    if (!failedConfirm.ok) {
      expect(failedConfirm.error).toBe('VALIDATION_FAILED')
    }
    const stillDraft = service.getReceipt(created.receipt.id)
    expect(stillDraft?.status).toBe('draft')
    expect(stillDraft?.confirmedAt).toBeUndefined()
  })

  it('updates a draft cleanly and preserves stored state on invalid update', () => {
    const service = createPurchaseService({
      products: PRODUCTS,
      now: createClock(),
    })

    const created = service.createDraft(makeDraftInput())
    expect(created.ok).toBe(true)
    if (!created.ok) return

    const badUpdate = service.updateDraft(
      created.receipt.id,
      makeDraftInput({ supplierId: '' })
    )
    expect(badUpdate.ok).toBe(false)
    expect(service.getReceipt(created.receipt.id)?.supplierId).toBe('s001')

    const updated = service.updateDraft(
      created.receipt.id,
      makeDraftInput({
        supplierInvoiceNo: 'INV-900',
        taxMode: 'inclusive',
        discount: 20,
        items: [
          {
            productId: 'p002',
            orderedQty: 4,
            receivedQty: 4,
            unitCost: 55,
            taxRate: 10,
            batchNumber: 'M-02',
            expiryDate: '2026-12-20',
          },
        ],
      })
    )
    expect(updated.ok).toBe(true)
    if (!updated.ok) return

    expect(updated.receipt.receiptNumber).toBe('GRN-0001')
    expect(updated.receipt.createdAt).toBe(created.receipt.createdAt)
    expect(updated.receipt.updatedAt).not.toBe(created.receipt.createdAt)
    expect(updated.receipt.subtotal).toBe(220)
    expect(updated.receipt.discount).toBe(20)
    expect(updated.receipt.grandTotal).toBe(200)
    expect(updated.receipt.items[0].productName).toBe('Fresh Milk')
  })

  it('confirms a valid draft into received status and prevents later edits or re-confirmation', () => {
    const service = createPurchaseService({
      products: PRODUCTS,
      now: createClock(),
    })

    const created = service.createDraft(
      makeDraftInput({
        supplierInvoiceNo: 'INV-42',
        items: [
          {
            productId: 'p002',
            orderedQty: 5,
            receivedQty: 5,
            unitCost: 60,
            taxRate: 5,
            batchNumber: 'B-99',
            expiryDate: '2026-12-15',
          },
        ],
      })
    )
    expect(created.ok).toBe(true)
    if (!created.ok) return

    expect(service.validateForConfirmation(created.receipt.id).valid).toBe(true)

    const confirmed = service.confirmReceipt(created.receipt.id)
    expect(confirmed.ok).toBe(true)
    if (!confirmed.ok) return

    expect(confirmed.receipt.status).toBe('received')
    expect(confirmed.receipt.confirmedAt).toBeTruthy()
    expect(confirmed.receipt.grandTotal).toBe(315)

    // Confirmed receipts cannot be edited, re-confirmed, or cancelled.
    const editAfterConfirm = service.updateDraft(
      created.receipt.id,
      makeDraftInput({ supplierInvoiceNo: 'INV-43' })
    )
    expect(editAfterConfirm.ok).toBe(false)
    if (!editAfterConfirm.ok) {
      expect(editAfterConfirm.error).toBe('INVALID_STATUS')
    }

    const reconfirm = service.confirmReceipt(created.receipt.id)
    expect(reconfirm.ok).toBe(false)
    if (!reconfirm.ok) {
      expect(reconfirm.error).toBe('INVALID_STATUS')
    }

    const cancelConfirmed = service.cancelDraft(created.receipt.id)
    expect(cancelConfirmed.ok).toBe(false)
    if (!cancelConfirmed.ok) {
      expect(cancelConfirmed.error).toBe('INVALID_STATUS')
    }
  })

  it('supports cancelling drafts, filtering receipts, and handling missing IDs', () => {
    const service = createPurchaseService({
      products: PRODUCTS,
      now: createClock(),
    })

    const r1 = service.createDraft(
      makeDraftInput({ supplierId: 's001', supplierInvoiceNo: 'INV-A' })
    )
    const r2 = service.createDraft(
      makeDraftInput({
        supplierId: 's002',
        supplierInvoiceNo: 'INV-B',
        receivedDate: '2026-12-09',
      })
    )
    expect(r1.ok && r2.ok).toBe(true)
    if (!r1.ok || !r2.ok) return

    const cancelled = service.cancelDraft(r1.receipt.id)
    expect(cancelled.ok).toBe(true)
    if (cancelled.ok) {
      expect(cancelled.receipt.status).toBe('cancelled')
      expect(cancelled.receipt.cancelledAt).toBeTruthy()
    }

    expect(service.listReceipts({ status: 'cancelled' })).toHaveLength(1)
    expect(service.listReceipts({ supplierId: 's002' })).toHaveLength(1)
    expect(service.listReceipts({ search: 'hillside' })).toHaveLength(1)
    expect(service.listReceipts({ dateFrom: '2026-12-09' })).toHaveLength(1)
    expect(service.getSuppliers().length).toBeGreaterThanOrEqual(6)

    const missingUpdate = service.updateDraft('missing', makeDraftInput())
    expect(missingUpdate.ok).toBe(false)
    if (!missingUpdate.ok) expect(missingUpdate.error).toBe('NOT_FOUND')

    const missingConfirm = service.confirmReceipt('missing')
    expect(missingConfirm.ok).toBe(false)
    if (!missingConfirm.ok) expect(missingConfirm.error).toBe('NOT_FOUND')
  })
})
