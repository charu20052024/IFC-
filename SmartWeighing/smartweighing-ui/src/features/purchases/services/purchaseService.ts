/* ==========================================================================
   Growth Enzyme WeighPOS — Purchase Service
   Coordinates purchase types, calculations, and validation.
   - Desktop (WebView2): persists suppliers & draft/cancelled receipts in SQLite.
   - Browser preview: in-memory session store only (not shared with desktop).
   ========================================================================== */

import { callDotnet } from '../../../webview'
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
  readonly supportsConfirmation: boolean
  getSuppliers: () => Promise<Supplier[]>
  listReceipts: (filter?: Partial<ReceiptFilter>) => Promise<PurchaseReceipt[]>
  getReceipt: (id: string) => Promise<PurchaseReceipt | null>
  validateDraft: (input: ReceiptDraftInput) => ReceiptValidation
  validateForConfirmation: (
    target: string | ReceiptDraftInput
  ) => Promise<ReceiptValidation>
  createDraft: (input: ReceiptDraftInput) => Promise<PurchaseMutationResult>
  updateDraft: (
    id: string,
    input: ReceiptDraftInput
  ) => Promise<PurchaseMutationResult>
  confirmReceipt: (id: string) => Promise<PurchaseMutationResult>
  cancelDraft: (id: string) => Promise<PurchaseMutationResult>
}

const SUPPLIER_SEED_FLAG_KEY = 'weighpos-suppliers-seeded-v1'

const cloneReceipt = (receipt: PurchaseReceipt): PurchaseReceipt => ({
  ...receipt,
  items: receipt.items.map((item) => ({ ...item })),
})

const sumQuantities = (values: number[]): number =>
  Math.round(values.reduce((sum, v) => sum + (Number.isFinite(v) ? v : 0), 0) * 1000) /
  1000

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

const mapBridgeError = (message: string): Extract<PurchaseMutationResult, { ok: false }> | null => {
  if (message === 'RECEIPT_NOT_FOUND') {
    return {
      ok: false,
      error: 'NOT_FOUND',
      validation: validationFailure('receiptId', 'Purchase receipt not found'),
    }
  }
  if (message.startsWith('INVALID_STATUS:')) {
    return {
      ok: false,
      error: 'INVALID_STATUS',
      validation: validationFailure('status', message.slice('INVALID_STATUS:'.length)),
    }
  }
  if (message === 'SUPPLIER_NOT_FOUND') {
    return {
      ok: false,
      error: 'VALIDATION_FAILED',
      validation: validationFailure('supplierId', 'Selected supplier does not exist'),
    }
  }
  if (message.startsWith('PRODUCT_NOT_FOUND:')) {
    return {
      ok: false,
      error: 'VALIDATION_FAILED',
      validation: validationFailure('items', 'One or more selected products do not exist'),
    }
  }
  const colonIdx = message.indexOf(':')
  const prefix = colonIdx > 0 ? message.slice(0, colonIdx) : ''
  const detail = colonIdx > 0 ? message.slice(colonIdx + 1).trim() : message
  const fieldByPrefix: Record<string, string> = {
    INVALID_SUPPLIER: 'supplierId',
    INVALID_DATE: 'invoiceDate',
    INVALID_TAX_MODE: 'taxMode',
    NEGATIVE_DISCOUNT: 'discount',
    EMPTY_ITEMS: 'items',
    INVALID_PRODUCT: 'items',
    INVALID_QUANTITY: 'items',
    INVALID_COST: 'items',
    INVALID_TAX_RATE: 'items',
    INVALID_EXPIRY_DATE: 'items',
  }
  const field = fieldByPrefix[prefix]
  if (field) {
    return {
      ok: false,
      error: 'VALIDATION_FAILED',
      validation: validationFailure(field, detail),
    }
  }
  return null
}

