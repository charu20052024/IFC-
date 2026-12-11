/* ==========================================================================
   Growth Enzyme WeighPOS — POS / Billing Page
   Product grid → weigh interface → cart → SQLite checkout with FEFO stock.
   ========================================================================== */

import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Badge, Button } from '../../design-system/components'
import { useOptionalAuth } from '../../features/auth/AuthContext'
import ProductCatalogue, { type Product } from '../components/ProductCatalogue'
import WeighInterface from '../components/WeighInterface'
import BillingPanel, {
  type CartItem,
  type PaymentMethod,
} from '../components/BillingPanel'
import CheckoutDialog, { type CheckoutLine } from '../components/CheckoutDialog'
import HeldBillsDialog from '../components/HeldBillsDialog'
import ShiftDialog from '../components/ShiftDialog'
import {
  assessHeldBillAgainstCatalogue,
  createHeldBillsServiceForMode,
  createHoldRequestId,
  heldBillToCartItems,
  mapHeldBillError,
  type HeldBillDto,
  type HeldBillsService,
} from '../services/heldBillsService'
import {
  createShiftsServiceForMode,
  type ShiftDto,
  type ShiftsService,
} from '../services/shiftsService'
import {
  aggregateCartByProduct,
  computePosTotalsPaise,
  createSaleRequestId,
  createUnavailablePosCheckoutService,
  fetchDesktopPosProducts,
  resolvePosSession,
  rupeesToPaise,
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
  activeHeldBill?: {
    id: string
    holdNumber: string
    version: number
    note: string
  } | null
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
  initialHeldService?: HeldBillsService
  initialHeldBills?: HeldBillDto[]
  initialShiftsService?: ShiftsService
  initialActiveShift?: ShiftDto | null
  initialShiftHistory?: ShiftDto[]
  initialProducts?: Product[]
  initialApiError?: string | null
}

