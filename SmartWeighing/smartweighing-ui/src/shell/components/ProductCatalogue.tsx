/* ==========================================================================
   Growth Enzyme WeighPOS — Product Catalogue
   Searchable product grid. Select a product to open weighing.
   ========================================================================== */

import { useMemo, useState } from 'react'
import { Input } from '../../design-system/components'
import ProductCard, { type Product } from './ProductCard'

export { type Product }

export interface ProductCatalogueProps {
  products: Product[]
  onSelect: (product: Product) => void
}

const ProductCatalogue = ({ products, onSelect }: ProductCatalogueProps) => {
  const [search, setSearch] = useState('')
  const [activeCategory, setActiveCategory] = useState<string>('All')
  const query = search.trim().toLocaleLowerCase('en-IN')

  const categories = useMemo(() => {
    const set = new Set(products.map((p) => p.category).filter(Boolean))
    return ['All', ...Array.from(set).sort((a, b) => a.localeCompare(b))]
  }, [products])

  // Reset category chip if the active one disappears after a refresh.
  const effectiveCategory =
    activeCategory !== 'All' && !categories.includes(activeCategory)
      ? 'All'
      : activeCategory

  const filtered = useMemo(() => {
    return products.filter((p) => {
      const codes = [p.barcode, p.plu]
      const matchesSearch =
        !query ||
        p.name.toLocaleLowerCase('en-IN').includes(query) ||
        p.category.toLocaleLowerCase('en-IN').includes(query) ||
        codes.some((code) => code?.toLocaleLowerCase('en-IN').includes(query))
      const matchesCategory =
        effectiveCategory === 'All' || p.category === effectiveCategory
      return matchesSearch && matchesCategory
    })
  }, [products, query, effectiveCategory])

  return (
    <section className="product-catalogue" aria-label="Product catalogue">
      <div className="product-catalogue__header">
        <div className="product-catalogue__heading">
          <h2 className="product-catalogue__title">Products</h2>
          <p className="product-catalogue__subtitle">Select an item to weigh</p>
        </div>
        <div className="product-catalogue__search">
          <svg
            className="product-catalogue__search-icon"
            xmlns="http://www.w3.org/2000/svg"
            width="16"
            height="16"
            viewBox="0 0 16 16"
            fill="none"
            stroke="currentColor"
            strokeWidth="1.5"
            strokeLinecap="round"
            strokeLinejoin="round"
            aria-hidden
          >
            <circle cx="7" cy="7" r="5" />
            <path d="M10 10l2.5 2.5" />
          </svg>
          <Input
            className="product-catalogue__search-input"
            placeholder="Search products"
            aria-label="Search products"
            value={search}
            onChange={(e: React.ChangeEvent<HTMLInputElement>) =>
              setSearch(e.target.value)
            }
          />
        </div>
      </div>

      <div className="product-catalogue__categories" role="tablist" aria-label="Categories">
        {categories.map((cat) => (
          <button
            key={cat}
            type="button"
            role="tab"
            aria-selected={effectiveCategory === cat}
            className={`product-catalogue__category ${
              effectiveCategory === cat ? 'product-catalogue__category--active' : ''
            }`}
            onClick={() => setActiveCategory(cat)}
          >
            {cat}
          </button>
        ))}
      </div>

      <div className="product-catalogue__grid">
        {filtered.length === 0 ? (
          <div className="product-catalogue__empty" role="status">
            No products match these filters
          </div>
        ) : (
          filtered.map((p) => (
            <ProductCard key={p.id} product={p} onSelect={onSelect} />
          ))
        )}
      </div>
    </section>
  )
}

ProductCatalogue.displayName = 'ProductCatalogue'
export default ProductCatalogue
