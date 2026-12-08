/* ==========================================================================
   Growth Enzyme WeighPOS — Purchases Shell Page
   Loads active catalogue products via productService and connects PurchasesPage
   to SQLite in Desktop mode or in-memory session storage in localhost browser.
   ========================================================================== */

import { useEffect, useMemo, useState } from 'react'
import PurchasesPageImpl from '../../features/purchases/PurchasesPage'
import { MOCK_SUPPLIERS } from '../../features/purchases/data/suppliers'
import {
  createDesktopPurchaseService,
  createPurchaseService,
  type PurchaseProductInfo,
} from '../../features/purchases/services/purchaseService'
import { isDesktop } from '../../webview'
import { productService } from '../products/mock-data'
import '../../features/purchases/purchases.css'

const PurchasesShellPage = () => {
  const [products, setProducts] = useState<PurchaseProductInfo[]>([])
  const [loading, setLoading] = useState(true)
  const [loadError, setLoadError] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    void (async () => {
      try {
        const all = await productService.listAll({ status: 'active' })
        if (cancelled) return
        setProducts(
          all.map((p) => ({
            id: p.id,
            nameEn: p.nameEn,
            sku: p.sku,
            unit: p.unit,
            expiryTracking: p.expiryTracking,
          }))
        )
        setLoadError(null)
      } catch {
        if (!cancelled) {
          setProducts([])
          setLoadError('Could not load the active product catalogue')
        }
      } finally {
        if (!cancelled) setLoading(false)
      }
    })()
    return () => {
      cancelled = true
    }
  }, [])

  const service = useMemo(
    () =>
      isDesktop()
        ? createDesktopPurchaseService(products)
        : createPurchaseService({
            suppliers: MOCK_SUPPLIERS,
            products,
          }),
    [products]
  )

  if (loading) {
    return (
      <div className="purchases-page">
        <div className="purchases-list">
          <div className="purchases-list__empty" role="status" aria-busy="true">
            <p className="purchases-list__empty-title">Loading product catalogue…</p>
            <p className="purchases-list__empty-detail">
              Fetching active products for purchase receipt entry
            </p>
          </div>
        </div>
      </div>
    )
  }

  if (loadError) {
    return (
      <div className="purchases-page">
        <div className="purchases-list">
          <div className="purchases-list__empty" role="alert">
            <p className="purchases-list__empty-title">Product catalogue unavailable</p>
            <p className="purchases-list__empty-detail">{loadError}</p>
          </div>
        </div>
      </div>
    )
  }

  return <PurchasesPageImpl service={service} products={products} />
}

PurchasesShellPage.displayName = 'PurchasesShellPage'
export default PurchasesShellPage
