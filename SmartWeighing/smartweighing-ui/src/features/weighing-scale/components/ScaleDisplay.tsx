/* ==========================================================================
   Growth Enzyme WeighPOS — Scale Weight Display
   Simulated reading panel. Never presents as connected hardware.
   ========================================================================== */

import { formatWeight } from '../calculations'
import type { ScaleReading } from '../types'

export interface ScaleDisplayProps {
  reading: ScaleReading
}

const ScaleDisplay = ({ reading }: ScaleDisplayProps) => {
  return (
    <div className="scale-display">
      <div className="scale-display__status">
        <span className="scale-display__sim-badge">Simulated weight</span>
      </div>

      <div className="scale-display__net">
        <span className="scale-display__net-label">Net weight</span>
        <span
          className="scale-display__net-value"
          aria-live="polite"
          aria-atomic="true"
        >
          {formatWeight(reading.netWeightKg)}
        </span>
      </div>

      <div className="scale-display__grid">
        <div className="scale-display__cell">
          <span className="scale-display__cell-label">Gross weight</span>
          <span className="scale-display__cell-value">
            {formatWeight(reading.grossWeightKg)}
          </span>
        </div>
        <div className="scale-display__cell">
          <span className="scale-display__cell-label">Tare</span>
          <span className="scale-display__cell-value">
            {formatWeight(reading.tareKg)}
          </span>
        </div>
      </div>
    </div>
  )
}

ScaleDisplay.displayName = 'ScaleDisplay'
export default ScaleDisplay
