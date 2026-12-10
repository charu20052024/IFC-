/* ==========================================================================
   Growth Enzyme WeighPOS — Shifts & Cash Reconciliation Dialog
   Open single active shift, record explicit cash-in/cash-out movements,
   reconcile expected vs counted cash, and review historical shifts.
   ========================================================================== */

import { useMemo, useRef, useState } from 'react'
import { Badge, Button, Input, Select } from '../../design-system/components'
import { formatCurrency } from '../formatCurrency'
import {
  type CashMovementType,
  computeShiftReconciliationPreview,
  createShiftRequestId,
  mapShiftError,
  type ShiftDto,
  type ShiftsService,
  validateCashMovementInput,
  validateCloseShiftInput,
  validateOpenShiftInput,
} from '../services/shiftsService'

export interface ShiftDialogProps {
  open: boolean
  activeShift: ShiftDto | null
  shifts: readonly ShiftDto[]
  service: ShiftsService
  hostUnavailable?: boolean
  initialTab?: 'active' | 'history'
  onClose: () => void
  onShiftUpdated: (active: ShiftDto | null, list: ShiftDto[]) => void
}

function formatTimestamp(iso: string | null): string {
  if (!iso) return '—'
  const parsed = new Date(iso)
  if (Number.isNaN(parsed.getTime())) return iso
  return parsed.toLocaleString(undefined, {
    month: 'short',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
  })
}

function formatDiscrepancy(diff: number | null): string {
  if (diff === null) return '—'
  if (diff === 0) return 'Exact (₹0.00)'
  return diff > 0 ? `+${formatCurrency(diff)} (Over)` : `−${formatCurrency(Math.abs(diff))} (Short)`
}

