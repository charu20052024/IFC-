/* ==========================================================================
   Growth Enzyme WeighPOS — Held Bills Drawer / Dialog
   Lists active SQLite held bills, shows line details + price/stock diffs,
   guards active cart collisions, and dispatches Resume / Discard actions.
   ========================================================================== */

import { useState } from 'react'
import { Badge, Button, Input } from '../../design-system/components'
import { formatCurrency } from '../formatCurrency'
import type { HeldBillDto } from '../services/heldBillsService'

export interface HeldBillsDialogProps {
  open: boolean
  heldBills: readonly HeldBillDto[]
  loading?: boolean
  error?: string | null
  hostUnavailable?: boolean
  currentCartCount: number
  busyId?: string | null
  onClose: () => void
  onRefresh: (search?: string) => void
  onResumeDirect: (bill: HeldBillDto) => Promise<void>
  onHoldCurrentAndResume: (bill: HeldBillDto) => Promise<void>
  onDiscard: (bill: HeldBillDto) => Promise<void>
}

function formatTimestamp(iso: string): string {
  const parsed = new Date(iso)
  if (Number.isNaN(parsed.getTime())) return iso
  return parsed.toLocaleString(undefined, {
    month: 'short',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
  })
}

const HeldBillsDialog = ({
  open,
  heldBills,
  loading = false,
  error = null,
  hostUnavailable = false,
  currentCartCount,
  busyId = null,
  onClose,
  onRefresh,
  onResumeDirect,
  onHoldCurrentAndResume,
  onDiscard,
}: HeldBillsDialogProps) => {
  const [search, setSearch] = useState('')
  const [expandedId, setExpandedId] = useState<string | null>(null)
  const [collisionTarget, setCollisionTarget] = useState<HeldBillDto | null>(null)

  if (!open) return null

  const handleResumeClick = (bill: HeldBillDto) => {
    if (currentCartCount > 0) {
      setCollisionTarget(bill)
      return
    }
    void onResumeDirect(bill)
  }

  return (
    <div className="overlay" onClick={onClose} role="presentation">
      <div
        className="dialog held-dialog"
        role="dialog"
        aria-modal="true"
        aria-labelledby="held-bills-title"
        onClick={(e) => e.stopPropagation()}
      >
        <div className="dialog-header">
          <div>
            <h2 className="dialog-title" id="held-bills-title">
              Held bills
            </h2>
            <p className="dialog-description">
              Parked carts stored in SQLite without deducting or reserving sellable stock.
            </p>
          </div>
          <button
            type="button"
            className="dialog-close"
            aria-label="Close held bills"
            onClick={onClose}
          >
            ×
          </button>
        </div>

        <div className="dialog-content held-dialog__body">
          {hostUnavailable && (
            <div className="held-dialog__alert held-dialog__alert--error" role="alert">
              Desktop SQLite connection is required to view, resume, or discard held bills.
            </div>
          )}

          {error && (
            <div className="held-dialog__alert held-dialog__alert--error" role="alert">
              {error}
            </div>
          )}

          {collisionTarget && (
            <div className="held-dialog__collision" role="alertdialog" aria-label="Active cart conflict">
              <p className="held-dialog__collision-title">
                Your current bill already has {currentCartCount}{' '}
                {currentCartCount === 1 ? 'item' : 'items'}.
              </p>
              <p className="held-dialog__collision-detail">
                Choose whether to hold the active cart first or replace it with{' '}
                <strong>{collisionTarget.holdNumber}</strong>.
              </p>
              <div className="held-dialog__collision-actions">
                <Button
                  type="button"
                  variant="primary"
                  size="sm"
                  disabled={busyId !== null}
                  onClick={() => {
                    const target = collisionTarget
                    setCollisionTarget(null)
                    void onHoldCurrentAndResume(target)
                  }}
                >
                  Hold current cart &amp; resume
                </Button>
                <Button
                  type="button"
                  variant="secondary"
                  size="sm"
                  disabled={busyId !== null}
                  onClick={() => {
                    const target = collisionTarget
                    setCollisionTarget(null)
                    void onResumeDirect(target)
                  }}
                >
                  Replace current cart
                </Button>
                <Button
                  type="button"
                  variant="ghost"
                  size="sm"
                  onClick={() => setCollisionTarget(null)}
                >
                  Cancel
                </Button>
              </div>
            </div>
          )}

          <form
            className="held-dialog__search"
            onSubmit={(e) => {
              e.preventDefault()
              onRefresh(search)
            }}
          >
            <Input
              aria-label="Search held bills"
              placeholder="Search HLD-0001, customer, or note…"
              value={search}
              disabled={hostUnavailable}
              onChange={(e) => setSearch(e.target.value)}
            />
            <Button
              type="submit"
              variant="secondary"
              size="sm"
              disabled={hostUnavailable || loading}
            >
              {loading ? 'Loading…' : 'Refresh'}
            </Button>
          </form>

          {heldBills.length === 0 ? (
            <div className="held-dialog__empty">
              {hostUnavailable
                ? 'Connect SmartWeighing.Desktop to view held bills.'
                : 'No held bills found in SQLite.'}
            </div>
          ) : (
            <div className="held-dialog__list">
              {heldBills.map((bill) => {
                const expanded = expandedId === bill.id
                const isBusy = busyId === bill.id
                return (
                  <article key={bill.id} className="held-card">
                    <div className="held-card__top">
                      <div>
                        <div className="held-card__title-row">
                          <strong className="held-card__number">{bill.holdNumber}</strong>
                          <Badge variant="neutral">v{bill.version}</Badge>
                          {bill.hasPriceChanges && (
                            <Badge variant="primary">Price changed</Badge>
                          )}
                          {(bill.hasStockIssues || bill.hasInactiveProducts) && (
                            <Badge variant="danger">Stock / item check</Badge>
                          )}
                        </div>
                        <p className="held-card__meta">
                          {bill.customerName} · {bill.lines.length}{' '}
                          {bill.lines.length === 1 ? 'item' : 'items'} ·{' '}
                          {formatTimestamp(bill.updatedAt)}
                          {bill.note ? ` · "${bill.note}"` : ''}
                        </p>
                      </div>
                      <div className="held-card__total">
                        {formatCurrency(bill.grandTotal)}
                      </div>
                    </div>

                    {expanded && (
                      <div className="held-card__details">
                        <table className="held-card__table">
                          <thead>
                            <tr>
                              <th>Item</th>
                              <th className="held-card__num">Qty</th>
                              <th className="held-card__num">Held rate</th>
                              <th className="held-card__num">Line</th>
                              <th>Live check</th>
                            </tr>
                          </thead>
                          <tbody>
                            {bill.lines.map((line) => (
                              <tr key={line.id}>
                                <td>
                                  <div>{line.productName}</div>
                                  <div className="held-card__sku">{line.sku}</div>
                                </td>
                                <td className="held-card__num">
                                  {line.quantity.toFixed(3)} {line.unit}
                                </td>
                                <td className="held-card__num">
                                  {formatCurrency(line.unitPrice)}/{line.unit}
                                </td>
                                <td className="held-card__num">
                                  {formatCurrency(line.lineTotal)}
                                </td>
                                <td>
                                  {!line.productExists
                                    ? 'Removed from catalogue'
                                    : !line.productActive
                                      ? 'Inactive product'
                                      : line.stockInsufficient
                                        ? `Low stock (${line.currentSellableStock.toFixed(3)} ${line.unit})`
                                        : line.priceChanged
                                          ? `Now ${formatCurrency(line.currentUnitPrice)}/${line.unit}`
                                          : 'Ready'}
                                </td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                      </div>
                    )}

                    <div className="held-card__actions">
                      <Button
                        type="button"
                        variant="ghost"
                        size="sm"
                        onClick={() => setExpandedId(expanded ? null : bill.id)}
                      >
                        {expanded ? 'Hide details' : 'Details'}
                      </Button>
                      <div className="held-card__actions-right">
                        <Button
                          type="button"
                          variant="ghost"
                          size="sm"
                          disabled={hostUnavailable || isBusy}
                          onClick={() => void onDiscard(bill)}
                        >
                          Discard
                        </Button>
                        <Button
                          type="button"
                          variant="primary"
                          size="sm"
                          disabled={hostUnavailable || isBusy}
                          onClick={() => handleResumeClick(bill)}
                        >
                          Resume bill
                        </Button>
                      </div>
                    </div>
                  </article>
                )
              })}
            </div>
          )}
        </div>
      </div>
    </div>
  )
}

export default HeldBillsDialog
