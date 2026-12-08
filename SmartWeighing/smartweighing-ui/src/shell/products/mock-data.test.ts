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

  it('browser fallback sets only the browser seed flag and leaves desktop seed flag unset', async () => {
    vi.doMock('../../webview', () => ({
      isDesktop: () => true,
      callDotnet: vi.fn().mockRejectedValue(new Error('Timeout waiting for product.list')),
    }))

    const {
      BROWSER_SEED_FLAG_KEY,
      DESKTOP_SEED_FLAG_KEY,
      productService,
    } = await import('./mock-data')

    const rows = await productService.listAll()

    expect(rows.length).toBeGreaterThan(0)
    expect(storage.getItem(BROWSER_SEED_FLAG_KEY)).toBe('1')
    expect(storage.getItem(DESKTOP_SEED_FLAG_KEY)).toBeNull()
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
})
