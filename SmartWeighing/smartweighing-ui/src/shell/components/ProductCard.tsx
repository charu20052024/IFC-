/* ==========================================================================
   Growth Enzyme WeighPOS — Product Card
   Catalogue tile: art, name, category, rate, select to weigh.
   ========================================================================== */

import '../../design-system/components.css'
import { formatCurrency } from '../formatCurrency'
import ProductThumb from './ProductThumb'
import type { Product } from './productTypes'

export type { Product }

export interface ProductCardProps {
  product: Product
  onSelect: (product: Product) => void
}

const ProductCard = ({ product, onSelect }: ProductCardProps) => {
  const sellable = product.sellableStock ?? product.currentStock ?? 0
  const expired = product.expiredStock ?? 0
  const outOfStock = sellable <= 0

  return (
    <button
      type="button"
      className={`product-card ${outOfStock ? 'product-card--out' : ''}`}
      onClick={() => onSelect(product)}
      aria-label={`Weigh ${product.name} at ${formatCurrency(product.price)} per ${product.unit}`}
    >
      <ProductThumb product={product} className="product-card__thumb" />
      <div className="product-card__body">
        <span className="product-card__name">{product.name}</span>
        <span className="product-card__price-row">
          <span className="product-card__amount">
            {formatCurrency(product.price)}
          </span>
          <span className="product-card__unit">/ {product.unit}</span>
        </span>
        <span className="product-card__meta">{product.category}</span>
        <span
          className={`product-card__stock ${
            outOfStock ? 'product-card__stock--empty' : 'product-card__stock--ok'
          }`}
        >
          {outOfStock
            ? expired > 0
              ? `Out of sellable stock (${expired.toFixed(3)} ${product.unit} expired)`
              : 'Out of sellable stock'
            : expired > 0
              ? `Sellable: ${sellable.toFixed(3)} ${product.unit} · ${expired.toFixed(3)} exp`
              : `Sellable: ${sellable.toFixed(3)} ${product.unit}`}
        </span>
      </div>
    </button>
  )
}

ProductCard.displayName = 'ProductCard'
export default ProductCard
