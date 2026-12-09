/* ==========================================================================
   Growth Enzyme WeighPOS — Orders & Invoices History Page
   Read-only SQLite invoice history, search/date/tender filters, line/FEFO/
   payment/return detail inspection, and copy-marked receipt reprint.
   Never creates a new sale, allocates invoice numbers, or mutates stock.
   ========================================================================== */

import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Badge, Button, Input, Select } from '../../design-system/components'
import { formatCurrency } from '../../shell/formatCurrency'
import {
  computeFilteredOrdersTotals,
  createDesktopOrdersService,
  mapOrdersError,
  type OrdersService,
} from './services/ordersService'
import type {
  OrderDetailContextDto,
  OrderPaymentFilter,
  OrderSummaryDto,
} from './types'
import './orders.css'

export interface OrdersPageProps {
  initialOrders?: readonly OrderSummaryDto[]
  initialDetail?: OrderDetailContextDto | null
  initialReprintOpen?: boolean
  service?: OrdersService
  desktopMode?: boolean
  apiError?: string | null
  onReconnectDesktop?: () => void
}

const PAYMENT_FILTER_OPTIONS: { value: OrderPaymentFilter; label: string }[] = [
  { value: 'all', label: 'All payment methods' },
  { value: 'cash', label: 'Cash' },
  { value: 'upi', label: 'UPI' },
  { value: 'card', label: 'Card' },
]

