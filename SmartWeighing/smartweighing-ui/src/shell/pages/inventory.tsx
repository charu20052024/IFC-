/* ==========================================================================
   Growth Enzyme WeighPOS — Inventory Shell Page
   Wires Opening Stock and Wastage & Adjustments to:
   - Desktop WebView2 SQLite when inside SmartWeighing.Desktop
   - Desktop loopback HTTP API (127.0.0.1:5174) when localhost browser can reach Desktop
   - Explicit read-only disabled state when Desktop host is unavailable
   ========================================================================== */

import { useCallback, useEffect, useState } from 'react'
import { useOptionalAuth } from '../../features/auth/AuthContext'
import OpeningStockPage from '../../features/inventory-control/OpeningStockPage'
import WastageAdjustmentPanel from '../../features/inventory-control/WastageAdjustmentPanel'
import {
  createDesktopOpeningStockService,
  createUnavailableOpeningStockService,
  resolveBrowserOpeningStockSession,
  type OpeningStockService,
} from '../../features/inventory-control/services/openingStockService'
import {
  createDesktopStockAdjustmentService,
  createHttpStockAdjustmentService,
  createUnavailableStockAdjustmentService,
  type StockAdjustmentService,
} from '../../features/inventory-control/services/stockAdjustmentService'
import type { OpeningStockProductInfo } from '../../features/inventory-control/types/openingStock'
import { isDesktop } from '../../webview'
import {
  invalidateDesktopProductCache,
  productService,
  refreshDesktopProductStock,
} from '../products/mock-data'

type InventoryTab = 'opening' | 'adjustments'

const mapOpeningProducts = (
  all: Awaited<ReturnType<typeof productService.listAll>>
): OpeningStockProductInfo[] =>
  all.map((p) => {
    const currentStock = p.currentStock ?? 0
    return {
      id: p.id,
      nameEn: p.nameEn,
      sku: p.sku,
      unit: p.unit,
      purchaseCost: p.purchaseCost,
      currentStock,
      sellableStock: p.sellableStock ?? currentStock,
      expiredStock: p.expiredStock ?? 0,
      batchTracking: p.batchTracking,
      expiryTracking: p.expiryTracking,
    }
  })

const InventoryShellPage = () => {
  const auth = useOptionalAuth()
  const canAdjustInventory = auth?.can('inventory.adjust') ?? true
  const [activeTab, setActiveTab] = useState<InventoryTab>('opening')
  const [products, setProducts] = useState<OpeningStockProductInfo[]>([])
  const [openingService, setOpeningService] = useState<OpeningStockService | null>(null)
  const [adjustmentService, setAdjustmentService] = useState<StockAdjustmentService | null>(null)
  const [loading, setLoading] = useState(true)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [apiError, setApiError] = useState<string | null>(null)
  const [connectionEpoch, setConnectionEpoch] = useState(0)

  const handleReconnectDesktop = useCallback(() => {
    setLoading(true)
    setConnectionEpoch((n) => n + 1)
  }, [])

  useEffect(() => {
    let active = true
    void (async () => {
      try {
        if (isDesktop()) {
          const all = await productService.listAll({ status: 'active' })
          if (!active) return
          setProducts(mapOpeningProducts(all))
          setOpeningService(createDesktopOpeningStockService())
          setAdjustmentService(createDesktopStockAdjustmentService())
          setApiError(null)
          setLoadError(null)
          return
        }

        const session = await resolveBrowserOpeningStockSession()
        if (!active) return
        setProducts(session.products)
        setOpeningService(session.service)
        setAdjustmentService(
          session.mode === 'browser-http'
            ? createHttpStockAdjustmentService()
            : createUnavailableStockAdjustmentService(session.apiError)
        )
        setApiError(session.apiError)
        setLoadError(null)
      } catch (err) {
        if (!active) return
        setProducts([])
        setOpeningService(isDesktop() ? null : createUnavailableOpeningStockService())
        setAdjustmentService(isDesktop() ? null : createUnavailableStockAdjustmentService())
        setLoadError(
          err instanceof Error
            ? err.message
            : 'Could not load the active product catalogue'
        )
      } finally {
        if (active) setLoading(false)
      }
    })()
    return () => {
      active = false
    }
  }, [connectionEpoch])

  const handleStockUpdated = useCallback(
    (
      productId: string,
      updatedCurrentStock: number,
      updatedSellableStock?: number,
      updatedExpiredStock?: number
    ) => {
      refreshDesktopProductStock(
        productId,
        updatedCurrentStock,
        updatedSellableStock,
        updatedExpiredStock
      )
      invalidateDesktopProductCache()
      setProducts((prev) =>
        prev.map((p) =>
          p.id === productId
            ? {
                ...p,
                currentStock: updatedCurrentStock,
                ...(updatedSellableStock !== undefined
                  ? { sellableStock: updatedSellableStock }
                  : {}),
                ...(updatedExpiredStock !== undefined
                  ? { expiredStock: updatedExpiredStock }
                  : {}),
              }
            : p
        )
      )
    },
    []
  )

  if (loading || !openingService || !adjustmentService) {
    return (
      <div className="opening-page">
        <div className="opening-card" role="status" aria-busy="true">
          <div className="opening-empty">
            Checking desktop ledger connection and active products…
          </div>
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
    <div className="inventory-workspace">
      <div className="inventory-tabs" role="tablist" aria-label="Inventory workflows">
        <button
          type="button"
          role="tab"
          aria-selected={activeTab === 'opening'}
          className={`inventory-tabs__tab${
            activeTab === 'opening' ? ' inventory-tabs__tab--active' : ''
          }`}
          onClick={() => setActiveTab('opening')}
        >
          Opening stock
        </button>
        <button
          type="button"
          role="tab"
          aria-selected={activeTab === 'adjustments'}
          className={`inventory-tabs__tab${
            activeTab === 'adjustments' ? ' inventory-tabs__tab--active' : ''
          }`}
          onClick={() => setActiveTab('adjustments')}
        >
          Wastage &amp; adjustments
        </button>
      </div>

      {activeTab === 'opening' ? (
        <OpeningStockPage
          products={products}
          service={
            canAdjustInventory
              ? openingService
              : createUnavailableOpeningStockService(
                  'Read-only inventory view: inventory.adjust permission is required to post opening stock.'
                )
          }
          apiError={
            canAdjustInventory
              ? apiError
              : 'Read-only inventory view: inventory.adjust permission is required to post opening stock.'
          }
          onReconnectDesktop={isDesktop() ? undefined : handleReconnectDesktop}
          onStockUpdated={handleStockUpdated}
        />
      ) : (
        <WastageAdjustmentPanel
          products={products}
          service={
            canAdjustInventory
              ? adjustmentService
              : createUnavailableStockAdjustmentService(
                  'Read-only inventory view: inventory.adjust permission is required to post wastage or adjustments.'
                )
          }
          apiError={
            canAdjustInventory
              ? apiError
              : 'Read-only inventory view: inventory.adjust permission is required to post wastage or adjustments.'
          }
          onReconnectDesktop={isDesktop() ? undefined : handleReconnectDesktop}
          onStockUpdated={handleStockUpdated}
        />
      )}
    </div>
  )
}

InventoryShellPage.displayName = 'InventoryShellPage'
export default InventoryShellPage
