/* ==========================================================================
   Growth Enzyme WeighPOS — Simulated Weighing Scale Types
   Software-only weight simulation. No physical scale hardware.
   ========================================================================== */

import type { Product } from '../../shell/components/productTypes'

export type IncrementGrams = 10 | 50 | 100 | 500

export type ScaleStability = 'simulated-unverified'

export interface ScaleReading {
  grossWeightKg: number
  tareKg: number
  netWeightKg: number
  stability: ScaleStability
}

export interface WeighLineResult {
  product: Product
  netWeightKg: number
  pricePerUnit: number
  lineAmount: number
}

export interface SimulatedScaleProps {
  products: Product[]
  onAddToBill: (product: Product, netWeightKg: number) => void
}
