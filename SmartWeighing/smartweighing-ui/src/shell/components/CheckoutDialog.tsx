/* ==========================================================================
   Growth Enzyme WeighPOS — Checkout
   Received amount, balance, printable receipt.
   ========================================================================== */

import { useMemo, useRef, useState } from 'react'
import { Button, Input } from '../../design-system/components'
import { formatCurrency } from '../formatCurrency'
import type { PosSaleDto } from '../services/posCheckoutService'
import type { CartItem } from './BillingPanel'
import type { Product } from './productTypes'

export interface CheckoutLine {
  item: CartItem
  product: Product
  amount: number
}

export interface CheckoutDialogProps {
  open: boolean
  lines: CheckoutLine[]
  subtotal: number
  tax: number
  discount: number
  grandTotal: number
  paymentMethod: 'cash' | 'upi' | 'card'
  customerName: string
  saleResult: PosSaleDto | null
  submitting?: boolean
  error?: string | null
  offlineDisabled?: boolean
  onClose: () => void
  onFinalizeSale: (receivedAmount: number) => Promise<void>
}

const PAYMENT_LABELS: Record<'cash' | 'upi' | 'card', string> = {
  cash: 'Cash',
  upi: 'UPI',
  card: 'Card',
}

const CheckoutDialog = ({
  open,
  subtotal,
  tax,
  discount,
  grandTotal,
  paymentMethod,
  customerName,
  saleResult,
  submitting = false,
  error = null,
  offlineDisabled = false,
  onClose,
  onFinalizeSale,
}: CheckoutDialogProps) => {
  const [receivedRaw, setReceivedRaw] = useState('')
  const submitGuardRef = useRef(false)

  const received = Number(receivedRaw)
  const receivedValid =
    paymentMethod !== 'cash' ||
    (receivedRaw.trim() !== '' && Number.isFinite(received) && received >= grandTotal)
  const change =
    paymentMethod === 'cash' && receivedValid ? received - grandTotal : 0

  const showReceipt = saleResult !== null

  const formattedCommittedTime = useMemo(() => {
    if (!saleResult?.createdAt) {
      return new Date().toLocaleString('en-IN', {
        day: '2-digit',
        month: 'short',
        year: 'numeric',
        hour: '2-digit',
        minute: '2-digit',
      })
    }
    const parsed = new Date(saleResult.createdAt)
    if (Number.isNaN(parsed.getTime())) return saleResult.businessDate
    return parsed.toLocaleString('en-IN', {
      day: '2-digit',
      month: 'short',
      year: 'numeric',
      hour: '2-digit',
      minute: '2-digit',
    })
  }, [saleResult])

  if (!open) return null

  const handlePrint = () => {
    window.print()
  }

  const handleComplete = async () => {
    if (showReceipt) {
      setReceivedRaw('')
      onClose()
      return
    }
    if (offlineDisabled || !receivedValid || submitting || submitGuardRef.current) return
    submitGuardRef.current = true
    try {
      await onFinalizeSale(paymentMethod === 'cash' ? received : grandTotal)
    } finally {
      submitGuardRef.current = false
    }
  }

  const handleCancel = () => {
    if (submitting) return
    setReceivedRaw('')
    onClose()
  }

  return (
    <div className="overlay" onClick={handleCancel} role="presentation">
      <div
        className={`dialog checkout-dialog ${showReceipt ? 'checkout-dialog--receipt' : ''}`}
        role="dialog"
        aria-modal="true"
        aria-labelledby="checkout-title"
        onClick={(e) => e.stopPropagation()}
      >
        <div className="dialog-header">
          <div>
            <h2 className="dialog-title" id="checkout-title">
              {showReceipt ? 'Receipt' : 'Checkout'}
            </h2>
            <p className="dialog-description">
              {showReceipt
                ? `${saleResult.invoiceNumber} · ${PAYMENT_LABELS[saleResult.paymentMethod]} · ${saleResult.customerName}`
                : `Pending sale · ${PAYMENT_LABELS[paymentMethod]} · ${customerName}`}
            </p>
          </div>
          <button
            type="button"
            className="dialog-close"
            aria-label="Close checkout"
            disabled={submitting}
            onClick={handleCancel}
          >
            <svg
              xmlns="http://www.w3.org/2000/svg"
              width="16"
              height="16"
              viewBox="0 0 16 16"
              fill="none"
              stroke="currentColor"
              strokeWidth="1.5"
              strokeLinecap="round"
            >
              <path d="M2 2l12 12M12 2l-12 12" />
            </svg>
          </button>
        </div>

        <div className="dialog-content">
          {!showReceipt ? (
            <div className="checkout-pay">
              {error && (
                <div className="checkout-pay__error" role="alert">
                  {error}
                </div>
              )}

              <div className="checkout-pay__summary">
                <div className="totals-row">
                  <span className="totals-row__label">Subtotal</span>
                  <span className="totals-row__value">{formatCurrency(subtotal)}</span>
                </div>
                <div className="totals-row">
                  <span className="totals-row__label">Discount</span>
                  <span
                    className={`totals-row__value ${
                      discount > 0 ? 'totals-row__value--success' : ''
                    }`}
                  >
                    −{formatCurrency(discount)}
                  </span>
                </div>
                <div className="totals-row">
                  <span className="totals-row__label">Tax</span>
                  <span className="totals-row__value">{formatCurrency(tax)}</span>
                </div>
                <div className="totals-row totals-row--total">
                  <span className="totals-row__label">Amount due</span>
                  <span className="totals-row__value">
                    {formatCurrency(grandTotal)}
                  </span>
                </div>
              </div>

              <div className="checkout-pay__fields">
                <p className="checkout-pay__method">
                  Payment: <strong>{PAYMENT_LABELS[paymentMethod]}</strong>
                </p>

                {paymentMethod === 'cash' ? (
                  <>
                    <Input
                      label="Received amount (₹)"
                      type="number"
                      min={grandTotal}
                      step="0.01"
                      placeholder={grandTotal.toFixed(2)}
                      value={receivedRaw}
                      disabled={submitting || offlineDisabled}
                      onChange={(e: React.ChangeEvent<HTMLInputElement>) =>
                        setReceivedRaw(e.target.value)
                      }
                    />
                    <div className="checkout-pay__balance">
                      <span className="checkout-pay__balance-label">Balance / change</span>
                      <span className="checkout-pay__balance-value">
                        {receivedValid ? formatCurrency(change) : '—'}
                      </span>
                    </div>
                    {!receivedValid && receivedRaw.trim() !== '' && (
                      <p className="weigh-error" role="alert">
                        Received amount must cover the grand total
                      </p>
                    )}
                  </>
                ) : (
                  <p className="checkout-pay__note">
                    {paymentMethod === 'upi'
                      ? 'Confirm the UPI payment on the customer device, then complete the sale'
                      : 'Swipe or insert the card on the terminal, then complete the sale'}
                  </p>
                )}
              </div>
            </div>
          ) : (
            <div className="receipt" id="printable-receipt">
              <div className="receipt__ready" role="status">
                Receipt saved · SQLite stock deducted via FEFO
              </div>
              <header className="receipt__header">
                <p className="receipt__store">WeighPOS</p>
                <p className="receipt__meta">Growth Enzyme · Retail Counter</p>
              </header>
              <div className="receipt__info">
                <span>Invoice {saleResult.invoiceNumber}</span>
                <span>{formattedCommittedTime}</span>
              </div>
              <div className="receipt__info">
                <span>{saleResult.customerName}</span>
                <span>{PAYMENT_LABELS[saleResult.paymentMethod]}</span>
              </div>
              <table className="receipt__table">
                <thead>
                  <tr>
                    <th>Item</th>
                    <th>Qty</th>
                    <th>Rate</th>
                    <th>Amount</th>
                  </tr>
                </thead>
                <tbody>
                  {saleResult.lines.map((line) => {
                    const lineLots = saleResult.allocations.filter(
                      (a) => a.saleLineId === line.id
                    )
                    return (
                      <tr key={line.id}>
                        <td>
                          <div>{line.productName}</div>
                          {lineLots.some((a) => a.batchNumber || a.expiryDate) && (
                            <div className="receipt__lot-meta">
                              {lineLots
                                .map((a) => {
                                  const lotParts = [
                                    a.batchNumber ? `Batch ${a.batchNumber}` : 'No batch',
                                    a.expiryDate ? `exp ${a.expiryDate}` : 'no exp',
                                  ]
                                  return `${lotParts.join(' · ')} (${a.deductedQty.toFixed(3)} ${line.unit})`
                                })
                                .join(', ')}
                            </div>
                          )}
                        </td>
                        <td>
                          {line.quantity.toFixed(3)} {line.unit}
                        </td>
                        <td>{formatCurrency(line.unitPrice)}</td>
                        <td>{formatCurrency(line.lineTotal)}</td>
                      </tr>
                    )
                  })}
                </tbody>
              </table>
              <div className="receipt__totals">
                <div className="receipt__row">
                  <span>Subtotal</span>
                  <span>{formatCurrency(saleResult.subtotal)}</span>
                </div>
                <div className="receipt__row">
                  <span>Discount</span>
                  <span>−{formatCurrency(saleResult.discount)}</span>
                </div>
                <div className="receipt__row">
                  <span>Tax</span>
                  <span>{formatCurrency(saleResult.taxTotal)}</span>
                </div>
                <div className="receipt__row receipt__row--total">
                  <span>Total</span>
                  <span>{formatCurrency(saleResult.grandTotal)}</span>
                </div>
                {saleResult.paymentMethod === 'cash' && (
                  <>
                    <div className="receipt__row">
                      <span>Received</span>
                      <span>{formatCurrency(saleResult.receivedAmount)}</span>
                    </div>
                    <div className="receipt__row">
                      <span>Change</span>
                      <span>{formatCurrency(saleResult.changeAmount)}</span>
                    </div>
                  </>
                )}
              </div>
              <p className="receipt__footer">
                Simulated weights · Committed to SQLite ledger ({saleResult.businessDate})
              </p>
            </div>
          )}
        </div>

        <div className="dialog-footer">
          {!showReceipt && (
            <Button
              type="button"
              variant="ghost"
              size="md"
              disabled={submitting}
              onClick={handleCancel}
            >
              Cancel
            </Button>
          )}
          {showReceipt && (
            <Button type="button" variant="success" size="md" onClick={handlePrint}>
              Bill &amp; Print
            </Button>
          )}
          <Button
            type="button"
            variant="primary"
            size="md"
            isLoading={submitting}
            disabled={!showReceipt && (offlineDisabled || !receivedValid || submitting)}
            onClick={() => void handleComplete()}
          >
            {showReceipt ? 'New bill' : 'Complete sale'}
          </Button>
        </div>
      </div>
    </div>
  )
}

CheckoutDialog.displayName = 'CheckoutDialog'
export default CheckoutDialog
