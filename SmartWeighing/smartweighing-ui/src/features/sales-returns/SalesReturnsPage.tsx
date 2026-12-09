/* ==========================================================================
   Growth Enzyme WeighPOS — Sales Returns Page
   Looks up completed POS invoices from SQLite, calculates integer-paise
   proportional refunds, validates cumulative returnable limits, restocks only
   non-expired resellable goods, and prints a committed return receipt.
   ========================================================================== */

import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Badge, Button, Input, Select } from '../../design-system/components'
import { formatCurrency } from '../../shell/formatCurrency'
import {
  computeReturnRefundPreview,
  createDesktopSalesReturnService,
  createReturnRequestId,
  validateReturnDraft,
  type SalesReturnService,
} from './services/salesReturnService'
import type {
  PostSaleReturnInput,
  PostSaleReturnResult,
  RefundMethod,
  ReturnCondition,
  SaleReturnContextDto,
  SaleSummaryDto,
} from './types'
import './salesReturns.css'

export interface SalesReturnsPageProps {
  initialSales?: readonly SaleSummaryDto[]
  service?: SalesReturnService
  desktopMode?: boolean
  apiError?: string | null
  onReconnectDesktop?: () => void
  onReturnCommitted?: (result: PostSaleReturnResult) => void
}

interface LineDraftRow {
  quantityRaw: string
  condition: ReturnCondition
  reason: string
}

const CONDITION_OPTIONS: { value: ReturnCondition; label: string }[] = [
  { value: 'resellable', label: 'Resellable (restock)' },
  { value: 'damaged', label: 'Damaged (waste — no restock)' },
  { value: 'spoiled', label: 'Spoiled (waste — no restock)' },
  { value: 'expired', label: 'Expired (waste — no restock)' },
]

const REFUND_METHOD_OPTIONS: { value: RefundMethod; label: string }[] = [
  { value: 'original', label: 'Original payment method' },
  { value: 'cash', label: 'Cash' },
  { value: 'upi', label: 'UPI' },
  { value: 'card', label: 'Card' },
]

function formatQty(qty: number, unit: string): string {
  const rounded = Math.round(qty * 1000) / 1000
  return `${rounded} ${unit}`
}

function formatTimestamp(iso: string): string {
  const parsed = new Date(iso)
  if (Number.isNaN(parsed.getTime())) return iso
  return parsed.toLocaleString(undefined, {
    year: 'numeric',
    month: 'short',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
  })
}

function buildEmptyLineDrafts(context: SaleReturnContextDto): Record<string, LineDraftRow> {
  const map: Record<string, LineDraftRow> = {}
  for (const state of context.lineStates) {
    map[state.saleLineId] = {
      quantityRaw: '',
      condition: 'resellable',
      reason: '',
    }
  }
  return map
}

