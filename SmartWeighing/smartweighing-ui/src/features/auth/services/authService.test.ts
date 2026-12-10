import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  clearDesktopBearerToken,
  fetchDesktopApiJson,
  getDesktopBearerToken,
  setDesktopBearerToken,
  subscribeDesktopUnauthorized,
} from '../../../shell/desktopApi'
import { AuthProvider } from '../AuthContext'
import { AuthGate } from '../AuthScreens'
import AppShell from '../../../shell/AppShell'
import PosBilling from '../../../shell/pages/pos-billing'
import PurchasesPage from '../../purchases/PurchasesPage'
import { createHttpPurchaseService } from '../../purchases/services/purchaseService'
import { createHttpOpeningStockService } from '../../inventory-control/services/openingStockService'
import { createHttpPosCheckoutService } from '../../../shell/services/posCheckoutService'
import { createAuthService } from './authService'

function createMemoryStorage(): Storage {
  const store = new Map<string, string>()
  return {
    get length() {
      return store.size
    },
    clear() {
      store.clear()
    },
    getItem(key: string) {
      return store.has(key) ? store.get(key)! : null
    },
    key(index: number) {
      return Array.from(store.keys())[index] ?? null
    },
    removeItem(key: string) {
      store.delete(key)
    },
    setItem(key: string, value: string) {
      store.set(key, String(value))
    },
  }
}

