/* ==========================================================================
   Growth Enzyme WeighPOS — Weigh Product Panel
   Selected product, rate, live line amount, Add to Bill.
   ========================================================================== */

import { Button, Select } from '../../../design-system/components'
import { formatCurrency } from '../../../shell/formatCurrency'
import { computeLineAmount, formatWeight } from '../calculations'
import type { Product } from '../../../shell/components/productTypes'

export interface WeighProductPanelProps {
  products: Product[]
  selectedProductId: string
  onProductChange: (productId: string) => void
  netWeightKg: number
  onAddToBill: () => void
  disabled?: boolean
}

const WeighProductPanel = ({
  products,
  selectedProductId,
  onProductChange,
  netWeightKg,
  onAddToBill,
  disabled = false,
}: WeighProductPanelProps) => {
  const selected =
    products.find((p) => p.id === selectedProductId) ?? null
  const pricePerUnit = selected ? selected.price : 0
  const lineAmount = computeLineAmount(netWeightKg, pricePerUnit)
  const canAdd =
    !disabled && selected !== null && netWeightKg > 0

  return (
    <div className="weigh-product">
      <div className="weigh-product__header">
        <h3 className="weigh-product__title">Weigh item</h3>
        <p className="weigh-product__subtitle">
          Net weight × rate updates live
        </p>
      </div>

      <label className="weigh-product__field">
        <span className="weigh-product__label">Product</span>
        <Select
          aria-label="Product for weighing"
          value={selectedProductId}
          disabled={disabled}
          onChange={(e: React.ChangeEvent<HTMLSelectElement>) =>
            onProductChange(e.target.value)
          }
        >
          <option value="">Select a product…</option>
          {products.map((p) => (
            <option key={p.id} value={p.id}>
              {p.name} — {formatCurrency(p.price)}/{p.unit}
            </option>
          ))}
        </Select>
      </label>

      {selected ? (
        <div className="weigh-product__summary">
          <div className="weigh-product__summary-row">
            <span className="weigh-product__summary-label">Product</span>
            <span className="weigh-product__summary-value">
              {selected.name}
            </span>
          </div>
          <div className="weigh-product__summary-row">
            <span className="weigh-product__summary-label">
              Selling price
            </span>
            <span className="weigh-product__summary-value">
              {formatCurrency(selected.price)} / {selected.unit}
            </span>
          </div>
          <div className="weigh-product__summary-row">
            <span className="weigh-product__summary-label">Net weight</span>
            <span className="weigh-product__summary-value weigh-product__summary-value--mono">
              {formatWeight(netWeightKg)}
            </span>
          </div>
          <div className="weigh-product__amount">
            <span className="weigh-product__amount-label">Line amount</span>
            <span className="weigh-product__amount-value">
              {formatCurrency(lineAmount)}
            </span>
          </div>
        </div>
      ) : (
        <p className="weigh-product__empty" role="status">
          Select a product to see price and amount.
        </p>
      )}

      <Button
        type="button"
        variant="primary"
        size="lg"
        className="weigh-product__add"
        disabled={!canAdd}
        onClick={onAddToBill}
      >
        Add to Bill
      </Button>
      {!selected && (
        <p className="weigh-product__hint">Choose a product first.</p>
      )}
      {selected && netWeightKg <= 0 && (
        <p className="weigh-product__hint">
          Simulated net weight must be greater than zero.
        </p>
      )}
    </div>
  )
}

WeighProductPanel.displayName = 'WeighProductPanel'
export default WeighProductPanel
