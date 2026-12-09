/* ==========================================================================
   Growth Enzyme WeighPOS — Inventory Shell Page
   Wires OpeningStockPage to the active product catalogue and the desktop
   SQLite WebView2 bridge (PurchaseStore.PostOpeningStock).
   ========================================================================== */

import { useCallback, useEffect, useState } from 'react'
import OpeningStockPage from '../../features/inventory-control/OpeningStockPage'
import type { OpeningStockProductInfo } from '../../features/inventory-control/types/openingStock'
import { isDesktop } from '../../webview'
import { productService } from '../products/mock-data'

const mapOpeningProducts = (
  all: Awaited<ReturnType<typeof productService.listAll>>
): OpeningStockProductInfo[] =>
  all.map((p) => ({
    id: p.id,
    nameEn: p.nameEn,
    sku: p.sku,
    unit: p.unit,
    purchaseCost: p.purchaseCost,
    currentStock: p.currentStock ?? 0,
    batchTracking: p.batchTracking,
    expiryTracking: p.expiryTracking,
  }))

const InventoryShellPage = () => {
  const [products, setProducts] = useState<OpeningStockProductInfo[]>([])
  const [loading, setLoading] = useState(true)
  const [loadError, setLoadError] = useState<string | null>(null)
  const desktopHost = isDesktop()

  useEffect(() => {
    let active = true
    void (async () => {
      try {
        const all = await productService.listAll({ status: 'active' })
        if (!active) return
        setProducts(mapOpeningProducts(all))
        setLoadError(null)
      } catch {
        if (!active) return
        setProducts([])
        setLoadError('Could not load the active product catalogue')
      } finally {
        if (active) setLoading(false)
      }
    })()
    return () => {
      active = false
    }
  }, [])

  const handleStockUpdated = useCallback((productId: string, updatedCurrentStock: number) => {
    setProducts((prev) =>
      prev.map((p) =>
        p.id === productId ? { ...p, currentStock: updatedCurrentStock } : p
      )
    )
  }, [])

  if (loading) {
    return (
      <div className="opening-page">
        <div className="opening-card" role="status" aria-busy="true">
          <div className="opening-empty">Loading active products for opening stock…</div>
        </div>
      </div>
    )
  }

  if (loadError) {
    return (
      <div className="opening-page">
        <div className="opening-page__banner opening-page__banner--error" role="alert">
          <p className="opening-page__banner-title">Product catalogue unavailable</p>
          <p className="opening-page__banner-detail">{loadError}</p>
        </div>
      </div>
    )
  }

  return (
    <OpeningStockPage
      products={products}
      desktopMode={desktopHost}
      onStockUpdated={handleStockUpdated}
    />
  )
}

InventoryShellPage.displayName = 'InventoryShellPage'
export default InventoryShellPage
