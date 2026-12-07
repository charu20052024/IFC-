/* ==========================================================================
   Growth Enzyme WeighPOS — Placeholder Pages
   Navigation targets. Page content to be built in later passes.
   ========================================================================== */

import PosBillingPageImpl from './pages/pos-billing'
import DashboardPageImpl from './pages/DashboardPage'
import ProductsPageImpl from './pages/products'

interface PlaceholderPageProps {
  title: string
  subtitle: string
}

const PlaceholderPage = ({ title, subtitle }: PlaceholderPageProps) => {
  return (
    <div className="placeholder-page">
      <p className="placeholder-page__message">
        {title} is not included in this UI pass yet
      </p>
      <p className="placeholder-page__detail">{subtitle}</p>
    </div>
  )
}

export const DashboardPage = DashboardPageImpl

export const PosBillingPage = PosBillingPageImpl

export const ProductsPage = ProductsPageImpl

export const OrdersPage = () => (
  <PlaceholderPage title="Orders" subtitle="View and manage customer orders" />
)

export const PurchasesPage = () => (
  <PlaceholderPage title="Purchases" subtitle="Record purchase receipts and supplier deliveries" />
)

export const InventoryPage = () => (
  <PlaceholderPage title="Inventory" subtitle="Track stock levels and inventory movements" />
)

export const SalesReturnsPage = () => (
  <PlaceholderPage title="Sales Returns" subtitle="Process returns, refunds and exchanges" />
)

export const WastagePage = () => (
  <PlaceholderPage title="Wastage" subtitle="Record damaged and expired stock write-offs" />
)

export const ReportsPage = () => (
  <PlaceholderPage title="Reports" subtitle="Generate business and compliance reports" />
)

export const SettingsPage = () => (
  <PlaceholderPage title="Settings" subtitle="Application preferences and user configuration" />
)

export type PageKey =
  | 'dashboard'
  | 'pos-billing'
  | 'orders'
  | 'products'
  | 'purchases'
  | 'inventory'
  | 'sales-returns'
  | 'wastage'
  | 'reports'
  | 'settings'

export const PAGES: Record<PageKey, React.ComponentType> = {
  dashboard: DashboardPage,
  'pos-billing': PosBillingPage,
  orders: OrdersPage,
  products: ProductsPage,
  purchases: PurchasesPage,
  inventory: InventoryPage,
  'sales-returns': SalesReturnsPage,
  wastage: WastagePage,
  reports: ReportsPage,
  settings: SettingsPage,
}

export const PAGE_LABELS: Record<PageKey, string> = {
  dashboard: 'Dashboard',
  'pos-billing': 'POS / Billing',
  orders: 'Orders',
  products: 'Products',
  purchases: 'Purchases',
  inventory: 'Inventory',
  'sales-returns': 'Sales Returns',
  wastage: 'Wastage',
  reports: 'Reports',
  settings: 'Settings',
}

export const PAGE_SUBTITLES: Record<PageKey, string> = {
  dashboard: 'Overview of today\u2019s sales and stock activity',
  'pos-billing': 'Retail counter \u00b7 Demo checkout only',
  orders: 'View and manage customer orders',
  products: 'Manage product catalogue, pricing, and units',
  purchases: 'Record purchase receipts and supplier deliveries',
  inventory: 'Track stock levels and inventory movements',
  'sales-returns': 'Process returns, refunds and exchanges',
  wastage: 'Record damaged and expired stock write-offs',
  reports: 'Generate business and compliance reports',
  settings: 'Application preferences and user configuration',
}
