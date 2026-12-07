/* ==========================================================================
   Growth Enzyme WeighPOS — Scale Simulation Controls
   Manual +/-, manual entry, zero, tare, reset, auto-simulation.
   ========================================================================== */

import { useState } from 'react'
import { Button, Input, Select } from '../../../design-system/components'
import {
  INCREMENT_OPTIONS,
  formatWeight,
  gramsToKg,
} from '../calculations'
import type { IncrementGrams } from '../types'

export interface ScaleControlsProps {
  incrementGrams: IncrementGrams
  onIncrementChange: (grams: IncrementGrams) => void
  onIncrease: () => void
  onDecrease: () => void
  onManualSet: (kg: number) => void
  onZero: () => void
  onSetTare: () => void
  onReset: () => void
  autoRunning: boolean
  onAutoToggle: () => void
  disabled?: boolean
}

const ScaleControls = ({
  incrementGrams,
  onIncrementChange,
  onIncrease,
  onDecrease,
  onManualSet,
  onZero,
  onSetTare,
  onReset,
  autoRunning,
  onAutoToggle,
  disabled = false,
}: ScaleControlsProps) => {
  const [manualValue, setManualValue] = useState('')

  const handleManualSubmit = () => {
    const parsed = Number(manualValue)
    if (!Number.isFinite(parsed)) return
    onManualSet(parsed)
    setManualValue('')
  }

  return (
    <div className="scale-controls">
      <div className="scale-controls__row">
        <label className="scale-controls__field">
          <span className="scale-controls__label">Increment</span>
          <Select
            aria-label="Weight increment"
            value={String(incrementGrams)}
            disabled={disabled}
            onChange={(e: React.ChangeEvent<HTMLSelectElement>) => {
              const value = Number(e.target.value) as IncrementGrams
              if (INCREMENT_OPTIONS.includes(value)) {
                onIncrementChange(value)
              }
            }}
          >
            {INCREMENT_OPTIONS.map((g) => (
              <option key={g} value={String(g)}>
                {g} g
              </option>
            ))}
          </Select>
        </label>
        <div className="scale-controls__step-hint" aria-hidden="true">
          ± {formatWeight(gramsToKg(incrementGrams))}
        </div>
      </div>

      <div className="scale-controls__row scale-controls__row--actions">
        <Button
          type="button"
          variant="secondary"
          size="md"
          disabled={disabled || autoRunning}
          onClick={onIncrease}
          aria-label="Increase simulated weight"
        >
          + Increase
        </Button>
        <Button
          type="button"
          variant="secondary"
          size="md"
          disabled={disabled || autoRunning}
          onClick={onDecrease}
          aria-label="Decrease simulated weight"
        >
          − Decrease
        </Button>
      </div>

      <div className="scale-controls__row scale-controls__row--manual">
        <label className="scale-controls__field scale-controls__field--grow">
          <span className="scale-controls__label">Manual weight (kg)</span>
          <Input
            type="number"
            min="0"
            step="0.001"
            inputMode="decimal"
            placeholder="e.g. 1.250"
            aria-label="Manual gross weight in kilograms"
            value={manualValue}
            disabled={disabled || autoRunning}
            onChange={(e: React.ChangeEvent<HTMLInputElement>) =>
              setManualValue(e.target.value)
            }
            onKeyDown={(e: React.KeyboardEvent<HTMLInputElement>) => {
              if (e.key === 'Enter') {
                e.preventDefault()
                handleManualSubmit()
              }
            }}
          />
        </label>
        <Button
          type="button"
          variant="ghost"
          size="md"
          disabled={disabled || autoRunning || manualValue.trim() === ''}
          onClick={handleManualSubmit}
        >
          Apply
        </Button>
      </div>

      <div className="scale-controls__row scale-controls__row--utility">
        <Button
          type="button"
          variant="ghost"
          size="sm"
          disabled={disabled || autoRunning}
          onClick={onZero}
        >
          Zero scale
        </Button>
        <Button
          type="button"
          variant="ghost"
          size="sm"
          disabled={disabled || autoRunning}
          onClick={onSetTare}
        >
          Set tare
        </Button>
        <Button
          type="button"
          variant="ghost"
          size="sm"
          disabled={disabled}
          onClick={onReset}
        >
          Reset simulation
        </Button>
      </div>

      <div className="scale-controls__auto">
        <div className="scale-controls__auto-info">
          <span className="scale-controls__label">Auto simulation</span>
          <span
            className={`scale-controls__auto-state ${
              autoRunning ? 'scale-controls__auto-state--on' : ''
            }`}
            role="status"
          >
            {autoRunning ? 'Running' : 'Stopped'}
          </span>
        </div>
        <Button
          type="button"
          variant={autoRunning ? 'danger' : 'success'}
          size="sm"
          disabled={disabled}
          onClick={onAutoToggle}
          aria-pressed={autoRunning}
        >
          {autoRunning ? 'Stop auto' : 'Start auto'}
        </Button>
      </div>
    </div>
  )
}

ScaleControls.displayName = 'ScaleControls'
export default ScaleControls
