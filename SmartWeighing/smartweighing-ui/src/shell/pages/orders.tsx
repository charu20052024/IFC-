/* ==========================================================================
   Growth Enzyme WeighPOS — Orders Shell Page
   Wires OrdersPage to:
   - Desktop WebView2 SQLite when inside SmartWeighing.Desktop
   - Desktop loopback HTTP API (127.0.0.1:5174) when localhost browser can reach Desktop
   - Explicit disabled state when Desktop host is unavailable (zero localStorage)
   ========================================================================== */

import { useCallback, useEffect, useState } from 'react'
import OrdersPage from '../../features/orders/OrdersPage'
import {
  createDesktopOrdersService,
  createUnavailableOrdersService,
  mapOrdersError,
  resolveBrowserOrdersSession,
  type OrdersService,
} from '../../features/orders/services/ordersService'
import type { OrderSummaryDto } from '../../features/orders/types'
import { isDesktop } from '../../webview'

const OrdersShellPage = () => {
  const [orders, setOrders] = useState<OrderSummaryDto[]>([])
  const [service, setService] = useState<OrdersService | null>(null)
  const [loading, setLoading] = useState(true)
  const [apiError, setApiError] = useState<string | null>(null)
  const [connectionEpoch, setConnectionEpoch] = useState(0)

  const handleReconnectDesktop = useCallback(() => {
    setLoading(true)
    setConnectionEpoch((n) => n + 1)
  }, [])

  useEffect(() => {
    let active = true
    void (async () => {
      if (isDesktop()) {
        const desktopService = createDesktopOrdersService()
        try {
          const initialOrders = await desktopService.listOrders({ limit: 50 })
          if (!active) return
          setOrders(initialOrders)
          setService(desktopService)
          setApiError(null)
        } catch (err) {
          if (!active) return
          setOrders([])
          setService(desktopService)
          setApiError(mapOrdersError(err))
        } finally {
          if (active) setLoading(false)
        }
        return
      }

      const session = await resolveBrowserOrdersSession()
      if (!active) return
      setOrders(session.initialOrders)
      setService(session.service)
      setApiError(session.apiError)
      setLoading(false)
    })()

    return () => {
      active = false
    }
  }, [connectionEpoch])

  if (loading) {
    return (
      <div className="orders-page">
        <div className="orders-empty" role="status" aria-busy="true">
          Loading committed invoices and SQLite connection…
        </div>
      </div>
    )
  }

  return (
    <OrdersPage
      initialOrders={orders}
      service={service ?? createUnavailableOrdersService(apiError)}
      desktopMode={service?.isDesktopAvailable ?? false}
      apiError={apiError}
      onReconnectDesktop={handleReconnectDesktop}
    />
  )
}

export default OrdersShellPage
