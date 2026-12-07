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
  return (
    <button
      type="button"
      className="product-card"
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
      </div>
    </button>
  )
}

ProductCard.displayName = 'ProductCard'
export default ProductCard
