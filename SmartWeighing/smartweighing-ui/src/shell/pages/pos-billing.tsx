/* ==========================================================================
   Growth Enzyme WeighPOS — POS / Billing Page
   Product grid → weigh interface → cart → checkout receipt.
   ========================================================================== */

import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import ProductCatalogue, { type Product } from '../components/ProductCatalogue'
import { toPosProduct } from '../components/productTypes'
import WeighInterface from '../components/WeighInterface'
import BillingPanel, {
  type CartItem,
  type PaymentMethod,
} from '../components/BillingPanel'
import CheckoutDialog, { type CheckoutLine } from '../components/CheckoutDialog'
import { productService } from '../products/mock-data'
import './pos-billing.css'

const DEMO_TAX_RATE = 0
const CART_STORAGE_KEY = 'weighpos-bill-v1'

const CUSTOMERS = [
  { id: 'walk-in', name: 'Walk-in customer' },
  { id: 'c1', name: 'Priya Sharma' },
  { id: 'c2', name: 'Rahul Verma' },
  { id: 'c3', name: 'Meena Iyer' },
]

const createLineId = (productId: string) =>
  `${productId}-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 7)}`

const round2 = (n: number) => Math.round((n + Number.EPSILON) * 100) / 100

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

const PosBilling = () => {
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
  const [flash, setFlash] = useState<string | null>(null)
  const flashTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null)
  const [products, setProducts] = useState<Product[]>([])
  const [productsLoading, setProductsLoading] = useState(true)
  const [invoiceSeq, setInvoiceSeq] = useState(() => {
    const n = Number(sessionStorage.getItem('weighpos-invoice-seq') || '1001')
    return Number.isFinite(n) && n > 0 ? n : 1001
  })

  // Single source of truth: same catalogue as the Products section.
  useEffect(() => {
    let cancelled = false
    void (async () => {
      setProductsLoading(true)
      try {
        const all = await productService.listAll({ status: 'active' })
        if (cancelled) return
        setProducts(all.map(toPosProduct))
      } catch {
        if (!cancelled) setProducts([])
      } finally {
        if (!cancelled) setProductsLoading(false)
      }
    })()
    return () => {
      cancelled = true
    }
  }, [])

  // Keep the open weigh modal in sync if the catalogue refreshes under it.
  useEffect(() => {
    if (!selectedProduct) return
    const fresh = products.find((p) => p.id === selectedProduct.id)
    if (fresh && (fresh.price !== selectedProduct.price || fresh.unit !== selectedProduct.unit)) {
      setSelectedProduct(fresh)
    }
  }, [products, selectedProduct])

  const showFlash = useCallback((message: string) => {
    setFlash(message)
    if (flashTimerRef.current) clearTimeout(flashTimerRef.current)
    flashTimerRef.current = setTimeout(() => {
      setFlash(null)
      flashTimerRef.current = null
    }, 2600)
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
      showFlash(`Added ${product.name} · ${weightKg.toFixed(3)} kg to bill`)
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

  const checkoutLines: CheckoutLine[] = useMemo(() => {
    return cart.flatMap((item) => {
      const product = products.find((p) => p.id === item.productId)
      if (!product) return []
      return [{ item, product, amount: product.price * item.weightKg }]
    })
  }, [cart, products])

  const subtotal = useMemo(
    () => round2(checkoutLines.reduce((sum, l) => sum + l.amount, 0)),
    [checkoutLines]
  )
  const discount = round2(subtotal * (discountPercent / 100))
  const tax = round2((subtotal - discount) * DEMO_TAX_RATE)
  const grandTotal = round2(subtotal - discount + tax)

  const invoiceNumber = useMemo(
    () => `WP-${invoiceSeq}`,
    [invoiceSeq]
  )

  const customerName =
    CUSTOMERS.find((c) => c.id === customerId)?.name ?? 'Walk-in customer'

  const handleCheckoutOpen = useCallback(() => {
    if (cart.length === 0) return
    setCheckoutOpen(true)
  }, [cart.length])

  const handleCheckoutComplete = useCallback(() => {
    setCheckoutOpen(false)
    clearBill()
    const next = invoiceSeq + 1
    setInvoiceSeq(next)
    try {
      sessionStorage.setItem('weighpos-invoice-seq', String(next))
    } catch {
      /* ignore */
    }
  }, [clearBill, invoiceSeq])

  return (
    <>
      <div
        className={`pos-flash ${flash ? 'pos-flash--visible' : ''}`}
        role="status"
        aria-live="polite"
      >
        {flash ?? ''}
      </div>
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
          subtotal={subtotal}
          tax={tax}
          discount={discount}
          grandTotal={grandTotal}
        />
      </div>

      {selectedProduct && (
        <WeighInterface
          product={selectedProduct}
          onAdd={addToBill}
          onClose={() => setSelectedProduct(null)}
        />
      )}

      <CheckoutDialog
        open={checkoutOpen}
        lines={checkoutLines}
        subtotal={subtotal}
        tax={tax}
        discount={discount}
        grandTotal={grandTotal}
        paymentMethod={paymentMethod}
        customerName={customerName}
        invoiceNumber={invoiceNumber}
        onClose={() => setCheckoutOpen(false)}
        onComplete={handleCheckoutComplete}
      />
    </>
  )
}

PosBilling.displayName = 'PosBilling'
export default PosBilling