describe('authService and AuthGate', () => {
  let local: Storage
  let session: Storage

  beforeEach(() => {
    clearDesktopBearerToken()
    local = createMemoryStorage()
    session = createMemoryStorage()
    vi.stubGlobal('localStorage', local)
    vi.stubGlobal('sessionStorage', session)
  })

  afterEach(() => {
    clearDesktopBearerToken()
    vi.unstubAllGlobals()
  })

  it('detects first-run bootstrap on WebView2 and HTTP, handles setup, and never writes tokens to storage', async () => {
    const bridgeCalls: { type: string; payload: unknown }[] = []
    const desktopService = createAuthService({
      isDesktopFn: () => true,
      callDotnetFn: (async (type: string, payload?: unknown) => {
        bridgeCalls.push({ type, payload })
        if (type === 'auth.status') {
          return { needsBootstrap: true, authenticated: false, user: null, permissions: [] }
        }
        if (type === 'auth.bootstrapOwner') {
          return {
            authenticated: true,
            user: { id: 'u1', username: 'owner', displayName: 'Store Owner', roles: ['owner'] },
            permissions: ['users.manage', 'pos.sell', 'purchases.write', 'inventory.adjust'],
            recoveryKey: 'GWPOS-ABCDE-FGHIJ-KLMNO-PQRST-UVWXY',
          }
        }
        throw new Error(`Unexpected ${type}`)
      }) as never,
    })

    const initial = await desktopService.getStatus()
    expect(initial.transport).toBe('desktop-webview')
    expect(initial.needsBootstrap).toBe(true)
    expect(initial.authenticated).toBe(false)

    const boot = await desktopService.bootstrapOwner({
      username: 'owner',
      displayName: 'Store Owner',
      password: 'OwnerPass!123',
    })
    expect(boot.authenticated).toBe(true)
    expect(boot.recoveryKey).toBe('GWPOS-ABCDE-FGHIJ-KLMNO-PQRST-UVWXY')
    expect(getDesktopBearerToken()).toBeNull()
    expect(local.length).toBe(0)
    expect(session.length).toBe(0)
    expect(bridgeCalls.map((c) => c.type)).toEqual(['auth.status', 'auth.bootstrapOwner'])

    // Over localhost HTTP: bootstrap stores bearer token strictly in memory and injects Authorization on protected calls.
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if (url.endsWith('/api/auth/bootstrap-owner')) {
        return new Response(
          JSON.stringify({
            authenticated: true,
            accessToken: 'secret-http-token-abc',
            user: { id: 'u1', username: 'owner', displayName: 'Store Owner', roles: ['owner'] },
            permissions: ['pos.sell', 'purchases.write'],
            recoveryKey: 'GWPOS-11111-22222-33333-44444-55555',
          }),
          { status: 201, headers: { 'Content-Type': 'application/json' } }
        )
      }
      if (url.endsWith('/api/purchases')) {
        const authHeader = new Headers(init?.headers).get('Authorization')
        expect(authHeader).toBe('Bearer secret-http-token-abc')
        return new Response(JSON.stringify({ receipts: [] }), { status: 200 })
      }
      if (url.endsWith('/api/auth/logout')) {
        return new Response(JSON.stringify({ ok: true, authenticated: false }), { status: 200 })
      }
      return new Response(JSON.stringify({ ok: false, error: 'NOT_FOUND' }), { status: 404 })
    })

    const httpService = createAuthService({
      isDesktopFn: () => false,
      fetchFn: fetchMock as unknown as typeof fetch,
    })

    const httpBoot = await httpService.bootstrapOwner({
      username: 'owner',
      displayName: 'Store Owner',
      password: 'OwnerPass!123',
    })
    expect(httpBoot.authenticated).toBe(true)
    expect(getDesktopBearerToken()).toBe('secret-http-token-abc')
    expect(local.length).toBe(0)
    expect(session.length).toBe(0)

    await fetchDesktopApiJson('http://127.0.0.1:5174', '/api/purchases', { method: 'GET' }, {
      fetchFn: fetchMock as unknown as typeof fetch,
      timeoutMs: 2000,
    })

    await httpService.logout()
    expect(getDesktopBearerToken()).toBeNull()
  })

  it('supports password and PIN login, maps lockout/inactive errors safely, and handles recovery without minting a session', async () => {
    setDesktopBearerToken('stale-token-before-reset')

    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if (url.endsWith('/api/auth/login')) {
        const body = JSON.parse(String(init?.body ?? '{}')) as { username?: string; password?: string }
        if (body.username === 'locked') {
          return new Response(
            JSON.stringify({ ok: false, error: 'ACCOUNT_LOCKED:Account locked until 2026-12-10T10:15:00Z' }),
            { status: 423 }
          )
        }
        if (body.username === 'inactive') {
          return new Response(
            JSON.stringify({ ok: false, error: 'USER_INACTIVE:User account is inactive.' }),
            { status: 403 }
          )
        }
        return new Response(
          JSON.stringify({
            authenticated: true,
            accessToken: 'cashier-token-1',
            user: { id: 'c1', username: 'cashier', displayName: 'Asha', roles: ['cashier'] },
            permissions: ['pos.sell', 'pos.shift.open'],
          }),
          { status: 200 }
        )
      }
      if (url.endsWith('/api/auth/verify-pin')) {
        return new Response(
          JSON.stringify({
            authenticated: true,
            accessToken: 'pin-token-2',
            user: { id: 'c1', username: 'cashier', displayName: 'Asha', roles: ['cashier'] },
            permissions: ['pos.sell'],
          }),
          { status: 200 }
        )
      }
      if (url.endsWith('/api/auth/reset-owner-password')) {
        return new Response(
          JSON.stringify({
            ok: true,
            code: 'PASSWORD_RESET',
            message: 'Owner password reset and recovery key rotated.',
            newRecoveryKey: 'GWPOS-ROTAT-EDKEY-11111-22222-33333',
          }),
          { status: 200 }
        )
      }
      return new Response('{}', { status: 404 })
    })

    const service = createAuthService({
      isDesktopFn: () => false,
      fetchFn: fetchMock as unknown as typeof fetch,
    })

    await expect(service.loginWithPassword('locked', 'bad')).rejects.toThrow('Account locked until')
    await expect(service.loginWithPassword('inactive', 'pass')).rejects.toThrow('deactivated')

    const pwLogin = await service.loginWithPassword('cashier', 'CashierPass!1')
    expect(pwLogin.user.username).toBe('cashier')
    expect(getDesktopBearerToken()).toBe('cashier-token-1')

    const pinLogin = await service.loginWithPin('cashier', '1234')
    expect(pinLogin.user.username).toBe('cashier')
    expect(getDesktopBearerToken()).toBe('pin-token-2')

    const reset = await service.resetOwnerPassword({
      username: 'owner',
      recoveryKey: 'GWPOS-OLD-KEY',
      newPassword: 'NewOwnerPass!99',
    })
    expect(reset.ok).toBe(true)
    expect(reset.newRecoveryKey).toBe('GWPOS-ROTAT-EDKEY-11111-22222-33333')
    // Recovery reset clears active session rather than bypassing login.
    expect(getDesktopBearerToken()).toBeNull()
  })

  it('clears in-memory token and emits unauthorized signal on HTTP 401 session expiry', async () => {
    setDesktopBearerToken('expired-token-xyz')
    const onExpired = vi.fn()
    const unsub = subscribeDesktopUnauthorized(onExpired)

    const fetchMock = vi.fn(async () =>
      new Response(
        JSON.stringify({ ok: false, error: 'INVALID_TOKEN:Bearer token is invalid, expired, or revoked.' }),
        { status: 401, headers: { 'Content-Type': 'application/json' } }
      )
    )

    try {
      await expect(
        fetchDesktopApiJson(
          'http://127.0.0.1:5174',
          '/api/products',
          { method: 'GET' },
          { fetchFn: fetchMock as unknown as typeof fetch, timeoutMs: 2000 }
        )
      ).rejects.toThrow('INVALID_TOKEN')

      expect(onExpired).toHaveBeenCalledTimes(1)
      expect(getDesktopBearerToken()).toBeNull()
    } finally {
      unsub()
    }
  })

  it('gates POS workspace behind Owner Setup / Login / Desktop-Required screens and filters nav by native permissions', () => {
    const setupHtml = renderToStaticMarkup(
      createElement(
        AuthProvider,
        {
          initialStatus: {
            transport: 'desktop-webview',
            needsBootstrap: true,
            authenticated: false,
            user: null,
            permissions: [],
          },
        },
        createElement(AuthGate, null, createElement(AppShell))
      )
    )
    expect(setupHtml).toContain('Set up store Owner')
    expect(setupHtml).toContain('Create Owner account')
    expect(setupHtml).not.toContain('POS / Billing')
    expect(setupHtml).not.toContain('Demo mode')

    // When no active user has a PIN configured (pinLoginAvailable=false), hide Quick PIN tab.
    const loginNoPinHtml = renderToStaticMarkup(
      createElement(
        AuthProvider,
        {
          initialStatus: {
            transport: 'browser-http',
            needsBootstrap: false,
            authenticated: false,
            hasPin: false,
            pinLoginAvailable: false,
            user: null,
            permissions: [],
          },
        },
        createElement(AuthGate, null, createElement(AppShell))
      )
    )
    expect(loginNoPinHtml).toContain('Sign in to terminal')
    expect(loginNoPinHtml).toContain('Password')
    expect(loginNoPinHtml).not.toContain('Quick PIN')
    expect(loginNoPinHtml).toContain('Recover Owner password')
    expect(loginNoPinHtml).not.toContain('Checkout')

    // When a PIN-enabled account exists (pinLoginAvailable=true), show Quick PIN while defaulting to Password.
    const loginWithPinHtml = renderToStaticMarkup(
      createElement(
        AuthProvider,
        {
          initialStatus: {
            transport: 'desktop-webview',
            needsBootstrap: false,
            authenticated: false,
            hasPin: false,
            pinLoginAvailable: true,
            user: null,
            permissions: [],
          },
        },
        createElement(AuthGate, null, createElement(AppShell))
      )
    )
    expect(loginWithPinHtml).toContain('Quick PIN')
    expect(loginWithPinHtml).toMatch(/aria-selected="true"[^>]*>Password</)

    // Genuine WebView2 bridge failure inside WPF shows Desktop authentication error (not "Desktop host required").
    const bridgeErrorHtml = renderToStaticMarkup(
      createElement(
        AuthProvider,
        {
          initialStatus: {
            transport: 'desktop-webview',
            needsBootstrap: false,
            authenticated: false,
            hasPin: false,
            pinLoginAvailable: false,
            user: null,
            permissions: [],
            apiError: 'Unhandled message type: auth.status',
          },
        },
        createElement(AuthGate, null, createElement(AppShell))
      )
    )
    expect(bridgeErrorHtml).toContain('Desktop authentication error')
    expect(bridgeErrorHtml).toContain('Unhandled message type: auth.status')
    expect(bridgeErrorHtml).not.toContain('Desktop host required')

    const unavailableHtml = renderToStaticMarkup(
      createElement(
        AuthProvider,
        {
          initialStatus: {
            transport: 'desktop-unavailable',
            needsBootstrap: false,
            authenticated: false,
            user: null,
            permissions: [],
            apiError: 'Connection refused',
          },
        },
        createElement(AuthGate, null, createElement(AppShell))
      )
    )
    expect(unavailableHtml).toContain('Desktop host required')
    expect(unavailableHtml).toContain('Reconnect desktop')

    // Cashier sees POS, Orders, Products, Sales Returns — NOT Purchases, Inventory, Wastage, Settings.
    const cashierShell = renderToStaticMarkup(
      createElement(
        AuthProvider,
        {
          initialStatus: {
            transport: 'desktop-webview',
            needsBootstrap: false,
            authenticated: true,
            user: {
              id: 'u-cash',
              username: 'asha',
              displayName: 'Asha Counter',
              roles: ['cashier'],
            },
            permissions: ['pos.sell', 'pos.return_request', 'pos.shift.open', 'reports.read_own'],
          },
        },
        createElement(AuthGate, null, createElement(AppShell))
      )
    )
    expect(cashierShell).toContain('Asha Counter')
    expect(cashierShell).toContain('Sign out')
    expect(cashierShell).toContain('Desktop SQLite')
    expect(cashierShell).toContain('POS / Billing')
    expect(cashierShell).toContain('Orders')
    expect(cashierShell).not.toContain('Demo mode')
    expect(cashierShell).not.toContain('>Purchases<')
    expect(cashierShell).not.toContain('>Inventory<')
    expect(cashierShell).not.toContain('>Settings<')

    // Inventory clerk sees Products, Purchases, Inventory, Wastage — NOT POS / Billing or Settings.
    const clerkShell = renderToStaticMarkup(
      createElement(
        AuthProvider,
        {
          initialStatus: {
            transport: 'browser-http',
            needsBootstrap: false,
            authenticated: true,
            user: {
              id: 'u-clerk',
              username: 'meera',
              displayName: 'Meera Stock',
              roles: ['inventory_clerk'],
            },
            permissions: ['purchases.write', 'inventory.adjust', 'reports.read_stock'],
          },
        },
        createElement(AuthGate, null, createElement(AppShell))
      )
    )
    expect(clerkShell).toContain('Desktop HTTP API')
    expect(clerkShell).toContain('>Purchases<')
    expect(clerkShell).toContain('>Inventory<')
    expect(clerkShell).not.toContain('>POS / Billing<')
    expect(clerkShell).not.toContain('>Sales Returns<')
    expect(clerkShell).not.toContain('>Settings<')
  })

  it('attaches in-memory bearer token across POS, inventory, and purchases requests and disables unpermitted controls', async () => {
    const authHeadersSeen: string[] = []
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if (url.endsWith('/api/auth/login')) {
        return new Response(
          JSON.stringify({
            authenticated: true,
            accessToken: 'scoped-session-token-99',
            user: { id: 'u-mgr', username: 'mgr', displayName: 'Store Mgr', roles: ['manager'] },
            permissions: ['pos.sell', 'purchases.write', 'inventory.adjust'],
          }),
          { status: 200 }
        )
      }
      const authHeader = new Headers(init?.headers).get('Authorization')
      if (authHeader) authHeadersSeen.push(authHeader)
      if (url.endsWith('/api/pos/checkout')) {
        return new Response(
          JSON.stringify({
            alreadyCommitted: false,
            sale: { id: 's1', invoiceNumber: 'INV-1', grandTotal: 60 },
            updatedStocks: [],
          }),
          { status: 201 }
        )
      }
      if (url.includes('/api/inventory/opening-movements')) {
        return new Response(JSON.stringify({ movements: [] }), { status: 200 })
      }
      if (url.includes('/api/purchases')) {
        return new Response(JSON.stringify({ receipts: [] }), { status: 200 })
      }
      if (url.endsWith('/api/suppliers')) {
        return new Response(JSON.stringify({ suppliers: [] }), { status: 200 })
      }
      return new Response('{}', { status: 404 })
    })

    const authSvc = createAuthService({
      isDesktopFn: () => false,
      fetchFn: fetchMock as unknown as typeof fetch,
    })
    await authSvc.loginWithPassword('mgr', 'MgrPass!123')

    const posSvc = createHttpPosCheckoutService({ fetchFn: fetchMock as unknown as typeof fetch })
    await posSvc.finalizeSale({
      idempotencyKey: 'k-1',
      customerId: 'walk-in',
      customerName: 'Walk-in',
      discountPercent: 0,
      paymentMethod: 'cash',
      receivedAmount: 100,
      items: [{ productId: 'p1', quantity: 1 }],
    })

    const openSvc = createHttpOpeningStockService({ fetchFn: fetchMock as unknown as typeof fetch })
    await openSvc.listOpeningMovements()

    const purSvc = createHttpPurchaseService(
      [{ id: 'p1', nameEn: 'Tomato', sku: 'VEG001', unit: 'kg', expiryTracking: false }],
      { fetchFn: fetchMock as unknown as typeof fetch }
    )
    await purSvc.listReceipts()

    expect(authHeadersSeen.length).toBeGreaterThanOrEqual(3)
    expect(authHeadersSeen.every((h) => h === 'Bearer scoped-session-token-99')).toBe(true)

    // Verify Discount % input is disabled when cashier lacks pos.discount_override, and New receipt draft is disabled in readOnly mode.
    const restrictedPosHtml = renderToStaticMarkup(
      createElement(
        AuthProvider,
        {
          initialStatus: {
            transport: 'desktop-webview',
            needsBootstrap: false,
            authenticated: true,
            user: { id: 'c1', username: 'asha', displayName: 'Asha', roles: ['cashier'] },
            permissions: ['pos.sell'],
          },
        },
        createElement(PosBilling, {
          initialProducts: [],
        })
      )
    )
    expect(restrictedPosHtml).toMatch(/disabled=""[^>]*title="Discount override requires Manager or Owner permission"|title="Discount override requires Manager or Owner permission"[^>]*disabled=""/)

    const readOnlyPurchasesHtml = renderToStaticMarkup(
      createElement(PurchasesPage, { readOnly: true })
    )
    expect(readOnlyPurchasesHtml).toMatch(/disabled=""[^>]*>New receipt draft</)
  })

  it('preserves desktop-webview transport and untruncated error message when desktop auth.status fails', async () => {
    const failingDesktop = createAuthService({
      isDesktopFn: () => true,
      callDotnetFn: (async () => {
        throw new Error('Unhandled message type: auth.status')
      }) as never,
    })

    const status = await failingDesktop.getStatus()
    expect(status.transport).toBe('desktop-webview')
    expect(status.authenticated).toBe(false)
    expect(status.apiError).toBe('Unhandled message type: auth.status')
  })
})
