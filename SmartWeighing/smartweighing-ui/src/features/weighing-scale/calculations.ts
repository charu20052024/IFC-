/* ==========================================================================
   Growth Enzyme WeighPOS — Simulated Scale Calculations
   Pure helpers for weight math. Reusable and side-effect free.
   ========================================================================== */

import type { IncrementGrams, ScaleReading } from './types'

export const KG_DECIMALS = 3
export const MONEY_DECIMALS = 2

export const AUTO_SIM_MIN_KG = 0
export const AUTO_SIM_MAX_KG = 5

export const INITIAL_GROSS_KG = 1.3
export const INITIAL_TARE_KG = 0.05

export const INCREMENT_OPTIONS: readonly IncrementGrams[] = [
  10,
  50,
  100,
  500,
] as const

export const roundTo = (value: number, decimals: number): number => {
  if (!Number.isFinite(value)) return 0
  const factor = 10 ** decimals
  return Math.round((value + Number.EPSILON) * factor) / factor
}

export const roundKg = (value: number): number => roundTo(value, KG_DECIMALS)

export const roundMoney = (value: number): number =>
  roundTo(value, MONEY_DECIMALS)

export const clampNonNegative = (value: number): number => {
  if (!Number.isFinite(value) || value < 0) return 0
  return value
}

export const gramsToKg = (grams: number): number =>
  roundKg(clampNonNegative(grams) / 1000)

export const formatWeight = (kg: number): string =>
  `${roundKg(kg).toFixed(KG_DECIMALS)} kg`

/** Tare can never exceed gross weight. */
export const clampTare = (tare: number, grossWeightKg: number): number =>
  roundKg(Math.min(clampNonNegative(tare), clampNonNegative(grossWeightKg)))

/** Net Weight = Gross Weight − Tare, floored at zero. */
export const computeNetWeight = (
  grossWeightKg: number,
  tareKg: number
): number => {
  const net = clampNonNegative(grossWeightKg) - clampNonNegative(tareKg)
  return roundKg(Math.max(0, net))
}

/** Line Amount = Net Weight × Price per unit. */
export const computeLineAmount = (
  netWeightKg: number,
  pricePerUnit: number
): number =>
  roundMoney(Math.max(0, netWeightKg) * Math.max(0, pricePerUnit))

export const normalizeReading = (
  grossWeightKg: number,
  tareKg: number
): ScaleReading => {
  const gross = roundKg(clampNonNegative(grossWeightKg))
  const tare = clampTare(tareKg, gross)
  return {
    grossWeightKg: gross,
    tareKg: tare,
    netWeightKg: computeNetWeight(gross, tare),
    stability: 'simulated-unverified',
  }
}

export const increaseWeight = (
  grossWeightKg: number,
  incrementGrams: IncrementGrams
): number =>
  roundKg(clampNonNegative(grossWeightKg) + gramsToKg(incrementGrams))

/** Never decrease gross below tare (keeps net ≥ 0 without moving tare). */
export const decreaseWeight = (
  grossWeightKg: number,
  tareKg: number,
  incrementGrams: IncrementGrams
): number => {
  const floor = clampNonNegative(tareKg)
  const next = clampNonNegative(grossWeightKg) - gramsToKg(incrementGrams)
  return roundKg(Math.max(floor, next))
}

/** Zero scale: gross and net reset to 0 (tare cleared with them). */
export const zeroScale = (): ScaleReading => normalizeReading(0, 0)

/** Set tare: capture current gross as tare (standard tare operation). */
export const setTareFromGross = (grossWeightKg: number): ScaleReading => {
  const gross = roundKg(clampNonNegative(grossWeightKg))
  return normalizeReading(gross, gross)
}

/** Manual gross entry — rejects negatives by clamping to zero. */
export const setManualGross = (
  manualKg: number,
  currentTareKg: number
): ScaleReading => normalizeReading(manualKg, currentTareKg)

export const resetSimulation = (): ScaleReading =>
  normalizeReading(INITIAL_GROSS_KG, INITIAL_TARE_KG)

/** One step of optional auto-simulation (random walk, bounded). */
export const nextAutoGross = (
  grossWeightKg: number,
  tareKg: number,
  incrementGrams: IncrementGrams
): number => {
  const step = gramsToKg(incrementGrams)
  const direction = Math.random() < 0.5 ? -1 : 1
  const jitter = step * (1 + Math.floor(Math.random() * 3))
  const next = clampNonNegative(grossWeightKg) + direction * jitter
  const min = clampNonNegative(tareKg) >= 0 ? AUTO_SIM_MIN_KG : 0
  const max = Math.max(AUTO_SIM_MAX_KG, clampNonNegative(tareKg) + step)
  return roundKg(Math.min(max, Math.max(min, next)))
}
