/* ==========================================================================
   Growth Enzyme WeighPOS — POS / Billing Page
   Product grid → weigh interface → cart → SQLite checkout with FEFO stock.
   ========================================================================== */

import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Badge, Button } from '../../design-system/components'
import ProductCatalogue, { type Product } from '../components/ProductCatalogue'
import WeighInterface from '../components/WeighInterface'
import BillingPanel, {
  type CartItem,
  type PaymentMethod,
} from '../components/BillingPanel'
import CheckoutDialog, { type CheckoutLine } from '../components/CheckoutDialog'
import {
  aggregateCartByProduct,
  computePosTotalsPaise,
  createSaleRequestId,
  createUnavailablePosCheckoutService,
  fetchDesktopPosProducts,
  resolvePosSession,
  validatePosCartStock,
  type PosCheckoutService,
  type PosSaleDto,
  type PosStorageMode,
} from '../services/posCheckoutService'
import './pos-billing.css'

const CART_STORAGE_KEY = 'weighpos-bill-v1'

const CUSTOMERS = [
  { id: 'walk-in', name: 'Walk-in customer' },
  { id: 'c1', name: 'Priya Sharma' },
  { id: 'c2', name: 'Rahul Verma' },
  { id: 'c3', name: 'Meena Iyer' },
]

const HOST_MODE_META: Record<
  PosStorageMode,
  { badge: string; variant: 'secondary' | 'neutral'; detail: string }
> = {
  'desktop-webview': {
    badge: 'Desktop SQLite',
    variant: 'secondary',
    detail: 'Sellable non-expired stock validated against SQLite · FEFO deduction on checkout',
  },
  'browser-http': {
    badge: 'Connected to desktop SQLite',
    variant: 'secondary',
    detail: 'Shared with desktop SQLite via 127.0.0.1:5174 · FEFO deduction on checkout',
  },
  'desktop-unavailable': {
    badge: 'Desktop required',
    variant: 'neutral',
    detail: 'Start SmartWeighing.Desktop to load sellable SQLite stock and complete sales',
  },
}

const createLineId = (productId: string) =>
  `${productId}-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 7)}`

interface PersistedBill {
  cart: CartItem[]
  paymentMethod: PaymentMethod
  discountPercent: number
  customerId: string
}

const loadBill = (): PersistedBill | null => {
  try {
    const raw = sessionStorage.getItem(CART_STORAGE_KEY)
    if (!raw) return null
    const parsed = JSON.parse(raw) as PersistedBill
    if (!Array.isArray(parsed.cart)) return null
    return parsed
  } catch {
    return null
  }
}

export interface PosBillingProps {
  initialService?: PosCheckoutService
  initialProducts?: Product[]
  initialApiError?: string | null
}

