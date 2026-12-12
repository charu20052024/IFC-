import { useCallback, useEffect, useMemo, useState } from 'react'
import { Button } from '../../design-system/components'
import { useOptionalAuth } from '../../features/auth/AuthContext'
import { formatCurrency } from '../formatCurrency'
import { IconPosBilling } from '../icons'
import {
  createDashboardServiceForMode,
  type DashboardActivityDto,
  type DashboardSummaryDto,
} from '../services/dashboardService'
import './dashboard.css'

interface DashboardPageProps {
  onOpenBilling?: () => void
}

const quantityFormatter = new Intl.NumberFormat('en-IN', {
  maximumFractionDigits: 3,
})

const activityTimeFormatter = new Intl.DateTimeFormat('en-IN', {
  day: '2-digit',
  month: 'short',
  hour: '2-digit',
  minute: '2-digit',
})

const activityTypeLabels: Record<DashboardActivityDto['type'], string> = {
  sale: 'Sale',
  return: 'Return',
  purchase: 'Purchase',
  inventory: 'Inventory',
}

function formatQuantity(micros: number): string {
  return quantityFormatter.format(micros / 1_000_000)
}

function formatActivityTime(value: string): string {
  const parsed = new Date(value)
  return Number.isNaN(parsed.getTime())
    ? value
    : activityTimeFormatter.format(parsed)
}

function formatActivityAmount(paise: number | null): string | null {
  if (paise === null || paise === 0) return null
  return formatCurrency(paise / 100)
}

