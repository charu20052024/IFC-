/* ==========================================================================
   Growth Enzyme WeighPOS — Purchase Receipt Form
   Create/edit a receipt draft, preview totals via calculations.ts, and
   run confirmation validation separately from saving a draft.
   ========================================================================== */

import { useEffect, useMemo, useRef, useState } from 'react'
import {
  Badge,
  Button,
  Dialog,
  Input,
  Select,
} from '../../../design-system/components'
import { formatCurrency } from '../../../shell/formatCurrency'
import {
  computeReceiptTotals,
  formatQtyDiff,
  parseNumber,
  quantityDiff,
  quantityStatus,
} from '../services/calculations'
import type {
  PurchaseMutationResult,
  PurchaseProductInfo,
  PurchaseService,
} from '../services/purchaseService'
import type {
  PurchaseReceipt,
  PurchaseReturnContext,
  QuantityStatus,
  ReceiptDraftInput,
  ReceiptStatus,
  ReceiptValidation,
  Supplier,
  TaxMode,
} from '../types'

interface LineFormRow {
  key: string
  productId: string
  orderedQty: string
  receivedQty: string
  unitCost: string
  taxRate: string
  batchNumber: string
  expiryDate: string
}

export interface ReceiptFormProps {
  receipt: PurchaseReceipt | null
  suppliers: Supplier[]
  products: PurchaseProductInfo[]
  service: PurchaseService
  onBack: () => void
  onSaved: (receipt: PurchaseReceipt, message: string) => void
}

const STATUS_BADGE: Record<
  ReceiptStatus,
  { label: string; variant: 'neutral' | 'secondary' | 'danger' }
> = {
  draft: { label: 'Draft', variant: 'neutral' },
  received: { label: 'Received', variant: 'secondary' },
  cancelled: { label: 'Cancelled', variant: 'danger' },
}

const QTY_STATUS_LABEL: Record<QuantityStatus, string> = {
  exact: 'Exact',
  short: 'Short',
  excess: 'Excess',
  none: 'Unordered',
}

const toNumeric = (raw: string): number =>
  raw.trim() === '' ? 0 : (parseNumber(raw) ?? Number.NaN)

const todayIso = (): string => new Date().toISOString().slice(0, 10)

const emptyLine = (key: string, defaultProductId = ''): LineFormRow => ({
  key,
  productId: defaultProductId,
  orderedQty: '0',
  receivedQty: '0',
  unitCost: '0',
  taxRate: '0',
  batchNumber: '',
  expiryDate: '',
})

const initialLinesFromReceipt = (
  receipt: PurchaseReceipt | null,
  products: PurchaseProductInfo[]
): LineFormRow[] => {
  if (!receipt || receipt.items.length === 0) {
    return [emptyLine('line-1', products[0]?.id ?? '')]
  }
  return receipt.items.map((item, idx) => ({
    key: item.id || `line-${idx + 1}`,
    productId: item.productId,
    orderedQty: String(item.orderedQty),
    receivedQty: String(item.receivedQty),
    unitCost: String(item.unitCost),
    taxRate: String(item.taxRate),
    batchNumber: item.batchNumber,
    expiryDate: item.expiryDate,
  }))
}