const PosBilling = (props: PosBillingProps) => {
  const { initialService, initialProducts, initialApiError = null } = props
  const restored = useMemo(() => loadBill(), [])

  const [cart, setCart] = useState<CartItem[]>(restored?.cart ?? [])
  const [paymentMethod, setPaymentMethod] = useState<PaymentMethod>(
    restored?.paymentMethod ?? 'cash'
  )
  const [discountPercent, setDiscountPercent] = useState(
    restored?.discountPercent ?? 0
  )
  const [customerId, setCustomerId] = useState(restored?.customerId ?? 'walk-in')
  const [selectedProduct, setSelectedProduct] = useState<Product | null>(null)
  const [checkoutOpen, setCheckoutOpen] = useState(false)
  const [checkoutSubmitting, setCheckoutSubmitting] = useState(false)
  const [checkoutError, setCheckoutError] = useState<string | null>(null)
  const [committedSale, setCommittedSale] = useState<PosSaleDto | null>(null)
  const [idempotencyKey, setIdempotencyKey] = useState<string>(() => createSaleRequestId())
  const [flash, setFlash] = useState<string | null>(null)
  const flashTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null)

  const [products, setProducts] = useState<Product[]>(initialProducts ?? [])
  const [service, setService] = useState<PosCheckoutService>(
    () => initialService ?? createUnavailablePosCheckoutService()
  )
  const [apiError, setApiError] = useState<string | null>(initialApiError)
  const [productsLoading, setProductsLoading] = useState(!initialService)

  const loadSession = useCallback(async () => {
    setProductsLoading(true)
    try {
      const session = await resolvePosSession()
      setService(session.service)
      setProducts(session.products)
      setApiError(session.apiError ?? null)
    } catch (err) {
      setService(createUnavailablePosCheckoutService())
      setProducts([])
      setApiError(err instanceof Error ? err.message : 'Unable to reach Desktop SQLite API')
    } finally {
      setProductsLoading(false)
    }
  }, [])

  useEffect(() => {
    if (initialService) return
    void loadSession()
  }, [initialService, loadSession])

  // Keep the open weigh modal in sync if the catalogue refreshes under it.
  useEffect(() => {
    if (!selectedProduct) return
    const fresh = products.find((p) => p.id === selectedProduct.id)
    if (
      fresh &&
      (fresh.price !== selectedProduct.price ||
        fresh.unit !== selectedProduct.unit ||
        fresh.sellableStock !== selectedProduct.sellableStock ||
        fresh.expiredStock !== selectedProduct.expiredStock)
    ) {
      setSelectedProduct(fresh)
    }
  }, [products, selectedProduct])

  const showFlash = useCallback((message: string) => {
    setFlash(message)
    if (flashTimerRef.current) clearTimeout(flashTimerRef.current)
    flashTimerRef.current = setTimeout(() => {
      setFlash(null)
      flashTimerRef.current = null
    }, 3000)
  }, [])

  useEffect(() => {
    return () => {
      if (flashTimerRef.current) clearTimeout(flashTimerRef.current)
    }
  }, [])

  useEffect(() => {
    const payload: PersistedBill = {
      cart,
      paymentMethod,
      discountPercent,
      customerId,
    }
    try {
      sessionStorage.setItem(CART_STORAGE_KEY, JSON.stringify(payload))
    } catch {
      /* ignore quota */
    }
  }, [cart, paymentMethod, discountPercent, customerId])

  const qtyByProduct = useMemo(() => aggregateCartByProduct(cart), [cart])

  const stockValidation = useMemo(
    () => (service.supportsCheckout ? validatePosCartStock(cart, products) : { valid: false, errorsByProduct: {}, firstError: null }),
    [cart, products, service.supportsCheckout]
  )

  const addToBill = useCallback(
    (product: Product, weightKg: number) => {
      if (weightKg <= 0) return
      setCart((prev) => [
        ...prev,
        {
          lineId: createLineId(product.id),
          productId: product.id,
          weightKg: Math.round(weightKg * 1000) / 1000,
        },
      ])
      showFlash(`Added ${product.name} · ${weightKg.toFixed(3)} ${product.unit} to bill`)
    },
    [showFlash]
  )

  const changeWeight = useCallback((lineId: string, weightKg: number) => {
    if (!Number.isFinite(weightKg) || weightKg <= 0) {
      setCart((prev) => prev.filter((i) => i.lineId !== lineId))
      return
    }
    setCart((prev) =>
      prev.map((i) =>
        i.lineId === lineId
          ? { ...i, weightKg: Math.round(weightKg * 1000) / 1000 }
          : i
      )
    )
  }, [])

  const removeItem = useCallback((lineId: string) => {
    setCart((prev) => prev.filter((i) => i.lineId !== lineId))
  }, [])

  const clearBill = useCallback(() => {
    setCart([])
    setDiscountPercent(0)
    setCustomerId('walk-in')
    setPaymentMethod('cash')
  }, [])

  const totals = useMemo(() => {
    const pricedLines = cart.map((item) => {
      const product = products.find((p) => p.id === item.productId)
      return {
        price: product?.price ?? 0,
        quantity: item.weightKg,
        pricingBaseQty: product?.pricingBaseQty,
        sellMode: product?.sellMode,
      }
    })
    return computePosTotalsPaise(pricedLines, discountPercent)
  }, [cart, products, discountPercent])

  const checkoutLines: CheckoutLine[] = useMemo(() => {
    return cart.flatMap((item, idx) => {
      const product = products.find((p) => p.id === item.productId)
      if (!product) return []
      return [{ item, product, amount: (totals.lineTotalsPaise[idx] ?? 0) / 100 }]
    })
  }, [cart, products, totals.lineTotalsPaise])

  const customerName =
    CUSTOMERS.find((c) => c.id === customerId)?.name ?? 'Walk-in customer'

  const handleCheckoutOpen = useCallback(() => {
    if (cart.length === 0 || !service.supportsCheckout) return
    setCheckoutError(null)
    setCommittedSale(null)
    setIdempotencyKey(createSaleRequestId())
    setCheckoutOpen(true)
  }, [cart.length, service.supportsCheckout])

  const handleCheckoutClose = useCallback(() => {
    setCheckoutOpen(false)
    setCheckoutError(null)
    setCommittedSale(null)
    setIdempotencyKey(createSaleRequestId())
  }, [])

  const handleFinalizeSale = useCallback(
    async (receivedAmount: number) => {
      if (cart.length === 0 || !service.supportsCheckout) return
      setCheckoutSubmitting(true)
      setCheckoutError(null)
      try {
        const result = await service.finalizeSale({
          idempotencyKey,
          customerId,
          customerName,
          discountPercent,
          paymentMethod,
          receivedAmount,
          items: cart.map((line) => ({
            productId: line.productId,
            quantity: line.weightKg,
          })),
        })

        // Apply returned ledger stock immediately, then refresh full catalogue from SQLite.
        if (Array.isArray(result.updatedStocks) && result.updatedStocks.length > 0) {
          const updates = new Map(result.updatedStocks.map((s) => [s.productId, s]))
          setProducts((prev) =>
            prev.map((p) => {
              const u = updates.get(p.id)
              return u
                ? {
                    ...p,
                    currentStock: u.currentStock,
                    sellableStock: u.sellableStock,
                    expiredStock: u.expiredStock,
                  }
                : p
            })
          )
        }

        setCommittedSale(result.sale)
        clearBill()
        showFlash(
          `Sale ${result.sale.invoiceNumber} committed · stock deducted via FEFO`
        )

        if (!initialService) {
          try {
            const refreshed = await fetchDesktopPosProducts()
            setProducts(refreshed)
          } catch {
            /* Keep updatedStocks snapshot if background refresh fails */
          }
        }
      } catch (err) {
        setCheckoutError(
          err instanceof Error ? err.message : 'Checkout failed. Stock was not deducted.'
        )
      } finally {
        setCheckoutSubmitting(false)
      }
    },
    [
      cart,
      clearBill,
      customerId,
      customerName,
      discountPercent,
      idempotencyKey,
      initialService,
      paymentMethod,
      service,
      showFlash,
    ]
  )

  const modeMeta = HOST_MODE_META[service.mode]

  return (
    <>
      <div
        className={`pos-flash ${flash ? 'pos-flash--visible' : ''}`}
        role="status"
        aria-live="polite"
      >
        {flash ?? ''}
      </div>

      <div className="pos-status-bar">
        <div className="pos-status-bar__left">
          <Badge variant={modeMeta.variant}>{modeMeta.badge}</Badge>
          <span className="pos-status-bar__detail">{modeMeta.detail}</span>
        </div>
        {service.mode === 'desktop-unavailable' && !initialService && (
          <Button
            type="button"
            variant="secondary"
            size="sm"
            onClick={() => void loadSession()}
          >
            Reconnect desktop
          </Button>
        )}
      </div>

      {service.mode === 'desktop-unavailable' && apiError && (
        <div className="pos-unavailable-banner" role="alert">
          <strong>Desktop SQLite required for POS stock &amp; checkout.</strong>{' '}
          <span>{apiError}</span>
        </div>
      )}

      <div className="pos-workspace">
        <div className="pos-workspace__left">
          {productsLoading ? (
            <div className="product-catalogue" role="status" aria-busy="true">
              <div className="product-catalogue__empty">Loading products…</div>
            </div>
          ) : (
            <ProductCatalogue
              products={products}
              onSelect={setSelectedProduct}
            />
          )}
        </div>
        <BillingPanel
          cart={cart}
          products={products}
          customers={CUSTOMERS}
          customerId={customerId}
          onCustomerChange={setCustomerId}
          onWeightChange={changeWeight}
          onRemove={removeItem}
          onPaymentChange={setPaymentMethod}
          onCheckout={handleCheckoutOpen}
          onClearBill={clearBill}
          paymentMethod={paymentMethod}
          discountPercent={discountPercent}
          onDiscountChange={setDiscountPercent}
          subtotal={totals.subtotal}
          tax={totals.tax}
          discount={totals.discount}
          grandTotal={totals.grandTotal}
          hostUnavailable={!service.supportsCheckout}
          stockErrorsByProduct={stockValidation.errorsByProduct}
        />
      </div>

      {selectedProduct && (
        <WeighInterface
          product={selectedProduct}
          alreadyInCartQty={qtyByProduct.get(selectedProduct.id) ?? 0}
          enforceStock={service.supportsCheckout}
          onAdd={addToBill}
          onClose={() => setSelectedProduct(null)}
        />
      )}

      <CheckoutDialog
        open={checkoutOpen}
        lines={checkoutLines}
        subtotal={totals.subtotal}
        tax={totals.tax}
        discount={totals.discount}
        grandTotal={totals.grandTotal}
        paymentMethod={paymentMethod}
        customerName={customerName}
        saleResult={committedSale}
        submitting={checkoutSubmitting}
        error={checkoutError}
        offlineDisabled={!service.supportsCheckout}
        onClose={handleCheckoutClose}
        onFinalizeSale={handleFinalizeSale}
      />
    </>
  )
}

PosBilling.displayName = 'PosBilling'
export default PosBilling