const DashboardPage = ({ onOpenBilling }: DashboardPageProps) => {
  const auth = useOptionalAuth()
  const canSell = auth?.can('pos.sell') ?? true
  const [summary, setSummary] = useState<DashboardSummaryDto | null>(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [reloadKey, setReloadKey] = useState(0)

  const service = useMemo(
    () =>
      createDashboardServiceForMode(
        auth?.transport ?? 'desktop-unavailable',
        auth?.connectionError
      ),
    [auth?.transport, auth?.connectionError]
  )

  useEffect(() => {
    let active = true

    service
      .getSummary()
      .then((next) => {
        if (active) setSummary(next)
      })
      .catch((err: unknown) => {
        if (!active) return
        setError(
          err instanceof Error
            ? err.message
            : 'Dashboard metrics could not be loaded.'
        )
      })
      .finally(() => {
        if (active) setLoading(false)
      })

    return () => {
      active = false
    }
  }, [service, reloadKey])

  const refresh = useCallback(() => {
    setLoading(true)
    setError(null)
    setReloadKey((value) => value + 1)
  }, [])

  const sales = summary?.sales
  const items = summary?.items
  const lowStock = summary?.lowStock
  const margin = summary?.grossMargin
  const activity = summary?.recentActivity ?? []

  const salesDetail = !summary
    ? loading
      ? 'Loading today’s business'
      : 'Dashboard unavailable'
    : sales && sales.count > 0
      ? `${sales.count} completed bill${sales.count === 1 ? '' : 's'}${
          sales.refundsPaise > 0
            ? ` · ${formatCurrency(sales.refundsPaise / 100)} refunded`
            : ''
        }`
      : 'No completed sales yet'

  const itemsDetail = !summary
    ? loading
      ? 'Loading sales quantities'
      : 'Dashboard unavailable'
    : items && items.netQuantityMicros > 0
      ? `${formatQuantity(items.soldQuantityMicros)} sold${
          items.returnedQuantityMicros > 0
            ? ` · ${formatQuantity(items.returnedQuantityMicros)} returned`
            : ''
        }`
      : 'No items sold yet'

  const lowStockDetail = !summary
    ? loading
      ? 'Checking configured minimums'
      : 'Inventory data unavailable'
    : lowStock && lowStock.trackedCount === 0
      ? 'No minimum stock alerts configured'
      : lowStock && lowStock.count === 0
        ? `All ${lowStock.trackedCount} tracked products are above minimum`
        : `${lowStock?.trackedCount ?? 0} products tracked · at or below minimum`

  const marginValue =
    summary && margin?.available
      ? formatCurrency(margin.marginPaise / 100)
      : '—'
  const marginDetail = !summary
    ? loading
      ? 'Calculating from historical cost'
      : 'Cost data unavailable'
    : margin?.available
      ? `${((margin.marginBps ?? 0) / 100).toFixed(1)}% margin on ${formatCurrency(
          margin.revenuePaise / 100
        )}`
      : margin?.reason ?? 'Cost data unavailable'

  return (
    <div className="dashboard-page" aria-busy={loading}>
      {error && (
        <div className="dashboard-error" role="alert">
          <div>
            <p className="dashboard-error__title">Dashboard unavailable</p>
            <p className="dashboard-error__detail">{error}</p>
          </div>
          <Button variant="secondary" size="sm" onClick={refresh}>
            Retry
          </Button>
        </div>
      )}

      <section
        className="dashboard-metrics"
        aria-label="Today's business summary"
      >
        <article className="dashboard-metric">
          <h2 className="dashboard-metric__label">Sales today</h2>
          <p className="dashboard-metric__value">
            {sales ? formatCurrency(sales.netPaise / 100) : '—'}
          </p>
          <p className="dashboard-metric__detail">{salesDetail}</p>
        </article>
        <article className="dashboard-metric">
          <h2 className="dashboard-metric__label">Items sold</h2>
          <p className="dashboard-metric__value">
            {items ? formatQuantity(items.netQuantityMicros) : '—'}
          </p>
          <p className="dashboard-metric__detail">{itemsDetail}</p>
        </article>
        <article className="dashboard-metric">
          <h2 className="dashboard-metric__label">Low stock</h2>
          <p className="dashboard-metric__value">{lowStock?.count ?? '—'}</p>
          <p className="dashboard-metric__detail">{lowStockDetail}</p>
        </article>
        <article className="dashboard-metric">
          <h2 className="dashboard-metric__label">Gross margin</h2>
          <p className="dashboard-metric__value">{marginValue}</p>
          <p className="dashboard-metric__detail">{marginDetail}</p>
        </article>
      </section>

      <div className="dashboard-panels">
        <section className="dashboard-panel dashboard-activity">
          <header className="dashboard-panel__header">
            <div>
              <h2 className="dashboard-panel__title">Recent activity</h2>
              <p className="dashboard-panel__subtitle">
                Sales, returns, purchases, and stock changes
              </p>
            </div>
            <Button
              variant="ghost"
              size="sm"
              onClick={refresh}
              disabled={loading}
            >
              Refresh
            </Button>
          </header>

          {activity.length > 0 ? (
            <ul className="dashboard-activity__list">
              {activity.map((item) => {
                const amount = formatActivityAmount(item.amountPaise)
                return (
                  <li className="dashboard-activity__item" key={item.id}>
                    <span
                      className={`dashboard-activity__type dashboard-activity__type--${item.type}`}
                    >
                      {activityTypeLabels[item.type] ?? 'Activity'}
                    </span>
                    <div className="dashboard-activity__body">
                      <p className="dashboard-activity__item-title">
                        {item.title}
                      </p>
                      <p className="dashboard-activity__item-detail">
                        {item.detail}
                      </p>
                    </div>
                    <div className="dashboard-activity__meta">
                      {amount && (
                        <span
                          className={
                            item.type === 'return'
                              ? 'dashboard-activity__amount dashboard-activity__amount--negative'
                              : 'dashboard-activity__amount'
                          }
                        >
                          {amount}
                        </span>
                      )}
                      <time dateTime={item.occurredAt}>
                        {formatActivityTime(item.occurredAt)}
                      </time>
                    </div>
                  </li>
                )
              })}
            </ul>
          ) : (
            <div className="dashboard-activity__empty">
              <p className="dashboard-activity__title">
                {loading
                  ? 'Loading recent activity'
                  : error
                    ? 'Activity unavailable'
                    : 'No sales yet'}
              </p>
              <p className="dashboard-activity__detail">
                {loading
                  ? 'Checking the latest business records'
                  : error
                    ? 'Reconnect to the desktop database and retry'
                    : 'Completed sales will appear here'}
              </p>
              {!loading && !error && (
                <Button
                  variant="primary"
                  size="md"
                  leftIcon={<IconPosBilling />}
                  disabled={!canSell}
                  onClick={onOpenBilling}
                >
                  Open POS / Billing
                </Button>
              )}
            </div>
          )}
        </section>

        <section className="dashboard-panel dashboard-shortcuts">
          <header className="dashboard-panel__header">
            <div>
              <h2 className="dashboard-panel__title">Quick actions</h2>
              <p className="dashboard-panel__subtitle">Common tasks</p>
            </div>
          </header>
          <div className="dashboard-shortcut-list">
            <button
              type="button"
              className="dashboard-shortcut"
              disabled={!canSell}
              onClick={onOpenBilling}
            >
              <span className="dashboard-shortcut__label">Start a sale</span>
              <span className="dashboard-shortcut__hint">POS / Billing</span>
            </button>
            <div className="dashboard-shortcut dashboard-shortcut--static">
              <span className="dashboard-shortcut__label">Add a product</span>
              <span className="dashboard-shortcut__hint">Products</span>
            </div>
            <div className="dashboard-shortcut dashboard-shortcut--static">
              <span className="dashboard-shortcut__label">Record a purchase</span>
              <span className="dashboard-shortcut__hint">Purchases</span>
            </div>
          </div>
        </section>
      </div>
    </div>
  )
}

export default DashboardPage