const PosBilling = (props: PosBillingProps) => {
  const {
    initialService,
    initialHeldService,
    initialHeldBills = [],
    initialShiftsService,
    initialActiveShift = null,
    initialShiftHistory = [],
    initialProducts,
    initialApiError = null,
  } = props
  const auth = useOptionalAuth()
  const canSell = auth?.can('pos.sell') ?? true
  const canDiscount = auth?.can('pos.discount_override') ?? true
  const canRepriceHeld = auth?.can('pos.held_reprice') ?? true
  const canAccessShifts = auth
    ? auth.canAny(['pos.shift.open', 'pos.shift.close', 'pos.cash_movement'])
    : true
  const restored = useMemo(() => loadBill(), [])

  const [cart, setCart] = useState<CartItem[]>(restored?.cart ?? [])
  const [paymentMethod, setPaymentMethod] = useState<PaymentMethod>(
    restored?.paymentMethod ?? 'cash'
  )
  const [discountPercent, setDiscountPercent] = useState(
    restored?.discountPercent ?? 0
  )
  const [customerId, setCustomerId] = useState(restored?.customerId ?? 'walk-in')
  const [activeHeldBill, setActiveHeldBill] = useState<{
    id: string
    holdNumber: string
    version: number
    note: string
  } | null>(restored?.activeHeldBill ?? null)
  const [holdNote, setHoldNote] = useState(restored?.activeHeldBill?.note ?? '')
  const [holdRequestId, setHoldRequestId] = useState(() => createHoldRequestId())

  const [selectedProduct, setSelectedProduct] = useState<Product | null>(null)
  const [checkoutOpen, setCheckoutOpen] = useState(false)
  const [checkoutSubmitting, setCheckoutSubmitting] = useState(false)
  const [checkoutError, setCheckoutError] = useState<string | null>(null)
  const [committedSale, setCommittedSale] = useState<PosSaleDto | null>(null)
  const [idempotencyKey, setIdempotencyKey] = useState<string>(() => createSaleRequestId())

  const [heldDialogOpen, setHeldDialogOpen] = useState(false)
  const [heldBills, setHeldBills] = useState<HeldBillDto[]>(initialHeldBills)
  const [heldLoading, setHeldLoading] = useState(false)
  const [heldDialogError, setHeldDialogError] = useState<string | null>(null)
  const [heldBusyId, setHeldBusyId] = useState<string | null>(null)
  const [holdSubmitting, setHoldSubmitting] = useState(false)
  const [holdError, setHoldError] = useState<string | null>(null)
  const [repriceSubmitting, setRepriceSubmitting] = useState(false)

  const [flash, setFlash] = useState<string | null>(null)
  const flashTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null)

  const [products, setProducts] = useState<Product[]>(initialProducts ?? [])
  const [service, setService] = useState<PosCheckoutService>(
    () => initialService ?? createUnavailablePosCheckoutService()
  )
  const [heldService, setHeldService] = useState<HeldBillsService>(
    () =>
      initialHeldService ??
      createHeldBillsServiceForMode(
        (initialService ?? createUnavailablePosCheckoutService()).mode,
        initialApiError
      )
  )
  const [shiftsService, setShiftsService] = useState<ShiftsService>(
    () =>
      initialShiftsService ??
      createShiftsServiceForMode(
        (initialService ?? createUnavailablePosCheckoutService()).mode,
        initialApiError
      )
  )
  const [activeShift, setActiveShift] = useState<ShiftDto | null>(initialActiveShift)
  const [shiftHistory, setShiftHistory] = useState<ShiftDto[]>(initialShiftHistory)
  const [shiftDialogOpen, setShiftDialogOpen] = useState(false)
  const [apiError, setApiError] = useState<string | null>(initialApiError)
  const [productsLoading, setProductsLoading] = useState(!initialService)

  const refreshShiftState = useCallback(async (svc: ShiftsService) => {
    if (!svc.isDesktopAvailable) {
      setActiveShift(null)
      setShiftHistory([])
      return
    }
    try {
      const [active, list] = await Promise.all([
        svc.getActiveShift(),
        svc.listShifts(50),
      ])
      setActiveShift(active)
      setShiftHistory(list)
    } catch {
      /* Preserve current view on transient refresh issue */
    }
  }, [])

  const loadSession = useCallback(async () => {
    setProductsLoading(true)
    try {
      const session = await resolvePosSession()
      setService(session.service)
      const resolvedHeld = createHeldBillsServiceForMode(session.mode, session.apiError)
      setHeldService(resolvedHeld)
      const resolvedShifts = createShiftsServiceForMode(session.mode, session.apiError)
      setShiftsService(resolvedShifts)
      setProducts(session.products)
      setApiError(session.apiError ?? null)
      if (resolvedHeld.isDesktopAvailable) {
        try {
          const list = await resolvedHeld.listHeldBills('', 50)
          setHeldBills(list)
          setHeldDialogError(null)
        } catch {
          setHeldBills([])
        }
      } else {
        setHeldBills([])
      }
      await refreshShiftState(resolvedShifts)
    } catch (err) {
      setService(createUnavailablePosCheckoutService())
      setHeldService(createHeldBillsServiceForMode('desktop-unavailable'))
      setShiftsService(createShiftsServiceForMode('desktop-unavailable'))
      setProducts([])
      setHeldBills([])
      setActiveShift(null)
      setShiftHistory([])
      setApiError(err instanceof Error ? err.message : 'Unable to reach Desktop SQLite API')
    } finally {
      setProductsLoading(false)
    }
  }, [refreshShiftState])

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
      activeHeldBill,
    }
    try {
      sessionStorage.setItem(CART_STORAGE_KEY, JSON.stringify(payload))
    } catch {
      /* ignore quota */
    }
  }, [cart, paymentMethod, discountPercent, customerId, activeHeldBill])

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
    setActiveHeldBill(null)
    setHoldNote('')
    setHoldError(null)
    setHoldRequestId(createHoldRequestId())
  }, [])

  const totals = useMemo(() => {
    const pricedLines = cart.map((item) => {
      const product = products.find((p) => p.id === item.productId)
      return {
        price: item.heldUnitPrice ?? product?.price ?? 0,
        sellingPricePaise: item.heldUnitPrice != null
          ? rupeesToPaise(item.heldUnitPrice)
          : product?.sellingPricePaise,
        quantity: item.weightKg,
        pricingBaseQty: item.heldPricingBaseQty ?? product?.pricingBaseQty,
        sellMode: item.heldSellMode ?? product?.sellMode,
      }
    })
    return computePosTotalsPaise(pricedLines, discountPercent)
  }, [cart, products, discountPercent])

  const heldPriceDiffs = useMemo(() => {
    if (!activeHeldBill) return []
    const syntheticLines = cart.flatMap((item, idx) => {
      const product = products.find((p) => p.id === item.productId)
      if (!product || item.heldUnitPrice === undefined) return []
      return [
        {
          id: item.heldLineId ?? item.lineId,
          lineIndex: idx,
          productId: item.productId,
          productName: product.name,
          sku: product.plu ?? '',
          unit: product.unit,
          sellMode: item.heldSellMode ?? product.sellMode ?? 'weight',
          quantity: item.weightKg,
          unitPrice: item.heldUnitPrice,
          pricingBaseQty: item.heldPricingBaseQty ?? product.pricingBaseQty ?? 1,
          lineTotal: (totals.lineTotalsPaise[idx] ?? 0) / 100,
          productExists: true,
          productActive: true,
          currentUnitPrice: product.price,
          currentPricingBaseQty: product.pricingBaseQty ?? 1,
          priceChanged: false,
          currentSellableStock: product.sellableStock ?? product.currentStock ?? 0,
          stockInsufficient: false,
        },
      ]
    })
    if (syntheticLines.length === 0) return []
    const fakeBill: HeldBillDto = {
      id: activeHeldBill.id,
      holdNumber: activeHeldBill.holdNumber,
      idempotencyKey: '',
      customerId,
      customerName: '',
      discountPercent,
      paymentMethod,
      note: holdNote,
      status: 'held',
      version: activeHeldBill.version,
      convertedSaleId: null,
      subtotal: totals.subtotal,
      discount: totals.discount,
      taxTotal: totals.tax,
      grandTotal: totals.grandTotal,
      hasPriceChanges: false,
      hasStockIssues: false,
      hasInactiveProducts: false,
      businessDate: '',
      createdAt: '',
      updatedAt: '',
      lines: syntheticLines,
    }
    return assessHeldBillAgainstCatalogue(fakeBill, products).priceDiffs
  }, [
    activeHeldBill,
    cart,
    customerId,
    discountPercent,
    holdNote,
    paymentMethod,
    products,
    totals.discount,
    totals.grandTotal,
    totals.lineTotalsPaise,
    totals.subtotal,
    totals.tax,
  ])

  const checkoutLines: CheckoutLine[] = useMemo(() => {
    return cart.flatMap((item, idx) => {
      const product = products.find((p) => p.id === item.productId)
      if (!product) return []
      return [{ item, product, amount: (totals.lineTotalsPaise[idx] ?? 0) / 100 }]
    })
  }, [cart, products, totals.lineTotalsPaise])

  const customerName =
    CUSTOMERS.find((c) => c.id === customerId)?.name ?? 'Walk-in customer'

  const refreshHeldList = useCallback(
    async (search = '') => {
      if (!heldService.isDesktopAvailable) return
      setHeldLoading(true)
      setHeldDialogError(null)
      try {
        const list = await heldService.listHeldBills(search, 50)
        setHeldBills(list)
      } catch (err) {
        setHeldDialogError(mapHeldBillError(err).message)
      } finally {
        setHeldLoading(false)
      }
    },
    [heldService]
  )

  const handleOpenHeldBills = useCallback(() => {
    setHeldDialogError(null)
    setHeldDialogOpen(true)
    if (heldService.isDesktopAvailable) {
      void refreshHeldList('')
    }
  }, [heldService.isDesktopAvailable, refreshHeldList])

  const saveCurrentCartAsHeld = useCallback(
    async (repriceToCurrent = false): Promise<HeldBillDto | null> => {
      if (cart.length === 0 || !heldService.isDesktopAvailable) return null
      const res = await heldService.holdBill({
        ...(activeHeldBill
          ? { id: activeHeldBill.id, expectedVersion: activeHeldBill.version }
          : {}),
        idempotencyKey: holdRequestId,
        customerId,
        customerName,
        discountPercent,
        paymentMethod,
        note: holdNote,
        repriceToCurrent,
        lines: cart.map((line) => ({
          productId: line.productId,
          quantity: line.weightKg,
          ...(line.heldLineId ? { sourceCartLineId: line.heldLineId } : {}),
        })),
      })
      return res.heldBill
    },
    [
      activeHeldBill,
      cart,
      customerId,
      customerName,
      discountPercent,
      heldService,
      holdNote,
      holdRequestId,
      paymentMethod,
    ]
  )

  const handleHoldBill = useCallback(async () => {
    if (cart.length === 0 || !heldService.isDesktopAvailable || holdSubmitting) return
    setHoldSubmitting(true)
    setHoldError(null)
    try {
      const saved = await saveCurrentCartAsHeld(false)
      if (!saved) return
      clearBill()
      await refreshHeldList('')
      showFlash(`Bill parked as ${saved.holdNumber} (v${saved.version})`)
    } catch (err) {
      const mapped = mapHeldBillError(err)
      setHoldError(mapped.message)
      if (mapped.kind === 'conflict-version' || mapped.kind === 'not-active') {
        void refreshHeldList('')
      }
    } finally {
      setHoldSubmitting(false)
    }
  }, [
    cart.length,
    clearBill,
    heldService.isDesktopAvailable,
    holdSubmitting,
    refreshHeldList,
    saveCurrentCartAsHeld,
    showFlash,
  ])

  const handleRepriceToCurrent = useCallback(async () => {
    if (!activeHeldBill || !heldService.isDesktopAvailable || repriceSubmitting) return
    setRepriceSubmitting(true)
    setHoldError(null)
    try {
      const res = await heldService.holdBill({
        id: activeHeldBill.id,
        expectedVersion: activeHeldBill.version,
        idempotencyKey: createHoldRequestId(),
        customerId,
        customerName,
        discountPercent,
        paymentMethod,
        note: holdNote,
        repriceToCurrent: true,
        lines: cart.map((line) => ({
          productId: line.productId,
          quantity: line.weightKg,
          ...(line.heldLineId ? { sourceCartLineId: line.heldLineId } : {}),
        })),
      })
      const updated = res.heldBill
      setCart(heldBillToCartItems(updated))
      setActiveHeldBill({
        id: updated.id,
        holdNumber: updated.holdNumber,
        version: updated.version,
        note: updated.note,
      })
      setHoldRequestId(createHoldRequestId())
      await refreshHeldList('')
      showFlash(`Repriced ${updated.holdNumber} to current catalogue prices`)
    } catch (err) {
      const mapped = mapHeldBillError(err)
      setHoldError(mapped.message)
      if (mapped.kind === 'conflict-version' || mapped.kind === 'not-active') {
        void refreshHeldList('')
      }
    } finally {
      setRepriceSubmitting(false)
    }
  }, [
    activeHeldBill,
    cart,
    customerId,
    customerName,
    discountPercent,
    heldService,
    holdNote,
    paymentMethod,
    refreshHeldList,
    repriceSubmitting,
    showFlash,
  ])

  const applyResumedBill = useCallback(
    async (bill: HeldBillDto) => {
      const fresh = await heldService.getHeldBill(bill.id)
      if (fresh.status !== 'held') {
        throw new Error(`HELD_BILL_NOT_ACTIVE:Held bill ${fresh.holdNumber} is already ${fresh.status}.`)
      }
      setCart(heldBillToCartItems(fresh))
      setCustomerId(fresh.customerId || 'walk-in')
      setDiscountPercent(fresh.discountPercent)
      setPaymentMethod(fresh.paymentMethod)
      setHoldNote(fresh.note || '')
      setActiveHeldBill({
        id: fresh.id,
        holdNumber: fresh.holdNumber,
        version: fresh.version,
        note: fresh.note || '',
      })
      setHoldError(null)
      setHoldRequestId(createHoldRequestId())
      setHeldDialogOpen(false)
      showFlash(`Resumed ${fresh.holdNumber} (v${fresh.version})`)
    },
    [heldService, showFlash]
  )

  const handleResumeDirect = useCallback(
    async (bill: HeldBillDto) => {
      setHeldBusyId(bill.id)
      setHeldDialogError(null)
      try {
        await applyResumedBill(bill)
      } catch (err) {
        setHeldDialogError(mapHeldBillError(err).message)
        void refreshHeldList('')
      } finally {
        setHeldBusyId(null)
      }
    },
    [applyResumedBill, refreshHeldList]
  )

  const handleHoldCurrentAndResume = useCallback(
    async (bill: HeldBillDto) => {
      setHeldBusyId(bill.id)
      setHeldDialogError(null)
      try {
        const parked = await saveCurrentCartAsHeld(false)
        await applyResumedBill(bill)
        await refreshHeldList('')
        if (parked) {
          showFlash(`Parked ${parked.holdNumber} and resumed ${bill.holdNumber}`)
        }
      } catch (err) {
        setHeldDialogError(mapHeldBillError(err).message)
        void refreshHeldList('')
      } finally {
        setHeldBusyId(null)
      }
    },
    [applyResumedBill, refreshHeldList, saveCurrentCartAsHeld, showFlash]
  )

  const handleDiscardHeldBill = useCallback(
    async (bill: HeldBillDto) => {
      setHeldBusyId(bill.id)
      setHeldDialogError(null)
      try {
        await heldService.discardHeldBill(bill.id, bill.version)
        if (activeHeldBill?.id === bill.id) {
          clearBill()
        }
        await refreshHeldList('')
        showFlash(`Discarded ${bill.holdNumber}`)
      } catch (err) {
        setHeldDialogError(mapHeldBillError(err).message)
        void refreshHeldList('')
      } finally {
        setHeldBusyId(null)
      }
    },
    [activeHeldBill, clearBill, heldService, refreshHeldList, showFlash]
  )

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
          ...(activeHeldBill
            ? {
                heldBillId: activeHeldBill.id,
                expectedHeldBillVersion: activeHeldBill.version,
              }
            : {}),
          items: cart.map((line) => ({
            productId: line.productId,
            quantity: line.weightKg,
            ...(line.heldLineId ? { sourceCartLineId: line.heldLineId } : {}),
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

        const checkedOutHold = activeHeldBill
        setCommittedSale(result.sale)
        clearBill()
        showFlash(
          checkedOutHold
            ? `Sale ${result.sale.invoiceNumber} committed · ${checkedOutHold.holdNumber} completed`
            : `Sale ${result.sale.invoiceNumber} committed · stock deducted via FEFO`
        )

        if (!initialService) {
          try {
            const refreshed = await fetchDesktopPosProducts()
            setProducts(refreshed)
          } catch {
            /* Keep updatedStocks snapshot if background refresh fails */
          }
          if (heldService.isDesktopAvailable) {
            void refreshHeldList('')
          }
          if (shiftsService.isDesktopAvailable) {
            void refreshShiftState(shiftsService)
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
      activeHeldBill,
      cart,
      clearBill,
      customerId,
      customerName,
      discountPercent,
      heldService.isDesktopAvailable,
      idempotencyKey,
      initialService,
      paymentMethod,
      refreshHeldList,
      refreshShiftState,
      service,
      shiftsService,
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
        <div className="pos-status-bar__right">
          {service.supportsCheckout && (
            <>
              <Badge variant={activeShift ? 'secondary' : 'neutral'}>
                {activeShift ? `Shift ${activeShift.shiftNumber} open` : 'No open shift'}
              </Badge>
              <Button
                type="button"
                variant="secondary"
                size="sm"
                disabled={!canAccessShifts}
                onClick={() => {
                  if (!canAccessShifts) return
                  if (shiftsService.isDesktopAvailable) {
                    void refreshShiftState(shiftsService)
                  }
                  setShiftDialogOpen(true)
                }}
              >
                Shifts &amp; cash
              </Button>
            </>
          )}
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
          activeHoldNumber={activeHeldBill?.holdNumber ?? null}
          activeHoldVersion={activeHeldBill?.version ?? null}
          heldCount={heldBills.length}
          holdNote={holdNote}
          onHoldNoteChange={setHoldNote}
          onHoldBill={() => void handleHoldBill()}
          onOpenHeldBills={handleOpenHeldBills}
          holdSubmitting={holdSubmitting}
          holdError={holdError}
          priceDiffs={heldPriceDiffs}
          onRepriceToCurrent={() => void handleRepriceToCurrent()}
          repriceSubmitting={repriceSubmitting}
          canSell={canSell}
          canDiscount={canDiscount}
          canRepriceHeld={canRepriceHeld}
        />
      </div>

      <HeldBillsDialog
        open={heldDialogOpen}
        heldBills={heldBills}
        loading={heldLoading}
        error={heldDialogError}
        hostUnavailable={!heldService.isDesktopAvailable}
        currentCartCount={cart.length}
        busyId={heldBusyId}
        onClose={() => setHeldDialogOpen(false)}
        onRefresh={(q) => void refreshHeldList(q ?? '')}
        onResumeDirect={handleResumeDirect}
        onHoldCurrentAndResume={handleHoldCurrentAndResume}
        onDiscard={handleDiscardHeldBill}
      />

      <ShiftDialog
        open={shiftDialogOpen}
        activeShift={activeShift}
        shifts={shiftHistory}
        service={shiftsService}
        hostUnavailable={!shiftsService.isDesktopAvailable}
        onClose={() => setShiftDialogOpen(false)}
        onShiftUpdated={(active, list) => {
          setActiveShift(active)
          setShiftHistory(list)
        }}
      />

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
