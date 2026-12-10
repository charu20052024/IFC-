import { Button } from '../../design-system/components'
import { useOptionalAuth } from '../../features/auth/AuthContext'
import { IconPosBilling } from '../icons'
import './dashboard.css'

interface DashboardPageProps {
  onOpenBilling?: () => void
}

const METRICS = [
  { label: 'Sales today', value: '—', detail: 'No sales yet' },
  { label: 'Items sold', value: '—', detail: 'No sales yet' },
  { label: 'Low stock', value: '—', detail: 'Inventory data unavailable' },
  { label: 'Gross margin', value: '—', detail: 'Cost data unavailable' },
]

const DashboardPage = ({ onOpenBilling }: DashboardPageProps) => {
  const auth = useOptionalAuth()
  const canSell = auth?.can('pos.sell') ?? true
  return (
    <div className="dashboard-page">
    <section className="dashboard-metrics" aria-label="Today's business summary">
      {METRICS.map((metric) => (
        <article className="dashboard-metric" key={metric.label}>
          <h2 className="dashboard-metric__label">{metric.label}</h2>
          <p className="dashboard-metric__value">{metric.value}</p>
          <p className="dashboard-metric__detail">{metric.detail}</p>
        </article>
      ))}
    </section>

    <div className="dashboard-panels">
      <section className="dashboard-panel dashboard-activity">
        <header className="dashboard-panel__header">
          <div>
            <h2 className="dashboard-panel__title">Recent activity</h2>
            <p className="dashboard-panel__subtitle">Completed transactions</p>
          </div>
        </header>
        <div className="dashboard-activity__empty">
          <p className="dashboard-activity__title">No sales yet</p>
          <p className="dashboard-activity__detail">
            Completed sales will appear here
          </p>
          <Button
            variant="primary"
            size="md"
            leftIcon={<IconPosBilling />}
            disabled={!canSell}
            onClick={onOpenBilling}
          >
            Open POS / Billing
          </Button>
        </div>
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
