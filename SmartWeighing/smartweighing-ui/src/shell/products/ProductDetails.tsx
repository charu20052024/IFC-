/* ==========================================================================
   Growth Enzyme WeighPOS — Product Details
   Read-only product view with image, full metadata and Edit action.
   ========================================================================== */

import { useState } from 'react'
import { Button, Badge } from '../../design-system/components'
import { formatCurrency } from '../formatCurrency'
import type { Product } from './types'

interface ProductDetailsProps {
  product: Product
  onEdit: (product: Product) => void
  onClose: () => void
  onDelete?: (product: Product) => void
}

const SELL_MODE_LABELS: Record<string, string> = {
  weight: 'Weight',
  count: 'Count',
  prepack: 'Prepack',
}

const TAX_LABELS: Record<string, string> = {
  inclusive: 'Tax inclusive',
  exclusive: 'Tax exclusive',
}

const Row = ({ label, value }: { label: string; value: React.ReactNode }) => (
  <div className="product-details__row">
    <span className="product-details__row-label">{label}</span>
    <span className="product-details__row-value">{value}</span>
  </div>
)

const Card = ({
  title,
  children,
  className = '',
}: {
  title: string
  children: React.ReactNode
  className?: string
}) => (
  <section className={`product-details__card ${className}`}>
    <h3 className="product-details__card-title">{title}</h3>
    {children}
  </section>
)

