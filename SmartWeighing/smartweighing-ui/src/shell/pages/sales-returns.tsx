/* ==========================================================================
   Growth Enzyme WeighPOS — Sales Returns Shell Page
   Wires SalesReturnsPage to:
   - Desktop WebView2 SQLite when inside SmartWeighing.Desktop
   - Desktop loopback HTTP API (127.0.0.1:5174) when localhost browser can reach Desktop
   - Explicit disabled state when Desktop host is unavailable (zero localStorage)
   ========================================================================== */

import { useCallback, useEffect, useState } from 'react'
import { useOptionalAuth } from '../../features/auth/AuthContext'
import SalesReturnsPage from '../../features/sales-returns/SalesReturnsPage'
import {
  createDesktopSalesReturnService,
  createUnavailableSalesReturnService,
  resolveBrowserSalesReturnSession,
  type SalesReturnService,
} from '../../features/sales-returns/services/salesReturnService'
import type { SaleSummaryDto } from '../../features/sales-returns/types'
import { isDesktop } from '../../webview'

const SalesReturnsShellPage = () => {
  const auth = useOptionalAuth()
  const canApproveReturns = auth?.can('pos.return_approve') ?? true
  const [sales, setSales] = useState<SaleSummaryDto[]>([])
  const [service, setService] = useState<SalesReturnService | null>(null)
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
        const desktopService = createDesktopSalesReturnService()
        try {
          const initialSales = await desktopService.listSales('', 50)
          if (!active) return
          setSales(initialSales)
          setService(desktopService)
          setApiError(null)
        } catch (err) {
          if (!active) return
          setSales([])
          setService(desktopService)
          setApiError(
            err instanceof Error ? err.message : 'Could not load completed sales.'
          )
        } finally {
          if (active) setLoading(false)
        }
        return
      }

      const session = await resolveBrowserSalesReturnSession()
      if (!active) return
      setSales(session.initialSales)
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
      <div className="sales-returns-page">
        <div className="sales-returns-empty" role="status" aria-busy="true">
          Loading sales returns and SQLite connection…
        </div>
      </div>
    )
  }

  const approvalWarning = !canApproveReturns
    ? 'Posting sales returns requires Manager or Owner approval (pos.return_approve).'
    : null

  return (
    <SalesReturnsPage
      initialSales={sales}
      service={
        canApproveReturns
          ? (service ?? createUnavailableSalesReturnService(apiError))
          : createUnavailableSalesReturnService(approvalWarning)
      }
      desktopMode={canApproveReturns && (service?.isDesktopAvailable ?? false)}
      apiError={approvalWarning ?? apiError}
      onReconnectDesktop={handleReconnectDesktop}
    />
  )
}

export default SalesReturnsShellPage