function formatQty(value: number, unit: string): string {
  const rounded = Math.round(value * 1000) / 1000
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

const OrdersPage = ({
  initialOrders = [],
  initialDetail = null,
  initialReprintOpen = false,
  service: externalService,
  desktopMode: desktopModeOverride,
  apiError,
  onReconnectDesktop,
}: OrdersPageProps) => {
  const service = useMemo(
    () => externalService ?? createDesktopOrdersService(),
    [externalService]
  )
  const isDesktopAvailable = desktopModeOverride ?? service.isDesktopAvailable

  const [searchQuery, setSearchQuery] = useState('')
  const [businessDateFilter, setBusinessDateFilter] = useState('')
  const [paymentFilter, setPaymentFilter] = useState<OrderPaymentFilter>('all')

  const [loadedOrders, setLoadedOrders] = useState<OrderSummaryDto[] | null>(null)
  const orders = useMemo(
    () => loadedOrders ?? [...initialOrders],
    [loadedOrders, initialOrders]
  )
  const [listLoading, setListLoading] = useState(false)
  const [listError, setListError] = useState<string | null>(null)

  const [selectedOrderId, setSelectedOrderId] = useState<string | null>(
    () => initialDetail?.sale.id ?? null
  )
  const [loadedDetail, setLoadedDetail] = useState<OrderDetailContextDto | null>(null)
  const detail = loadedDetail ?? initialDetail
  const [detailLoading, setDetailLoading] = useState(false)
  const [detailError, setDetailError] = useState<string | null>(null)

  const [reprintOpen, setReprintOpen] = useState(initialReprintOpen)
  const initialFetchedRef = useRef(false)

  const filteredSummary = useMemo(
    () => computeFilteredOrdersTotals(orders),
    [orders]
  )

  const runListQuery = useCallback(
    async (nextSearch: string, nextDate: string, nextMethod: OrderPaymentFilter) => {
      if (!isDesktopAvailable) return
      setListLoading(true)
      setListError(null)
      try {
        const list = await service.listOrders({
          search: nextSearch,
          businessDate: nextDate,
          paymentMethod: nextMethod,
          limit: 50,
        })
        setLoadedOrders(list)
      } catch (err) {
        setListError(mapOrdersError(err))
      } finally {
        setListLoading(false)
      }
    },
    [isDesktopAvailable, service]
  )

  useEffect(() => {
    if (!isDesktopAvailable || initialFetchedRef.current) return
    if (initialOrders.length > 0) {
      initialFetchedRef.current = true
      return
    }
    initialFetchedRef.current = true
    let active = true
    void (async () => {
      try {
        const list = await service.listOrders({ limit: 50 })
        if (!active) return
        setLoadedOrders(list)
        setListError(null)
      } catch (err) {
        if (!active) return
        setListError(mapOrdersError(err))
      }
    })()
    return () => {
      active = false
    }
  }, [initialOrders.length, isDesktopAvailable, service])

  const handleSelectOrder = useCallback(
    async (saleIdOrInvoice: string) => {
      if (!isDesktopAvailable) return
      setSelectedOrderId(saleIdOrInvoice)
      setDetailLoading(true)
      setDetailError(null)
      setReprintOpen(false)
      try {
        const loaded = await service.getOrderDetail(saleIdOrInvoice)
        setSelectedOrderId(loaded.sale.id)
        setLoadedDetail(loaded)
      } catch (err) {
        setLoadedDetail(null)
        setDetailError(mapOrdersError(err))
      } finally {
        setDetailLoading(false)
      }
    },
    [isDesktopAvailable, service]
  )

  const handleFilterSubmit = (e: React.FormEvent) => {
    e.preventDefault()
    void runListQuery(searchQuery, businessDateFilter, paymentFilter)
  }

  const handleClearFilters = () => {
    setSearchQuery('')
    setBusinessDateFilter('')
    setPaymentFilter('all')
    void runListQuery('', '', 'all')
  }

  const handleTriggerPrint = () => {
    setReprintOpen(true)
    if (typeof window !== 'undefined' && typeof window.print === 'function') {
      window.print()
    }
  }

  const modeBadge =
    service.mode === 'desktop-webview'
      ? { label: 'Desktop SQLite', variant: 'primary' as const }
      : service.mode === 'browser-http'
        ? { label: 'Connected to desktop SQLite', variant: 'primary' as const }
        : { label: 'Desktop required', variant: 'danger' as const }

  return (
    <div className="orders-page">
      <header className="orders-header orders-no-print">
        <div className="orders-header__heading">
          <div className="orders-header__title-row">
            <h1 className="orders-header__title">Orders &amp; invoices</h1>
            <Badge variant={modeBadge.variant}>{modeBadge.label}</Badge>
          </div>
          <p className="orders-header__subtitle">
            Browse committed POS invoices, review line items, tax, tender details, FEFO lot
            allocations, and linked returns, or print a copy receipt without altering stock.
          </p>
        </div>
        {isDesktopAvailable && (
          <Button
            type="button"
            variant="secondary"
            size="sm"
            onClick={() => void runListQuery(searchQuery, businessDateFilter, paymentFilter)}
            disabled={listLoading}
          >
            Refresh invoices
          </Button>
        )}
      </header>

      {!isDesktopAvailable && (
        <div className="orders-banner orders-banner--error orders-no-print" role="alert">
          <span>
            <strong>Desktop required:</strong>{' '}
            {apiError ||
              'Start SmartWeighing.Desktop on this machine to view committed invoices and reprint receipts.'}
          </span>
          {onReconnectDesktop && (
            <Button type="button" variant="secondary" size="sm" onClick={onReconnectDesktop}>
              Reconnect desktop
            </Button>
          )}
        </div>
      )}

      <section className="orders-filters orders-no-print" aria-label="Invoice filters">
        <form className="orders-filters__row" onSubmit={handleFilterSubmit}>
          <Input
            label="Search invoice or customer"
            placeholder="WP-0001 or customer name…"
            value={searchQuery}
            disabled={!isDesktopAvailable}
            onChange={(e) => setSearchQuery(e.target.value)}
          />
          <Input
            label="Business date"
            type="date"
            value={businessDateFilter}
            disabled={!isDesktopAvailable}
            onChange={(e) => setBusinessDateFilter(e.target.value)}
          />
          <Select
            label="Payment method"
            value={paymentFilter}
            disabled={!isDesktopAvailable}
            onChange={(e) =>
              setPaymentFilter(e.target.value as OrderPaymentFilter)
            }
          >
            {PAYMENT_FILTER_OPTIONS.map((opt) => (
              <option key={opt.value} value={opt.value}>
                {opt.label}
              </option>
            ))}
          </Select>
          <div className="orders-filters__actions">
            <Button
              type="submit"
              variant="secondary"
              disabled={!isDesktopAvailable || listLoading}
            >
              Apply
            </Button>
            <Button
              type="button"
              variant="ghost"
              disabled={!isDesktopAvailable || listLoading}
              onClick={handleClearFilters}
            >
              Clear
            </Button>
          </div>
        </form>

        <div className="orders-totals-strip" aria-label="Filtered totals">
          <div className="orders-stat">
            <span className="orders-stat__label">Matching invoices</span>
            <span className="orders-stat__value">{filteredSummary.count}</span>
          </div>
          <div className="orders-stat">
            <span className="orders-stat__label">Gross billed</span>
            <span className="orders-stat__value">
              {formatCurrency(filteredSummary.grossTotal)}
            </span>
          </div>
          <div className="orders-stat">
            <span className="orders-stat__label">Refunded via returns</span>
            <span className="orders-stat__value">
              {formatCurrency(filteredSummary.totalRefunded)}
            </span>
          </div>
          <div className="orders-stat">
            <span className="orders-stat__label">Net collected</span>
            <span className="orders-stat__value">
              {formatCurrency(filteredSummary.netCollected)}
            </span>
          </div>
        </div>
      </section>

      {reprintOpen && detail && (
        <section
          className="orders-reprint-sheet"
          aria-label={`Receipt reprint for ${detail.sale.invoiceNumber}`}
        >
          <div className="orders-reprint-sheet__banner">
            <span>REPRINT · COPY — {detail.sale.invoiceNumber}</span>
            <span>Read-only duplicate · No new sale or stock deduction</span>
          </div>

          <div className="orders-card__head">
            <div>
              <h2 className="orders-card__title">
                WeighPOS Tax / Retail Receipt (Copy)
              </h2>
              <p className="orders-header__subtitle">
                Invoice {detail.sale.invoiceNumber} · {detail.sale.customerName} ·{' '}
                {formatTimestamp(detail.sale.createdAt)} ({detail.sale.businessDate})
              </p>
            </div>
            <div className="orders-filters__actions orders-no-print">
              <Button type="button" variant="primary" size="sm" onClick={handleTriggerPrint}>
                Print copy
              </Button>
              <Button
                type="button"
                variant="secondary"
                size="sm"
                onClick={() => setReprintOpen(false)}
              >
                Close copy
              </Button>
            </div>
          </div>

          <div className="orders-table-wrap">
            <table className="orders-table">
              <thead>
                <tr>
                  <th>Item</th>
                  <th className="orders-num">Qty</th>
                  <th className="orders-num">Rate</th>
                  <th className="orders-num">Amount</th>
                </tr>
              </thead>
              <tbody>
                {detail.sale.lines.map((line) => (
                  <tr key={line.id}>
                    <td>
                      <div className="orders-line-name">{line.productName}</div>
                      <div className="orders-line-sub">{line.sku}</div>
                    </td>
                    <td className="orders-num">{formatQty(line.quantity, line.unit)}</td>
                    <td className="orders-num">
                      {formatCurrency(line.unitPrice)} / {line.pricingBaseQty} {line.unit}
                    </td>
                    <td className="orders-num">{formatCurrency(line.lineTotal)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <div className="orders-detail-meta">
            <div className="orders-stat">
              <span className="orders-stat__label">Subtotal</span>
              <span className="orders-stat__value">
                {formatCurrency(detail.sale.subtotal)}
              </span>
            </div>
            <div className="orders-stat">
              <span className="orders-stat__label">Discount / tax</span>
              <span className="orders-stat__value">
                −{formatCurrency(detail.sale.discount)} / +
                {formatCurrency(detail.sale.taxTotal)}
              </span>
            </div>
            <div className="orders-stat">
              <span className="orders-stat__label">Grand total</span>
              <span className="orders-stat__value">
                {formatCurrency(detail.sale.grandTotal)}
              </span>
            </div>
            <div className="orders-stat">
              <span className="orders-stat__label">
                Paid ({detail.sale.payment.method.toUpperCase()})
              </span>
              <span className="orders-stat__value">
                {formatCurrency(detail.sale.payment.receivedAmount)}
                {detail.sale.payment.changeAmount > 0
                  ? ` (chg ${formatCurrency(detail.sale.payment.changeAmount)})`
                  : ''}
              </span>
            </div>
          </div>
        </section>
      )}

      <div className="orders-grid orders-no-print">
        <aside className="orders-card" aria-label="Invoice list">
          <div className="orders-card__head">
            <h2 className="orders-card__title">Completed invoices</h2>
            <span className="orders-card__meta">{orders.length} loaded</span>
          </div>

          {listError && (
            <div className="orders-banner orders-banner--error" role="alert">
              {listError}
            </div>
          )}

          {orders.length === 0 ? (
            <div className="orders-empty">
              {isDesktopAvailable
                ? 'No committed invoices match the current filter.'
                : 'Connect to SmartWeighing.Desktop to load committed invoices.'}
            </div>
          ) : (
            <div className="orders-list">
              {orders.map((order) => {
                const isSelected = order.id === (selectedOrderId ?? detail?.sale.id)
                return (
                  <button
                    key={order.id}
                    type="button"
                    className={`orders-list-item ${
                      isSelected ? 'orders-list-item--selected' : ''
                    }`}
                    disabled={!isDesktopAvailable}
                    onClick={() => void handleSelectOrder(order.id)}
                  >
                    <div className="orders-list-item__top">
                      <span className="orders-list-item__inv">
                        {order.invoiceNumber}
                      </span>
                      <span className="orders-list-item__amt">
                        {formatCurrency(order.grandTotal)}
                      </span>
                    </div>
                    <div className="orders-list-item__sub">
                      <span>{order.customerName}</span>
                      <span>
                        {order.paymentMethod.toUpperCase()} · {order.businessDate}
                      </span>
                    </div>
                    <div className="orders-list-item__sub">
                      <Badge variant="neutral">{order.status}</Badge>
                      <span>
                        {order.returnCount > 0
                          ? `Net ${formatCurrency(order.netCollected)} · ${order.returnCount} return(s)`
                          : `${order.lineCount} line(s)`}
                      </span>
                    </div>
                  </button>
                )
              })}
            </div>
          )}
        </aside>

        <main className="orders-card" aria-label="Invoice detail">
          {detailLoading ? (
            <div className="orders-empty" role="status">
              Loading committed invoice details…
            </div>
          ) : detailError ? (
            <div className="orders-banner orders-banner--error" role="alert">
              {detailError}
            </div>
          ) : !detail ? (
            <div className="orders-empty">
              Select an invoice on the left to inspect lines, FEFO lot deductions, tender
              breakdown, linked returns, or print a duplicate receipt copy.
            </div>
          ) : (
            <>
              <div className="orders-card__head">
                <div>
                  <div className="orders-header__title-row">
                    <h2 className="orders-card__title">
                      {detail.sale.invoiceNumber} — {detail.sale.customerName}
                    </h2>
                    <Badge variant="primary">{detail.sale.status}</Badge>
                    {detail.totalRefunded > 0 && (
                      <Badge variant="danger">
                        Refunded {formatCurrency(detail.totalRefunded)}
                      </Badge>
                    )}
                  </div>
                  <p className="orders-header__subtitle">
                    Committed {formatTimestamp(detail.sale.createdAt)} · Business date{' '}
                    {detail.sale.businessDate} · Key {detail.sale.idempotencyKey}
                  </p>
                </div>
                <Button
                  type="button"
                  variant="primary"
                  size="sm"
                  onClick={handleTriggerPrint}
                  disabled={!isDesktopAvailable}
                >
                  Reprint receipt
                </Button>
              </div>

              <div className="orders-detail-meta">
                <div className="orders-stat">
                  <span className="orders-stat__label">Subtotal</span>
                  <span className="orders-stat__value">
                    {formatCurrency(detail.sale.subtotal)}
                  </span>
                </div>
                <div className="orders-stat">
                  <span className="orders-stat__label">
                    Discount ({detail.sale.discountPercent}%) / tax
                  </span>
                  <span className="orders-stat__value">
                    −{formatCurrency(detail.sale.discount)} / +
                    {formatCurrency(detail.sale.taxTotal)}
                  </span>
                </div>
                <div className="orders-stat">
                  <span className="orders-stat__label">Grand total</span>
                  <span className="orders-stat__value">
                    {formatCurrency(detail.sale.grandTotal)}
                  </span>
                </div>
                <div className="orders-stat">
                  <span className="orders-stat__label">
                    Tender ({detail.sale.payment.method.toUpperCase()} ·{' '}
                    {detail.sale.payment.status})
                  </span>
                  <span className="orders-stat__value">
                    Rec {formatCurrency(detail.sale.payment.receivedAmount)} · Chg{' '}
                    {formatCurrency(detail.sale.payment.changeAmount)}
                  </span>
                </div>
              </div>

              <div>
                <h3 className="orders-section-label" style={{ marginBottom: 8 }}>
                  Sold line snapshots &amp; FEFO lot deductions
                </h3>
                <div className="orders-table-wrap">
                  <table className="orders-table">
                    <thead>
                      <tr>
                        <th>Product</th>
                        <th className="orders-num">Qty</th>
                        <th className="orders-num">Rate</th>
                        <th className="orders-num">Line total</th>
                        <th>FEFO lot deductions</th>
                      </tr>
                    </thead>
                    <tbody>
                      {detail.sale.lines.map((line) => {
                        const lots = detail.sale.allocations.filter(
                          (a) => a.saleLineId === line.id
                        )
                        return (
                          <tr key={line.id}>
                            <td>
                              <div className="orders-line-name">{line.productName}</div>
                              <div className="orders-line-sub">{line.sku}</div>
                            </td>
                            <td className="orders-num">
                              {formatQty(line.quantity, line.unit)}
                            </td>
                            <td className="orders-num">
                              {formatCurrency(line.unitPrice)} / {line.pricingBaseQty}{' '}
                              {line.unit}
                            </td>
                            <td className="orders-num">
                              {formatCurrency(line.lineTotal)}
                            </td>
                            <td>
                              {lots.length === 0 ? (
                                <span className="orders-card__meta">No lots recorded</span>
                              ) : (
                                lots.map((lot) => (
                                  <div key={lot.id} className="orders-line-sub">
                                    {lot.batchNumber || 'No batch'}
                                    {lot.expiryDate ? ` · exp ${lot.expiryDate}` : ''} ·{' '}
                                    {formatQty(lot.deductedQty, line.unit)} @{' '}
                                    {formatCurrency(lot.unitCost)}
                                  </div>
                                ))
                              )}
                            </td>
                          </tr>
                        )
                      })}
                    </tbody>
                  </table>
                </div>
              </div>

              <div className="orders-linked-returns">
                <h3 className="orders-section-label">Linked returns &amp; net status</h3>
                {detail.returns.length === 0 ? (
                  <p className="orders-card__meta">
                    No returns recorded against this invoice. Net refundable:{' '}
                    {formatCurrency(detail.remainingRefundable)}.
                  </p>
                ) : (
                  detail.returns.map((ret) => (
                    <div key={ret.id} className="orders-linked-return-row">
                      <div>
                        <strong>{ret.returnNumber}</strong> ·{' '}
                        {formatTimestamp(ret.createdAt)} ·{' '}
                        {ret.refundMethod.toUpperCase()} ·{' '}
                        {ret.lines
                          .map(
                            (l) =>
                              `${l.productName} (${formatQty(l.quantity, l.unit)}, ${l.condition} → ${l.disposition})`
                          )
                          .join(', ')}
                      </div>
                      <span className="orders-num">
                        −{formatCurrency(ret.totalRefund)}
                      </span>
                    </div>
                  ))
                )}
              </div>
            </>
          )}
        </main>
      </div>
    </div>
  )
}

export default OrdersPage