const ProductDetails = ({ product, onEdit, onClose, onDelete }: ProductDetailsProps) => {
  const [deleteConfirm, setDeleteConfirm] = useState(false)
  const image = product.images.find((i) => i.isPrimary)?.url

  const formatStamp = (iso: string) =>
    new Date(iso).toLocaleString('en-IN', {
      day: 'numeric',
      month: 'short',
      year: 'numeric',
      hour: '2-digit',
      minute: '2-digit',
    })

  return (
    <div className="overlay" role="dialog" aria-modal="true" aria-label={`Product details: ${product.nameEn}`}>
      <div className="product-details-panel" onClick={(e) => e.stopPropagation()}>
        <div className="product-details">
          <header className="product-details__header">
            <div className="product-details__heading">
              <div className="product-details__thumb" aria-hidden={!image}>
                {image ? (
                  <img src={image} alt="" />
                ) : (
                  <span>{product.nameEn.charAt(0).toUpperCase()}</span>
                )}
              </div>
              <div>
                <h2 className="product-details__title">{product.nameEn}</h2>
                <div className="product-details__subtitle">
                  {product.nameTamil && <span lang="ta">{product.nameTamil}</span>}
                  <span className="product-details__mono">{product.internalId}</span>
                  <Badge variant={product.isActive ? 'primary' : 'neutral'}>
                    {product.isActive ? 'Active' : 'Inactive'}
                  </Badge>
                  {product.isFavorite && <Badge variant="secondary">Favorite</Badge>}
                </div>
              </div>
            </div>
            <div className="product-details__actions">
              <Button variant="ghost" size="md" onClick={onClose}>
                Close
              </Button>
              <Button variant="secondary" size="md" onClick={() => onEdit(product)}>
                Edit
              </Button>
              {onDelete && (
                <Button variant="danger" size="md" onClick={() => setDeleteConfirm(true)}>
                  Delete
                </Button>
              )}
            </div>
          </header>

          <div className="product-details__content">
            <Card title="Identity">
              <Row label="Internal ID" value={<span className="product-details__mono">{product.internalId}</span>} />
              <Row label="SKU" value={<span className="product-details__mono">{product.sku}</span>} />
              <Row label="PLU" value={<span className="product-details__mono">{product.plu}</span>} />
              <Row label="Short label" value={product.shortLabel} />
              <Row label="Category" value={product.category} />
              <Row label="Brand" value={product.brand || '—'} />
              <Row label="Description" value={product.description || '—'} />
            </Card>

            <Card title="Barcodes">
              {product.barcodes.length === 0 ? (
                <Row label="None" value="—" />
              ) : (
                product.barcodes.map((b) => (
                  <Row
                    key={b.id}
                    label={`${b.type.toUpperCase()}${b.isPrimary ? ' · primary' : ''}`}
                    value={<span className="product-details__mono">{b.value}</span>}
                  />
                ))
              )}
            </Card>

            <Card title="Selling configuration">
              <Row label="Sell mode" value={SELL_MODE_LABELS[product.sellMode] ?? product.sellMode} />
              <Row label="Unit" value={product.unit} />
              <Row label="Pricing base qty" value={<span className="product-details__mono">{product.pricingBaseQty}</span>} />
              <Row label="Min sale qty" value={<span className="product-details__mono">{product.minSaleQty}</span>} />
              {product.maxSaleQty != null && (
                <Row label="Max sale qty" value={<span className="product-details__mono">{product.maxSaleQty}</span>} />
              )}
              {product.sellMode === 'weight' && product.weightModeApprovedTare != null && (
                <Row
                  label="Approved tare"
                  value={<span className="product-details__mono">{product.weightModeApprovedTare} kg</span>}
                />
              )}
              {product.sellMode === 'prepack' && (
                <>
                  <Row
                    label="Prepack"
                    value={
                      <span className="product-details__mono">
                        {product.prepackWeight} {product.prepackUnit}
                      </span>
                    }
                  />
                  <Row label="Price per pack" value={formatCurrency(product.pricePerPack ?? 0)} />
                </>
              )}
              {product.nonScaleConversion && (
                <Row
                  label="Conversion"
                  value={
                    <span className="product-details__mono">
                      1 {product.unit} = {product.nonScaleConversion.factor}{' '}
                      {product.nonScaleConversion.baseUnit} (non-scale)
                    </span>
                  }
                />
              )}
            </Card>

            <Card title="Pricing & tax">
              <Row label="Purchase cost" value={formatCurrency(product.purchaseCost)} />
              <Row label="Selling price" value={formatCurrency(product.sellingPrice)} />
              <Row label="MRP" value={product.mrp != null ? formatCurrency(product.mrp) : '—'} />
              <Row label="Tax" value={TAX_LABELS[product.taxCategory] ?? product.taxCategory} />
              <Row label="HSN" value={product.hsnCode || '—'} />
              <Row label="Currency" value="INR (₹)" />
            </Card>

            <Card title="Inventory">
              <Row
                label="Sellable stock"
                value={
                  <span className="product-details__mono">
                    {product.sellableStock ?? product.currentStock ?? 0} {product.unit}
                  </span>
                }
              />
              <Row
                label="Expired stock"
                value={
                  <span
                    className={`product-details__mono${
                      (product.expiredStock ?? 0) > 0 ? ' product-table__cell-stock-expired' : ''
                    }`}
                  >
                    {product.expiredStock ?? 0} {product.unit}
                  </span>
                }
              />
              <Row
                label="Total on-hand"
                value={
                  <span className="product-details__mono">
                    {product.currentStock ?? 0} {product.unit}
                  </span>
                }
              />
              <Row label="Reorder threshold" value={<span className="product-details__mono">{product.reorderThreshold}</span>} />
              <Row label="Opening stock" value={<span className="product-details__mono">{product.openingStock ?? '—'}</span>} />
              <Row label="Min alert" value={<span className="product-details__mono">{product.minStockAlert ?? '—'}</span>} />
              <Row label="Max alert" value={<span className="product-details__mono">{product.maxStockAlert ?? '—'}</span>} />
              <Row label="Batch tracking" value={product.batchTracking ? 'Yes' : 'No'} />
              <Row label="Expiry tracking" value={product.expiryTracking ? 'Yes' : 'No'} />
            </Card>

            <Card title="Supplier">
              {product.supplierMapping ? (
                <>
                  <Row label="Supplier" value={product.supplierMapping.supplierName} />
                  <Row
                    label="Product code"
                    value={<span className="product-details__mono">{product.supplierMapping.supplierProductCode || '—'}</span>}
                  />
                  <Row label="Purchase ref" value={product.supplierMapping.purchaseReference || '—'} />
                </>
              ) : (
                <Row label="Mapping" value={<span className="product-details__muted">No supplier mapped</span>} />
              )}
            </Card>

            <Card title="Timestamps" className="product-details__card--wide">
              <Row label="Created" value={<span className="product-details__mono">{formatStamp(product.createdAt)}</span>} />
              <Row label="Updated" value={<span className="product-details__mono">{formatStamp(product.updatedAt)}</span>} />
            </Card>
          </div>
        </div>

        {deleteConfirm && (
          <div className="overlay overlay--nested" onClick={() => setDeleteConfirm(false)}>
            <div
              className="dialog"
              role="alertdialog"
              aria-modal="true"
              aria-label="Delete product"
              onClick={(e) => e.stopPropagation()}
              style={{ maxWidth: '420px' }}
            >
              <div className="dialog-header">
                <h2 className="dialog-title">Delete product</h2>
              </div>
              <div className="dialog-content">
                <p style={{ margin: 0, fontSize: 14, lineHeight: 1.6 }}>
                  Delete <strong>{product.nameEn}</strong> ({product.sku})? This cannot be undone.
                </p>
              </div>
              <div className="dialog-footer">
                <Button variant="ghost" size="md" onClick={() => setDeleteConfirm(false)}>
                  Cancel
                </Button>
                <Button
                  variant="danger"
                  size="md"
                  onClick={() => {
                    setDeleteConfirm(false)
                    onDelete?.(product)
                  }}
                >
                  Delete
                </Button>
              </div>
            </div>
          </div>
        )}
      </div>
    </div>
  )
}

ProductDetails.displayName = 'ProductDetails'
export default ProductDetails
