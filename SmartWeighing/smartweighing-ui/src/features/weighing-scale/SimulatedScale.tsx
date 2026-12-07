/* ==========================================================================
   Growth Enzyme WeighPOS — Simulated Weighing Scale
   Software-only weight simulation for POS billing. No hardware.
   ========================================================================== */

import { useCallback, useEffect, useRef, useState } from 'react'
import ScaleDisplay from './components/ScaleDisplay'
import ScaleControls from './components/ScaleControls'
import WeighProductPanel from './components/WeighProductPanel'
import {
  INITIAL_GROSS_KG,
  INITIAL_TARE_KG,
  computeNetWeight,
  decreaseWeight,
  increaseWeight,
  nextAutoGross,
  normalizeReading,
  resetSimulation,
  setManualGross,
  setTareFromGross,
  zeroScale,
} from './calculations'
import type { IncrementGrams, ScaleReading, SimulatedScaleProps } from './types'
import './weighing-scale.css'

const AUTO_INTERVAL_MS = 750
const DEFAULT_INCREMENT: IncrementGrams = 100

const createInitialReading = (): ScaleReading =>
  normalizeReading(INITIAL_GROSS_KG, INITIAL_TARE_KG)

const SimulatedScale = ({
  products,
  onAddToBill,
}: SimulatedScaleProps) => {
  const [reading, setReading] = useState<ScaleReading>(createInitialReading)
  const [incrementGrams, setIncrementGrams] =
    useState<IncrementGrams>(DEFAULT_INCREMENT)
  const [autoRunning, setAutoRunning] = useState(false)
  const [selectedProductId, setSelectedProductId] = useState('')
  const [statusMessage, setStatusMessage] = useState<string | null>(null)
  const statusTimerRef = useRef<ReturnType<typeof setTimeout> | null>(null)

  const netWeightKg = reading.netWeightKg

  const flashStatus = useCallback((message: string) => {
    setStatusMessage(message)
    if (statusTimerRef.current) {
      clearTimeout(statusTimerRef.current)
    }
    statusTimerRef.current = setTimeout(() => {
      setStatusMessage(null)
      statusTimerRef.current = null
    }, 2400)
  }, [])

  useEffect(() => {
    return () => {
      if (statusTimerRef.current) {
        clearTimeout(statusTimerRef.current)
      }
    }
  }, [])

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

  const handleAddToBill = useCallback(() => {
    const product = products.find((p) => p.id === selectedProductId)
    if (!product) return
    const net = computeNetWeight(reading.grossWeightKg, reading.tareKg)
    if (net <= 0) return
    onAddToBill(product, net)
    flashStatus(
      `Added ${product.name} · ${net.toFixed(3)} kg to bill (simulated)`
    )
  }, [
    products,
    selectedProductId,
    reading.grossWeightKg,
    reading.tareKg,
    onAddToBill,
    flashStatus,
  ])

  return (
    <section
      className="simulated-scale"
      aria-label="Simulated weighing scale"
    >
      <div className="simulated-scale__header">
        <div className="simulated-scale__heading">
          <h2 className="simulated-scale__title">Weighing scale</h2>
          <p className="simulated-scale__subtitle">
            Software simulation · no hardware attached
          </p>
        </div>
      </div>

      <div className="simulated-scale__body">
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

        <WeighProductPanel
          products={products}
          selectedProductId={selectedProductId}
          onProductChange={setSelectedProductId}
          netWeightKg={netWeightKg}
          onAddToBill={handleAddToBill}
        />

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
    </section>
  )
}

SimulatedScale.displayName = 'SimulatedScale'
export default SimulatedScale
