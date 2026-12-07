/* ==========================================================================
   Growth Enzyme WeighPOS — Billing Cart
   One-page current bill: items, totals, payment, checkout.
   ========================================================================== */

import { Button, Input, Select } from '../../design-system/components'
import { formatCurrency } from '../formatCurrency'
import type { Product } from './productTypes'

export interface CartItem {
  lineId: string
  productId: string
  weightKg: number
}

export interface CustomerOption {
  id: string
  name: string
}

export type PaymentMethod = 'cash' | 'upi' | 'card'

export interface BillingPanelProps {
  cart: CartItem[]
  products: Product[]
  customers: CustomerOption[]
  customerId: string
  onCustomerChange: (customerId: string) => void
  onWeightChange: (lineId: string, weightKg: number) => void
  onRemove: (lineId: string) => void
  onPaymentChange: (method: PaymentMethod) => void
  onCheckout: () => void
  onClearBill: () => void
  paymentMethod: PaymentMethod
  discountPercent: number
  onDiscountChange: (value: number) => void
  subtotal: number
  tax: number
  discount: number
  grandTotal: number
}

const lineAmount = (product: Product, weightKg: number): number =>
  product.price * weightKg

const BillingPanel = ({
  cart,
  products,
  customers,
  customerId,
  onCustomerChange,
  onWeightChange,
  onRemove,
  onPaymentChange,
  onCheckout,
  onClearBill,
  paymentMethod,
  discountPercent,
  onDiscountChange,
  subtotal,
  tax,
  discount,
  grandTotal,
}: BillingPanelProps) => {
  return (
    <section className="billing-panel" aria-label="Current bill">
      <div className="billing-panel__header">
        <div className="billing-panel__header-text">
          <h2 className="billing-panel__title">Current bill</h2>
          <p
            className={`billing-panel__bill-info ${
              cart.length > 0 ? 'billing-panel__bill-info--active' : ''
            }`}
          >
            {cart.length > 0 && (
              <span className="billing-panel__item-dot" aria-hidden />
            )}
            {cart.length} {cart.length === 1 ? 'item' : 'items'}
          </p>
        </div>
        <Button
          variant="ghost"
          size="sm"
          disabled={cart.length === 0}
          onClick={onClearBill}
        >
          Clear
        </Button>
      </div>

      <div className="billing-panel__list">
        {cart.length === 0 ? (
          <div className="billing-panel__empty">
            <svg
              className="billing-panel__empty-icon"
              xmlns="http://www.w3.org/2000/svg"
              width="28"
              height="28"
              viewBox="0 0 16 16"
              fill="none"
              stroke="currentColor"
              strokeWidth="1.5"
              strokeLinecap="round"
              strokeLinejoin="round"
              aria-hidden
            >
              <circle cx="5.5" cy="13.5" r="1.5" />
              <circle cx="10.5" cy="13.5" r="1.5" />
              <path d="M1 5h4l1 9H2zM7 5h6l1 9H7z" />
            </svg>
            <p className="billing-panel__empty-title">Empty cart</p>
            <p className="billing-panel__empty-sub">
              Select a product, set weight, add to bill
            </p>
          </div>
        ) : (
          <ul className="bill-rows" aria-label="Items on current bill">
            {cart.map((item) => {
              const product = products.find((p) => p.id === item.productId)
              if (!product) return null
              const amount = lineAmount(product, item.weightKg)
              return (
                <li key={item.lineId} className="bill-row">
                  <div className="bill-row__main">
                    <span className="bill-row__name">{product.name}</span>
                    <span className="bill-row__rate">
                      {formatCurrency(product.price)}/{product.unit}
                    </span>
                    <span className="bill-row__amount">
                      {formatCurrency(amount)}
                    </span>
                    <button
                      type="button"
                      className="bill-row__delete"
                      aria-label={`Delete ${product.name}`}
                      title="Delete"
                      onClick={() => onRemove(item.lineId)}
                    >
                      <svg
                        xmlns="http://www.w3.org/2000/svg"
                        width="12"
                        height="12"
                        viewBox="0 0 16 16"
                        fill="none"
                        stroke="currentColor"
                        strokeWidth="2"
                        strokeLinecap="round"
                        aria-hidden
                      >
                        <path d="M2 2l12 12M12 2l-12 12" />
                      </svg>
                    </button>
                  </div>
                  <div className="bill-row__sub">
                    <label className="bill-row__weight">
                      <span className="visually-hidden">
                        Weight for {product.name}
                      </span>
                      <Input
                        type="number"
                        min="0.001"
                        max="500"
                        step="0.001"
                        value={item.weightKg}
                        onChange={(e: React.ChangeEvent<HTMLInputElement>) => {
                          const next = Number(e.target.value)
                          if (Number.isFinite(next)) {
                            onWeightChange(item.lineId, next)
                          }
                        }}
                      />
                      <span className="bill-row__unit">kg</span>
                    </label>
                    <span className="bill-row__grams">
                      {Math.round(item.weightKg * 1000)} g
                    </span>
                  </div>
                </li>
              )
            })}
          </ul>
        )}
      </div>

      <div className="billing-panel__footer">
        <div className="billing-panel__totals">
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
            <span className="totals-row__label">Grand total</span>
            <span className="totals-row__value">{formatCurrency(grandTotal)}</span>
          </div>
        </div>

        <div className="billing-panel__controls">
          <div className="billing-panel__control-row">
            <label className="billing-panel__field">
              <span className="billing-panel__field-label">Customer</span>
              <Select
                aria-label="Customer"
                value={customerId}
                onChange={(e: React.ChangeEvent<HTMLSelectElement>) =>
                  onCustomerChange(e.target.value)
                }
              >
                {customers.map((c) => (
                  <option key={c.id} value={c.id}>
                    {c.name}
                  </option>
                ))}
              </Select>
            </label>
            <label className="billing-panel__field billing-panel__field--discount">
              <span className="billing-panel__field-label">Disc %</span>
              <Input
                type="number"
                min="0"
                max="100"
                value={discountPercent}
                onChange={(e: React.ChangeEvent<HTMLInputElement>) =>
                  onDiscountChange(
                    Math.min(100, Math.max(0, Number(e.target.value) || 0))
                  )
                }
              />
            </label>
          </div>

          <fieldset className="payment-method">
            <legend className="payment-method__label">Payment</legend>
            <div className="payment-method__options">
              {(
                [
                  ['cash', 'Cash'],
                  ['upi', 'UPI'],
                  ['card', 'Card'],
                ] as const
              ).map(([value, label]) => (
                <label
                  key={value}
                  className={`payment-method__option ${
                    paymentMethod === value ? 'payment-method__option--active' : ''
                  }`}
                >
                  <input
                    className="payment-method__input"
                    type="radio"
                    name="payment"
                    value={value}
                    checked={paymentMethod === value}
                    onChange={() => onPaymentChange(value)}
                  />
                  {label}
                </label>
              ))}
            </div>
          </fieldset>

          <Button
            variant="primary"
            size="lg"
            className="billing-panel__checkout"
            disabled={cart.length === 0}
            onClick={onCheckout}
          >
            Checkout · {formatCurrency(grandTotal)}
          </Button>
        </div>
      </div>
    </section>
  )
}

BillingPanel.displayName = 'BillingPanel'
export default BillingPanel