const ReceiptForm = ({
  receipt,
  suppliers,
  products,
  service,
  onBack,
  onSaved,
}: ReceiptFormProps) => {
  const isEditing = receipt !== null
  const isReadOnly = receipt !== null && receipt.status !== 'draft'

  const [supplierId, setSupplierId] = useState(
    receipt?.supplierId ?? suppliers[0]?.id ?? ''
  )
  const [supplierInvoiceNo, setSupplierInvoiceNo] = useState(
    receipt?.supplierInvoiceNo ?? ''
  )
  const [invoiceDate, setInvoiceDate] = useState(
    receipt?.invoiceDate ?? todayIso()
  )
  const [receivedDate, setReceivedDate] = useState(
    receipt?.receivedDate ?? todayIso()
  )
  const [purchaseOrderRef, setPurchaseOrderRef] = useState(
    receipt?.purchaseOrderRef ?? ''
  )
  const [notes, setNotes] = useState(receipt?.notes ?? '')
  const [taxMode, setTaxMode] = useState<TaxMode>(
    receipt?.taxMode ?? 'exclusive'
  )
  const [discountRaw, setDiscountRaw] = useState(
    receipt ? String(receipt.discount) : '0'
  )
  const [lines, setLines] = useState<LineFormRow[]>(() =>
    initialLinesFromReceipt(receipt, products)
  )
  const [nextLineKey, setNextLineKey] = useState(() =>
    (receipt?.items.length ?? 1) + 1
  )

  const [validation, setValidation] = useState<ReceiptValidation | null>(null)
  const [validationMode, setValidationMode] = useState<'draft' | 'confirm' | null>(
    null
  )
  const [bridgeError, setBridgeError] = useState<string | null>(null)
  const [submitting, setSubmitting] = useState(false)
  const submittingRef = useRef(false)
  const [confirmDialogOpen, setConfirmDialogOpen] = useState(false)
  const [cancelDialogOpen, setCancelDialogOpen] = useState(false)
  const [returnContext, setReturnContext] = useState<PurchaseReturnContext | null>(null)
  const [returnQuantities, setReturnQuantities] = useState<Record<string, string>>({})
  const [returnReason, setReturnReason] = useState('')
  const [returnError, setReturnError] = useState<string | null>(null)
  const [returnNotice, setReturnNotice] = useState<string | null>(null)
  const [postingReturn, setPostingReturn] = useState(false)

  const productsById = useMemo(
    () => new Map(products.map((p) => [p.id, p])),
    [products]
  )

  useEffect(() => {
    if (!receipt || receipt.status !== 'received') {
      setReturnContext(null)
      return
    }
    let active = true
    void service.getReturnContext(receipt.id).then((context) => {
      if (!active) return
      setReturnContext(context)
      if (context) {
        setReturnQuantities(
          Object.fromEntries(context.lineStates.map((state) => [state.item.id, '0']))
        )
      }
    }).catch((err) => {
      if (active) setReturnError(err instanceof Error ? err.message : 'Failed to load purchase return context')
    })
    return () => {
      active = false
    }
  }, [receipt, service])

  const draftInput: ReceiptDraftInput = useMemo(
    () => ({
      supplierId,
      supplierInvoiceNo,
      invoiceDate,
      receivedDate,
      purchaseOrderRef,
      notes,
      taxMode,
      discount: toNumeric(discountRaw),
      items: lines.map((line) => ({
        productId: line.productId,
        orderedQty: toNumeric(line.orderedQty),
        receivedQty: toNumeric(line.receivedQty),
        unitCost: toNumeric(line.unitCost),
        taxRate: toNumeric(line.taxRate),
        batchNumber: line.batchNumber,
        expiryDate: line.expiryDate,
      })),
    }),
    [
      supplierId,
      supplierInvoiceNo,
      invoiceDate,
      receivedDate,
      purchaseOrderRef,
      notes,
      taxMode,
      discountRaw,
      lines,
    ]
  )

  const computed = useMemo(
    () =>
      computeReceiptTotals(
        draftInput.items.map((item) => ({
          receivedQty: Number.isFinite(item.receivedQty) ? item.receivedQty : 0,
          unitCost: Number.isFinite(item.unitCost) ? item.unitCost : 0,
          taxRate: Number.isFinite(item.taxRate) ? item.taxRate : 0,
        })),
        Number.isFinite(draftInput.discount) ? draftInput.discount : 0,
        draftInput.taxMode
      ),
    [draftInput]
  )

  const fieldError = (key: string): string | undefined =>
    validation?.fieldErrors[key]

  const updateLine = (key: string, patch: Partial<LineFormRow>) => {
    setLines((prev) =>
      prev.map((row) => (row.key === key ? { ...row, ...patch } : row))
    )
  }

  const handleAddLine = () => {
    const key = `line-${nextLineKey}`
    setNextLineKey((n) => n + 1)
    setLines((prev) => [...prev, emptyLine(key, products[0]?.id ?? '')])
  }

  const handleRemoveLine = (key: string) => {
    setLines((prev) => prev.filter((row) => row.key !== key))
  }

  const applyMutationFailure = (
    res: Extract<PurchaseMutationResult, { ok: false }>,
    mode: 'draft' | 'confirm'
  ) => {
    setValidation(res.validation)
    setValidationMode(mode)
  }

  const handleSaveDraft = async () => {
    if (isReadOnly || submitting) return
    setSubmitting(true)
    setBridgeError(null)
    try {
      const res = isEditing
        ? await service.updateDraft(receipt.id, draftInput)
        : await service.createDraft(draftInput)

      if (!res.ok) {
        applyMutationFailure(res, 'draft')
        return
      }

      setValidation(null)
      setValidationMode(null)
      onSaved(
        res.receipt,
        isEditing
          ? `Draft ${res.receipt.receiptNumber} updated`
          : `Draft ${res.receipt.receiptNumber} created`
      )
    } catch (err) {
      setBridgeError(
        err instanceof Error ? err.message : 'Failed to save draft through desktop bridge'
      )
    } finally {
      setSubmitting(false)
    }
  }

  const handleRequestConfirm = async () => {
    if (!receipt || receipt.status !== 'draft' || !service.supportsConfirmation || submittingRef.current) {
      return
    }
    submittingRef.current = true
    setSubmitting(true)
    setBridgeError(null)
    try {
      const check = await service.validateForConfirmation(draftInput)
      if (!check.valid) {
        setValidation(check)
        setValidationMode('confirm')
        return
      }
      setValidation(null)
      setValidationMode(null)
      setConfirmDialogOpen(true)
    } catch (err) {
      setBridgeError(
        err instanceof Error ? err.message : 'Failed to validate receipt for confirmation'
      )
    } finally {
      submittingRef.current = false
      setSubmitting(false)
    }
  }

  const handleConfirmApproved = async () => {
    if (!receipt || receipt.status !== 'draft' || !service.supportsConfirmation || submittingRef.current) {
      return
    }
    submittingRef.current = true
    setSubmitting(true)
    setBridgeError(null)
    try {
      const saved = await service.updateDraft(receipt.id, draftInput)
      if (!saved.ok) {
        setConfirmDialogOpen(false)
        applyMutationFailure(saved, 'confirm')
        return
      }
      const confirmed = await service.confirmReceipt(receipt.id)
      setConfirmDialogOpen(false)
      if (!confirmed.ok) {
        applyMutationFailure(confirmed, 'confirm')
        return
      }
      const confirmNotice =
        service.mode === 'browser-memory'
          ? `Receipt ${confirmed.receipt.receiptNumber} confirmed in session`
          : `Receipt ${confirmed.receipt.receiptNumber} confirmed — inbound stock posted to SQLite ledger`
      onSaved(confirmed.receipt, confirmNotice)
    } catch (err) {
      setConfirmDialogOpen(false)
      setBridgeError(
        err instanceof Error ? err.message : 'Failed to confirm receipt'
      )
    } finally {
      submittingRef.current = false
      setSubmitting(false)
    }
  }

  const handleCancelDraftApproved = async () => {
    if (!receipt || receipt.status !== 'draft' || submitting) return
    setSubmitting(true)
    setBridgeError(null)
    try {
      const res = await service.cancelDraft(receipt.id)
      setCancelDialogOpen(false)
      if (!res.ok) {
        applyMutationFailure(res, 'draft')
        return
      }
      onSaved(res.receipt, `Draft ${res.receipt.receiptNumber} cancelled`)
    } catch (err) {
      setCancelDialogOpen(false)
      setBridgeError(
        err instanceof Error ? err.message : 'Failed to cancel draft through desktop bridge'
      )
    } finally {
      setSubmitting(false)
    }
  }

  const handlePostPurchaseReturn = async () => {
    if (!receipt || receipt.status !== 'received' || !returnContext || postingReturn) return
    setReturnError(null)
    setReturnNotice(null)

    const lines = returnContext.lineStates
      .map((state) => ({
        receiptItemId: state.item.id,
        quantity: toNumeric(returnQuantities[state.item.id] ?? '0'),
      }))
      .filter((line) => Number.isFinite(line.quantity) && line.quantity > 0)

    if (!returnReason.trim()) {
      setReturnError('Enter a supplier return reason')
      return
    }
    if (lines.length === 0) {
      setReturnError('Enter a return quantity for at least one receipt line')
      return
    }

    for (const line of lines) {
      const state = returnContext.lineStates.find((entry) => entry.item.id === line.receiptItemId)
      if (state && line.quantity > state.returnableQty) {
        setReturnError(
          `${state.item.productName}: return quantity exceeds the returnable ${state.returnableQty} ${state.item.unit}`
        )
        return
      }
    }

    setPostingReturn(true)
    try {
      const idempotencyKey =
        globalThis.crypto?.randomUUID?.() ??
        `purchase-return-${receipt.id}-${Date.now()}`
      const result = await service.postReturn({
        idempotencyKey,
        receiptId: receipt.id,
        reason: returnReason.trim(),
        lines,
      })
      setReturnContext(result.context)
      setReturnQuantities(
        Object.fromEntries(result.context.lineStates.map((state) => [state.item.id, '0']))
      )
      setReturnReason('')
      setReturnNotice(
        `${result.returnRecord.returnNumber} ${result.alreadyCommitted ? 'was already recorded' : 'posted'} — ${formatCurrency(result.returnRecord.totalValue)} reversed from inventory`
      )
    } catch (err) {
      setReturnError(err instanceof Error ? err.message : 'Failed to post purchase return')
    } finally {
      setPostingReturn(false)
    }
  }

  const statusBadge = receipt
    ? STATUS_BADGE[receipt.status]
    : STATUS_BADGE.draft

  const headingTitle = !receipt
    ? 'New purchase receipt draft'
    : receipt.status === 'draft'
      ? `Edit draft · ${receipt.receiptNumber}`
      : `Purchase receipt · ${receipt.receiptNumber}`

  const scopeNote =
    service.mode === 'browser-http'
      ? 'Connected to desktop SQLite (127.0.0.1:5174) — saving, cancelling, or confirming persists to the shared desktop database and posts inbound stock on confirm'
      : service.mode === 'desktop-webview'
        ? 'Desktop SQLite — drafts persist locally; confirming marks the receipt received and posts inbound stock to SQLite'
        : 'Browser preview session — drafts save locally; desktop connection required to confirm stock'

  const errorAlertTitle =
    service.mode === 'browser-http'
      ? 'Desktop API connection error'
      : service.mode === 'desktop-webview'
        ? 'Desktop bridge error'
        : 'Save error'

  return (
    <div className="receipt-form">
      <header className="receipt-form__header">
        <div className="receipt-form__header-left">
          <div className="receipt-form__title-row">
            <h2 className="receipt-form__title">{headingTitle}</h2>
            <Badge variant={statusBadge.variant}>{statusBadge.label}</Badge>
          </div>
          <p className="receipt-form__scope-note">{scopeNote}</p>
        </div>
        <Button type="button" variant="ghost" size="md" disabled={submitting} onClick={onBack}>
          Back to receipts
        </Button>
      </header>

      {bridgeError && (
        <div className="receipt-form__validation" role="alert">
          <p className="receipt-form__validation-title">{errorAlertTitle}</p>
          <p className="receipt-form__scope-note">{bridgeError}</p>
        </div>
      )}

      {validation && !validation.valid && (
        <div className="receipt-form__validation" role="alert">
          <p className="receipt-form__validation-title">
            {validationMode === 'confirm'
              ? 'Not ready to confirm receipt — confirmation requires:'
              : 'Cannot save draft — fix these fields:'}
          </p>
          <ul className="receipt-form__validation-list">
            {validation.summary.map((msg, i) => (
              <li key={`${msg}-${i}`}>{msg}</li>
            ))}
          </ul>
        </div>
      )}

      <section className="receipt-form__section" aria-labelledby="sec-receipt-details">
        <div className="receipt-form__section-header">
          <h3 className="receipt-form__section-title" id="sec-receipt-details">
            Supplier and invoice details
          </h3>
          <span className="receipt-form__section-meta">
            Supplier invoice number can be blank on drafts, required to confirm
          </span>
        </div>

        <div className="receipt-form__grid">
          <div className="receipt-form__field">
            <Select
              id="receipt-supplier"
              label="Supplier"
              disabled={isReadOnly}
              value={supplierId}
              onChange={(e) => setSupplierId(e.target.value)}
            >
              <option value="">Select supplier</option>
              {suppliers.map((s) => (
                <option key={s.id} value={s.id}>
                  {s.name} ({s.code})
                </option>
              ))}
            </Select>
            {fieldError('supplierId') && (
              <span className="receipt-form__error" role="alert">
                {fieldError('supplierId')}
              </span>
            )}
          </div>

          <div className="receipt-form__field">
            <Input
              id="receipt-invoice-no"
              label="Supplier invoice no."
              placeholder="e.g. INV-2026-041"
              disabled={isReadOnly}
              error={Boolean(fieldError('supplierInvoiceNo'))}
              value={supplierInvoiceNo}
              onChange={(e) => setSupplierInvoiceNo(e.target.value)}
            />
            {fieldError('supplierInvoiceNo') ? (
              <span className="receipt-form__error" role="alert">
                {fieldError('supplierInvoiceNo')}
              </span>
            ) : (
              <span className="receipt-form__hint">Required for confirmation</span>
            )}
          </div>

          <div className="receipt-form__field">
            <Input
              id="receipt-po-ref"
              label="PO reference (optional)"
              placeholder="e.g. PO-104"
              disabled={isReadOnly}
              value={purchaseOrderRef}
              onChange={(e) => setPurchaseOrderRef(e.target.value)}
            />
          </div>

          <div className="receipt-form__field">
            <Input
              id="receipt-invoice-date"
              label="Invoice date"
              type="date"
              disabled={isReadOnly}
              error={Boolean(fieldError('invoiceDate'))}
              value={invoiceDate}
              onChange={(e) => setInvoiceDate(e.target.value)}
            />
            {fieldError('invoiceDate') && (
              <span className="receipt-form__error" role="alert">
                {fieldError('invoiceDate')}
              </span>
            )}
          </div>

          <div className="receipt-form__field">
            <Input
              id="receipt-received-date"
              label="Received date"
              type="date"
              disabled={isReadOnly}
              error={Boolean(fieldError('receivedDate'))}
              value={receivedDate}
              onChange={(e) => setReceivedDate(e.target.value)}
            />
            {fieldError('receivedDate') && (
              <span className="receipt-form__error" role="alert">
                {fieldError('receivedDate')}
              </span>
            )}
          </div>

          <div className="receipt-form__field">
            <Input
              id="receipt-notes"
              label="Notes (optional)"
              placeholder="Delivery condition or remarks"
              disabled={isReadOnly}
              value={notes}
              onChange={(e) => setNotes(e.target.value)}
            />
          </div>
        </div>
      </section>

      <section className="receipt-form__section" aria-labelledby="sec-receipt-lines">
        <div className="receipt-form__section-header">
          <h3 className="receipt-form__section-title" id="sec-receipt-lines">
            Line items ({lines.length})
          </h3>
          {!isReadOnly && (
            <Button
              type="button"
              variant="secondary"
              size="sm"
              onClick={handleAddLine}
            >
              Add line
            </Button>
          )}
        </div>

        <div className="receipt-lines">
          {fieldError('items') && (
            <span className="receipt-form__error" role="alert">
              {fieldError('items')}
            </span>
          )}

          {lines.map((line, index) => {
            const product = productsById.get(line.productId)
            const ordered = toNumeric(line.orderedQty)
            const received = toNumeric(line.receivedQty)
            const status = quantityStatus(
              Number.isFinite(ordered) ? ordered : 0,
              Number.isFinite(received) ? received : 0
            )
            const diff = quantityDiff(
              Number.isFinite(ordered) ? ordered : 0,
              Number.isFinite(received) ? received : 0
            )
            const lineComputed = computed.lines[index] ?? {
              lineTotal: 0,
              taxAmount: 0,
            }

            const pidErr = fieldError(`items.${index}.productId`)
            const ordErr = fieldError(`items.${index}.orderedQty`)
            const recErr = fieldError(`items.${index}.receivedQty`)
            const costErr = fieldError(`items.${index}.unitCost`)
            const taxErr = fieldError(`items.${index}.taxRate`)
            const expErr = fieldError(`items.${index}.expiryDate`)

            return (
              <div className="receipt-line" key={line.key}>
                <div className="receipt-line__top">
                  <span className="receipt-line__index">
                    Line {index + 1}
                    {product ? ` · ${product.sku} (${product.unit})` : ''}
                  </span>
                  <div className="receipt-line__badges">
                    <span
                      className={`receipt-line__qty-badge receipt-line__qty-badge--${status}`}
                    >
                      {QTY_STATUS_LABEL[status]}
                      {status !== 'none' && status !== 'exact'
                        ? ` (${formatQtyDiff(diff)})`
                        : ''}
                    </span>
                    {!isReadOnly && lines.length > 1 && (
                      <Button
                        type="button"
                        variant="ghost"
                        size="sm"
                        onClick={() => handleRemoveLine(line.key)}
                      >
                        Remove
                      </Button>
                    )}
                  </div>
                </div>

                <div className="receipt-line__grid">
                  <div className="receipt-form__field">
                    <Select
                      id={`line-${line.key}-product`}
                      label="Product"
                      disabled={isReadOnly}
                      value={line.productId}
                      onChange={(e) =>
                        updateLine(line.key, { productId: e.target.value })
                      }
                    >
                      <option value="">Select product</option>
                      {products.map((p) => (
                        <option key={p.id} value={p.id}>
                          {p.nameEn} ({p.sku})
                        </option>
                      ))}
                    </Select>
                    {pidErr && (
                      <span className="receipt-form__error" role="alert">
                        {pidErr}
                      </span>
                    )}
                  </div>

                  <div className="receipt-form__field">
                    <Input
                      id={`line-${line.key}-ordered`}
                      label="Ordered qty"
                      type="number"
                      min="0"
                      step="0.001"
                      disabled={isReadOnly}
                      error={Boolean(ordErr)}
                      value={line.orderedQty}
                      onChange={(e) =>
                        updateLine(line.key, { orderedQty: e.target.value })
                      }
                    />
                    {ordErr && (
                      <span className="receipt-form__error" role="alert">
                        {ordErr}
                      </span>
                    )}
                  </div>

                  <div className="receipt-form__field">
                    <Input
                      id={`line-${line.key}-received`}
                      label="Received qty"
                      type="number"
                      min="0"
                      step="0.001"
                      disabled={isReadOnly}
                      error={Boolean(recErr)}
                      value={line.receivedQty}
                      onChange={(e) =>
                        updateLine(line.key, { receivedQty: e.target.value })
                      }
                    />
                    {recErr && (
                      <span className="receipt-form__error" role="alert">
                        {recErr}
                      </span>
                    )}
                  </div>

                  <div className="receipt-form__field">
                    <Input
                      id={`line-${line.key}-cost`}
                      label="Unit cost (₹)"
                      type="number"
                      min="0"
                      step="0.01"
                      disabled={isReadOnly}
                      error={Boolean(costErr)}
                      value={line.unitCost}
                      onChange={(e) =>
                        updateLine(line.key, { unitCost: e.target.value })
                      }
                    />
                    {costErr && (
                      <span className="receipt-form__error" role="alert">
                        {costErr}
                      </span>
                    )}
                  </div>

                  <div className="receipt-form__field">
                    <Input
                      id={`line-${line.key}-tax`}
                      label="Tax %"
                      type="number"
                      min="0"
                      max="100"
                      step="0.01"
                      disabled={isReadOnly}
                      error={Boolean(taxErr)}
                      value={line.taxRate}
                      onChange={(e) =>
                        updateLine(line.key, { taxRate: e.target.value })
                      }
                    />
                    {taxErr && (
                      <span className="receipt-form__error" role="alert">
                        {taxErr}
                      </span>
                    )}
                  </div>

                  <div className="receipt-form__field">
                    <Input
                      id={`line-${line.key}-batch`}
                      label="Batch no."
                      placeholder="Optional"
                      disabled={isReadOnly}
                      value={line.batchNumber}
                      onChange={(e) =>
                        updateLine(line.key, { batchNumber: e.target.value })
                      }
                    />
                  </div>

                  <div className="receipt-form__field">
                    <Input
                      id={`line-${line.key}-expiry`}
                      label={
                        product?.expiryTracking ? 'Expiry date (required)' : 'Expiry date'
                      }
                      type="date"
                      disabled={isReadOnly}
                      error={Boolean(expErr)}
                      value={line.expiryDate}
                      onChange={(e) =>
                        updateLine(line.key, { expiryDate: e.target.value })
                      }
                    />
                    {expErr && (
                      <span className="receipt-form__error" role="alert">
                        {expErr}
                      </span>
                    )}
                  </div>
                </div>

                <div className="receipt-line__footer">
                  <span className="receipt-form__hint">
                    {product?.expiryTracking
                      ? 'Expiry tracking enabled — date required to confirm'
                      : 'Standard receiving line'}
                  </span>
                  <div className="receipt-line__amounts">
                    <span>Tax: {formatCurrency(lineComputed.taxAmount)}</span>
                    <span className="receipt-line__total">
                      Line total: {formatCurrency(lineComputed.lineTotal)}
                    </span>
                  </div>
                </div>
              </div>
            )
          })}
        </div>
      </section>

      <section className="receipt-form__section" aria-labelledby="sec-receipt-totals">
        <div className="receipt-form__section-header">
          <h3 className="receipt-form__section-title" id="sec-receipt-totals">
            Tax and totals
          </h3>
          <span className="receipt-form__section-meta">
            Calculated in integer paise and reconciled to line totals
          </span>
        </div>

        <div className="receipt-summary">
          <div className="receipt-summary__controls">
            <div className="receipt-form__field">
              <span className="input-label">Tax mode</span>
              <div className="segmented" role="radiogroup" aria-label="Tax mode">
                {(
                  [
                    ['exclusive', 'Tax exclusive'],
                    ['inclusive', 'Tax inclusive'],
                  ] as const
                ).map(([mode, label]) => (
                  <button
                    key={mode}
                    type="button"
                    role="radio"
                    aria-checked={taxMode === mode}
                    disabled={isReadOnly}
                    className={`segmented__option ${
                      taxMode === mode ? 'segmented__option--active' : ''
                    }`}
                    onClick={() => setTaxMode(mode)}
                  >
                    {label}
                  </button>
                ))}
              </div>
            </div>

            <div className="receipt-form__field">
              <Input
                id="receipt-discount"
                label="Invoice discount (₹)"
                type="number"
                min="0"
                step="0.01"
                disabled={isReadOnly}
                error={Boolean(fieldError('discount'))}
                value={discountRaw}
                onChange={(e) => setDiscountRaw(e.target.value)}
              />
              {fieldError('discount') && (
                <span className="receipt-form__error" role="alert">
                  {fieldError('discount')}
                </span>
              )}
            </div>
          </div>

          <div className="receipt-summary__totals">
            <div className="receipt-summary__row">
              <span className="receipt-summary__label">Subtotal</span>
              <span className="receipt-summary__value">
                {formatCurrency(computed.totals.subtotal)}
              </span>
            </div>
            <div className="receipt-summary__row">
              <span className="receipt-summary__label">Discount</span>
              <span className="receipt-summary__value">
                −{formatCurrency(computed.totals.discount)}
              </span>
            </div>
            <div className="receipt-summary__row">
              <span className="receipt-summary__label">Taxable base</span>
              <span className="receipt-summary__value">
                {formatCurrency(computed.totals.taxable)}
              </span>
            </div>
            <div className="receipt-summary__row">
              <span className="receipt-summary__label">
                Tax ({taxMode === 'inclusive' ? 'included' : 'added'})
              </span>
              <span className="receipt-summary__value">
                {formatCurrency(computed.totals.taxTotal)}
              </span>
            </div>
            <div className="receipt-summary__row receipt-summary__row--grand">
              <span className="receipt-summary__label">Grand total</span>
              <span className="receipt-summary__value">
                {formatCurrency(computed.totals.grandTotal)}
              </span>
            </div>
          </div>
        </div>
      </section>

      {receipt?.status === 'received' && (
        <section className="receipt-form__section" aria-labelledby="sec-purchase-return">
          <div className="receipt-form__section-header">
            <h3 className="receipt-form__section-title" id="sec-purchase-return">
              Supplier return
            </h3>
            <span className="receipt-form__section-meta">
              Partial or full return · original receipt lots only
            </span>
          </div>

          <div className="purchase-return">
            {returnError && (
              <div className="purchase-return__notice purchase-return__notice--error" role="alert">
                {returnError}
              </div>
            )}
            {returnNotice && (
              <div className="purchase-return__notice" role="status">
                {returnNotice}
              </div>
            )}

            {returnContext ? (
              <>
                <div className="purchase-return__summary">
                  <span>
                    Returned: <strong>{returnContext.totalReturnedQuantity}</strong>
                  </span>
                  <span>
                    Value reversed: <strong>{formatCurrency(returnContext.totalReturnedValue)}</strong>
                  </span>
                </div>

                <div className="purchase-return__lines">
                  {returnContext.lineStates.map((state) => (
                    <div className="purchase-return__line" key={state.item.id}>
                      <div>
                        <strong>{state.item.productName}</strong>
                        <span>{state.item.sku} · {state.item.batchNumber || 'No batch'} · on hand {state.onHandQty} {state.item.unit}</span>
                      </div>
                      <div className="purchase-return__quantity">
                        <Input
                          id={`purchase-return-${state.item.id}`}
                          label={`Return qty (${state.item.unit})`}
                          type="number"
                          min="0"
                          max={state.returnableQty}
                          step="0.001"
                          disabled={state.returnableQty <= 0 || postingReturn}
                          value={returnQuantities[state.item.id] ?? '0'}
                          onChange={(e) =>
                            setReturnQuantities((current) => ({
                              ...current,
                              [state.item.id]: e.target.value,
                            }))
                          }
                        />
                        <span className="receipt-form__hint">
                          Returnable {state.returnableQty} {state.item.unit}
                        </span>
                      </div>
                    </div>
                  ))}
                </div>

                <div className="purchase-return__footer">
                  <Input
                    id="purchase-return-reason"
                    label="Supplier return reason"
                    placeholder="Damaged, wrong product, or rejected quality"
                    value={returnReason}
                    disabled={postingReturn}
                    onChange={(e) => setReturnReason(e.target.value)}
                  />
                  <Button
                    type="button"
                    variant="primary"
                    size="md"
                    disabled={
                      postingReturn ||
                      !returnContext.lineStates.some((state) => state.returnableQty > 0)
                    }
                    onClick={() => void handlePostPurchaseReturn()}
                  >
                    {postingReturn ? 'Posting return…' : 'Post supplier return'}
                  </Button>
                </div>
              </>
            ) : (
              <p className="purchase-return__loading">Loading returnable receipt lines…</p>
            )}
          </div>
        </section>
      )}

      <footer className="receipt-form__footer">
        <div className="receipt-form__footer-group">
          <Button type="button" variant="ghost" size="md" disabled={submitting} onClick={onBack}>
            {isReadOnly ? 'Back to receipts' : 'Cancel'}
          </Button>
          {receipt && receipt.status === 'draft' && (
            <Button
              type="button"
              variant="ghost"
              size="md"
              disabled={submitting}
              onClick={() => setCancelDialogOpen(true)}
            >
              Cancel draft
            </Button>
          )}
        </div>

        {!isReadOnly && (
          <div className="receipt-form__footer-group">
            <Button
              type="button"
              variant={isEditing && service.supportsConfirmation ? 'secondary' : 'primary'}
              size="md"
              isLoading={submitting}
              onClick={() => void handleSaveDraft()}
            >
              {isEditing ? 'Save draft changes' : 'Save draft'}
            </Button>

            {isEditing && service.supportsConfirmation ? (
              <div className="receipt-form__confirm-box">
                <Button
                  type="button"
                  variant="primary"
                  size="md"
                  disabled={submitting}
                  onClick={() => void handleRequestConfirm()}
                >
                  Validate &amp; confirm receipt
                </Button>
              </div>
            ) : (
              <span className="receipt-form__hint">
                {service.mode === 'browser-memory' && !service.supportsConfirmation
                  ? 'Desktop SQLite required to confirm receipts into stock'
                  : 'Save draft first before confirming'}
              </span>
            )}
          </div>
        )}
      </footer>

      <Dialog
        open={confirmDialogOpen}
        onClose={() => {
          if (!submitting) setConfirmDialogOpen(false)
        }}
        title="Confirm purchase receipt?"
        description={
          receipt
            ? service.mode === 'browser-memory'
              ? `Marks ${receipt.receiptNumber} as Received in this session.`
              : `Marks ${receipt.receiptNumber} as Received in desktop SQLite and posts inbound stock movements to inventory.`
            : undefined
        }
        cancelLabel="Keep as draft"
        confirmLabel="Confirm receipt"
        confirmVariant="primary"
        onConfirm={() => void handleConfirmApproved()}
      >
        <p className="receipt-form__scope-note">
          Once confirmed, this receipt becomes read-only. Grand total:{' '}
          <strong>{formatCurrency(computed.totals.grandTotal)}</strong>.
        </p>
      </Dialog>

      <Dialog
        open={cancelDialogOpen}
        onClose={() => {
          if (!submitting) setCancelDialogOpen(false)
        }}
        title="Cancel this draft?"
        description={
          receipt
            ? `Marks draft ${receipt.receiptNumber} as Cancelled.`
            : undefined
        }
        cancelLabel="Keep draft"
        confirmLabel="Cancel draft"
        confirmVariant="danger"
        onConfirm={() => void handleCancelDraftApproved()}
      >
        <p className="receipt-form__scope-note">
          Cancelled drafts remain visible in the receipt list as read-only.
        </p>
      </Dialog>
    </div>
  )
}

ReceiptForm.displayName = 'ReceiptForm'
export default ReceiptForm
