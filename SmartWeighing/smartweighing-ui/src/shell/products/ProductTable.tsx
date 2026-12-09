/* ==========================================================================
   Growth Enzyme WeighPOS — Product Table
   Catalogue table: search, filters, sorting, row selection, pagination.
   Receives pre-filtered/sorted/paginated data from the page.
   ========================================================================== */

import { useCallback, useState, type ChangeEvent } from 'react'
import { Input, Select, Button, Badge } from '../../design-system/components'
import { formatCurrency } from '../formatCurrency'
import type {
  Product,
  ProductFilter,
  ProductSort,
  ProductSortField,
} from './types'

interface ProductTableProps {
  products: Product[]
  total: number
  filter: ProductFilter
  sort: ProductSort
  pagination: { page: number; pageSize: number; total: number }
  categories: string[]
  brands: string[]
  onFilterChange: (updates: Partial<ProductFilter>) => void
  onSortChange: (field: ProductSortField) => void
  onPageChange: (page: number) => void
  onPageSizeChange: (pageSize: number) => void
  onProductSelect: (product: Product) => void
  onEdit: (product: Product) => void
  onDelete: (product: Product) => void
  onToggleFavorite: (product: Product) => void
  selectedIds: string[]
  onSelectionChange: (ids: string[]) => void
}

const SELL_MODE_LABELS: Record<string, string> = {
  weight: 'Weight',
  count: 'Count',
  prepack: 'Prepack',
}

const COLUMNS: { key: ProductSortField | 'select' | 'image' | 'actions' | 'favorite'; label?: string; width: number; numeric?: boolean }[] = [
  { key: 'select', width: 40 },
  { key: 'image', label: 'Product', width: 220 },
  { key: 'sku', label: 'SKU', width: 92 },
  { key: 'plu', label: 'PLU', width: 76 },
  { key: 'category', label: 'Category', width: 116 },
  { key: 'sellMode', label: 'Sell mode', width: 96 },
  { key: 'unit', label: 'Unit', width: 64 },
  { key: 'purchaseCost', label: 'Cost', width: 96, numeric: true },
  { key: 'sellingPrice', label: 'Price', width: 96, numeric: true },
  { key: 'mrp', label: 'MRP', width: 88, numeric: true },
  { key: 'stock', label: 'Sellable', width: 96, numeric: true },
  { key: 'expiredStock', label: 'Expired', width: 84, numeric: true },
  { key: 'status', label: 'Status', width: 88 },
  { key: 'actions', label: 'Actions', width: 132 },
]

const SORTABLE: ProductSortField[] = [
  'name',
  'sku',
  'plu',
  'category',
  'sellMode',
  'unit',
  'purchaseCost',
  'sellingPrice',
  'mrp',
  'stock',
  'expiredStock',
  'status',
  'createdAt',
]

