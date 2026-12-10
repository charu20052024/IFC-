/* ==========================================================================
   Growth Enzyme WeighPOS — Application Shell
   Permission-aware navigation, native session status bar, and sign out.
   ========================================================================== */

import { useMemo, useState } from 'react'
import {
  Sidebar,
  SidebarItem,
  SidebarSection,
  Topbar,
  PageHeader,
  ContentContainer,
  Badge,
  Button,
} from '../design-system/components'
import { useAuth } from '../features/auth/AuthContext'
import { formatRoleLabel } from '../features/auth/AuthScreens'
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

interface NavItemDef {
  key: PageKey
  label: string
  Icon: React.ComponentType
  anyOfPermissions?: readonly string[]
}

const NAV_GROUPS: { label: string; items: NavItemDef[] }[] = [
  {
    label: 'Main',
    items: [
      { key: 'dashboard', label: 'Dashboard', Icon: IconDashboard },
      {
        key: 'pos-billing',
        label: 'POS / Billing',
        Icon: IconPosBilling,
        anyOfPermissions: ['pos.sell', 'weighing.capture'],
      },
      {
        key: 'orders',
        label: 'Orders',
        Icon: IconOrders,
        anyOfPermissions: ['pos.sell', 'pos.return_request', 'pos.return_approve', 'reports.read_all', 'reports.read_own'],
      },
    ],
  },
  {
    label: 'Management',
    items: [
      {
        key: 'products',
        label: 'Products',
        Icon: IconProducts,
        anyOfPermissions: [
          'pricing.write',
          'pos.sell',
          'weighing.capture',
          'purchases.write',
          'inventory.adjust',
          'reports.read_stock',
          'reports.read_all',
        ],
      },
      {
        key: 'purchases',
        label: 'Purchases',
        Icon: IconPurchases,
        anyOfPermissions: ['purchases.write', 'reports.read_stock', 'reports.read_all'],
      },
      {
        key: 'inventory',
        label: 'Inventory',
        Icon: IconInventory,
        anyOfPermissions: ['inventory.adjust', 'reports.read_stock', 'reports.read_all'],
      },
    ],
  },
  {
    label: 'Operations',
    items: [
      {
        key: 'sales-returns',
        label: 'Sales Returns',
        Icon: IconReturns,
        anyOfPermissions: ['pos.return_approve', 'pos.return_request'],
      },
      {
        key: 'wastage',
        label: 'Wastage',
        Icon: IconWastage,
        anyOfPermissions: ['inventory.adjust'],
      },
      {
        key: 'reports',
        label: 'Reports',
        Icon: IconReports,
        anyOfPermissions: ['reports.read_all', 'reports.read_own', 'reports.read_stock'],
      },
    ],
  },
  {
    label: 'System',
    items: [
      {
        key: 'settings',
        label: 'Settings',
        Icon: IconSettings,
        anyOfPermissions: ['users.manage', 'device.configure', 'audit.read'],
      },
    ],
  },
]

const PREFERRED_START_ORDER: PageKey[] = [
  'pos-billing',
  'inventory',
  'purchases',
  'orders',
  'products',
  'dashboard',
]

const AppShell = () => {
  const { user, transport, canAny, logout } = useAuth()
  const [signingOut, setSigningOut] = useState(false)

  const visibleGroups = useMemo(
    () =>
      NAV_GROUPS.map((group) => ({
        ...group,
        items: group.items.filter(
          (item) => !item.anyOfPermissions || canAny(item.anyOfPermissions)
        ),
      })).filter((group) => group.items.length > 0),
    [canAny]
  )

  const allowedKeys = useMemo(
    () => new Set(visibleGroups.flatMap((g) => g.items.map((i) => i.key))),
    [visibleGroups]
  )

  const defaultPage = useMemo(() => {
    for (const key of PREFERRED_START_ORDER) {
      if (allowedKeys.has(key)) return key
    }
    return 'dashboard'
  }, [allowedKeys])

  const [activePage, setActivePage] = useState<PageKey>(defaultPage)

  const effectivePage: PageKey = allowedKeys.has(activePage) ? activePage : defaultPage
  const PageComponent = PAGES[effectivePage]

  const transportLabel =
    transport === 'desktop-webview' ? 'Desktop SQLite' : 'Desktop HTTP API'

  const handleLogout = async () => {
    setSigningOut(true)
    try {
      await logout()
    } finally {
      setSigningOut(false)
    }
  }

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
          {visibleGroups.map((group) => (
            <SidebarSection key={group.label} label={group.label}>
              {group.items.map((item) => (
                <SidebarItem
                  key={item.key}
                  active={effectivePage === item.key}
                  icon={<item.Icon />}
                  onClick={() => setActivePage(item.key)}
                >
                  {item.label}
                </SidebarItem>
              ))}
            </SidebarSection>
          ))}
        </Sidebar>

        <Topbar
          actions={
            <div className="shell-topbar-user">
              <Badge variant="secondary">{transportLabel}</Badge>
              {user && (
                <>
                  <span className="shell-topbar-user__name">{user.displayName}</span>
                  <span className="shell-topbar-user__role">
                    ({formatRoleLabel(user.roles)})
                  </span>
                </>
              )}
              <Button
                type="button"
                variant="ghost"
                size="sm"
                isLoading={signingOut}
                onClick={() => void handleLogout()}
              >
                Sign out
              </Button>
            </div>
          }
        />

        <div className="shell-content">
          <div className="shell-main">
            <PageHeader
              title={PAGE_LABELS[effectivePage]}
              subtitle={PAGE_SUBTITLES[effectivePage]}
            />
            <ContentContainer narrow>
              {effectivePage === 'dashboard' ? (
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
