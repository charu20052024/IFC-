/* ==========================================================================
   Growth Enzyme WeighPOS — Purchase Service (Domain / In-Memory Slice)
   Coordinates purchase types, calculations, and draft/confirm validation.
   No UI, no browser storage, no SQLite/WebView2 persistence in this slice.
   ========================================================================== */

import { MOCK_SUPPLIERS } from '../data/suppliers'
import type {
  PurchaseReceipt,
  ReceiptDraftInput,
  ReceiptFilter,
  ReceiptItem,
  ReceiptValidation,
  Supplier,
} from '../types'
import { computeReceiptTotals, validateReceipt } from './calculations'

export interface PurchaseProductInfo {
  id: string
  nameEn: string
  sku: string
  unit: string
  expiryTracking: boolean
}

export interface PurchaseServiceOptions {
  suppliers?: readonly Supplier[]
  products?: readonly PurchaseProductInfo[]
  now?: () => string
}

export type PurchaseServiceErrorCode =
  | 'VALIDATION_FAILED'
  | 'NOT_FOUND'
  | 'INVALID_STATUS'

export type PurchaseMutationResult =
  | {
      ok: true
      receipt: PurchaseReceipt
      validation: ReceiptValidation
    }
  | {
      ok: false
      error: PurchaseServiceErrorCode
      validation: ReceiptValidation
    }

export interface PurchaseService {
  getSuppliers: () => Supplier[]
  listReceipts: (filter?: Partial<ReceiptFilter>) => PurchaseReceipt[]
  getReceipt: (id: string) => PurchaseReceipt | null
  validateDraft: (input: ReceiptDraftInput) => ReceiptValidation
  validateForConfirmation: (target: string | ReceiptDraftInput) => ReceiptValidation
  createDraft: (input: ReceiptDraftInput) => PurchaseMutationResult
  updateDraft: (id: string, input: ReceiptDraftInput) => PurchaseMutationResult
  confirmReceipt: (id: string) => PurchaseMutationResult
  cancelDraft: (id: string) => PurchaseMutationResult
}

const cloneReceipt = (receipt: PurchaseReceipt): PurchaseReceipt => ({
  ...receipt,
  items: receipt.items.map((item) => ({ ...item })),
})

const sumQuantities = (values: number[]): number =>
  Math.round(values.reduce((sum, v) => sum + (Number.isFinite(v) ? v : 0), 0) * 1000) / 1000

const toDraftInput = (receipt: PurchaseReceipt): ReceiptDraftInput => ({
  supplierId: receipt.supplierId,
  supplierInvoiceNo: receipt.supplierInvoiceNo,
  invoiceDate: receipt.invoiceDate,
  receivedDate: receipt.receivedDate,
  purchaseOrderRef: receipt.purchaseOrderRef,
  notes: receipt.notes,
  taxMode: receipt.taxMode,
  discount: receipt.discount,
  items: receipt.items.map((item) => ({
    productId: item.productId,
    orderedQty: item.orderedQty,
    receivedQty: item.receivedQty,
    unitCost: item.unitCost,
    taxRate: item.taxRate,
    batchNumber: item.batchNumber,
    expiryDate: item.expiryDate,
  })),
})

const validationFailure = (
  field: string,
  message: string
): ReceiptValidation => ({
  valid: false,
  fieldErrors: { [field]: message },
  summary: [message],
})

const mergeErrors = (
  base: ReceiptValidation,
  extraFieldErrors: Record<string, string>
): ReceiptValidation => {
  const entries = Object.entries(extraFieldErrors)
  if (entries.length === 0) return base
  const fieldErrors = { ...base.fieldErrors }
  const summary = [...base.summary]
  for (const [key, msg] of entries) {
    if (!fieldErrors[key]) {
      fieldErrors[key] = msg
      summary.push(msg)
    }
  }
  return {
    valid: summary.length === 0,
    fieldErrors,
    summary,
  }
}

