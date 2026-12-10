import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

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

describe('productService seeding flags', () => {
  let storage: Storage

  beforeEach(() => {
    vi.resetModules()
    storage = createMemoryStorage()
    vi.stubGlobal('localStorage', storage)
  })

  afterEach(() => {
    vi.unstubAllGlobals()
    vi.doUnmock('../../webview')
  })

  it('propagates desktop product.list errors instead of falling back to mock data or localStorage', async () => {
    vi.doMock('../../webview', () => ({
      isDesktop: () => true,
      callDotnet: vi.fn().mockRejectedValue(new Error('AUTH_REQUIRED:Active authenticated session is required.')),
    }))

    const {
      BROWSER_SEED_FLAG_KEY,
      DESKTOP_SEED_FLAG_KEY,
      productService,
    } = await import('./mock-data')

    await expect(productService.listAll()).rejects.toThrow('AUTH_REQUIRED')
    expect(storage.getItem(BROWSER_SEED_FLAG_KEY)).toBeNull()
    expect(storage.getItem(DESKTOP_SEED_FLAG_KEY)).toBeNull()
  })

  it('loads authenticated SQLite products via desktop HTTP API in browser mode without localStorage fallback', async () => {
    vi.doMock('../../webview', () => ({
      isDesktop: () => false,
      callDotnet: vi.fn(),
    }))

    const fetchMock = vi.fn().mockResolvedValue(
      new Response(
        JSON.stringify({
          products: [
            {
              id: 'sqlite-1',
              nameEn: 'Cardamom',
              shortLabel: 'CARDAMOM',
              sku: 'SPC001',
              plu: '3001',
              category: 'Spices',
              sellMode: 'weight',
              unit: 'kg',
              sellingPrice: 1200,
              purchaseCost: 900,
              currentStock: 4.5,
              sellableStock: 4.5,
              expiredStock: 0,
              isActive: true,
            },
          ],
        }),
        { status: 200, headers: { 'Content-Type': 'application/json' } }
      )
    )
    vi.stubGlobal('fetch', fetchMock)

    const { setDesktopBearerToken } = await import('../desktopApi')
    const { BROWSER_SEED_FLAG_KEY, productService } = await import('./mock-data')

    setDesktopBearerToken('mem-bearer-123')
    const rows = await productService.listAll()

    expect(rows).toHaveLength(1)
    expect(rows[0]?.id).toBe('sqlite-1')
    expect(storage.getItem(BROWSER_SEED_FLAG_KEY)).toBeNull()
    expect(fetchMock).toHaveBeenCalledTimes(1)
    const reqInit = fetchMock.mock.calls[0]?.[1] as RequestInit
    expect(new Headers(reqInit.headers).get('Authorization')).toBe('Bearer mem-bearer-123')
  })

  it('existing browser seed flag does not skip desktop SQLite seeding when SQLite is empty', async () => {
    const savedBodies: Record<string, unknown>[] = []
    let listCalls = 0
    const callDotnetMock = vi.fn(async (type: string, payload?: { product?: Record<string, unknown> }) => {
      if (type === 'product.list') {
        listCalls += 1
        if (listCalls === 1) return { products: [] }
        return {
          products: savedBodies.map((p, i) => ({
            ...p,
            id: `db-${i + 1}`,
            internalId: `INT-${String(i + 1).padStart(4, '0')}`,
          })),
        }
      }
      if (type === 'product.save' && payload?.product) {
        savedBodies.push(payload.product)
        return { product: { ...payload.product, id: `db-${savedBodies.length}` } }
      }
      throw new Error(`Unexpected method ${type}`)
    })

    vi.doMock('../../webview', () => ({
      isDesktop: () => true,
      callDotnet: callDotnetMock,
    }))

    const {
      BROWSER_SEED_FLAG_KEY,
      DESKTOP_SEED_FLAG_KEY,
      productService,
    } = await import('./mock-data')

    storage.setItem(BROWSER_SEED_FLAG_KEY, '1')

    const rows = await productService.listAll()

    expect(savedBodies.length).toBeGreaterThan(0)
    expect(rows.length).toBe(savedBodies.length)
    expect(rows[0]?.id).toBe('db-1')
    expect(storage.getItem(DESKTOP_SEED_FLAG_KEY)).toBe('1')
  })

  it('does not set desktop seed flag when every product.save fails during initial desktop seed', async () => {
    const callDotnetMock = vi.fn(async (type: string) => {
      if (type === 'product.list') return { products: [] }
      if (type === 'product.save') throw new Error('DB locked')
      throw new Error(`Unexpected method ${type}`)
    })

    vi.doMock('../../webview', () => ({
      isDesktop: () => true,
      callDotnet: callDotnetMock,
    }))

    const { DESKTOP_SEED_FLAG_KEY, productService } = await import('./mock-data')

    const rows = await productService.listAll()

    expect(rows).toEqual([])
    expect(storage.getItem(DESKTOP_SEED_FLAG_KEY)).toBeNull()
  })

  it('skips re-seeding desktop SQLite when desktop seed flag is already set', async () => {
    const callDotnetMock = vi.fn(async (type: string) => {
      if (type === 'product.list') return { products: [] }
      throw new Error(`Unexpected method ${type}`)
    })

    vi.doMock('../../webview', () => ({
      isDesktop: () => true,
      callDotnet: callDotnetMock,
    }))

    const { DESKTOP_SEED_FLAG_KEY, productService } = await import('./mock-data')
    storage.setItem(DESKTOP_SEED_FLAG_KEY, '1')

    const rows = await productService.listAll()

    expect(rows).toEqual([])
    expect(callDotnetMock).toHaveBeenCalledTimes(1)
    expect(callDotnetMock).toHaveBeenCalledWith('product.list')
  })

  it('invalidateDesktopProductCache clears cached promise so subsequent listAll fetches fresh ledger stock', async () => {
    let stockValue = 0
    const callDotnetMock = vi.fn(async (type: string) => {
      if (type === 'product.list') {
        return {
          products: [
            {
              id: 'db-1',
              internalId: 'INT-0001',
              nameEn: 'Tomato',
              shortLabel: 'TOMATO',
              category: 'Vegetables',
              sellMode: 'weight',
              unit: 'kg',
              sellingPrice: 60,
              isActive: true,
              currentStock: stockValue,
            },
          ],
        }
      }
      throw new Error(`Unexpected method ${type}`)
    })

    vi.doMock('../../webview', () => ({
      isDesktop: () => true,
      callDotnet: callDotnetMock,
    }))

    const { DESKTOP_SEED_FLAG_KEY, invalidateDesktopProductCache, productService } =
      await import('./mock-data')
    storage.setItem(DESKTOP_SEED_FLAG_KEY, '1')

    const initial = await productService.listAll()
    expect(initial[0]?.currentStock).toBe(0)

    // Subsequent call without invalidation uses cached list.
    stockValue = 5
    const cached = await productService.listAll()
    expect(cached[0]?.currentStock).toBe(0)
    expect(callDotnetMock).toHaveBeenCalledTimes(1)

    // After purchase confirmation invalidates cache, listAll fetches updated ledger balance.
    invalidateDesktopProductCache()
    const refreshed = await productService.listAll()
    expect(refreshed[0]?.currentStock).toBe(5)
    expect(callDotnetMock).toHaveBeenCalledTimes(2)
  })
})
