/* ==========================================================================
   Growth Enzyme WeighPOS — Weigh Interface
   Modal for a selected product: full simulated scale + live line price.
   ========================================================================== */

import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Button } from '../../design-system/components'
import ScaleDisplay from '../../features/weighing-scale/components/ScaleDisplay'
import ScaleControls from '../../features/weighing-scale/components/ScaleControls'
import {
  INITIAL_GROSS_KG,
  INITIAL_TARE_KG,
  computeLineAmount,
  computeNetWeight,
  decreaseWeight,
  increaseWeight,
  nextAutoGross,
  normalizeReading,
  resetSimulation,
  setManualGross,
  setTareFromGross,
  zeroScale,
} from '../../features/weighing-scale/calculations'
import type {
  IncrementGrams,
  ScaleReading,
} from '../../features/weighing-scale/types'
import '../../features/weighing-scale/weighing-scale.css'
import { formatCurrency } from '../formatCurrency'
import ProductThumb from './ProductThumb'
import type { Product } from './productTypes'

export interface WeighInterfaceProps {
  product: Product
  alreadyInCartQty?: number
  enforceStock?: boolean
  onAdd: (product: Product, weightKg: number) => void
  onClose: () => void
}

const AUTO_INTERVAL_MS = 750
const DEFAULT_INCREMENT: IncrementGrams = 100

const createInitialReading = (): ScaleReading =>
  normalizeReading(INITIAL_GROSS_KG, INITIAL_TARE_KG)