const ProductTable = ({
  products,
  total,
  filter,
  sort,
  pagination,
  categories,
  brands,
  onFilterChange,
  onSortChange,
  onPageChange,
  onPageSizeChange,
  onProductSelect,
  onEdit,
  onDelete,
  onToggleFavorite,
  selectedIds,
  onSelectionChange,
}: ProductTableProps) => {
  const [searchDraft, setSearchDraft] = useState(filter.search)

  const selectedSet = new Set(selectedIds)
  const isAllSelected = products.length > 0 && products.every((p) => selectedSet.has(p.id))
  const isIndeterminate = selectedIds.length > 0 && !isAllSelected

  const handleSearchSubmit = useCallback(
    (value: string) => {
      onFilterChange({ search: value })
    },
    [onFilterChange]
  )

  const handleSearchKeyDown = useCallback(
    (e: React.KeyboardEvent<HTMLInputElement>) => {
      if (e.key === 'Enter') {
        e.preventDefault()
        handleSearchSubmit(searchDraft)
      }
      if (e.key === 'Escape' && searchDraft) {
        setSearchDraft('')
        handleSearchSubmit('')
      }
    },
    [handleSearchSubmit, searchDraft]
  )

  const toggleRow = useCallback(
    (id: string) => {
      const next = new Set(selectedSet)
      if (next.has(id)) next.delete(id)
      else next.add(id)
      onSelectionChange(Array.from(next))
    },
    [selectedSet, onSelectionChange]
  )

  const toggleAll = useCallback(() => {
    if (isAllSelected) onSelectionChange([])
    else onSelectionChange(products.map((p) => p.id))
  }, [isAllSelected, products, onSelectionChange])

  const handleSort = useCallback(
    (field: ProductSortField) => {
      if (!SORTABLE.includes(field)) return
      onSortChange(field)
    },
    [onSortChange]
  )

  const sortIndicator = (field: ProductSortField) => {
    if (sort.field !== field) return null
    return (
      <span className="product-table__sort-indicator" aria-hidden>
        {sort.direction === 'asc' ? '↑' : '↓'}
      </span>
    )
  }

  const ariaSort = (field: ProductSortField): 'ascending' | 'descending' | undefined =>
    sort.field === field
      ? sort.direction === 'asc'
        ? 'ascending'
        : 'descending'
      : undefined

  const getSellableStock = (p: Product) => p.sellableStock ?? p.currentStock ?? 0
  const getExpiredStock = (p: Product) => p.expiredStock ?? 0

  const lowStock = (p: Product) =>
    p.minStockAlert != null && getSellableStock(p) <= p.minStockAlert

  const pageStart = total === 0 ? 0 : (pagination.page - 1) * pagination.pageSize + 1
  const pageEnd = Math.min(pagination.page * pagination.pageSize, total)

  return (
    <div className="product-table">
      <div className="product-table__toolbar">
        <div className="product-table__search">
          <Input
            type="search"
            placeholder="Search name, SKU, PLU, barcode…"
            aria-label="Search products"
            value={searchDraft}
            onChange={(e: ChangeEvent<HTMLInputElement>) => setSearchDraft(e.target.value)}
            onKeyDown={handleSearchKeyDown}
            onBlur={() => handleSearchSubmit(searchDraft)}
          />
        </div>
        <div className="product-table__filters">
          <Select
            aria-label="Filter by category"
            value={filter.category}
            onChange={(e: ChangeEvent<HTMLSelectElement>) =>
              onFilterChange({ category: e.target.value })
            }
          >
            <option value="all">All categories</option>
            {categories.map((cat) => (
              <option key={cat} value={cat}>{cat}</option>
            ))}
          </Select>
          <Select
            aria-label="Filter by brand"
            value={filter.brand}
            onChange={(e: ChangeEvent<HTMLSelectElement>) =>
              onFilterChange({ brand: e.target.value })
            }
          >
            <option value="all">All brands</option>
            {brands.map((brand) => (
              <option key={brand} value={brand}>{brand}</option>
            ))}
          </Select>
          <Select
            aria-label="Filter by sell mode"
            value={filter.sellMode}
            onChange={(e: ChangeEvent<HTMLSelectElement>) =>
              onFilterChange({ sellMode: e.target.value as ProductFilter['sellMode'] })
            }
          >
            <option value="all">All sell modes</option>
            <option value="weight">Weight</option>
            <option value="count">Count</option>
            <option value="prepack">Prepack</option>
          </Select>
          <Select
            aria-label="Filter by status"
            value={filter.status}
            onChange={(e: ChangeEvent<HTMLSelectElement>) =>
              onFilterChange({ status: e.target.value as ProductFilter['status'] })
            }
          >
            <option value="all">All statuses</option>
            <option value="active">Active</option>
            <option value="inactive">Inactive</option>
          </Select>
          <Select
            aria-label="Filter favorites"
            value={filter.favorite === 'all' ? 'all' : filter.favorite ? 'fav' : 'not'}
            onChange={(e: ChangeEvent<HTMLSelectElement>) =>
              onFilterChange({
                favorite:
                  e.target.value === 'all' ? 'all' : e.target.value === 'fav',
              })
            }
          >
            <option value="all">All products</option>
            <option value="fav">Favorites</option>
            <option value="not">Non-favorites</option>
          </Select>
          {(filter.search ||
            filter.category !== 'all' ||
            filter.brand !== 'all' ||
            filter.sellMode !== 'all' ||
            filter.status !== 'all' ||
            filter.favorite !== 'all') && (
            <Button
              variant="ghost"
              size="sm"
              onClick={() => {
                setSearchDraft('')
                onFilterChange({
                  search: '',
                  category: 'all',
                  brand: 'all',
                  sellMode: 'all',
                  status: 'all',
                  favorite: 'all',
                })
              }}
            >
              Clear
            </Button>
          )}
        </div>
        <div className="product-table__count" aria-live="polite">
          {total} product{total !== 1 ? 's' : ''}
        </div>
      </div>

      {selectedIds.length > 0 && (
        <div className="product-table__bulk-bar" role="status">
          <span>
            {selectedIds.length} selected
          </span>
          <Button variant="ghost" size="sm" onClick={() => onSelectionChange([])}>
            Clear selection
          </Button>
        </div>
      )}

      <div className="product-table__wrapper">
        <table className="table product-table__table">
          <thead>
            <tr>
              <th style={{ width: COLUMNS[0].width }}>
                <input
                  ref={(el) => {
                    if (el) el.indeterminate = isIndeterminate
                  }}
                  type="checkbox"
                  checked={isAllSelected}
                  aria-label="Select all products on this page"
                  onChange={toggleAll}
                />
              </th>
              {COLUMNS.slice(1).map((col) => {
                const field = col.key as ProductSortField
                const sortable = SORTABLE.includes(field)
                return (
                  <th
                    key={col.key}
                    style={{ width: col.width }}
                    className={col.numeric ? 'numeric' : undefined}
                    aria-sort={sortable ? ariaSort(field) : undefined}
                  >
                    {sortable ? (
                      <button
                        type="button"
                        className="product-table__sort-button"
                        onClick={() => handleSort(field)}
                      >
                        {col.label}
                        {sortIndicator(field)}
                      </button>
                    ) : (
                      col.label
                    )}
                  </th>
                )
              })}
            </tr>
          </thead>
          <tbody>
            {products.length === 0 && (
              <tr>
                <td colSpan={COLUMNS.length} className="product-table__empty">
                  No products match the current filters
                </td>
              </tr>
            )}
            {products.map((product) => {
              const isSelected = selectedSet.has(product.id)
              const image = product.images.find((i) => i.isPrimary)?.url
              return (
                <tr
                  key={product.id}
                  className={`product-table__row${isSelected ? ' product-table__row--selected' : ''}`}
                  tabIndex={0}
                  onClick={(e) => {
                    if ((e.target as HTMLElement).closest('button, input, select, a')) return
                    onProductSelect(product)
                  }}
                  onKeyDown={(e) => {
                    if (e.key === 'Enter' && e.target === e.currentTarget) {
                      onProductSelect(product)
                    }
                  }}
                >
                  <td onClick={(e) => e.stopPropagation()}>
                    <input
                      type="checkbox"
                      checked={isSelected}
                      aria-label={`Select ${product.nameEn}`}
                      onChange={() => toggleRow(product.id)}
                    />
                  </td>
                  <td>
                    <div className="product-table__cell-product">
                      <div className="product-table__cell-image">
                        {image ? (
                          <img src={image} alt="" className="product-table__cell-image-img" />
                        ) : (
                          <span className="product-table__cell-image-placeholder" aria-hidden>
                            {product.nameEn.charAt(0).toUpperCase()}
                          </span>
                        )}
                      </div>
                      <div className="product-table__cell-info">
                        <div className="product-table__cell-name">
                          <button
                            type="button"
                            className="product-table__name-button"
                            onClick={(e) => {
                              e.stopPropagation()
                              onProductSelect(product)
                            }}
                          >
                            {product.nameEn}
                          </button>
                          <button
                            type="button"
                            className={`product-table__fav${product.isFavorite ? ' product-table__fav--on' : ''}`}
                            aria-label={
                              product.isFavorite
                                ? `Remove ${product.nameEn} from favorites`
                                : `Add ${product.nameEn} to favorites`
                            }
                            aria-pressed={product.isFavorite}
                            onClick={(e) => {
                              e.stopPropagation()
                              onToggleFavorite(product)
                            }}
                          >
                            {product.isFavorite ? '★' : '☆'}
                          </button>
                        </div>
                        {product.nameTamil && (
                          <div className="product-table__cell-tamil">{product.nameTamil}</div>
                        )}
                        <div className="product-table__cell-short">{product.shortLabel}</div>
                      </div>
                    </div>
                  </td>
                  <td className="numeric product-table__cell-mono">{product.sku}</td>
                  <td className="numeric product-table__cell-mono">{product.plu}</td>
                  <td>{product.category}</td>
                  <td>
                    <Badge variant="neutral">{SELL_MODE_LABELS[product.sellMode] ?? product.sellMode}</Badge>
                  </td>
                  <td>{product.unit}</td>
                  <td className="numeric">{formatCurrency(product.purchaseCost)}</td>
                  <td className="numeric product-table__cell-price">
                    {formatCurrency(product.sellingPrice)}
                  </td>
                  <td className="numeric">
                    {product.mrp != null ? formatCurrency(product.mrp) : '—'}
                  </td>
                  <td className="numeric product-table__cell-stock">
                    <div>
                      {getSellableStock(product)}
                      {lowStock(product) && (
                        <span className="product-table__cell-stock-low">Low</span>
                      )}
                    </div>
                    {getExpiredStock(product) > 0 && (
                      <div className="product-table__cell-stock-sub">
                        On-hand: {product.currentStock ?? 0}
                      </div>
                    )}
                  </td>
                  <td className="numeric product-table__cell-stock">
                    {getExpiredStock(product) > 0 ? (
                      <span className="product-table__cell-stock-expired">
                        {getExpiredStock(product)}
                      </span>
                    ) : (
                      <span className="product-table__cell-stock-sub">0</span>
                    )}
                  </td>
                  <td>
                    <Badge variant={product.isActive ? 'primary' : 'neutral'}>
                      {product.isActive ? 'Active' : 'Inactive'}
                    </Badge>
                  </td>
                  <td className="product-table__cell-actions" onClick={(e) => e.stopPropagation()}>
                    <Button
                      variant="ghost"
                      size="sm"
                      onClick={() => onProductSelect(product)}
                    >
                      View
                    </Button>
                    <Button
                      variant="ghost"
                      size="sm"
                      onClick={() => onEdit(product)}
                    >
                      Edit
                    </Button>
                    <Button
                      variant="ghost"
                      size="sm"
                      className="product-table__delete"
                      onClick={() => onDelete(product)}
                    >
                      Delete
                    </Button>
                  </td>
                </tr>
              )
            })}
          </tbody>
        </table>
      </div>

      <div className="product-table__pagination">
        <div className="product-table__pagination-info">
          {total === 0
            ? 'No products'
            : `Showing ${pageStart}–${pageEnd} of ${total}`}
        </div>
        <div className="product-table__pagination-controls">
          <Button
            variant="ghost"
            size="sm"
            disabled={pagination.page <= 1}
            onClick={() => onPageChange(pagination.page - 1)}
          >
            Previous
          </Button>
          <span className="product-table__page-of">
            Page {pagination.page} of {Math.max(1, Math.ceil(total / pagination.pageSize))}
          </span>
          <Button
            variant="ghost"
            size="sm"
            disabled={pagination.page * pagination.pageSize >= total}
            onClick={() => onPageChange(pagination.page + 1)}
          >
            Next
          </Button>
          <Select
            aria-label="Rows per page"
            value={pagination.pageSize}
            onChange={(e: ChangeEvent<HTMLSelectElement>) =>
              onPageSizeChange(Number(e.target.value))
            }
          >
            <option value={10}>10 / page</option>
            <option value={15}>15 / page</option>
            <option value={25}>25 / page</option>
            <option value={50}>50 / page</option>
          </Select>
        </div>
      </div>
    </div>
  )
}

ProductTable.displayName = 'ProductTable'
export default ProductTable
