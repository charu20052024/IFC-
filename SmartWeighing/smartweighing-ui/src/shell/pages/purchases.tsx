/* ==========================================================================
   Growth Enzyme WeighPOS — Purchases Shell Page
   Connects PurchasesPage to:
   - Desktop WebView2 SQLite when inside SmartWeighing.Desktop
   - Desktop HTTP API (127.0.0.1:5174) when localhost browser can reach Desktop
   - Browser localStorage fallback when Desktop API is unavailable
   ========================================================================== */

import { useCallback, useEffect, useState } from 'react'
import { useOptionalAuth } from '../../features/auth/AuthContext'
import PurchasesPageImpl from '../../features/purchases/PurchasesPage'
import {
  createDesktopPurchaseService,
  resolveBrowserPurchaseSession,
  type PurchaseProductInfo,
  type PurchaseService,
} from '../../features/purchases/services/purchaseService'
import { isDesktop } from '../../webview'
import { invalidateDesktopProductCache, productService } from '../products/mock-data'
import '../../features/purchases/purchases.css'

const mapProducts = (
  all: Awaited<ReturnType<typeof productService.listAll>>
): PurchaseProductInfo[] =>
  all.map((p) => ({
    id: p.id,
    nameEn: p.nameEn,
    sku: p.sku,
    unit: p.unit,
    expiryTracking: p.expiryTracking,
  }))

const PurchasesShellPage = () => {
  const auth = useOptionalAuth()
  const canWritePurchases = auth?.can('purchases.write') ?? true
  const [products, setProducts] = useState<PurchaseProductInfo[]>([])
  const [service, setService] = useState<PurchaseService | null>(null)
  const [loading, setLoading] = useState(true)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [connectionEpoch, setConnectionEpoch] = useState(0)

  const handleReconnectDesktop = useCallback(() => {
    setLoading(true)
    setConnectionEpoch((n) => n + 1)
  }, [])

  useEffect(() => {
    let cancelled = false
    void (async () => {
      try {
        if (isDesktop()) {
          const all = await productService.listAll({ status: 'active' })
          if (cancelled) return
          const mapped = mapProducts(all)
          setProducts(mapped)
          setService(createDesktopPurchaseService(mapped))
          setLoadError(null)
          return
        }

        const session = await resolveBrowserPurchaseSession(async () =>
          mapProducts(await productService.listAll({ status: 'active' }))
        )
        if (cancelled) return
        setProducts(session.products)
        setService(session.service)
        setLoadError(null)
      } catch (err) {
        if (!cancelled) {
          setProducts([])
          setService(null)
          setLoadError(
            err instanceof Error
              ? err.message
              : 'Could not load the active product catalogue'
          )
        }
      } finally {
        if (!cancelled) setLoading(false)
      }
    })()
    return () => {
      cancelled = true
    }
  }, [connectionEpoch])

  if (loading || !service) {
    return (
      <div className="purchases-page">
        <div className="purchases-list">
          <div className="purchases-list__empty" role="status" aria-busy="true">
            <p className="purchases-list__empty-title">Loading purchases…</p>
            <p className="purchases-list__empty-detail">
              Checking storage connection and active product catalogue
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

  return (
    <PurchasesPageImpl
      service={service}
      products={products}
      readOnly={!canWritePurchases}
      onReconnectDesktop={isDesktop() ? undefined : handleReconnectDesktop}
      onReceiptConfirmed={() => invalidateDesktopProductCache()}
    />
  )
}

PurchasesShellPage.displayName = 'PurchasesShellPage'
export default PurchasesShellPage
