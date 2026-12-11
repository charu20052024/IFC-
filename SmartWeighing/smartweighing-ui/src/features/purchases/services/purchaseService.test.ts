import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import PurchasesPage from '../PurchasesPage'
import ReceiptForm from '../components/ReceiptForm'
import type { PurchaseReceipt, ReceiptDraftInput, Supplier } from '../types'
import { computeReceiptTotals } from './calculations'
import {
  BROWSER_PURCHASE_STORAGE_KEY,
  createDesktopPurchaseService,
  createHttpPurchaseService,
  createPurchaseService,
  resolveBrowserPurchaseSession,
  type PurchaseProductInfo,
} from './purchaseService'

function createMemoryStorage(): Storage {
  const store = new Map<string, string>()
  return {
    get length() {
      return store.size
    },
    clear() {
      store.clear()
    },
    getItem(key: string) {
      return store.has(key) ? store.get(key)! : null
    },
    key(index: number) {
      return Array.from(store.keys())[index] ?? null
    },
    removeItem(key: string) {
      store.delete(key)
    },
    setItem(key: string, value: string) {
      store.set(key, String(value))
    },
  }
}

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
  beforeEach(() => {
    vi.stubEnv('DEV', true)
  })

  afterEach(() => {
    vi.unstubAllGlobals()
    vi.unstubAllEnvs()
  })

  it('creates a receipt draft using calculation helpers and catalog metadata', async () => {
    const service = createPurchaseService({
      products: PRODUCTS,
      now: createClock(),
    })

    const res = await service.createDraft(makeDraftInput())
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
    expect((await service.getReceipt('grn-1'))?.grandTotal).toBe(399)
  })

  it('rejects invalid draft creation (unknown supplier, unknown product, empty items)', async () => {
    const service = createPurchaseService({ products: PRODUCTS })

    const badSupplier = await service.createDraft(
      makeDraftInput({ supplierId: 's999' })
    )
    expect(badSupplier.ok).toBe(false)
    if (!badSupplier.ok) {
      expect(badSupplier.error).toBe('VALIDATION_FAILED')
      expect(badSupplier.validation.fieldErrors.supplierId).toBeDefined()
    }

    const badProduct = await service.createDraft(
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

    const emptyItems = await service.createDraft(makeDraftInput({ items: [] }))
    expect(emptyItems.ok).toBe(false)
    expect(await service.listReceipts()).toHaveLength(0)
  })

  it('keeps draft validation distinct from confirmation validation', async () => {
    const service = createPurchaseService({
      products: PRODUCTS,
      now: createClock(),
    })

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

    const created = await service.createDraft(draftInput)
    expect(created.ok).toBe(true)
    if (!created.ok) return

    const confirmCheck = await service.validateForConfirmation(created.receipt.id)
    expect(confirmCheck.valid).toBe(false)
    expect(confirmCheck.fieldErrors.supplierInvoiceNo).toBeDefined()
    expect(confirmCheck.fieldErrors['items.0.receivedQty']).toBeDefined()
    expect(confirmCheck.fieldErrors['items.0.expiryDate']).toBeDefined()

    const failedConfirm = await service.confirmReceipt(created.receipt.id)
    expect(failedConfirm.ok).toBe(false)
    if (!failedConfirm.ok) {
      expect(failedConfirm.error).toBe('VALIDATION_FAILED')
    }
    const stillDraft = await service.getReceipt(created.receipt.id)
    expect(stillDraft?.status).toBe('draft')
    expect(stillDraft?.confirmedAt).toBeUndefined()
  })

  it('updates a draft cleanly and preserves stored state on invalid update', async () => {
    const service = createPurchaseService({
      products: PRODUCTS,
      now: createClock(),
    })

    const created = await service.createDraft(makeDraftInput())
    expect(created.ok).toBe(true)
    if (!created.ok) return

    const badUpdate = await service.updateDraft(
      created.receipt.id,
      makeDraftInput({ supplierId: '' })
    )
    expect(badUpdate.ok).toBe(false)
    expect((await service.getReceipt(created.receipt.id))?.supplierId).toBe('s001')

    const updated = await service.updateDraft(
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

  it('confirms a valid draft into received status and prevents later edits or re-confirmation', async () => {
    const service = createPurchaseService({
      products: PRODUCTS,
      now: createClock(),
    })

    const created = await service.createDraft(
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

    expect((await service.validateForConfirmation(created.receipt.id)).valid).toBe(true)

    const confirmed = await service.confirmReceipt(created.receipt.id)
    expect(confirmed.ok).toBe(true)
    if (!confirmed.ok) return

    expect(confirmed.receipt.status).toBe('received')
    expect(confirmed.receipt.confirmedAt).toBeTruthy()
    expect(confirmed.receipt.grandTotal).toBe(315)

    const editAfterConfirm = await service.updateDraft(
      created.receipt.id,
      makeDraftInput({ supplierInvoiceNo: 'INV-43' })
    )
    expect(editAfterConfirm.ok).toBe(false)
    if (!editAfterConfirm.ok) {
      expect(editAfterConfirm.error).toBe('INVALID_STATUS')
    }

    const reconfirm = await service.confirmReceipt(created.receipt.id)
    expect(reconfirm.ok).toBe(false)
    if (!reconfirm.ok) {
      expect(reconfirm.error).toBe('INVALID_STATUS')
    }

    const cancelConfirmed = await service.cancelDraft(created.receipt.id)
    expect(cancelConfirmed.ok).toBe(false)
    if (!cancelConfirmed.ok) {
      expect(cancelConfirmed.error).toBe('INVALID_STATUS')
    }
  })

  it('supports cancelling drafts, filtering receipts, and handling missing IDs', async () => {
    const service = createPurchaseService({
      products: PRODUCTS,
      now: createClock(),
    })

    const r1 = await service.createDraft(
      makeDraftInput({ supplierId: 's001', supplierInvoiceNo: 'INV-A' })
    )
    const r2 = await service.createDraft(
      makeDraftInput({
        supplierId: 's002',
        supplierInvoiceNo: 'INV-B',
        receivedDate: '2026-12-09',
      })
    )
    expect(r1.ok && r2.ok).toBe(true)
    if (!r1.ok || !r2.ok) return

    const cancelled = await service.cancelDraft(r1.receipt.id)
    expect(cancelled.ok).toBe(true)
    if (cancelled.ok) {
      expect(cancelled.receipt.status).toBe('cancelled')
      expect(cancelled.receipt.cancelledAt).toBeTruthy()
    }

    expect(await service.listReceipts({ status: 'cancelled' })).toHaveLength(1)
    expect(await service.listReceipts({ supplierId: 's002' })).toHaveLength(1)
    expect(await service.listReceipts({ search: 'hillside' })).toHaveLength(1)
    expect(await service.listReceipts({ dateFrom: '2026-12-09' })).toHaveLength(1)
    expect((await service.getSuppliers()).length).toBeGreaterThanOrEqual(6)

    const missingUpdate = await service.updateDraft('missing', makeDraftInput())
    expect(missingUpdate.ok).toBe(false)
    if (!missingUpdate.ok) expect(missingUpdate.error).toBe('NOT_FOUND')

    const missingConfirm = await service.confirmReceipt('missing')
    expect(missingConfirm.ok).toBe(false)
    if (!missingConfirm.ok) expect(missingConfirm.error).toBe('NOT_FOUND')
  })

  it('desktop service enables confirmation via WebView2 bridge and rejects outside WebView2', async () => {
    vi.stubGlobal('window', {})
    try {
      const desktop = createDesktopPurchaseService(PRODUCTS)
      expect(desktop.supportsConfirmation).toBe(true)

      await expect(desktop.validateForConfirmation('grn-1')).rejects.toThrow('NOT_DESKTOP')
      await expect(desktop.confirmReceipt('grn-1')).rejects.toThrow('NOT_DESKTOP')
      await expect(desktop.listReceipts()).rejects.toThrow('NOT_DESKTOP')
    } finally {
      vi.unstubAllGlobals()
    }

    vi.resetModules()
    const draftReceipt: PurchaseReceipt = {
      id: 'grn-desk-1',
      receiptNumber: 'GRN-0001',
      supplierId: 'sup-1',
      supplierName: 'Green Valley Farms',
      supplierInvoiceNo: 'INV-DESK-1',
      invoiceDate: '2026-12-09',
      receivedDate: '2026-12-09',
      purchaseOrderRef: '',
      notes: '',
      status: 'draft',
      taxMode: 'exclusive',
      discount: 0,
      items: [
        {
          id: 'line-1',
          productId: 'p001',
          productName: 'Tomato',
          sku: 'VEG001',
          unit: 'kg',
          orderedQty: 5,
          receivedQty: 5,
          unitCost: 40,
          taxRate: 5,
          taxAmount: 10,
          lineTotal: 210,
          batchNumber: '',
          expiryDate: '',
        },
      ],
      totalItems: 1,
      totalOrderedQty: 5,
      totalReceivedQty: 5,
      subtotal: 200,
      taxTotal: 10,
      grandTotal: 210,
      createdAt: '2026-12-09T10:00:00Z',
      updatedAt: '2026-12-09T10:00:00Z',
    }
    let current = draftReceipt
    const callDotnetMock = vi.fn(async (type: string, payload?: { id?: string }) => {
      if (type === 'purchase.get') {
        return { receipt: payload?.id === current.id ? current : null }
      }
      if (type === 'purchase.confirm') {
        if (payload?.id !== current.id) throw new Error('RECEIPT_NOT_FOUND')
        if (current.status !== 'draft') {
          throw new Error('INVALID_STATUS:Receipt is already received and cannot be confirmed.')
        }
        current = { ...current, status: 'received', confirmedAt: '2026-12-09T10:05:00Z' }
        return { receipt: current }
      }
      throw new Error(`Unexpected bridge call ${type}`)
    })

    vi.doMock('../../../webview', () => ({
      isDesktop: () => true,
      callDotnet: callDotnetMock,
    }))
    try {
      const { createDesktopPurchaseService: createMockedDesktop } = await import('./purchaseService')
      const desktop = createMockedDesktop(PRODUCTS)
      expect(desktop.supportsConfirmation).toBe(true)

      const validCheck = await desktop.validateForConfirmation('grn-desk-1')
      expect(validCheck.valid).toBe(true)

      const confirmed = await desktop.confirmReceipt('grn-desk-1')
      expect(confirmed.ok).toBe(true)
      if (confirmed.ok) expect(confirmed.receipt.status).toBe('received')
      expect(callDotnetMock).toHaveBeenCalledWith('purchase.confirm', { id: 'grn-desk-1' })

      // Duplicate/retried confirm after status switched -> safe INVALID_STATUS
      const duplicate = await desktop.confirmReceipt('grn-desk-1')
      expect(duplicate.ok).toBe(false)
      if (!duplicate.ok) expect(duplicate.error).toBe('INVALID_STATUS')

      const missing = await desktop.confirmReceipt('missing-id')
      expect(missing.ok).toBe(false)
      if (!missing.ok) expect(missing.error).toBe('NOT_FOUND')
    } finally {
      vi.doUnmock('../../../webview')
      vi.resetModules()
    }
  })

  it('HTTP browser service shares drafts across reloads and maps domain errors without memory fallback', async () => {
    const suppliers: Supplier[] = [
      {
        id: 'sup-db-1',
        name: 'Green Valley Farms',
        code: 'GVF',
      },
    ]
    const dbProducts: PurchaseProductInfo[] = [
      {
        id: 'prod-db-1',
        nameEn: 'Tomato',
        sku: 'VEG001',
        unit: 'kg',
        expiryTracking: false,
      },
    ]
    const receipts = new Map<string, PurchaseReceipt>()
    let seq = 0

    const mockApiFetch: typeof fetch = vi.fn(async (input, init) => {
      const url = new URL(String(input))
      const method = (init?.method ?? 'GET').toUpperCase()
      const jsonRes = (status: number, body: unknown) =>
        new Response(JSON.stringify(body), {
          status,
          headers: { 'Content-Type': 'application/json' },
        })

      if (url.pathname === '/api/products' && method === 'GET') {
        return jsonRes(200, { products: dbProducts })
      }
      if (url.pathname === '/api/suppliers' && method === 'GET') {
        return jsonRes(200, { suppliers })
      }
      if (url.pathname === '/api/purchases' && method === 'GET') {
        return jsonRes(200, { receipts: Array.from(receipts.values()) })
      }
      if (url.pathname === '/api/purchases/drafts' && method === 'POST') {
        const draft = JSON.parse(String(init?.body ?? '{}')) as ReceiptDraftInput
        if (draft.items.some((l) => l.productId === 'missing')) {
          return jsonRes(400, { ok: false, error: 'PRODUCT_NOT_FOUND:missing' })
        }
        seq += 1
        const id = `grn-db-${seq}`
        const computed = computeReceiptTotals(draft.items, draft.discount, draft.taxMode)
        const receipt: PurchaseReceipt = {
          id,
          receiptNumber: `GRN-${String(seq).padStart(4, '0')}`,
          supplierId: draft.supplierId,
          supplierName: 'Green Valley Farms',
          supplierInvoiceNo: draft.supplierInvoiceNo,
          invoiceDate: draft.invoiceDate,
          receivedDate: draft.receivedDate,
          purchaseOrderRef: draft.purchaseOrderRef,
          notes: draft.notes,
          taxMode: draft.taxMode,
          discount: computed.totals.discount,
          status: 'draft',
          items: draft.items.map((line, i) => ({
            id: `${id}-line-${i + 1}`,
            productId: line.productId,
            productName: 'Tomato',
            sku: 'VEG001',
            unit: 'kg',
            orderedQty: line.orderedQty,
            receivedQty: line.receivedQty,
            unitCost: line.unitCost,
            taxRate: line.taxRate,
            batchNumber: line.batchNumber,
            expiryDate: line.expiryDate,
            lineTotal: computed.lines[i].lineTotal,
            taxAmount: computed.lines[i].taxAmount,
          })),
          totalItems: draft.items.length,
          totalOrderedQty: draft.items.reduce((s, l) => s + l.orderedQty, 0),
          totalReceivedQty: draft.items.reduce((s, l) => s + l.receivedQty, 0),
          subtotal: computed.totals.subtotal,
          taxTotal: computed.totals.taxTotal,
          grandTotal: computed.totals.grandTotal,
          createdAt: '2026-12-08T10:00:00Z',
          updatedAt: '2026-12-08T10:00:00Z',
        }
        receipts.set(id, receipt)
        return jsonRes(201, { receipt })
      }
      if (url.pathname.startsWith('/api/purchases/drafts/') && url.pathname.endsWith('/cancel') && method === 'POST') {
        const id = decodeURIComponent(url.pathname.slice('/api/purchases/drafts/'.length, -'/cancel'.length))
        const existing = receipts.get(id)
        if (!existing) return jsonRes(404, { ok: false, error: 'RECEIPT_NOT_FOUND' })
        if (existing.status !== 'draft') {
          return jsonRes(409, { ok: false, error: `INVALID_STATUS:Cannot cancel ${existing.status}` })
        }
        const cancelled: PurchaseReceipt = {
          ...existing,
          status: 'cancelled',
          cancelledAt: '2026-12-08T10:05:00Z',
        }
        receipts.set(id, cancelled)
        return jsonRes(200, { receipt: cancelled })
      }
      if (url.pathname.startsWith('/api/purchases/drafts/') && method === 'PUT') {
        const id = decodeURIComponent(url.pathname.slice('/api/purchases/drafts/'.length))
        const existing = receipts.get(id)
        if (!existing) return jsonRes(404, { ok: false, error: 'RECEIPT_NOT_FOUND' })
        const draft = JSON.parse(String(init?.body ?? '{}')) as ReceiptDraftInput
        const computed = computeReceiptTotals(draft.items, draft.discount, draft.taxMode)
        const updated: PurchaseReceipt = {
          ...existing,
          supplierInvoiceNo: draft.supplierInvoiceNo,
          grandTotal: computed.totals.grandTotal,
          updatedAt: '2026-12-08T10:02:00Z',
        }
        receipts.set(id, updated)
        return jsonRes(200, { receipt: updated })
      }
      if (url.pathname.startsWith('/api/purchases/') && url.pathname.endsWith('/confirm') && method === 'POST') {
        const id = decodeURIComponent(
          url.pathname.slice('/api/purchases/'.length, -'/confirm'.length)
        )
        const existing = receipts.get(id)
        if (!existing) return jsonRes(404, { ok: false, error: 'RECEIPT_NOT_FOUND' })
        if (existing.status !== 'draft') {
          return jsonRes(409, { ok: false, error: `INVALID_STATUS:Cannot confirm ${existing.status}` })
        }
        if (!existing.supplierInvoiceNo.trim()) {
          return jsonRes(400, { ok: false, error: 'INVALID_INVOICE_NO:Supplier invoice number is required.' })
        }
        const confirmed: PurchaseReceipt = {
          ...existing,
          status: 'received',
          confirmedAt: '2026-12-09T10:10:00Z',
          updatedAt: '2026-12-09T10:10:00Z',
        }
        receipts.set(id, confirmed)
        // Simulate SQLite ledger update visible on /api/products
        const firstLine = confirmed.items[0]
        if (firstLine) {
          const prod = dbProducts.find((p) => p.id === firstLine.productId)
          if (prod) {
            const current = (prod as PurchaseProductInfo & { currentStock?: number }).currentStock ?? 0
            ;(prod as PurchaseProductInfo & { currentStock?: number }).currentStock =
              current + firstLine.receivedQty
          }
        }
        return jsonRes(200, { receipt: confirmed })
      }
      if (url.pathname.startsWith('/api/purchases/') && method === 'GET') {
        const id = decodeURIComponent(url.pathname.slice('/api/purchases/'.length))
        const found = receipts.get(id)
        if (!found) return jsonRes(404, { ok: false, error: 'RECEIPT_NOT_FOUND' })
        return jsonRes(200, { receipt: found })
      }
      return jsonRes(404, { ok: false, error: 'NOT_FOUND' })
    })

    // 1. Browser session selects browser-http with desktop SQLite products when API is reachable.
    const session = await resolveBrowserPurchaseSession(
      async () => PRODUCTS,
      { baseUrl: 'http://127.0.0.1:5174', fetchFn: mockApiFetch }
    )
    expect(session.mode).toBe('browser-http')
    expect(session.service.supportsConfirmation).toBe(true)
    expect(session.products[0]?.id).toBe('prod-db-1')

    const created = await session.service.createDraft(
      makeDraftInput({
        supplierId: 'sup-db-1',
        supplierInvoiceNo: 'INV-HTTP-1',
        items: [
          {
            productId: 'prod-db-1',
            orderedQty: 5,
            receivedQty: 5,
            unitCost: 40,
            taxRate: 5,
            batchNumber: 'B1',
            expiryDate: '',
          },
        ],
      })
    )
    expect(created.ok).toBe(true)
    if (!created.ok) return

    const updated = await session.service.updateDraft(
      created.receipt.id,
      makeDraftInput({
        supplierId: 'sup-db-1',
        supplierInvoiceNo: 'INV-HTTP-2',
        items: [
          {
            productId: 'prod-db-1',
            orderedQty: 5,
            receivedQty: 5,
            unitCost: 50,
            taxRate: 5,
            batchNumber: 'B1',
            expiryDate: '',
          },
        ],
      })
    )
    expect(updated.ok).toBe(true)

    // Confirm another draft via HTTP API -> status switches to received and /api/products stock increases
    const confirmable = await session.service.createDraft(
      makeDraftInput({
        supplierId: 'sup-db-1',
        supplierInvoiceNo: 'INV-HTTP-CFM',
        items: [
          {
            productId: 'prod-db-1',
            orderedQty: 3,
            receivedQty: 3,
            unitCost: 45,
            taxRate: 5,
            batchNumber: 'B2',
            expiryDate: '',
          },
        ],
      })
    )
    expect(confirmable.ok).toBe(true)
    if (!confirmable.ok) return
    const confirmedHttp = await session.service.confirmReceipt(confirmable.receipt.id)
    expect(confirmedHttp.ok).toBe(true)
    if (confirmedHttp.ok) {
      expect(confirmedHttp.receipt.status).toBe('received')
      expect((dbProducts[0] as PurchaseProductInfo & { currentStock?: number }).currentStock).toBe(3)
    }

    // Repeated HTTP confirmation -> 409 INVALID_STATUS without altering stock
    const reconfirmHttp = await session.service.confirmReceipt(confirmable.receipt.id)
    expect(reconfirmHttp.ok).toBe(false)
    if (!reconfirmHttp.ok) expect(reconfirmHttp.error).toBe('INVALID_STATUS')
    expect((dbProducts[0] as PurchaseProductInfo & { currentStock?: number }).currentStock).toBe(3)

    // Missing HTTP receipt -> 404 NOT_FOUND
    const missingHttp = await session.service.confirmReceipt('does-not-exist')
    expect(missingHttp.ok).toBe(false)
    if (!missingHttp.ok) expect(missingHttp.error).toBe('NOT_FOUND')

    // 2. Simulating localhost page refresh: new service instance still loads the saved & confirmed receipts.
    const reloadedSession = await resolveBrowserPurchaseSession(
      async () => PRODUCTS,
      { baseUrl: 'http://127.0.0.1:5174', fetchFn: mockApiFetch }
    )
    expect(reloadedSession.mode).toBe('browser-http')
    const listedAfterRefresh = await reloadedSession.service.listReceipts()
    expect(listedAfterRefresh).toHaveLength(2)
    expect(listedAfterRefresh[0].supplierInvoiceNo).toBe('INV-HTTP-2')
    expect((await reloadedSession.service.getReceipt(created.receipt.id))?.supplierInvoiceNo).toBe(
      'INV-HTTP-2'
    )
    expect(await reloadedSession.service.getReceipt('non-existent')).toBeNull()

    // 3. Domain 404/409/400 errors map cleanly without crashing.
    const cancelled = await reloadedSession.service.cancelDraft(created.receipt.id)
    expect(cancelled.ok).toBe(true)
    const recancel = await reloadedSession.service.cancelDraft(created.receipt.id)
    expect(recancel.ok).toBe(false)
    if (!recancel.ok) expect(recancel.error).toBe('INVALID_STATUS')
  })

  it('falls back to in-memory only at session startup and disables confirmation in offline browser mode', async () => {
    const offlineFetch: typeof fetch = vi.fn().mockRejectedValue(new TypeError('Failed to fetch'))
    const fallbackSession = await resolveBrowserPurchaseSession(
      async () => PRODUCTS,
      { baseUrl: 'http://127.0.0.1:5174', fetchFn: offlineFetch }
    )
    expect(fallbackSession.mode).toBe('browser-memory')
    expect(fallbackSession.service.supportsConfirmation).toBe(false)
    expect(fallbackSession.apiError).toMatch(/Desktop SQLite API unavailable/i)

    const offlineDraft = await fallbackSession.service.createDraft(makeDraftInput())
    expect(offlineDraft.ok).toBe(true)
    if (offlineDraft.ok) {
      const checkOffline = await fallbackSession.service.validateForConfirmation(offlineDraft.receipt.id)
      expect(checkOffline.valid).toBe(false)
      expect(checkOffline.fieldErrors.status).toMatch(/SmartWeighing\.Desktop must be running/i)

      const confirmOffline = await fallbackSession.service.confirmReceipt(offlineDraft.receipt.id)
      expect(confirmOffline.ok).toBe(false)
      if (!confirmOffline.ok) expect(confirmOffline.error).toBe('INVALID_STATUS')
      expect((await fallbackSession.service.getReceipt(offlineDraft.receipt.id))?.status).toBe('draft')
    }

    // Mid-session disconnect during createDraft/cancelDraft/confirmReceipt must throw instead of silently saving in memory.
    const disconnectingHttp = createHttpPurchaseService(PRODUCTS, {
      baseUrl: 'http://127.0.0.1:5174',
      fetchFn: offlineFetch,
    })
    expect(disconnectingHttp.mode).toBe('browser-http')
    await expect(disconnectingHttp.createDraft(makeDraftInput())).rejects.toThrow(
      /Desktop SQLite API unavailable/i
    )
    await expect(disconnectingHttp.cancelDraft('grn-1')).rejects.toThrow(
      /Desktop SQLite API unavailable/i
    )
    await expect(disconnectingHttp.confirmReceipt('grn-1')).rejects.toThrow(
      /Desktop SQLite API unavailable/i
    )
  })

  it('persists browser preview create, update, cancel, list, and get across reloads via localStorage', async () => {
    const storage = createMemoryStorage()
    vi.stubGlobal('localStorage', storage)

    const session1 = createPurchaseService({
      products: PRODUCTS,
      now: createClock(),
    })

    const r1 = await session1.createDraft(
      makeDraftInput({ supplierInvoiceNo: 'BROWSER-001', notes: 'First save' })
    )
    const r2 = await session1.createDraft(
      makeDraftInput({ supplierInvoiceNo: 'BROWSER-002' })
    )
    expect(r1.ok && r2.ok).toBe(true)
    if (!r1.ok || !r2.ok) return

    const updated = await session1.updateDraft(
      r1.receipt.id,
      makeDraftInput({ supplierInvoiceNo: 'BROWSER-001-REV', discount: 10 })
    )
    expect(updated.ok).toBe(true)

    const cancelled = await session1.cancelDraft(r2.receipt.id)
    expect(cancelled.ok).toBe(true)

    expect(storage.getItem(BROWSER_PURCHASE_STORAGE_KEY)).toBeTruthy()

    // Simulate page reload with a brand-new service instance backed by the same localStorage.
    const reloaded = createPurchaseService({
      products: PRODUCTS,
      now: createClock(),
    })

    const allAfterReload = await reloaded.listReceipts()
    expect(allAfterReload).toHaveLength(2)

    const fetched1 = await reloaded.getReceipt(r1.receipt.id)
    expect(fetched1?.supplierInvoiceNo).toBe('BROWSER-001-REV')
    expect(fetched1?.status).toBe('draft')
    expect(fetched1?.discount).toBe(10)

    const fetched2 = await reloaded.getReceipt(r2.receipt.id)
    expect(fetched2?.status).toBe('cancelled')
    expect(fetched2?.cancelledAt).toBeTruthy()

    // Sequence advances past reloaded receipts instead of overwriting GRN-0001/GRN-0002.
    const r3 = await reloaded.createDraft(
      makeDraftInput({ supplierInvoiceNo: 'BROWSER-003' })
    )
    expect(r3.ok).toBe(true)
    if (r3.ok) {
      expect(r3.receipt.id).toBe('grn-3')
      expect(r3.receipt.receiptNumber).toBe('GRN-0003')
    }
  })

  it('disables browser HTTP and localStorage persistence outside Vite development mode', async () => {
    vi.stubEnv('DEV', false)
    const storage = createMemoryStorage()
    const previousValue = '{"seq":9,"receipts":[]}'
    storage.setItem(BROWSER_PURCHASE_STORAGE_KEY, previousValue)
    vi.stubGlobal('localStorage', storage)
    const fetchFn: typeof fetch = vi.fn()

    const session = await resolveBrowserPurchaseSession(
      async () => PRODUCTS,
      { baseUrl: 'http://127.0.0.1:5174', fetchFn }
    )
    expect(session.mode).toBe('browser-memory')
    expect(session.service.supportsConfirmation).toBe(false)
    expect(fetchFn).not.toHaveBeenCalled()

    const draft = await session.service.createDraft(makeDraftInput())
    expect(draft.ok).toBe(true)
    expect(storage.getItem(BROWSER_PURCHASE_STORAGE_KEY)).toBe(previousValue)
  })

  it('handles corrupted, unexpected, and quota-limited localStorage safely without throwing', async () => {
    const storage = createMemoryStorage()
    vi.stubGlobal('localStorage', storage)

    // 1. Corrupt JSON string
    storage.setItem(BROWSER_PURCHASE_STORAGE_KEY, '{not valid json')
    const fromCorrupt = createPurchaseService({ products: PRODUCTS, now: createClock() })
    expect(await fromCorrupt.listReceipts()).toEqual([])
    const createdAfterCorrupt = await fromCorrupt.createDraft(makeDraftInput())
    expect(createdAfterCorrupt.ok).toBe(true)

    // 2. Mixed valid + invalid records in stored array
    const validSample = (await fromCorrupt.listReceipts())[0]
    storage.setItem(
      BROWSER_PURCHASE_STORAGE_KEY,
      JSON.stringify({
        seq: 5,
        receipts: [
          validSample,
          { id: 'bad-1', status: 'unknown-status' },
          null,
          42,
        ],
      })
    )
    const fromMixed = createPurchaseService({ products: PRODUCTS, now: createClock() })
    const mixedList = await fromMixed.listReceipts()
    expect(mixedList).toHaveLength(1)
    expect(mixedList[0].id).toBe(validSample.id)

    const nextAfterMixed = await fromMixed.createDraft(makeDraftInput())
    expect(nextAfterMixed.ok).toBe(true)
    if (nextAfterMixed.ok) {
      expect(nextAfterMixed.receipt.id).toBe('grn-6')
    }

    // 3. Throwing storage.setItem (quota/private mode) degrades cleanly in-session
    const quotaStorage: Storage = {
      ...createMemoryStorage(),
      setItem() {
        throw new DOMException('QuotaExceededError')
      },
    }
    const quotaService = createPurchaseService({
      products: PRODUCTS,
      now: createClock(),
      storage: quotaStorage,
    })
    const createdInQuota = await quotaService.createDraft(makeDraftInput())
    expect(createdInQuota.ok).toBe(true)
    expect(await quotaService.listReceipts()).toHaveLength(1)
  })

  it('renders confirmation action for desktop/HTTP services and disables it for offline browser fallback', async () => {
    const baseService = createPurchaseService({ products: PRODUCTS, now: createClock() })
    const created = await baseService.createDraft(makeDraftInput())
    expect(created.ok).toBe(true)
    if (!created.ok) return

    const httpLikeService = { ...baseService, mode: 'browser-http' as const, supportsConfirmation: true }
    const offlineService = { ...baseService, mode: 'browser-memory' as const, supportsConfirmation: false }

    const httpHtml = renderToStaticMarkup(
      createElement(ReceiptForm, {
        receipt: created.receipt,
        suppliers: [],
        products: PRODUCTS,
        service: httpLikeService,
        onBack: () => {},
        onSaved: () => {},
      })
    )
    expect(httpHtml).toContain('Validate &amp; confirm receipt')
    expect(httpHtml).not.toContain('Desktop SQLite required to confirm receipts into stock')

    const offlineHtml = renderToStaticMarkup(
      createElement(ReceiptForm, {
        receipt: created.receipt,
        suppliers: [],
        products: PRODUCTS,
        service: offlineService,
        onBack: () => {},
        onSaved: () => {},
      })
    )
    expect(offlineHtml).toContain('Desktop SQLite required to confirm receipts into stock')
    expect(offlineHtml).not.toContain('Validate &amp; confirm receipt')

    const offlinePageHtml = renderToStaticMarkup(
      createElement(PurchasesPage, {
        service: offlineService,
        products: PRODUCTS,
      })
    )
    expect(offlinePageHtml).toContain('Browser local storage')
    expect(offlinePageHtml).toContain('desktop required to confirm stock')
  })
})