/** In-memory browser/test PurchaseService (no persistence). */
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
    supportsConfirmation: true,

    getSuppliers: async () => suppliers.map((s) => ({ ...s })),

    listReceipts: async (filter = {}) => {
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

    getReceipt: async (id) => {
      const found = receipts.get(id)
      return found ? cloneReceipt(found) : null
    },

    validateDraft: (input) => validateWithContext(input, 'draft'),

    validateForConfirmation: async (target) => {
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

    createDraft: async (input) => {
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

    updateDraft: async (id, input) => {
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

    confirmReceipt: async (id) => {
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

    cancelDraft: async (id) => {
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

/** Desktop WebView2-backed PurchaseService (persists drafts/suppliers to SQLite). */
export function createDesktopPurchaseService(
  products: readonly PurchaseProductInfo[]
): PurchaseService {
  const productsById = new Map(products.map((p) => [p.id, p]))

  const validateDraftLocal = (input: ReceiptDraftInput): ReceiptValidation => {
    const base = validateReceipt(input, { mode: 'draft', productsById })
    const extra: Record<string, string> = {}
    input.items.forEach((line, index) => {
      const pid = typeof line.productId === 'string' ? line.productId.trim() : ''
      if (pid && !productsById.has(pid)) {
        extra[`items.${index}.productId`] = `Line ${index + 1}: selected product does not exist`
      }
    })
    return mergeErrors(base, extra)
  }

  const saveThroughBridge = async (
    id: string | undefined,
    input: ReceiptDraftInput
  ): Promise<PurchaseMutationResult> => {
    const validation = validateDraftLocal(input)
    if (!validation.valid) {
      return { ok: false, error: 'VALIDATION_FAILED', validation }
    }
    try {
      const res = await callDotnet<{ receipt: PurchaseReceipt }>(
        'purchase.saveDraft',
        { draft: id ? { ...input, id } : input }
      )
      return { ok: true, receipt: res.receipt, validation }
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'Failed to save purchase draft'
      const mapped = mapBridgeError(msg)
      if (mapped) return mapped
      throw err
    }
  }

  return {
    supportsConfirmation: false,

    getSuppliers: async () => {
      const res = await callDotnet<{ suppliers: Supplier[] }>('supplier.list')
      let list = Array.isArray(res.suppliers) ? res.suppliers : []

      const alreadySeeded = (() => {
        try {
          return localStorage.getItem(SUPPLIER_SEED_FLAG_KEY) === '1'
        } catch {
          return false
        }
      })()

      if (list.length === 0 && !alreadySeeded) {
        for (const s of MOCK_SUPPLIERS) {
          await callDotnet('supplier.save', {
            supplier: {
              code: s.code,
              name: s.name,
              gstin: s.gstin,
              phone: s.phone,
              city: s.city,
              isActive: true,
            },
          })
        }
        try {
          localStorage.setItem(SUPPLIER_SEED_FLAG_KEY, '1')
        } catch {
          // Ignore storage error
        }
        const again = await callDotnet<{ suppliers: Supplier[] }>('supplier.list')
        list = Array.isArray(again.suppliers) ? again.suppliers : []
      }

      return list
    },

    listReceipts: async (filter = {}) => {
      const res = await callDotnet<{ receipts: PurchaseReceipt[] }>('purchase.list', {
        filter,
      })
      return Array.isArray(res.receipts) ? res.receipts : []
    },

    getReceipt: async (id) => {
      const res = await callDotnet<{ receipt: PurchaseReceipt | null }>('purchase.get', {
        id,
      })
      return res.receipt ?? null
    },

    validateDraft: validateDraftLocal,

    validateForConfirmation: async () =>
      validationFailure(
        'status',
        'Receipt confirmation is not enabled in desktop SQLite yet'
      ),

    createDraft: (input) => saveThroughBridge(undefined, input),

    updateDraft: (id, input) => saveThroughBridge(id, input),

    confirmReceipt: async () => ({
      ok: false,
      error: 'INVALID_STATUS',
      validation: validationFailure(
        'status',
        'Receipt confirmation is not enabled in desktop SQLite yet'
      ),
    }),

    cancelDraft: async (id) => {
      try {
        const res = await callDotnet<{ receipt: PurchaseReceipt }>(
          'purchase.cancelDraft',
          { id }
        )
        return {
          ok: true,
          receipt: res.receipt,
          validation: { valid: true, fieldErrors: {}, summary: [] },
        }
      } catch (err) {
        const msg = err instanceof Error ? err.message : 'Failed to cancel draft'
        const mapped = mapBridgeError(msg)
        if (mapped) return mapped
        throw err
      }
    },
  }
}