const SalesReturnsPage = ({
  initialSales = [],
  service: externalService,
  desktopMode: desktopModeOverride,
  apiError,
  onReconnectDesktop,
  onReturnCommitted,
}: SalesReturnsPageProps) => {
  const service = useMemo(
    () => externalService ?? createDesktopSalesReturnService(),
    [externalService]
  )
  const isDesktopAvailable = desktopModeOverride ?? service.isDesktopAvailable

  const [searchQuery, setSearchQuery] = useState('')
  const [loadedSales, setLoadedSales] = useState<SaleSummaryDto[] | null>(null)
  const sales = useMemo(() => loadedSales ?? [...initialSales], [loadedSales, initialSales])
  const [listLoading, setListLoading] = useState(false)
  const [listError, setListError] = useState<string | null>(null)

  const [selectedSaleId, setSelectedSaleId] = useState<string | null>(null)
  const [context, setContext] = useState<SaleReturnContextDto | null>(null)
  const [contextLoading, setContextLoading] = useState(false)
  const [contextError, setContextError] = useState<string | null>(null)

  const [lineDrafts, setLineDrafts] = useState<Record<string, LineDraftRow>>({})
  const [refundMethod, setRefundMethod] = useState<RefundMethod>('original')
  const [requestId, setRequestId] = useState(() => createReturnRequestId())

  const [validationErrors, setValidationErrors] = useState<string[]>([])
  const [lineErrors, setLineErrors] = useState<Record<string, string>>({})
  const [submitError, setSubmitError] = useState<string | null>(null)
  const [submitting, setSubmitting] = useState(false)
  const [committedResult, setCommittedResult] = useState<PostSaleReturnResult | null>(null)

  const submittingRef = useRef(false)
  const initialFetchedRef = useRef(false)

  const loadSalesList = useCallback(
    async (query: string) => {
      if (!isDesktopAvailable) return
      setListLoading(true)
      setListError(null)
      try {
        const list = await service.listSales(query, 50)
        setLoadedSales(list)
      } catch (err) {
        setListError(
          err instanceof Error ? err.message : 'Could not load invoices from SQLite.'
        )
      } finally {
        setListLoading(false)
      }
    },
    [isDesktopAvailable, service]
  )

  useEffect(() => {
    if (!isDesktopAvailable || initialFetchedRef.current) return
    if (initialSales.length > 0) {
      initialFetchedRef.current = true
      return
    }
    initialFetchedRef.current = true
    let active = true
    void (async () => {
      try {
        const list = await service.listSales('', 50)
        if (!active) return
        setLoadedSales(list)
        setListError(null)
      } catch (err) {
        if (!active) return
        setListError(
          err instanceof Error ? err.message : 'Could not load invoices from SQLite.'
        )
      }
    })()
    return () => {
      active = false
    }
  }, [initialSales.length, isDesktopAvailable, service])

  const handleSelectInvoice = useCallback(
    async (saleIdOrInvoice: string) => {
      if (!isDesktopAvailable) return
      setSelectedSaleId(saleIdOrInvoice)
      setContextLoading(true)
      setContextError(null)
      setValidationErrors([])
      setLineErrors({})
      setSubmitError(null)
      setCommittedResult(null)
      setRequestId(createReturnRequestId())

      try {
        const loaded = await service.getSale(saleIdOrInvoice)
        setSelectedSaleId(loaded.sale.id)
        setContext(loaded)
        setLineDrafts(buildEmptyLineDrafts(loaded))
      } catch (err) {
        setContext(null)
        setLineDrafts({})
        setContextError(
          err instanceof Error ? err.message : 'Could not load invoice details.'
        )
      } finally {
        setContextLoading(false)
      }
    },
    [isDesktopAvailable, service]
  )

  const handleSearchSubmit = (e: React.FormEvent) => {
    e.preventDefault()
    void loadSalesList(searchQuery)
  }

  const updateLineDraft = (
    saleLineId: string,
    patch: Partial<LineDraftRow>
  ) => {
    setLineDrafts((prev) => ({
      ...prev,
      [saleLineId]: {
        quantityRaw: prev[saleLineId]?.quantityRaw ?? '',
        condition: prev[saleLineId]?.condition ?? 'resellable',
        reason: prev[saleLineId]?.reason ?? '',
        ...patch,
      },
    }))
    setValidationErrors([])
    setLineErrors((prev) => {
      if (!prev[saleLineId]) return prev
      const next = { ...prev }
      delete next[saleLineId]
      return next
    })
    if (submitError !== null) {
      setRequestId(createReturnRequestId())
      setSubmitError(null)
    }
  }

  const activeDraftLines = useMemo(() => {
    if (!context) return []
    return context.lineStates
      .map((state) => {
        const row = lineDrafts[state.saleLineId]
        const qty = Number(row?.quantityRaw ?? '')
        if (!Number.isFinite(qty) || qty <= 0) return null
        return {
          saleLineId: state.saleLineId,
          quantity: qty,
          condition: row?.condition ?? 'resellable',
          reason: row?.reason ?? '',
        }
      })
      .filter((x): x is NonNullable<typeof x> => x !== null)
  }, [context, lineDrafts])

  const refundPreview = useMemo(
    () =>
      context
        ? computeReturnRefundPreview(context.lineStates, activeDraftLines)
        : { totalRefundPaise: 0, totalRefundRupees: 0, byLineId: {} },
    [context, activeDraftLines]
  )

  const handleResetDraft = () => {
    if (!context) return
    setLineDrafts(buildEmptyLineDrafts(context))
    setRefundMethod('original')
    setRequestId(createReturnRequestId())
    setValidationErrors([])
    setLineErrors({})
    setSubmitError(null)
  }

  const handlePostReturn = async () => {
    if (!isDesktopAvailable || !context || submittingRef.current) return

    const payload: PostSaleReturnInput = {
      idempotencyKey: requestId,
      saleId: context.sale.id,
      refundMethod,
      lines: activeDraftLines,
    }

    const validation = validateReturnDraft(payload, context.lineStates)
    if (!validation.valid) {
      setValidationErrors(validation.errors)
      setLineErrors(validation.lineErrors)
      return
    }

    submittingRef.current = true
    setSubmitting(true)
    setSubmitError(null)

    try {
      const outcome = await service.postReturn(payload)
      if (!outcome.ok) {
        setSubmitError(outcome.error.message)
        return
      }

      setCommittedResult(outcome.result)
      setContext(outcome.result.context)
      setLineDrafts(buildEmptyLineDrafts(outcome.result.context))
      setRequestId(createReturnRequestId())
      setValidationErrors([])
      setLineErrors({})

      setLoadedSales((prev) =>
        (prev ?? [...initialSales]).map((s) =>
          s.id === outcome.result.context.sale.id
            ? outcome.result.context.sale
            : s
        )
      )

      onReturnCommitted?.(outcome.result)
    } finally {
      submittingRef.current = false
      setSubmitting(false)
    }
  }

  const modeBadge =
    service.mode === 'desktop-webview'
      ? { label: 'Desktop SQLite', variant: 'primary' as const }
      : service.mode === 'browser-http'
        ? { label: 'Connected to desktop SQLite', variant: 'primary' as const }
        : { label: 'Desktop required', variant: 'danger' as const }

  const hasReturnableLines = Boolean(
    context && context.lineStates.some((line) => line.returnableQty > 0)
  )

  return (
    <div className="sales-returns-page">
      <header className="sales-returns-header sales-returns-no-print">
        <div className="sales-returns-header__heading">
          <div className="sales-returns-header__title-row">
            <h1 className="sales-returns-header__title">Sales returns &amp; refunds</h1>
            <Badge variant={modeBadge.variant}>{modeBadge.label}</Badge>
          </div>
          <p className="sales-returns-header__subtitle">
            Look up a completed POS invoice, choose condition per line, and commit refunds
            against the SQLite ledger. Resellable items restock original lots; spoiled,
            damaged, or expired items record waste without increasing sellable stock.
          </p>
        </div>
        {isDesktopAvailable && (
          <Button
            type="button"
            variant="secondary"
            size="sm"
            onClick={() => void loadSalesList(searchQuery)}
            disabled={listLoading}
          >
            Refresh invoices
          </Button>
        )}
      </header>

      {!isDesktopAvailable && (
        <div
          className="sales-returns-banner sales-returns-banner--error sales-returns-no-print"
          role="alert"
        >
          <span>
            <strong>Desktop required:</strong>{' '}
            {apiError ||
              'Start SmartWeighing.Desktop on this machine to process sales returns, refunds, and lot restocking.'}
          </span>
          {onReconnectDesktop && (
            <Button type="button" variant="secondary" size="sm" onClick={onReconnectDesktop}>
              Reconnect desktop
            </Button>
          )}
        </div>
      )}

      {committedResult && (
        <section
          className="sales-returns-receipt"
          aria-label={`Return receipt ${committedResult.returnRecord.returnNumber}`}
        >
          <div className="sales-returns-receipt__head">
            <div>
              <Badge variant="primary">
                {committedResult.alreadyCommitted
                  ? 'Return receipt (already recorded)'
                  : 'Return recorded'}
              </Badge>
              <h2 className="sales-returns-card__title" style={{ marginTop: 8 }}>
                Return Receipt {committedResult.returnRecord.returnNumber}
              </h2>
              <p className="sales-returns-header__subtitle">
                Invoice {committedResult.returnRecord.invoiceNumber} •{' '}
                {committedResult.returnRecord.customerName}
              </p>
            </div>
            <div className="sales-returns-footer__actions sales-returns-no-print">
              <Button
                type="button"
                variant="secondary"
                size="sm"
                onClick={() => {
                  if (typeof window !== 'undefined' && typeof window.print === 'function') {
                    window.print()
                  }
                }}
              >
                Print return receipt
              </Button>
              <Button
                type="button"
                variant="secondary"
                size="sm"
                onClick={() => setCommittedResult(null)}
              >
                Dismiss
              </Button>
            </div>
          </div>

          <div className="sales-returns-receipt__meta">
            <div>
              <div className="sales-returns-stat__label">Total refund</div>
              <div className="sales-returns-stat__value">
                {formatCurrency(committedResult.returnRecord.totalRefund)}
              </div>
            </div>
            <div>
              <div className="sales-returns-stat__label">Refund method</div>
              <div className="sales-returns-stat__value">
                {committedResult.returnRecord.refundMethod.toUpperCase()}
              </div>
            </div>
            <div>
              <div className="sales-returns-stat__label">Recorded at</div>
              <div className="sales-returns-stat__value">
                {formatTimestamp(committedResult.returnRecord.createdAt)}
              </div>
            </div>
          </div>

          <div className="sales-returns-table-wrap">
            <table className="sales-returns-table">
              <thead>
                <tr>
                  <th>Product</th>
                  <th className="sales-returns-num">Returned qty</th>
                  <th>Condition &amp; disposition</th>
                  <th>Reason</th>
                  <th className="sales-returns-num">Refund</th>
                </tr>
              </thead>
              <tbody>
                {committedResult.returnRecord.lines.map((line) => (
                  <tr key={line.id}>
                    <td>
                      <div className="sales-returns-line-product">{line.productName}</div>
                      <div className="sales-returns-line-sku">{line.sku}</div>
                    </td>
                    <td className="sales-returns-num">
                      {formatQty(line.quantity, line.unit)}
                    </td>
                    <td>
                      <Badge variant={line.disposition === 'sellable' ? 'primary' : 'danger'}>
                        {line.condition} ({line.disposition === 'sellable' ? 'restocked' : 'waste'})
                      </Badge>
                    </td>
                    <td>{line.reason}</td>
                    <td className="sales-returns-num">{formatCurrency(line.refundAmount)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          {committedResult.restockedAllocations.length > 0 && (
            <p className="sales-returns-header__subtitle">
              Restocked lots:{' '}
              {committedResult.restockedAllocations
                .map(
                  (a) =>
                    `${a.quantity} (${a.batchNumber || 'no batch'}${a.expiryDate ? `, exp ${a.expiryDate}` : ''})`
                )
                .join(' · ')}
            </p>
          )}
        </section>
      )}

      <div className="sales-returns-grid sales-returns-no-print">
        <aside className="sales-returns-card" aria-label="Invoice lookup">
          <div className="sales-returns-card__head">
            <h2 className="sales-returns-card__title">Completed invoices</h2>
            <span className="sales-returns-card__meta">{sales.length} shown</span>
          </div>

          <form className="sales-returns-search" onSubmit={handleSearchSubmit}>
            <Input
              label="Invoice number or customer"
              placeholder="Search WP-0001 or customer name…"
              value={searchQuery}
              onChange={(e) => setSearchQuery(e.target.value)}
              disabled={!isDesktopAvailable}
            />
            <Button
              type="submit"
              variant="secondary"
              disabled={!isDesktopAvailable || listLoading}
            >
              Find
            </Button>
          </form>

          {listError && (
            <div className="sales-returns-banner sales-returns-banner--error" role="alert">
              {listError}
            </div>
          )}

          {sales.length === 0 ? (
            <div className="sales-returns-empty">
              {isDesktopAvailable
                ? 'No matching completed POS invoices found.'
                : 'Connect to SmartWeighing.Desktop to search completed invoices.'}
            </div>
          ) : (
            <div className="sales-returns-invoice-list">
              {sales.map((sale) => {
                const isSelected = sale.id === selectedSaleId
                return (
                  <button
                    key={sale.id}
                    type="button"
                    className={`sales-returns-invoice-item ${
                      isSelected ? 'sales-returns-invoice-item--selected' : ''
                    }`}
                    onClick={() => void handleSelectInvoice(sale.id)}
                    disabled={!isDesktopAvailable}
                  >
                    <div className="sales-returns-invoice-item__top">
                      <span className="sales-returns-invoice-item__number">
                        {sale.invoiceNumber}
                      </span>
                      <span className="sales-returns-invoice-item__total">
                        {formatCurrency(sale.grandTotal)}
                      </span>
                    </div>
                    <div className="sales-returns-invoice-item__sub">
                      <span>{sale.customerName}</span>
                      <span>
                        {sale.returnCount > 0
                          ? `${sale.returnCount} return(s) · ${formatCurrency(sale.totalRefunded)} refunded`
                          : `${sale.lineCount} item(s) · ${sale.paymentMethod.toUpperCase()}`}
                      </span>
                    </div>
                  </button>
                )
              })}
            </div>
          )}
        </aside>

        <main className="sales-returns-card" aria-label="Return builder">
          {contextLoading ? (
            <div className="sales-returns-empty" role="status">
              Loading invoice details…
            </div>
          ) : contextError ? (
            <div className="sales-returns-banner sales-returns-banner--error" role="alert">
              {contextError}
            </div>
          ) : !context ? (
            <div className="sales-returns-empty">
              Select a completed POS invoice on the left to review sold quantities, enter
              return quantities, and post a refund.
            </div>
          ) : (
            <>
              <div className="sales-returns-card__head">
                <div>
                  <h2 className="sales-returns-card__title">
                    Invoice {context.sale.invoiceNumber} — {context.sale.customerName}
                  </h2>
                  <p className="sales-returns-header__subtitle">
                    Paid by {context.sale.paymentMethod.toUpperCase()} on{' '}
                    {formatTimestamp(context.sale.createdAt)} · Request {requestId}
                  </p>
                </div>
                <Badge variant={hasReturnableLines ? 'primary' : 'neutral'}>
                  {hasReturnableLines ? 'Returnable' : 'Fully returned'}
                </Badge>
              </div>

              <div className="sales-returns-summary-strip">
                <div className="sales-returns-stat">
                  <span className="sales-returns-stat__label">Invoice net total</span>
                  <span className="sales-returns-stat__value">
                    {formatCurrency(context.sale.grandTotal)}
                  </span>
                </div>
                <div className="sales-returns-stat">
                  <span className="sales-returns-stat__label">Already refunded</span>
                  <span className="sales-returns-stat__value">
                    {formatCurrency(context.totalRefunded)}
                  </span>
                </div>
                <div className="sales-returns-stat">
                  <span className="sales-returns-stat__label">Remaining refundable</span>
                  <span className="sales-returns-stat__value">
                    {formatCurrency(context.remainingRefundable)}
                  </span>
                </div>
                <div className="sales-returns-stat">
                  <span className="sales-returns-stat__label">Discount / tax</span>
                  <span className="sales-returns-stat__value">
                    −{formatCurrency(context.sale.discount)} / +
                    {formatCurrency(context.sale.taxTotal)}
                  </span>
                </div>
              </div>

              {validationErrors.length > 0 && (
                <div className="sales-returns-banner sales-returns-banner--error" role="alert">
                  {validationErrors.join(' ')}
                </div>
              )}

              {submitError && (
                <div className="sales-returns-banner sales-returns-banner--error" role="alert">
                  {submitError}
                </div>
              )}

              <div className="sales-returns-table-wrap">
                <table className="sales-returns-table">
                  <thead>
                    <tr>
                      <th>Product</th>
                      <th className="sales-returns-num">Sold</th>
                      <th className="sales-returns-num">Returned</th>
                      <th className="sales-returns-num">Remaining</th>
                      <th className="sales-returns-num">Net paid</th>
                      <th>Return qty</th>
                      <th>Condition</th>
                      <th>Reason</th>
                      <th className="sales-returns-num">Est. refund</th>
                    </tr>
                  </thead>
                  <tbody>
                    {context.lineStates.map((line) => {
                      const draft = lineDrafts[line.saleLineId] ?? {
                        quantityRaw: '',
                        condition: 'resellable' as ReturnCondition,
                        reason: '',
                      }
                      const err = lineErrors[line.saleLineId]
                      const linePreview = refundPreview.byLineId[line.saleLineId]
                      const disabledLine = !isDesktopAvailable || line.returnableQty <= 0

                      return (
                        <tr key={line.saleLineId}>
                          <td>
                            <div className="sales-returns-line-product">
                              {line.productName}
                            </div>
                            <div className="sales-returns-line-sku">{line.sku}</div>
                            {err && (
                              <p className="sales-returns-line-error" role="alert">
                                {err}
                              </p>
                            )}
                          </td>
                          <td className="sales-returns-num">
                            {formatQty(line.soldQty, line.unit)}
                          </td>
                          <td className="sales-returns-num">
                            {formatQty(line.returnedQty, line.unit)}
                          </td>
                          <td className="sales-returns-num">
                            {formatQty(line.returnableQty, line.unit)}
                          </td>
                          <td className="sales-returns-num">
                            {formatCurrency(line.netPaidLineTotal)}
                          </td>
                          <td style={{ minWidth: 100 }}>
                            <Input
                              aria-label={`Return quantity for ${line.productName}`}
                              type="number"
                              step="0.001"
                              min="0"
                              max={line.returnableQty}
                              placeholder="0"
                              value={draft.quantityRaw}
                              error={Boolean(err)}
                              disabled={disabledLine}
                              onChange={(e) =>
                                updateLineDraft(line.saleLineId, {
                                  quantityRaw: e.target.value,
                                })
                              }
                            />
                          </td>
                          <td style={{ minWidth: 170 }}>
                            <Select
                              aria-label={`Condition for ${line.productName}`}
                              value={draft.condition}
                              disabled={disabledLine}
                              onChange={(e) =>
                                updateLineDraft(line.saleLineId, {
                                  condition: e.target.value as ReturnCondition,
                                })
                              }
                            >
                              {CONDITION_OPTIONS.map((opt) => (
                                <option key={opt.value} value={opt.value}>
                                  {opt.label}
                                </option>
                              ))}
                            </Select>
                          </td>
                          <td style={{ minWidth: 160 }}>
                            <Input
                              aria-label={`Reason for ${line.productName}`}
                              placeholder="Required if returning…"
                              value={draft.reason}
                              error={Boolean(err)}
                              disabled={disabledLine}
                              onChange={(e) =>
                                updateLineDraft(line.saleLineId, { reason: e.target.value })
                              }
                            />
                          </td>
                          <td className="sales-returns-num">
                            {linePreview ? formatCurrency(linePreview.refundRupees) : '—'}
                          </td>
                        </tr>
                      )
                    })}
                  </tbody>
                </table>
              </div>

              <div className="sales-returns-footer">
                <div className="sales-returns-footer__controls">
                  <div style={{ minWidth: 210 }}>
                    <Select
                      label="Refund method"
                      value={refundMethod}
                      disabled={!isDesktopAvailable || !hasReturnableLines}
                      onChange={(e) => {
                        setRefundMethod(e.target.value as RefundMethod)
                        if (submitError !== null) {
                          setRequestId(createReturnRequestId())
                          setSubmitError(null)
                        }
                      }}
                    >
                      {REFUND_METHOD_OPTIONS.map((opt) => (
                        <option key={opt.value} value={opt.value}>
                          {opt.label}
                        </option>
                      ))}
                    </Select>
                  </div>
                  <Button
                    type="button"
                    variant="secondary"
                    onClick={handleResetDraft}
                    disabled={submitting || !hasReturnableLines}
                  >
                    Reset form
                  </Button>
                </div>

                <div className="sales-returns-footer__actions">
                  <div className="sales-returns-total-box">
                    <span className="sales-returns-total-box__label">
                      Estimated refund
                    </span>
                    <span className="sales-returns-total-box__amount">
                      {formatCurrency(refundPreview.totalRefundRupees)}
                    </span>
                  </div>
                  <Button
                    type="button"
                    variant="primary"
                    onClick={() => void handlePostReturn()}
                    disabled={!isDesktopAvailable || !hasReturnableLines || submitting}
                  >
                    {submitting ? 'Posting return…' : 'Post return & refund'}
                  </Button>
                </div>
              </div>

              {context.returns.length > 0 && (
                <section className="sales-returns-history" aria-label="Prior returns">
                  <h3 className="sales-returns-card__title">Prior returns on this invoice</h3>
                  {context.returns.map((ret) => (
                    <div key={ret.id} className="sales-returns-history__item">
                      <div>
                        <strong>{ret.returnNumber}</strong> · {formatTimestamp(ret.createdAt)} ·{' '}
                        {ret.lines.length} line(s) ({ret.refundMethod.toUpperCase()})
                      </div>
                      <span className="sales-returns-num">
                        {formatCurrency(ret.totalRefund)}
                      </span>
                    </div>
                  ))}
                </section>
              )}
            </>
          )}
        </main>
      </div>
    </div>
  )
}

export default SalesReturnsPage
