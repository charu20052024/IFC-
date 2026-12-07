/* ==========================================================================
   Growth Enzyme WeighPOS — Products Page
   Catalogue header, filters, table, add/edit form, details view and
   bulk import/export. Backed by an isolated mock service layer.
   ========================================================================== */

import { useCallback, useEffect, useMemo, useState } from 'react'
import { Button } from '../../design-system/components'
import ProductTable from '../products/ProductTable'
import ProductForm from '../products/ProductForm'
import ProductDetails from '../products/ProductDetails'
import BulkImportExport from '../products/BulkImportExport'
import { productService } from '../products/mock-data'
import type {
  Product,
  ProductDraft,
  ProductFilter,
  ProductSort,
  ProductSortField,
  ProductStats,
  PaginationState,
} from '../products/types'

const INITIAL_FILTER: ProductFilter = {
  search: '',
  category: 'all',
  brand: 'all',
  sellMode: 'all',
  status: 'all',
  favorite: 'all',
}

const INITIAL_SORT: ProductSort = { field: 'name', direction: 'asc' }

const ProductsPage = () => {
  const [products, setProducts] = useState<Product[]>([])
  const [stats, setStats] = useState<ProductStats | null>(null)
  const [categories, setCategories] = useState<string[]>([])
  const [brands, setBrands] = useState<string[]>([])
  const [filter, setFilter] = useState<ProductFilter>(INITIAL_FILTER)
  const [sort, setSort] = useState<ProductSort>(INITIAL_SORT)
  const [pagination, setPagination] = useState<PaginationState>({
    page: 1,
    pageSize: 15,
    total: 0,
  })
  const [loading, setLoading] = useState(false)

  const [showForm, setShowForm] = useState(false)
  const [showDetails, setShowDetails] = useState(false)
  const [showImport, setShowImport] = useState(false)
  const [editingProduct, setEditingProduct] = useState<Product | null>(null)
  const [viewingProduct, setViewingProduct] = useState<Product | null>(null)
  const [formBusy, setFormBusy] = useState(false)
  const [selectedIds, setSelectedIds] = useState<string[]>([])
  const [notice, setNotice] = useState('')

  const fetchProducts = useCallback(async () => {
    setLoading(true)
    try {
      const result = await productService.getProducts({ filter, sort, pagination })
      setProducts(result.products)
      setPagination((prev) => ({ ...prev, total: result.total }))
      if (result.total > 0 && result.products.length === 0) {
        const lastPage = Math.max(1, Math.ceil(result.total / pagination.pageSize))
        if (lastPage !== pagination.page) setPagination((p) => ({ ...p, page: lastPage }))
      }
    } finally {
      setLoading(false)
    }
  }, [filter, sort, pagination.page, pagination.pageSize])

  const fetchMeta = useCallback(async () => {
    const [all, , brandList, s] = await Promise.all([
      productService.listAll(),
      productService.listAll(),
      productService.listAll(),
      productService.getStats(),
    ])
    setCategories(Array.from(new Set(all.map((p) => p.category))).sort())
    setBrands(Array.from(new Set(brandList.map((p) => p.brand))).filter(Boolean).sort())
    setStats(s)
    return all
  }, [])

  useEffect(() => {
    void fetchProducts()
  }, [fetchProducts])

  useEffect(() => {
    void fetchMeta()
  }, [fetchMeta])

  // Keep totals, stats and lists fresh after mutations.
  const refreshAll = useCallback(async () => {
    await Promise.all([fetchProducts(), fetchMeta()])
  }, [fetchProducts, fetchMeta])

  const showNotice = useCallback((message: string) => {
    setNotice(message)
    window.setTimeout(() => setNotice(''), 3200)
  }, [])

  const handleFilterChange = useCallback((updates: Partial<ProductFilter>) => {
    setFilter((prev) => ({ ...prev, ...updates }))
    setPagination((prev) => ({ ...prev, page: 1 }))
    setSelectedIds([])
  }, [])

  const handleSortChange = useCallback((field: ProductSortField) => {
    setSort((prev) =>
      prev.field === field
        ? { field, direction: prev.direction === 'asc' ? 'desc' : 'asc' }
        : { field, direction: 'asc' }
    )
    setPagination((prev) => ({ ...prev, page: 1 }))
  }, [])

  const handleAdd = useCallback(() => {
    setEditingProduct(null)
    setShowForm(true)
  }, [])

  const handleEdit = useCallback((product: Product) => {
    setShowDetails(false)
    setViewingProduct(null)
    setEditingProduct(product)
    setShowForm(true)
  }, [])

  const handleView = useCallback((product: Product) => {
    setViewingProduct(product)
    setShowDetails(true)
  }, [])

  const handleDelete = useCallback(
    async (product: Product) => {
      await productService.deleteProduct(product.id)
      setShowDetails(false)
      setViewingProduct(null)
      setSelectedIds((prev) => prev.filter((id) => id !== product.id))
      showNotice(`${product.nameEn} deleted`)
      await refreshAll()
    },
    [refreshAll, showNotice]
  )

  const handleToggleFavorite = useCallback(
    async (product: Product) => {
      await productService.updateProduct(product.id, { isFavorite: !product.isFavorite })
      await refreshAll()
    },
    [refreshAll]
  )

  const handleSave = useCallback(
    async (draft: ProductDraft) => {
      setFormBusy(true)
      try {
        if (editingProduct) {
          const updated = await productService.updateProduct(editingProduct.id, draft)
          if (updated) setViewingProduct(updated)
          showNotice(`${draft.nameEn} updated`)
        } else {
          const created = await productService.createProduct(draft)
          showNotice(`${created.nameEn} added (${created.internalId})`)
        }
        setShowForm(false)
        setEditingProduct(null)
        await refreshAll()
      } finally {
        setFormBusy(false)
      }
    },
    [editingProduct, refreshAll, showNotice]
  )

  const handleSaveAndAdd = useCallback(
    async (draft: ProductDraft) => {
      setFormBusy(true)
      try {
        const created = await productService.createProduct(draft)
        showNotice(`${created.nameEn} added — enter the next product`)
        setEditingProduct(null)
        await refreshAll()
      } finally {
        setFormBusy(false)
      }
    },
    [refreshAll, showNotice]
  )

  const handleImport = useCallback(
    async (drafts: ProductDraft[]) => {
      await productService.createMany(drafts)
      showNotice(`${drafts.length} product${drafts.length !== 1 ? 's' : ''} imported`)
      await refreshAll()
    },
    [refreshAll, showNotice]
  )

  const handleExport = useCallback(
    async (scope: 'all' | 'filtered') => {
      const rows =
        scope === 'all'
          ? await productService.listAll()
          : await productService.listAll(filter)
      const blob = await productService.exportProducts(rows)
      const url = URL.createObjectURL(blob)
      const a = document.createElement('a')
      a.href = url
      a.download = `weighpos-products-${scope}-${new Date().toISOString().slice(0, 10)}.csv`
      document.body.appendChild(a)
      a.click()
      document.body.removeChild(a)
      URL.revokeObjectURL(url)
      showNotice(`${rows.length} product${rows.length !== 1 ? 's' : ''} exported`)
    },
    [filter, showNotice]
  )

  const statsLabel = useMemo(() => {
    if (!stats) return 'Loading catalogue…'
    const parts = [`${stats.total} total`, `${stats.active} active`]
    if (stats.inactive > 0) parts.push(`${stats.inactive} inactive`)
    if (stats.favorites > 0) parts.push(`${stats.favorites} favorite${stats.favorites !== 1 ? 's' : ''}`)
    return parts.join(' · ')
  }, [stats])

  if (showForm) {
    return (
      <div className="products-page">
        <ProductForm
          product={editingProduct}
          isLoading={formBusy}
          onSave={handleSave}
          onSaveAndAdd={handleSaveAndAdd}
          onCancel={() => {
            setShowForm(false)
            setEditingProduct(null)
          }}
        />
      </div>
    )
  }

  return (
    <div className="products-page">
      <div className="products-page__header">
        <div className="products-page__counts" aria-live="polite">
          <span className="products-page__count-main">
            {stats ? `${stats.total}` : '—'}
          </span>
          <span className="products-page__count-label">products</span>
          <span className="products-page__count-detail">{statsLabel}</span>
        </div>
        <div className="products-page__actions">
          <Button variant="secondary" size="md" onClick={() => setShowImport(true)}>
            Import
          </Button>
          <Button
            variant="ghost"
            size="md"
            onClick={() => void handleExport('filtered')}
            disabled={loading}
          >
            Export
          </Button>
          <Button variant="primary" size="md" onClick={handleAdd}>
            Add product
          </Button>
        </div>
      </div>

      {notice && (
        <div className="products-page__notice" role="status">
          {notice}
        </div>
      )}

      <div className="products-page__surface">
        <ProductTable
          products={products}
          total={pagination.total}
          filter={filter}
          sort={sort}
          pagination={pagination}
          categories={categories}
          brands={brands}
          onFilterChange={handleFilterChange}
          onSortChange={handleSortChange}
          onPageChange={(page) => setPagination((prev) => ({ ...prev, page }))}
          onPageSizeChange={(pageSize) =>
            setPagination((prev) => ({ ...prev, pageSize, page: 1 }))
          }
          onProductSelect={handleView}
          onEdit={handleEdit}
          onDelete={handleDelete}
          onToggleFavorite={handleToggleFavorite}
          selectedIds={selectedIds}
          onSelectionChange={setSelectedIds}
        />
      </div>

      {showDetails && viewingProduct && (
        <ProductDetails
          product={viewingProduct}
          onEdit={handleEdit}
          onClose={() => {
            setShowDetails(false)
            setViewingProduct(null)
          }}
          onDelete={handleDelete}
        />
      )}

      {showImport && (
        <BulkImportExport
          open={showImport}
          onClose={() => setShowImport(false)}
          onImport={handleImport}
          onExport={(scope) => void handleExport(scope)}
          products={products}
          filteredCount={pagination.total}
        />
      )}
    </div>
  )
}

ProductsPage.displayName = 'ProductsPage'
export default ProductsPage