export function createPurchaseService(
  options: PurchaseServiceOptions = {}
): PurchaseService {
  const suppliers = [...(options.suppliers ?? MOCK_SUPPLIERS)]
  const suppliersById = new Map(suppliers.map((s) => [s.id, s]))
  const productsById = new Map(
    (options.products ?? []).map((p) => [p.id, p])
  )
  const now = options.now ?? (() => new Date().toISOString())

  const receipts = new Map<string, PurchaseReceipt>()
  let receiptSeq = 0

  const validateWithContext = (
    input: ReceiptDraftInput,
    mode: 'draft' | 'confirm'
  ): ReceiptValidation => {
    const base = validateReceipt(input, { mode, productsById })
    const extra: Record<string, string> = {}

    if (input.supplierId && !suppliersById.has(input.supplierId)) {
      extra.supplierId = 'Selected supplier does not exist'
    }

    input.items.forEach((line, index) => {
      const pid = typeof line.productId === 'string' ? line.productId.trim() : ''
      if (pid && !productsById.has(pid)) {
        extra[`items.${index}.productId`] = `Line ${index + 1}: selected product does not exist`
      }
    })

    return mergeErrors(base, extra)
  }

  const buildReceiptRecord = (
    id: string,
    receiptNumber: string,
    input: ReceiptDraftInput,
    createdAt: string,
    updatedAt: string
  ): PurchaseReceipt => {
    const supplier = suppliersById.get(input.supplierId)!
    const computed = computeReceiptTotals(input.items, input.discount, input.taxMode)

    const items: ReceiptItem[] = input.items.map((line, index) => {
      const product = productsById.get(line.productId.trim())!
      return {
        id: `${id}-line-${index + 1}`,
        productId: product.id,
        productName: product.nameEn,
        sku: product.sku,
        unit: product.unit,
        orderedQty: line.orderedQty,
        receivedQty: line.receivedQty,
        unitCost: line.unitCost,
        taxRate: line.taxRate,
        batchNumber: line.batchNumber.trim(),
        expiryDate: line.expiryDate.trim(),
        lineTotal: computed.lines[index].lineTotal,
        taxAmount: computed.lines[index].taxAmount,
      }
    })

    return {
      id,
      receiptNumber,
      supplierId: supplier.id,
      supplierName: supplier.name,
      supplierInvoiceNo: input.supplierInvoiceNo.trim(),
      invoiceDate: input.invoiceDate,
      receivedDate: input.receivedDate,
      purchaseOrderRef: input.purchaseOrderRef.trim(),
      notes: input.notes.trim(),
      taxMode: input.taxMode,
      discount: computed.totals.discount,
      status: 'draft',
      items,
      totalItems: items.length,
      totalOrderedQty: sumQuantities(items.map((i) => i.orderedQty)),
      totalReceivedQty: sumQuantities(items.map((i) => i.receivedQty)),
      subtotal: computed.totals.subtotal,
      taxTotal: computed.totals.taxTotal,
      grandTotal: computed.totals.grandTotal,
      createdAt,
      updatedAt,
    }
  }

  return {
    getSuppliers: () => suppliers.map((s) => ({ ...s })),

    listReceipts: (filter = {}) => {
      const search = (filter.search ?? '').trim().toLowerCase()
      const status = filter.status ?? 'all'
      const supplierId = filter.supplierId ?? ''
      const dateFrom = filter.dateFrom ?? ''
      const dateTo = filter.dateTo ?? ''

      return Array.from(receipts.values())
        .filter((r) => {
          if (status !== 'all' && r.status !== status) return false
          if (supplierId && r.supplierId !== supplierId) return false
          if (dateFrom && r.receivedDate < dateFrom) return false
          if (dateTo && r.receivedDate > dateTo) return false
          if (search) {
            const hay = `${r.receiptNumber} ${r.supplierInvoiceNo} ${r.supplierName}`.toLowerCase()
            if (!hay.includes(search)) return false
          }
          return true
        })
        .map(cloneReceipt)
    },

    getReceipt: (id) => {
      const found = receipts.get(id)
      return found ? cloneReceipt(found) : null
    },

    validateDraft: (input) => validateWithContext(input, 'draft'),

    validateForConfirmation: (target) => {
      if (typeof target !== 'string') {
        return validateWithContext(target, 'confirm')
      }
      const existing = receipts.get(target)
      if (!existing) {
        return validationFailure('receiptId', 'Purchase receipt not found')
      }
      if (existing.status !== 'draft') {
        return validationFailure(
          'status',
          `Only draft receipts can be confirmed (current status: ${existing.status})`
        )
      }
      return validateWithContext(toDraftInput(existing), 'confirm')
    },

    createDraft: (input) => {
      const validation = validateWithContext(input, 'draft')
      if (!validation.valid) {
        return { ok: false, error: 'VALIDATION_FAILED', validation }
      }

      receiptSeq += 1
      const id = `grn-${receiptSeq}`
      const receiptNumber = `GRN-${String(receiptSeq).padStart(4, '0')}`
      const stamp = now()
      const receipt = buildReceiptRecord(id, receiptNumber, input, stamp, stamp)
      receipts.set(id, receipt)
      return { ok: true, receipt: cloneReceipt(receipt), validation }
    },

    updateDraft: (id, input) => {
      const existing = receipts.get(id)
      if (!existing) {
        return {
          ok: false,
          error: 'NOT_FOUND',
          validation: validationFailure('receiptId', 'Purchase receipt not found'),
        }
      }
      if (existing.status !== 'draft') {
        return {
          ok: false,
          error: 'INVALID_STATUS',
          validation: validationFailure(
            'status',
            `Cannot edit a ${existing.status} purchase receipt`
          ),
        }
      }

      const validation = validateWithContext(input, 'draft')
      if (!validation.valid) {
        return { ok: false, error: 'VALIDATION_FAILED', validation }
      }

      const updated = buildReceiptRecord(
        existing.id,
        existing.receiptNumber,
        input,
        existing.createdAt,
        now()
      )
      receipts.set(id, updated)
      return { ok: true, receipt: cloneReceipt(updated), validation }
    },

    confirmReceipt: (id) => {
      const existing = receipts.get(id)
      if (!existing) {
        return {
          ok: false,
          error: 'NOT_FOUND',
          validation: validationFailure('receiptId', 'Purchase receipt not found'),
        }
      }
      if (existing.status !== 'draft') {
        return {
          ok: false,
          error: 'INVALID_STATUS',
          validation: validationFailure(
            'status',
            `Only draft receipts can be confirmed (current status: ${existing.status})`
          ),
        }
      }

      const draftInput = toDraftInput(existing)
      const validation = validateWithContext(draftInput, 'confirm')
      if (!validation.valid) {
        return { ok: false, error: 'VALIDATION_FAILED', validation }
      }

      const stamp = now()
      const recomputed = buildReceiptRecord(
        existing.id,
        existing.receiptNumber,
        draftInput,
        existing.createdAt,
        stamp
      )
      const confirmed: PurchaseReceipt = {
        ...recomputed,
        status: 'received',
        confirmedAt: stamp,
      }
      receipts.set(id, confirmed)
      return { ok: true, receipt: cloneReceipt(confirmed), validation }
    },

    cancelDraft: (id) => {
      const existing = receipts.get(id)
      if (!existing) {
        return {
          ok: false,
          error: 'NOT_FOUND',
          validation: validationFailure('receiptId', 'Purchase receipt not found'),
        }
      }
      if (existing.status !== 'draft') {
        return {
          ok: false,
          error: 'INVALID_STATUS',
          validation: validationFailure(
            'status',
            `Only draft receipts can be cancelled (current status: ${existing.status})`
          ),
        }
      }

      const stamp = now()
      const cancelled: PurchaseReceipt = {
        ...cloneReceipt(existing),
        status: 'cancelled',
        cancelledAt: stamp,
        updatedAt: stamp,
      }
      receipts.set(id, cancelled)
      return {
        ok: true,
        receipt: cloneReceipt(cancelled),
        validation: { valid: true, fieldErrors: {}, summary: [] },
      }
    },
  }
}
