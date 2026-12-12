/* ==========================================================================
   Growth Enzyme WeighPOS — Purchase Service
   Coordinates purchase types, calculations, and validation.
   - Desktop (WebView2): persists suppliers & draft/cancelled receipts in SQLite.
   - Localhost HTTP: connects standalone browser to desktop SQLite over 127.0.0.1.
   - Browser preview: persists receipts in localStorage when desktop API is offline.
   ========================================================================== */

import { callDotnet } from '../../../webview'
import {
  DEFAULT_DESKTOP_API_BASE_URL,
  DesktopHttpDomainError as HttpDomainError,
  fetchDesktopApiJson as fetchApiJson,
  normalizeDesktopBaseUrl as normalizeBaseUrl,
} from '../../../shell/desktopApi'
import { MOCK_SUPPLIERS } from '../data/suppliers'
import type {
  PurchaseReceipt,
  PurchaseReturnContext,
  PostPurchaseReturnResult,
  ReturnInput,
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

export interface PurchaseStorageAdapter {
  getItem: (key: string) => string | null
  setItem: (key: string, value: string) => void
}

export interface PurchaseServiceOptions {
  suppliers?: readonly Supplier[]
  products?: readonly PurchaseProductInfo[]
  now?: () => string
  storageKey?: string | null
  storage?: PurchaseStorageAdapter | null
  supportsConfirmation?: boolean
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

export type PurchaseStorageMode =
  | 'desktop-webview'
  | 'browser-http'
  | 'browser-memory'

export interface HttpPurchaseServiceOptions {
  baseUrl?: string
  fetchFn?: typeof fetch
  timeoutMs?: number
}

export interface PurchaseService {
  readonly mode: PurchaseStorageMode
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
  getReturnContext: (id: string) => Promise<PurchaseReturnContext | null>
  postReturn: (input: ReturnInput & { idempotencyKey: string }) => Promise<PostPurchaseReturnResult>
}

export { DEFAULT_DESKTOP_API_BASE_URL }
export const BROWSER_PURCHASE_STORAGE_KEY = 'weighpos-purchases-v1'
const SUPPLIER_SEED_FLAG_KEY = 'weighpos-suppliers-seeded-v1'
const HTTP_SUPPLIER_SEED_FLAG_KEY = 'weighpos-http-suppliers-seeded-v1'

const validateDraftWithProducts = (
  input: ReceiptDraftInput,
  productsById: Map<string, PurchaseProductInfo>,
  mode: 'draft' | 'confirm' = 'draft'
): ReceiptValidation => {
  const base = validateReceipt(input, { mode, productsById })
  const extra: Record<string, string> = {}
  input.items.forEach((line, index) => {
    const pid = typeof line.productId === 'string' ? line.productId.trim() : ''
    if (pid && !productsById.has(pid)) {
      extra[`items.${index}.productId`] = `Line ${index + 1}: selected product does not exist`
    }
  })
  return mergeErrors(base, extra)
}

async function validateTargetForConfirmation(
  target: string | ReceiptDraftInput,
  productsById: Map<string, PurchaseProductInfo>,
  getReceipt: (id: string) => Promise<PurchaseReceipt | null>
): Promise<ReceiptValidation> {
  if (typeof target !== 'string') {
    return validateDraftWithProducts(target, productsById, 'confirm')
  }
  const existing = await getReceipt(target)
  if (!existing) {
    return validationFailure('receiptId', 'Purchase receipt not found')
  }
  if (existing.status !== 'draft') {
    return validationFailure(
      'status',
      `Only draft receipts can be confirmed (current status: ${existing.status})`
    )
  }
  return validateDraftWithProducts(toDraftInput(existing), productsById, 'confirm')
}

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
    INVALID_INVOICE_NO: 'supplierInvoiceNo',
    INVALID_DATE: 'invoiceDate',
    INVALID_TAX_MODE: 'taxMode',
    NEGATIVE_DISCOUNT: 'discount',
    INVALID_DISCOUNT: 'discount',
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

const isPlainRecord = (v: unknown): v is Record<string, unknown> =>
  typeof v === 'object' && v !== null && !Array.isArray(v)

const isFiniteNumber = (v: unknown): v is number =>
  typeof v === 'number' && Number.isFinite(v)

const asString = (v: unknown): string | null => (typeof v === 'string' ? v : null)

const sanitizeStoredItem = (raw: unknown): ReceiptItem | null => {
  if (!isPlainRecord(raw)) return null
  const id = asString(raw.id)
  const productId = asString(raw.productId)?.trim()
  const productName = asString(raw.productName)
  const sku = asString(raw.sku)
  const unit = asString(raw.unit)
  if (!id || !productId || productName === null || sku === null || unit === null) {
    return null
  }
  if (
    !isFiniteNumber(raw.orderedQty) ||
    !isFiniteNumber(raw.receivedQty) ||
    !isFiniteNumber(raw.unitCost) ||
    !isFiniteNumber(raw.taxRate) ||
    !isFiniteNumber(raw.lineTotal) ||
    !isFiniteNumber(raw.taxAmount)
  ) {
    return null
  }
  return {
    id,
    productId,
    productName,
    sku,
    unit,
    orderedQty: raw.orderedQty,
    receivedQty: raw.receivedQty,
    unitCost: raw.unitCost,
    taxRate: raw.taxRate,
    batchNumber: asString(raw.batchNumber) ?? '',
    expiryDate: asString(raw.expiryDate) ?? '',
    lineTotal: raw.lineTotal,
    taxAmount: raw.taxAmount,
  }
}

const sanitizeStoredReceipt = (raw: unknown): PurchaseReceipt | null => {
  if (!isPlainRecord(raw)) return null
  const id = asString(raw.id)?.trim()
  const receiptNumber = asString(raw.receiptNumber)?.trim()
  const supplierId = asString(raw.supplierId)?.trim()
  const supplierName = asString(raw.supplierName)
  const invoiceDate = asString(raw.invoiceDate)
  const receivedDate = asString(raw.receivedDate)
  const createdAt = asString(raw.createdAt)
  const updatedAt = asString(raw.updatedAt)
  const taxMode = raw.taxMode === 'inclusive' || raw.taxMode === 'exclusive' ? raw.taxMode : null
  const status =
    raw.status === 'draft' || raw.status === 'received' || raw.status === 'cancelled'
      ? raw.status
      : null

  if (
    !id ||
    !receiptNumber ||
    !supplierId ||
    supplierName === null ||
    !invoiceDate ||
    !receivedDate ||
    !createdAt ||
    !updatedAt ||
    !taxMode ||
    !status ||
    !Array.isArray(raw.items)
  ) {
    return null
  }

  if (
    !isFiniteNumber(raw.discount) ||
    !isFiniteNumber(raw.totalItems) ||
    !isFiniteNumber(raw.totalOrderedQty) ||
    !isFiniteNumber(raw.totalReceivedQty) ||
    !isFiniteNumber(raw.subtotal) ||
    !isFiniteNumber(raw.taxTotal) ||
    !isFiniteNumber(raw.grandTotal)
  ) {
    return null
  }

  const items: ReceiptItem[] = []
  for (const rawItem of raw.items) {
    const clean = sanitizeStoredItem(rawItem)
    if (!clean) return null
    items.push(clean)
  }

  const confirmedAt = asString(raw.confirmedAt)
  const cancelledAt = asString(raw.cancelledAt)

  return {
    id,
    receiptNumber,
    supplierId,
    supplierName,
    supplierInvoiceNo: asString(raw.supplierInvoiceNo) ?? '',
    invoiceDate,
    receivedDate,
    purchaseOrderRef: asString(raw.purchaseOrderRef) ?? '',
    notes: asString(raw.notes) ?? '',
    taxMode,
    discount: raw.discount,
    status,
    items,
    totalItems: raw.totalItems,
    totalOrderedQty: raw.totalOrderedQty,
    totalReceivedQty: raw.totalReceivedQty,
    subtotal: raw.subtotal,
    taxTotal: raw.taxTotal,
    grandTotal: raw.grandTotal,
    createdAt,
    updatedAt,
    ...(confirmedAt ? { confirmedAt } : {}),
    ...(cancelledAt ? { cancelledAt } : {}),
  }
}

const trailingSeq = (value: string): number => {
  const m = value.match(/(\d+)$/)
  if (!m) return 0
  const n = Number(m[1])
  return Number.isFinite(n) && n > 0 ? Math.floor(n) : 0
}

const resolveBrowserStorage = (
  options: PurchaseServiceOptions
): { key: string; adapter: PurchaseStorageAdapter } | null => {
  if (!import.meta.env.DEV) return null
  if (options.storageKey === null || options.storage === null) return null
  const key = options.storageKey ?? BROWSER_PURCHASE_STORAGE_KEY
  if (!key) return null

  if (options.storage) {
    return { key, adapter: options.storage }
  }

  try {
    const ls = (globalThis as { localStorage?: unknown }).localStorage
    if (
      ls &&
      typeof (ls as PurchaseStorageAdapter).getItem === 'function' &&
      typeof (ls as PurchaseStorageAdapter).setItem === 'function'
    ) {
      return { key, adapter: ls as PurchaseStorageAdapter }
    }
  } catch {
    // Storage unavailable (private mode / SSR / restricted environment).
  }
  return null
}

const loadStoredReceipts = (
  storageRef: { key: string; adapter: PurchaseStorageAdapter } | null
): { receipts: Map<string, PurchaseReceipt>; seq: number } => {
  const receipts = new Map<string, PurchaseReceipt>()
  let seq = 0
  if (!storageRef) return { receipts, seq }

  try {
    const raw = storageRef.adapter.getItem(storageRef.key)
    if (!raw) return { receipts, seq }

    const parsed: unknown = JSON.parse(raw)
    let rawList: unknown[] = []
    if (Array.isArray(parsed)) {
      rawList = parsed
    } else if (isPlainRecord(parsed) && Array.isArray(parsed.receipts)) {
      rawList = parsed.receipts
      if (isFiniteNumber(parsed.seq) && parsed.seq > 0) {
        seq = Math.floor(parsed.seq)
      }
    } else {
      return { receipts, seq }
    }

    for (const entry of rawList) {
      const clean = sanitizeStoredReceipt(entry)
      if (!clean) continue
      receipts.set(clean.id, clean)
      seq = Math.max(seq, trailingSeq(clean.id), trailingSeq(clean.receiptNumber))
    }
  } catch {
    // Corrupted JSON or storage error — fall back safely to empty state.
    return { receipts: new Map(), seq: 0 }
  }

  return { receipts, seq }
}

const persistStoredReceipts = (
  storageRef: { key: string; adapter: PurchaseStorageAdapter } | null,
  receipts: Map<string, PurchaseReceipt>,
  seq: number
): void => {
  if (!storageRef) return
  try {
    storageRef.adapter.setItem(
      storageRef.key,
      JSON.stringify({ seq, receipts: Array.from(receipts.values()) })
    )
  } catch {
    // Quota exceeded or blocked storage — keep in-memory state intact.
  }
}

/** Development-preview PurchaseService backed by localStorage (with safe in-memory fallback). */
export function createPurchaseService(
  options: PurchaseServiceOptions = {}
): PurchaseService {
  const suppliers = [...(options.suppliers ?? MOCK_SUPPLIERS)]
  const suppliersById = new Map(suppliers.map((s) => [s.id, s]))
  const productsById = new Map(
    (options.products ?? []).map((p) => [p.id, p])
  )
  const now = options.now ?? (() => new Date().toISOString())
  const storageRef = resolveBrowserStorage(options)

  const initial = loadStoredReceipts(storageRef)
  const receipts = initial.receipts
  let receiptSeq = initial.seq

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

  const allowConfirmation = options.supportsConfirmation ?? true

  return {
    mode: 'browser-memory',
    supportsConfirmation: allowConfirmation,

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
      if (!allowConfirmation) {
        return validationFailure(
          'status',
          'SmartWeighing.Desktop must be running to confirm purchase receipts into SQLite inventory'
        )
      }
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
      persistStoredReceipts(storageRef, receipts, receiptSeq)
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
      persistStoredReceipts(storageRef, receipts, receiptSeq)
      return { ok: true, receipt: cloneReceipt(updated), validation }
    },

    confirmReceipt: async (id) => {
      if (!allowConfirmation) {
        return {
          ok: false,
          error: 'INVALID_STATUS',
          validation: validationFailure(
            'status',
            'SmartWeighing.Desktop must be running to confirm purchase receipts into SQLite inventory'
          ),
        }
      }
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
      persistStoredReceipts(storageRef, receipts, receiptSeq)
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
      persistStoredReceipts(storageRef, receipts, receiptSeq)
      return {
        ok: true,
        receipt: cloneReceipt(cancelled),
        validation: { valid: true, fieldErrors: {}, summary: [] },
      }
    },
    getReturnContext: async (id) => {
      const receipt = receipts.get(id)
      if (!receipt || receipt.status !== 'received') return null
      return {
        receipt: cloneReceipt(receipt),
        lineStates: receipt.items.map((item) => ({
          item: { ...item },
          line: { ...item },
          returnedQty: 0,
          onHandQty: item.receivedQty,
          returnableQty: 0,
        })),
        returns: [],
        totalReturnedQuantity: 0,
        totalReturnedValue: 0,
      }
    },
    postReturn: async () => {
      throw new Error('DESKTOP_REQUIRED:Purchase returns require the desktop SQLite connection')
    },
  }
}

/** Desktop WebView2-backed PurchaseService (persists drafts/suppliers to SQLite). */
export function createDesktopPurchaseService(
  products: readonly PurchaseProductInfo[]
): PurchaseService {
  const productsById = new Map(products.map((p) => [p.id, p]))

  const validateDraftLocal = (input: ReceiptDraftInput): ReceiptValidation =>
    validateDraftWithProducts(input, productsById)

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

  const getDesktopReceipt = async (id: string) => {
    const res = await callDotnet<{ receipt: PurchaseReceipt | null }>('purchase.get', {
      id,
    })
    return res.receipt ?? null
  }

  return {
    mode: 'desktop-webview',
    supportsConfirmation: true,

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

    getReceipt: getDesktopReceipt,

    validateDraft: validateDraftLocal,

    validateForConfirmation: (target) =>
      validateTargetForConfirmation(target, productsById, getDesktopReceipt),

    createDraft: (input) => saveThroughBridge(undefined, input),

    updateDraft: (id, input) => saveThroughBridge(id, input),

    confirmReceipt: async (id) => {
      try {
        const res = await callDotnet<{ receipt: PurchaseReceipt }>(
          'purchase.confirm',
          { id }
        )
        return {
          ok: true,
          receipt: res.receipt,
          validation: { valid: true, fieldErrors: {}, summary: [] },
        }
      } catch (err) {
        const msg = err instanceof Error ? err.message : 'Failed to confirm receipt'
        const mapped = mapBridgeError(msg)
        if (mapped) return mapped
        throw err
      }
    },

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

    getReturnContext: async (id) => {
      const res = await callDotnet<{ context: PurchaseReturnContext | null }>(
        'purchase.getReturnContext',
        { id }
      )
      return res.context
    },

    postReturn: async (input) => {
      const res = await callDotnet<{ result: PostPurchaseReturnResult }>(
        'purchase.postReturn',
        {
          purchaseReturn: {
            idempotencyKey: input.idempotencyKey,
            receiptId: input.receiptId,
            reason: input.reason,
            lines: input.lines,
          },
        }
      )
      return res.result
    },
  }
}

/** Reads active SQLite products from the desktop HTTP API. */
export async function fetchDesktopPurchaseProducts(
  options: HttpPurchaseServiceOptions = {}
): Promise<PurchaseProductInfo[]> {
  const baseUrl = normalizeBaseUrl(options.baseUrl)
  const fetchFn = options.fetchFn ?? fetch
  const timeoutMs = options.timeoutMs ?? 2000

  const { data } = await fetchApiJson<{ products?: PurchaseProductInfo[] }>(
    baseUrl,
    '/api/products?status=active',
    {
      method: 'GET',
      headers: { Accept: 'application/json' },
    },
    { fetchFn, timeoutMs }
  )

  return Array.isArray(data?.products)
    ? data.products.map((p) => ({
        id: p.id,
        nameEn: p.nameEn,
        sku: p.sku,
        unit: p.unit,
        expiryTracking: Boolean(p.expiryTracking),
      }))
    : []
}

/** Standalone browser PurchaseService backed by the desktop loopback HTTP API. */
export function createHttpPurchaseService(
  products: readonly PurchaseProductInfo[],
  options: HttpPurchaseServiceOptions = {}
): PurchaseService {
  const baseUrl = normalizeBaseUrl(options.baseUrl)
  const fetchFn = options.fetchFn ?? fetch
  const timeoutMs = options.timeoutMs ?? 8000
  const productsById = new Map(products.map((p) => [p.id, p]))

  const validateDraftLocal = (input: ReceiptDraftInput): ReceiptValidation =>
    validateDraftWithProducts(input, productsById)

  const saveThroughHttp = async (
    id: string | undefined,
    input: ReceiptDraftInput
  ): Promise<PurchaseMutationResult> => {
    const validation = validateDraftLocal(input)
    if (!validation.valid) {
      return { ok: false, error: 'VALIDATION_FAILED', validation }
    }

    const path = id
      ? `/api/purchases/drafts/${encodeURIComponent(id)}`
      : '/api/purchases/drafts'
    const method = id ? 'PUT' : 'POST'

    try {
      const { data } = await fetchApiJson<{ receipt: PurchaseReceipt }>(
        baseUrl,
        path,
        {
          method,
          headers: {
            Accept: 'application/json',
            'Content-Type': 'application/json',
          },
          body: JSON.stringify(id ? { ...input, id } : input),
        },
        { fetchFn, timeoutMs }
      )
      return { ok: true, receipt: data.receipt, validation }
    } catch (err) {
      if (err instanceof HttpDomainError) {
        const mapped = mapBridgeError(err.message)
        if (mapped) return mapped
      }
      throw err
    }
  }

  const getHttpReceipt = async (id: string) => {
    try {
      const res = await fetchApiJson<{ receipt: PurchaseReceipt | null }>(
        baseUrl,
        `/api/purchases/${encodeURIComponent(id)}`,
        {
          method: 'GET',
          headers: { Accept: 'application/json' },
        },
        { fetchFn, timeoutMs }
      )
      return res.data?.receipt ?? null
    } catch (err) {
      if (err instanceof HttpDomainError && err.message === 'RECEIPT_NOT_FOUND') {
        return null
      }
      throw err
    }
  }

  return {
    mode: 'browser-http',
    supportsConfirmation: true,

    getSuppliers: async () => {
      const res = await fetchApiJson<{ suppliers?: Supplier[] }>(
        baseUrl,
        '/api/suppliers',
        {
          method: 'GET',
          headers: { Accept: 'application/json' },
        },
        { fetchFn, timeoutMs }
      )
      let list = Array.isArray(res.data?.suppliers) ? res.data.suppliers : []

      const alreadySeeded = (() => {
        try {
          return localStorage.getItem(HTTP_SUPPLIER_SEED_FLAG_KEY) === '1'
        } catch {
          return false
        }
      })()

      if (list.length === 0 && !alreadySeeded) {
        for (const s of MOCK_SUPPLIERS) {
          try {
            await fetchApiJson(
              baseUrl,
              '/api/suppliers',
              {
                method: 'POST',
                headers: {
                  Accept: 'application/json',
                  'Content-Type': 'application/json',
                },
                body: JSON.stringify({
                  code: s.code,
                  name: s.name,
                  gstin: s.gstin,
                  phone: s.phone,
                  city: s.city,
                  isActive: true,
                }),
              },
              { fetchFn, timeoutMs }
            )
          } catch (err) {
            if (err instanceof HttpDomainError && err.message === 'DUPLICATE_SUPPLIER_CODE') {
              continue
            }
            throw err
          }
        }
        try {
          localStorage.setItem(HTTP_SUPPLIER_SEED_FLAG_KEY, '1')
        } catch {
          // Ignore storage error
        }
        const again = await fetchApiJson<{ suppliers?: Supplier[] }>(
          baseUrl,
          '/api/suppliers',
          {
            method: 'GET',
            headers: { Accept: 'application/json' },
          },
          { fetchFn, timeoutMs }
        )
        list = Array.isArray(again.data?.suppliers) ? again.data.suppliers : []
      }

      return list
    },

    listReceipts: async (filter = {}) => {
      const params = new URLSearchParams()
      if (filter.search) params.set('search', filter.search)
      if (filter.status) params.set('status', filter.status)
      if (filter.supplierId) params.set('supplierId', filter.supplierId)
      if (filter.dateFrom) params.set('dateFrom', filter.dateFrom)
      if (filter.dateTo) params.set('dateTo', filter.dateTo)
      const qs = params.toString()

      const res = await fetchApiJson<{ receipts?: PurchaseReceipt[] }>(
        baseUrl,
        qs ? `/api/purchases?${qs}` : '/api/purchases',
        {
          method: 'GET',
          headers: { Accept: 'application/json' },
        },
        { fetchFn, timeoutMs }
      )
      return Array.isArray(res.data?.receipts) ? res.data.receipts : []
    },

    getReceipt: getHttpReceipt,

    validateDraft: validateDraftLocal,

    validateForConfirmation: (target) =>
      validateTargetForConfirmation(target, productsById, getHttpReceipt),

    createDraft: (input) => saveThroughHttp(undefined, input),

    updateDraft: (id, input) => saveThroughHttp(id, input),

    confirmReceipt: async (id) => {
      try {
        const res = await fetchApiJson<{ receipt: PurchaseReceipt }>(
          baseUrl,
          `/api/purchases/${encodeURIComponent(id)}/confirm`,
          {
            method: 'POST',
            headers: {
              Accept: 'application/json',
              'Content-Type': 'application/json',
            },
            body: '{}',
          },
          { fetchFn, timeoutMs }
        )
        return {
          ok: true,
          receipt: res.data.receipt,
          validation: { valid: true, fieldErrors: {}, summary: [] },
        }
      } catch (err) {
        if (err instanceof HttpDomainError) {
          const mapped = mapBridgeError(err.message)
          if (mapped) return mapped
        }
        throw err
      }
    },

    cancelDraft: async (id) => {
      try {
        const res = await fetchApiJson<{ receipt: PurchaseReceipt }>(
          baseUrl,
          `/api/purchases/drafts/${encodeURIComponent(id)}/cancel`,
          {
            method: 'POST',
            headers: {
              Accept: 'application/json',
              'Content-Type': 'application/json',
            },
            body: '{}',
          },
          { fetchFn, timeoutMs }
        )
        return {
          ok: true,
          receipt: res.data.receipt,
          validation: { valid: true, fieldErrors: {}, summary: [] },
        }
      } catch (err) {
        if (err instanceof HttpDomainError) {
          const mapped = mapBridgeError(err.message)
          if (mapped) return mapped
        }
        throw err
      }
    },

    getReturnContext: async (id) => {
      try {
        const res = await fetchApiJson<{ context: PurchaseReturnContext | null }>(
          baseUrl,
          `/api/purchases/${encodeURIComponent(id)}/return-context`,
          {
            method: 'GET',
            headers: { Accept: 'application/json' },
          },
          { fetchFn, timeoutMs }
        )
        return res.data.context
      } catch (err) {
        if (err instanceof HttpDomainError && err.message === 'RECEIPT_NOT_FOUND') return null
        throw err
      }
    },

    postReturn: async (input) => {
      const res = await fetchApiJson<{ result: PostPurchaseReturnResult }>(
        baseUrl,
        '/api/purchases/returns',
        {
          method: 'POST',
          headers: {
            Accept: 'application/json',
            'Content-Type': 'application/json',
          },
          body: JSON.stringify({
            purchaseReturn: {
              idempotencyKey: input.idempotencyKey,
              receiptId: input.receiptId,
              reason: input.reason,
              lines: input.lines,
            },
          }),
        },
        { fetchFn, timeoutMs }
      )
      return res.data.result
    },
  }
}

export interface BrowserPurchaseSession {
  mode: Extract<PurchaseStorageMode, 'browser-http' | 'browser-memory'>
  products: PurchaseProductInfo[]
  service: PurchaseService
  apiError: string | null
}

/**
 * Resolves standalone browser purchase persistence: connects to the desktop
 * HTTP API when running, or explicitly falls back to in-memory preview.
 */
export async function resolveBrowserPurchaseSession(
  loadFallbackProducts: () => Promise<PurchaseProductInfo[]>,
  options: HttpPurchaseServiceOptions = {}
): Promise<BrowserPurchaseSession> {
  try {
    const products = await fetchDesktopPurchaseProducts({
      ...options,
      timeoutMs: options.timeoutMs ?? 2000,
    })
    return {
      mode: 'browser-http',
      products,
      service: createHttpPurchaseService(products, {
        baseUrl: options.baseUrl,
        fetchFn: options.fetchFn,
      }),
      apiError: null,
    }
  } catch (err) {
    const fallbackProducts = await loadFallbackProducts()
    return {
      mode: 'browser-memory',
      products: fallbackProducts,
      service: createPurchaseService({
        suppliers: MOCK_SUPPLIERS,
        products: fallbackProducts,
        supportsConfirmation: false,
      }),
      apiError: err instanceof Error ? err.message : 'Desktop SQLite API unavailable',
    }
  }
}
