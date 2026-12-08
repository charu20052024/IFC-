/* ==========================================================================
   Growth Enzyme WeighPOS — Application Shell
    Main layout: fixed sidebar, fixed topbar, scrollable content area.
   ========================================================================== */

import { useState } from 'react'
import {
  Sidebar,
  SidebarItem,
  SidebarSection,
  Topbar,
  PageHeader,
  ContentContainer,
  Badge,
} from '../design-system/components'
import {
  IconDashboard,
  IconPosBilling,
  IconOrders,
  IconProducts,
  IconPurchases,
  IconInventory,
  IconReturns,
  IconWastage,
  IconReports,
  IconSettings,
  IconScale,
} from './icons'
import { PAGES, PAGE_LABELS, PAGE_SUBTITLES, type PageKey } from './pages'
import { DashboardPage } from './pages'
import './shell.css'

const NAV_GROUPS = [
  {
    label: 'Main',
    items: [
      { key: 'dashboard' as PageKey, label: 'Dashboard', Icon: IconDashboard },
      { key: 'pos-billing' as PageKey, label: 'POS / Billing', Icon: IconPosBilling },
      { key: 'orders' as PageKey, label: 'Orders', Icon: IconOrders },
    ],
  },
  {
    label: 'Management',
    items: [
      { key: 'products' as PageKey, label: 'Products', Icon: IconProducts },
      { key: 'purchases' as PageKey, label: 'Purchases', Icon: IconPurchases },
      { key: 'inventory' as PageKey, label: 'Inventory', Icon: IconInventory },
    ],
  },
  {
    label: 'Operations',
    items: [
      { key: 'sales-returns' as PageKey, label: 'Sales Returns', Icon: IconReturns },
      { key: 'wastage' as PageKey, label: 'Wastage', Icon: IconWastage },
      { key: 'reports' as PageKey, label: 'Reports', Icon: IconReports },
    ],
  },
  {
    label: 'System',
    items: [
      { key: 'settings' as PageKey, label: 'Settings', Icon: IconSettings },
    ],
  },
]

const AppShell = () => {
  const [activePage, setActivePage] = useState<PageKey>('pos-billing')

  const PageComponent = PAGES[activePage]

  return (
    <div className="shell">
      <div className="sidebar-spacer" />
      <div className="shell-body">
        <Sidebar>
          <div className="sidebar-brand">
            <span className="sidebar-brand-mark" aria-hidden>
              <IconScale />
            </span>
            <span className="sidebar-brand-text">WeighPOS</span>
          </div>
          {NAV_GROUPS.map((group) => (
            <SidebarSection key={group.label} label={group.label}>
              {group.items.map((item) => (
                <SidebarItem
                  key={item.key}
                  active={activePage === item.key}
                  icon={<item.Icon />}
                  onClick={() => setActivePage(item.key)}
                >
                  {item.label}
                </SidebarItem>
              ))}
            </SidebarSection>
          ))}
        </Sidebar>

        <Topbar actions={<Badge variant="neutral">Demo mode</Badge>} />

        <div className="shell-content">
          <div className="shell-main">
            <PageHeader
              title={PAGE_LABELS[activePage]}
              subtitle={PAGE_SUBTITLES[activePage]}
            />
            <ContentContainer narrow>
              {activePage === 'dashboard' ? (
                <DashboardPage onOpenBilling={() => setActivePage('pos-billing')} />
              ) : (
                <PageComponent />
              )}
            </ContentContainer>
          </div>
        </div>
      </div>
    </div>
  )
}

export default AppShell