const ShiftDialog = ({
  open,
  activeShift,
  shifts,
  service,
  hostUnavailable = false,
  initialTab = 'active',
  onClose,
  onShiftUpdated,
}: ShiftDialogProps) => {
  const [tab, setTab] = useState<'active' | 'history'>(initialTab)
  const [error, setError] = useState<string | null>(null)
  const [submitting, setSubmitting] = useState(false)
  const submitLockRef = useRef(false)

  // Open shift state
  const [openingCashRaw, setOpeningCashRaw] = useState('0')
  const [openedBy, setOpenedBy] = useState('Counter 01')
  const [openingNote, setOpeningNote] = useState('')
  const [openKey, setOpenKey] = useState(() => createShiftRequestId('open'))

  // Cash movement state
  const [movType, setMovType] = useState<CashMovementType>('cash_in')
  const [movAmountRaw, setMovAmountRaw] = useState('')
  const [movReason, setMovReason] = useState('')
  const [movKey, setMovKey] = useState(() => createShiftRequestId('cmov'))

  // Close & reconcile state
  const [countedCashRaw, setCountedCashRaw] = useState('')
  const [closingNote, setClosingNote] = useState('')
  const [closeKey, setCloseKey] = useState(() => createShiftRequestId('close'))

  // History selected detail
  const [selectedHistoryId, setSelectedHistoryId] = useState<string | null>(null)

  const countedNumeric = countedCashRaw.trim() === '' ? NaN : Number(countedCashRaw)
  const reconciliationPreview = useMemo(() => {
    if (!activeShift || !Number.isFinite(countedNumeric) || countedNumeric < 0) return null
    return computeShiftReconciliationPreview(activeShift.expectedCash, countedNumeric)
  }, [activeShift, countedNumeric])

  if (!open) return null

  const refreshFromServer = async () => {
    const [active, list] = await Promise.all([
      service.getActiveShift(),
      service.listShifts(50),
    ])
    onShiftUpdated(active, list)
  }

  const handleOpenShift = async (e: React.FormEvent) => {
    e.preventDefault()
    if (hostUnavailable || submitLockRef.current) return
    const val = Number(openingCashRaw)
    const validationErr = validateOpenShiftInput(val)
    if (validationErr) {
      setError(validationErr)
      return
    }

    submitLockRef.current = true
    setSubmitting(true)
    setError(null)
    try {
      await service.openShift({
        idempotencyKey: openKey,
        openingCash: val,
        openedBy: openedBy.trim() || 'Counter 01',
        openingNote: openingNote.trim(),
      })
      setOpeningCashRaw('0')
      setOpeningNote('')
      setOpenKey(createShiftRequestId('open'))
      await refreshFromServer()
    } catch (err) {
      const mapped = mapShiftError(err)
      setError(mapped.message)
      if (mapped.kind === 'already-open') {
        void refreshFromServer()
      }
    } finally {
      submitLockRef.current = false
      setSubmitting(false)
    }
  }

  const handleRecordMovement = async (e: React.FormEvent) => {
    e.preventDefault()
    if (!activeShift || hostUnavailable || submitLockRef.current) return
    const val = Number(movAmountRaw)
    const validationErr = validateCashMovementInput(val, movReason)
    if (validationErr) {
      setError(validationErr)
      return
    }

    submitLockRef.current = true
    setSubmitting(true)
    setError(null)
    try {
      await service.recordCashMovement({
        idempotencyKey: movKey,
        shiftId: activeShift.id,
        movementType: movType,
        amount: val,
        reason: movReason.trim(),
      })
      setMovAmountRaw('')
      setMovReason('')
      setMovKey(createShiftRequestId('cmov'))
      await refreshFromServer()
    } catch (err) {
      setError(mapShiftError(err).message)
    } finally {
      submitLockRef.current = false
      setSubmitting(false)
    }
  }

  const handleCloseShift = async (e: React.FormEvent) => {
    e.preventDefault()
    if (!activeShift || hostUnavailable || submitLockRef.current) return
    const val = Number(countedCashRaw)
    const validationErr = validateCloseShiftInput(val)
    if (validationErr) {
      setError(validationErr)
      return
    }

    submitLockRef.current = true
    setSubmitting(true)
    setError(null)
    try {
      const result = await service.closeShift({
        idempotencyKey: closeKey,
        shiftId: activeShift.id,
        expectedVersion: activeShift.version,
        countedCash: val,
        closingNote: closingNote.trim(),
      })
      setCountedCashRaw('')
      setClosingNote('')
      setCloseKey(createShiftRequestId('close'))
      await refreshFromServer()
      setSelectedHistoryId(result.shift.id)
      setTab('history')
    } catch (err) {
      const mapped = mapShiftError(err)
      setError(mapped.message)
      if (mapped.kind === 'conflict-version' || mapped.kind === 'already-closed') {
        void refreshFromServer()
      }
    } finally {
      submitLockRef.current = false
      setSubmitting(false)
    }
  }

  const selectedHistoryShift =
    shifts.find((s) => s.id === selectedHistoryId) ??
    shifts.find((s) => s.status === 'closed') ??
    null

  return (
    <div className="overlay" onClick={onClose} role="presentation">
      <div
        className="dialog shift-dialog"
        role="dialog"
        aria-modal="true"
        aria-labelledby="shift-dialog-title"
        onClick={(e) => e.stopPropagation()}
      >
        <div className="dialog-header">
          <div>
            <h2 className="dialog-title" id="shift-dialog-title">
              Shifts &amp; cash reconciliation
            </h2>
            <p className="dialog-description">
              Manage register shift cash float, cash-in/out movements, expected vs counted closing
              reconciliation, and closed shift history in SQLite.
            </p>
          </div>
          <button
            type="button"
            className="dialog-close"
            aria-label="Close shifts dialog"
            onClick={onClose}
          >
            ×
          </button>
        </div>

        <div className="shift-dialog__tabs" role="tablist">
          <button
            type="button"
            role="tab"
            aria-selected={tab === 'active'}
            className={`shift-dialog__tab ${tab === 'active' ? 'shift-dialog__tab--active' : ''}`}
            onClick={() => setTab('active')}
          >
            {activeShift ? `Active shift (${activeShift.shiftNumber})` : 'Open shift'}
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={tab === 'history'}
            className={`shift-dialog__tab ${tab === 'history' ? 'shift-dialog__tab--active' : ''}`}
            onClick={() => setTab('history')}
          >
            Shift history ({shifts.length})
          </button>
        </div>

        <div className="dialog-content shift-dialog__body">
          {hostUnavailable && (
            <div className="shift-alert shift-alert--error" role="alert">
              Desktop SQLite connection is required to open, modify, or close cash register shifts.
            </div>
          )}

          {error && (
            <div className="shift-alert shift-alert--error" role="alert">
              {error}
            </div>
          )}

          {tab === 'active' ? (
            !activeShift ? (
              <form className="shift-section" onSubmit={(e) => void handleOpenShift(e)}>
                <h3 className="shift-section__title">Open a register shift</h3>
                <p className="shift-section__hint">
                  Enter the counted opening drawer float. Only one shift can be open at a time in
                  single-terminal mode.
                </p>
                <div className="shift-form-grid">
                  <Input
                    label="Opening cash (₹)"
                    type="number"
                    min="0"
                    step="0.01"
                    value={openingCashRaw}
                    disabled={hostUnavailable || submitting}
                    onChange={(e) => {
                      setOpeningCashRaw(e.target.value)
                      if (error) {
                        setOpenKey(createShiftRequestId('open'))
                        setError(null)
                      }
                    }}
                  />
                  <Input
                    label="Operator / counter"
                    value={openedBy}
                    disabled={hostUnavailable || submitting}
                    onChange={(e) => setOpenedBy(e.target.value)}
                  />
                </div>
                <Input
                  label="Opening note (optional)"
                  placeholder="Morning till float count…"
                  value={openingNote}
                  disabled={hostUnavailable || submitting}
                  onChange={(e) => setOpeningNote(e.target.value)}
                />
                <div className="shift-form-actions">
                  <Button
                    type="submit"
                    variant="primary"
                    disabled={hostUnavailable || submitting}
                  >
                    {submitting ? 'Opening shift…' : 'Open shift'}
                  </Button>
                </div>
              </form>
            ) : (
              <>
                <section className="shift-section">
                  <div className="shift-section__head">
                    <div>
                      <div className="shift-section__title-row">
                        <h3 className="shift-section__title">
                          {activeShift.shiftNumber} — {activeShift.openedBy}
                        </h3>
                        <Badge variant="secondary">Open · v{activeShift.version}</Badge>
                      </div>
                      <p className="shift-section__hint">
                        Opened {formatTimestamp(activeShift.openedAt)} · Date{' '}
                        {activeShift.businessDate}
                      </p>
                    </div>
                  </div>

                  <div className="shift-kpi-grid">
                    <div className="shift-kpi">
                      <span className="shift-kpi__label">Opening cash</span>
                      <span className="shift-kpi__val">
                        {formatCurrency(activeShift.openingCash)}
                      </span>
                    </div>
                    <div className="shift-kpi">
                      <span className="shift-kpi__label">+ Cash sales</span>
                      <span className="shift-kpi__val">
                        {formatCurrency(activeShift.cashSales)}
                      </span>
                    </div>
                    <div className="shift-kpi">
                      <span className="shift-kpi__label">+ Cash in</span>
                      <span className="shift-kpi__val">
                        {formatCurrency(activeShift.cashIn)}
                      </span>
                    </div>
                    <div className="shift-kpi">
                      <span className="shift-kpi__label">− Cash refunds</span>
                      <span className="shift-kpi__val">
                        {formatCurrency(activeShift.cashRefunds)}
                      </span>
                    </div>
                    <div className="shift-kpi">
                      <span className="shift-kpi__label">− Cash out</span>
                      <span className="shift-kpi__val">
                        {formatCurrency(activeShift.cashOut)}
                      </span>
                    </div>
                    <div className="shift-kpi shift-kpi--highlight">
                      <span className="shift-kpi__label">Expected cash</span>
                      <span className="shift-kpi__val">
                        {formatCurrency(activeShift.expectedCash)}
                      </span>
                    </div>
                  </div>

                  <p className="shift-section__hint">
                    Non-cash tender (excluded from cash drawer): UPI sales{' '}
                    {formatCurrency(activeShift.upiSales)} · Card sales{' '}
                    {formatCurrency(activeShift.cardSales)}
                    {activeShift.upiRefunds > 0 || activeShift.cardRefunds > 0
                      ? ` · Non-cash refunds ${formatCurrency(activeShift.upiRefunds + activeShift.cardRefunds)}`
                      : ''}
                  </p>
                </section>

                <form className="shift-section" onSubmit={(e) => void handleRecordMovement(e)}>
                  <h3 className="shift-section__title">Cash in / cash out</h3>
                  <div className="shift-form-grid shift-form-grid--3">
                    <Select
                      label="Movement type"
                      value={movType}
                      disabled={hostUnavailable || submitting}
                      onChange={(e) => {
                        setMovType(e.target.value as CashMovementType)
                        if (error) {
                          setMovKey(createShiftRequestId('cmov'))
                          setError(null)
                        }
                      }}
                    >
                      <option value="cash_in">Cash in (+)</option>
                      <option value="cash_out">Cash out (−)</option>
                    </Select>
                    <Input
                      label="Amount (₹)"
                      type="number"
                      min="0.01"
                      step="0.01"
                      placeholder="0.00"
                      value={movAmountRaw}
                      disabled={hostUnavailable || submitting}
                      onChange={(e) => {
                        setMovAmountRaw(e.target.value)
                        if (error) {
                          setMovKey(createShiftRequestId('cmov'))
                          setError(null)
                        }
                      }}
                    />
                    <Input
                      label="Reason"
                      placeholder="Float top-up / petty cash…"
                      value={movReason}
                      disabled={hostUnavailable || submitting}
                      onChange={(e) => setMovReason(e.target.value)}
                    />
                  </div>
                  <div className="shift-form-actions">
                    <Button
                      type="submit"
                      variant="secondary"
                      size="sm"
                      disabled={hostUnavailable || submitting}
                    >
                      Record movement
                    </Button>
                  </div>

                  {activeShift.cashMovements.length > 0 && (
                    <div className="shift-movements-list">
                      {activeShift.cashMovements.map((m) => (
                        <div key={m.id} className="shift-movement-row">
                          <span>
                            <strong>{m.movementType === 'cash_in' ? 'Cash in' : 'Cash out'}</strong> ·{' '}
                            {m.reason} ({formatTimestamp(m.createdAt)})
                          </span>
                          <span className="shift-kpi__val">
                            {m.movementType === 'cash_in' ? '+' : '−'}
                            {formatCurrency(m.amount)}
                          </span>
                        </div>
                      ))}
                    </div>
                  )}
                </form>

                <form className="shift-section" onSubmit={(e) => void handleCloseShift(e)}>
                  <h3 className="shift-section__title">Close &amp; reconcile shift</h3>
                  <div className="shift-form-grid">
                    <Input
                      label="Actual counted cash (₹)"
                      type="number"
                      min="0"
                      step="0.01"
                      placeholder={activeShift.expectedCash.toFixed(2)}
                      value={countedCashRaw}
                      disabled={hostUnavailable || submitting}
                      onChange={(e) => {
                        setCountedCashRaw(e.target.value)
                        if (error) {
                          setCloseKey(createShiftRequestId('close'))
                          setError(null)
                        }
                      }}
                    />
                    <div className="shift-reconcile-preview">
                      <span className="shift-kpi__label">Discrepancy (Counted − Expected)</span>
                      <span
                        className={`shift-reconcile-val ${
                          reconciliationPreview && reconciliationPreview.outcome !== 'exact'
                            ? 'shift-reconcile-val--warn'
                            : ''
                        }`}
                      >
                        {reconciliationPreview
                          ? formatDiscrepancy(reconciliationPreview.discrepancy)
                          : 'Enter counted cash'}
                      </span>
                    </div>
                  </div>
                  <Input
                    label="Closing / variance note (optional)"
                    placeholder="Reason for short/over count if any…"
                    value={closingNote}
                    disabled={hostUnavailable || submitting}
                    onChange={(e) => setClosingNote(e.target.value)}
                  />
                  <div className="shift-form-actions">
                    <Button
                      type="submit"
                      variant="primary"
                      disabled={hostUnavailable || submitting || !reconciliationPreview}
                    >
                      {submitting ? 'Closing shift…' : 'Close & reconcile shift'}
                    </Button>
                  </div>
                </form>
              </>
            )
          ) : (
            <div className="shift-history">
              {shifts.length === 0 ? (
                <div className="held-dialog__empty">No shifts recorded yet in SQLite.</div>
              ) : (
                <>
                  <div className="shift-table-wrap">
                    <table className="shift-table">
                      <thead>
                        <tr>
                          <th>Shift</th>
                          <th>Status</th>
                          <th className="shift-num">Opening</th>
                          <th className="shift-num">Cash sales</th>
                          <th className="shift-num">Cash refunds</th>
                          <th className="shift-num">Expected</th>
                          <th className="shift-num">Counted</th>
                          <th className="shift-num">Discrepancy</th>
                        </tr>
                      </thead>
                      <tbody>
                        {shifts.map((s) => (
                          <tr
                            key={s.id}
                            className={`shift-history-row ${
                              selectedHistoryShift?.id === s.id ? 'shift-history-row--selected' : ''
                            }`}
                            onClick={() => setSelectedHistoryId(s.id)}
                          >
                            <td>
                              <div className="shift-line-name">{s.shiftNumber}</div>
                              <div className="shift-line-sub">{s.businessDate}</div>
                            </td>
                            <td>
                              <Badge variant={s.status === 'open' ? 'secondary' : 'neutral'}>
                                {s.status}
                              </Badge>
                            </td>
                            <td className="shift-num">{formatCurrency(s.openingCash)}</td>
                            <td className="shift-num">{formatCurrency(s.cashSales)}</td>
                            <td className="shift-num">{formatCurrency(s.cashRefunds)}</td>
                            <td className="shift-num">{formatCurrency(s.expectedCash)}</td>
                            <td className="shift-num">
                              {s.countedCash !== null ? formatCurrency(s.countedCash) : '—'}
                            </td>
                            <td className="shift-num">{formatDiscrepancy(s.discrepancy)}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>

                  {selectedHistoryShift && (
                    <section className="shift-section">
                      <h3 className="shift-section__title">
                        Reconciliation details — {selectedHistoryShift.shiftNumber}
                      </h3>
                      <p className="shift-section__hint">
                        Opened {formatTimestamp(selectedHistoryShift.openedAt)} · Closed{' '}
                        {formatTimestamp(selectedHistoryShift.closedAt)} · Operator{' '}
                        {selectedHistoryShift.openedBy}
                        {selectedHistoryShift.closingNote
                          ? ` · Note: ${selectedHistoryShift.closingNote}`
                          : ''}
                      </p>
                      <p className="shift-section__hint">
                        Cash in +{formatCurrency(selectedHistoryShift.cashIn)} · Cash out −
                        {formatCurrency(selectedHistoryShift.cashOut)} · UPI sales{' '}
                        {formatCurrency(selectedHistoryShift.upiSales)} · Card sales{' '}
                        {formatCurrency(selectedHistoryShift.cardSales)}
                      </p>
                    </section>
                  )}
                </>
              )}
            </div>
          )}
        </div>
      </div>
    </div>
  )
}

export default ShiftDialog