const WeighInterface = ({
  product,
  alreadyInCartQty = 0,
  enforceStock = true,
  onAdd,
  onClose,
}: WeighInterfaceProps) => {
  const [reading, setReading] = useState<ScaleReading>(createInitialReading)
  const [incrementGrams, setIncrementGrams] =
    useState<IncrementGrams>(DEFAULT_INCREMENT)
  const [autoRunning, setAutoRunning] = useState(false)
  const [statusMessage, setStatusMessage] = useState<string | null>(null)
  const statusTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null)
  const productRef = useRef(product)
  productRef.current = product

  const netWeightKg = reading.netWeightKg
  const effectiveUnitPrice =
    product.sellMode !== 'prepack' && product.pricingBaseQty && product.pricingBaseQty > 0
      ? product.price / product.pricingBaseQty
      : product.price
  const lineTotal = useMemo(
    () => computeLineAmount(netWeightKg, effectiveUnitPrice),
    [netWeightKg, effectiveUnitPrice]
  )
  const sellableStock = Math.max(0, product.sellableStock ?? product.currentStock ?? 0)
  const expiredStock = Math.max(0, product.expiredStock ?? 0)
  const remainingSellable = Math.max(0, Math.round((sellableStock - alreadyInCartQty) * 1000) / 1000)
  const stockBlocked =
    enforceStock && (remainingSellable <= 0 || netWeightKg > remainingSellable)

  const flashStatus = useCallback((message: string) => {
    setStatusMessage(message)
    if (statusTimerRef.current) clearTimeout(statusTimerRef.current)
    statusTimerRef.current = setTimeout(() => {
      setStatusMessage(null)
      statusTimerRef.current = null
    }, 2400)
  }, [])

  useEffect(() => {
    setReading(createInitialReading())
    setIncrementGrams(DEFAULT_INCREMENT)
    setAutoRunning(false)
    setStatusMessage(null)
    return () => {
      if (statusTimerRef.current) clearTimeout(statusTimerRef.current)
    }
  }, [product.id])

  useEffect(() => {
    if (!autoRunning) return
    const id = setInterval(() => {
      setReading((prev) => {
        const nextGross = nextAutoGross(
          prev.grossWeightKg,
          prev.tareKg,
          incrementGrams
        )
        return normalizeReading(nextGross, prev.tareKg)
      })
    }, AUTO_INTERVAL_MS)
    return () => clearInterval(id)
  }, [autoRunning, incrementGrams])

  const handleIncrease = useCallback(() => {
    setReading((prev) =>
      normalizeReading(
        increaseWeight(prev.grossWeightKg, incrementGrams),
        prev.tareKg
      )
    )
  }, [incrementGrams])

  const handleDecrease = useCallback(() => {
    setReading((prev) =>
      normalizeReading(
        decreaseWeight(prev.grossWeightKg, prev.tareKg, incrementGrams),
        prev.tareKg
      )
    )
  }, [incrementGrams])

  const handleManualSet = useCallback(
    (kg: number) => {
      if (!Number.isFinite(kg) || kg < 0) {
        flashStatus('Enter a valid non-negative weight')
        return
      }
      if (kg > 500) {
        flashStatus('Weight looks too large for this counter')
        return
      }
      setReading((prev) => setManualGross(kg, prev.tareKg))
      flashStatus(`Manual weight set to ${kg.toFixed(3)} kg (simulated)`)
    },
    [flashStatus]
  )

  const handleZero = useCallback(() => {
    setReading(zeroScale())
    flashStatus('Scale zeroed (simulated)')
  }, [flashStatus])

  const handleSetTare = useCallback(() => {
    setReading((prev) => setTareFromGross(prev.grossWeightKg))
    flashStatus('Tare captured from current gross (simulated)')
  }, [flashStatus])

  const handleReset = useCallback(() => {
    setAutoRunning(false)
    setReading(resetSimulation())
    setIncrementGrams(DEFAULT_INCREMENT)
    flashStatus('Simulation reset to default state')
  }, [flashStatus])

  const handleAutoToggle = useCallback(() => {
    setAutoRunning((running) => {
      const next = !running
      flashStatus(next ? 'Auto simulation started' : 'Auto simulation stopped')
      return next
    })
  }, [flashStatus])

  const handleAdd = useCallback(() => {
    const net = computeNetWeight(reading.grossWeightKg, reading.tareKg)
    if (net <= 0) {
      flashStatus('Set a simulated weight greater than zero')
      return
    }
    if (enforceStock && net > remainingSellable) {
      flashStatus(
        remainingSellable <= 0
          ? 'No non-expired stock remaining for this product'
          : `Only ${remainingSellable.toFixed(3)} ${product.unit} non-expired stock remaining`
      )
      return
    }
    onAdd(productRef.current, net)
    onClose()
  }, [reading.grossWeightKg, reading.tareKg, enforceStock, remainingSellable, product.unit, onAdd, onClose, flashStatus])

  const handleKeyDown = useCallback(
    (e: KeyboardEvent) => {
      if (e.key === 'Escape') onClose()
    },
    [onClose]
  )

  useEffect(() => {
    document.addEventListener('keydown', handleKeyDown)
    return () => document.removeEventListener('keydown', handleKeyDown)
  }, [handleKeyDown])

  return (
    <div className="overlay" onClick={onClose} role="presentation">
      <div
        className="dialog weigh-dialog"
        role="dialog"
        aria-modal="true"
        aria-labelledby="weigh-dialog-title"
        onClick={(e) => e.stopPropagation()}
      >
        <div className="dialog-header">
          <div className="weigh-dialog__identity">
            <ProductThumb product={product} className="weigh-dialog__thumb" />
            <div>
              <h2 className="dialog-title" id="weigh-dialog-title">
                {product.name}
              </h2>
              <p className="dialog-description">
                {product.category} · {formatCurrency(product.price)} /{' '}
                {product.unit}
              </p>
            </div>
          </div>
          <button
            type="button"
            className="dialog-close"
            aria-label="Close weigh dialog"
            onClick={onClose}
          >
            <svg
              xmlns="http://www.w3.org/2000/svg"
              width="16"
              height="16"
              viewBox="0 0 16 16"
              fill="none"
              stroke="currentColor"
              strokeWidth="1.5"
              strokeLinecap="round"
            >
              <path d="M2 2l12 12M12 2l-12 12" />
            </svg>
          </button>
        </div>

        <div className="dialog-content weigh-dialog__body">
          <div className="weigh-dialog__scale">
            <ScaleDisplay reading={reading} />
            <ScaleControls
              incrementGrams={incrementGrams}
              onIncrementChange={setIncrementGrams}
              onIncrease={handleIncrease}
              onDecrease={handleDecrease}
              onManualSet={handleManualSet}
              onZero={handleZero}
              onSetTare={handleSetTare}
              onReset={handleReset}
              autoRunning={autoRunning}
              onAutoToggle={handleAutoToggle}
            />
          </div>

          <div className="weigh-total">
            <div className="weigh-total__row">
              <span className="weigh-total__label">Rate</span>
              <span className="weigh-total__value">
                {formatCurrency(product.price)} / {product.unit}
              </span>
            </div>
            <div className="weigh-total__row">
              <span className="weigh-total__label">Net weight</span>
              <span className="weigh-total__value">
                {netWeightKg.toFixed(3)} kg
              </span>
            </div>
            <div className="weigh-total__row weigh-total__row--grand">
              <span className="weigh-total__label">Line amount</span>
              <span className="weigh-total__value">
                {formatCurrency(lineTotal)}
              </span>
            </div>
            <div className="weigh-total__row">
              <span className="weigh-total__label">Sellable stock</span>
              <span className="weigh-total__value">
                {remainingSellable.toFixed(3)} {product.unit}
                {alreadyInCartQty > 0 ? ` (${alreadyInCartQty.toFixed(3)} in cart)` : ''}
              </span>
            </div>
            {expiredStock > 0 && (
              <div className="weigh-total__row">
                <span className="weigh-total__label">Expired excluded</span>
                <span className="weigh-total__value weigh-total__value--warn">
                  {expiredStock.toFixed(3)} {product.unit}
                </span>
              </div>
            )}
            <p className="weigh-total__formula">
              ({Math.round(netWeightKg * 1000)} g ÷ 1000) ×{' '}
              {formatCurrency(effectiveUnitPrice)} = {formatCurrency(lineTotal)}
            </p>
            {stockBlocked ? (
              <span className="weigh-error" role="alert">
                {remainingSellable <= 0
                  ? expiredStock > 0
                    ? `No sellable stock (${expiredStock.toFixed(3)} ${product.unit} expired)`
                    : 'No non-expired sellable stock available'
                  : `Requested ${netWeightKg.toFixed(3)} ${product.unit} exceeds remaining ${remainingSellable.toFixed(3)} ${product.unit}`}
              </span>
            ) : (
              netWeightKg > 0 && (
                <span className="weigh-total__ready" role="status">
                  Weight ready · simulated
                </span>
              )
            )}
          </div>

          <div
            className={`simulated-scale__status ${
              statusMessage ? 'simulated-scale__status--visible' : ''
            }`}
            role="status"
            aria-live="polite"
          >
            {statusMessage ?? ''}
          </div>
        </div>

        <div className="dialog-footer">
          <Button type="button" variant="ghost" size="md" onClick={onClose}>
            Cancel
          </Button>
          <Button
            type="button"
            variant={netWeightKg > 0 && !stockBlocked ? 'success' : 'primary'}
            size="md"
            disabled={netWeightKg <= 0 || stockBlocked}
            onClick={handleAdd}
          >
            Add to bill · {formatCurrency(lineTotal)}
          </Button>
        </div>
      </div>
    </div>
  )
}

WeighInterface.displayName = 'WeighInterface'
export default WeighInterface
