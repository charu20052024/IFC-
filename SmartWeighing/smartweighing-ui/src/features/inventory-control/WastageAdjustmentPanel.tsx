/* ==========================================================================
   Growth Enzyme WeighPOS — Wastage & Stock Adjustments Panel
   Records append-only 'wastage' and 'adjustment' stock_movements via the
   trusted desktop SQLite bridge or loopback API (no localStorage stock).
   ========================================================================== */

import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Badge, Button, Input, Select } from '../../design-system/components'
import { formatCurrency } from '../../shell/formatCurrency'
import type { MappedOpeningBridgeError, OpeningStorageMode } from './services/openingStockService'
import {
  createAdjustmentRequestId,
  createDesktopStockAdjustmentService,
  type AdjustmentMovementType,
  type StockAdjustmentDraftInput,
  type StockAdjustmentPostResult,
  type StockAdjustmentService,
  type StockBalanceLotDto,
  validateStockAdjustmentInput,
} from './services/stockAdjustmentService'
import type { OpeningStockMovementDto, OpeningStockProductInfo } from './types/openingStock'
import './openingStock.css'

export interface WastageAdjustmentPanelProps {
  products: readonly OpeningStockProductInfo[]
  service?: StockAdjustmentService
  desktopMode?: boolean
  apiError?: string | null
  onReconnectDesktop?: () => void
  onStockUpdated?: (
    productId: string,
    updatedCurrentStock: number,
    updatedSellableStock?: number,
    updatedExpiredStock?: number
  ) => void
}

type AdjustmentEntryMode = 'count' | 'decrease' | 'increase'

const lotKey = (batchNumber: string, expiryDate: string): string =>
  `${batchNumber}\u0000${expiryDate}`

const formatQty = (value: number, unit: string): string => {
  const rounded = Math.round(value * 1000) / 1000
  return `${rounded} ${unit}`
}

const formatTimestamp = (iso: string): string => {
  const d = new Date(iso)
  if (Number.isNaN(d.getTime())) return iso
  return d.toLocaleString(undefined, {
    year: 'numeric',
    month: 'short',
    day: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
  })
}

const DEFAULT_REASON: Record<AdjustmentMovementType, string> = {
  wastage: 'Expired / spoiled stock write-off',
  adjustment: 'Physical stock count variance',
}

const WastageAdjustmentPanel = ({
  products,
  service: externalService,
  desktopMode: desktopModeOverride,
  apiError,
  onReconnectDesktop,
  onStockUpdated,
}: WastageAdjustmentPanelProps) => {
  const service = useMemo(
    () => externalService ?? createDesktopStockAdjustmentService(),
    [externalService]
  )
  const isDesktopHost = desktopModeOverride ?? service.isDesktopAvailable
  const effectiveMode: OpeningStorageMode =
    desktopModeOverride === false
      ? 'desktop-unavailable'
      : desktopModeOverride === true && service.mode === 'desktop-unavailable'
        ? 'desktop-webview'
        : service.mode

  const sortedProducts = useMemo(
    () => [...products].sort((a, b) => a.nameEn.localeCompare(b.nameEn)),
    [products]
  )

  const [movementType, setMovementType] = useState<AdjustmentMovementType>('wastage')
  const [adjMode, setAdjMode] = useState<AdjustmentEntryMode>('count')
  const [productId, setProductId] = useState<string>(() => sortedProducts[0]?.id ?? '')
  const selectedProduct = useMemo(
    () => sortedProducts.find((p) => p.id === productId),
    [sortedProducts, productId]
  )

  const [lots, setLots] = useState<StockBalanceLotDto[]>([])
  const [loadingLots, setLoadingLots] = useState(false)
  const [selectedLotKey, setSelectedLotKey] = useState<string>('__new__')

  const [quantityRaw, setQuantityRaw] = useState('')
  const [unitCostRaw, setUnitCostRaw] = useState(() =>
    sortedProducts[0] ? String(sortedProducts[0].purchaseCost) : '0'
  )
  const [batchNumber, setBatchNumber] = useState('')
  const [expiryDate, setExpiryDate] = useState('')
  const [reason, setReason] = useState(DEFAULT_REASON.wastage)
  const [sourceDocumentId, setSourceDocumentId] = useState('')
  const [requestId, setRequestId] = useState(() => createAdjustmentRequestId('wastage'))

  const [fieldErrors, setFieldErrors] = useState<Record<string, string>>({})
  const [bridgeError, setBridgeError] = useState<MappedOpeningBridgeError | null>(null)
  const [submitting, setSubmitting] = useState(false)
  const submittingRef = useRef(false)

  const [lastResult, setLastResult] = useState<StockAdjustmentPostResult | null>(null)
  const [movements, setMovements] = useState<OpeningStockMovementDto[]>([])
  const [loadingMovements, setLoadingMovements] = useState(isDesktopHost)
  const [movementsError, setMovementsError] = useState<string | null>(null)

  const productLots = useMemo(
    () => lots.filter((l) => l.productId === productId),
    [lots, productId]
  )

  const selectedLot = useMemo(() => {
    if (selectedLotKey === '__new__') return undefined
    return productLots.find((l) => lotKey(l.batchNumber, l.expiryDate) === selectedLotKey)
  }, [productLots, selectedLotKey])

  const refreshLotsAndMovements = useCallback(
    async (targetPid: string) => {
      if (!isDesktopHost) {
        setLots([])
        setMovements([])
        setLoadingLots(false)
        setLoadingMovements(false)
        return
      }
      setLoadingLots(true)
      setLoadingMovements(true)
      try {
        const [balList, movList] = await Promise.all([
          targetPid ? service.listBalances(targetPid) : Promise.resolve([]),
          service.listAdjustmentMovements(),
        ])
        setLots(balList)
        setMovements(movList)
        setMovementsError(null)
        const expiredFirst = balList.find((l) => l.isExpired) ?? balList[0]
        if (expiredFirst) {
          setSelectedLotKey(lotKey(expiredFirst.batchNumber, expiredFirst.expiryDate))
          setBatchNumber(expiredFirst.batchNumber)
          setExpiryDate(expiredFirst.expiryDate)
        } else {
          setSelectedLotKey('__new__')
          setBatchNumber('')
          setExpiryDate('')
        }
      } catch (err) {
        setMovementsError(
          err instanceof Error ? err.message : 'Failed to load stock balances & movements'
        )
      } finally {
        setLoadingLots(false)
        setLoadingMovements(false)
      }
    },
    [isDesktopHost, service]
  )

  useEffect(() => {
    if (!isDesktopHost) return
    let active = true
    void (async () => {
      try {
        const [balList, movList] = await Promise.all([
          productId ? service.listBalances(productId) : Promise.resolve([]),
          service.listAdjustmentMovements(),
        ])
        if (!active) return
        setLots(balList)
        setMovements(movList)
        setMovementsError(null)
        const expiredFirst = balList.find((l) => l.isExpired) ?? balList[0]
        if (expiredFirst) {
          setSelectedLotKey(lotKey(expiredFirst.batchNumber, expiredFirst.expiryDate))
          setBatchNumber(expiredFirst.batchNumber)
          setExpiryDate(expiredFirst.expiryDate)
        } else {
          setSelectedLotKey('__new__')
          setBatchNumber('')
          setExpiryDate('')
        }
      } catch (err) {
        if (!active) return
        setMovementsError(
          err instanceof Error ? err.message : 'Failed to load stock balances & movements'
        )
      } finally {
        if (active) {
          setLoadingLots(false)
          setLoadingMovements(false)
        }
      }
    })()
    return () => {
      active = false
    }
  }, [isDesktopHost, productId, service])

  const handleMovementTypeChange = (nextType: AdjustmentMovementType) => {
    if (submitting) return
    setMovementType(nextType)
    setReason(DEFAULT_REASON[nextType])
    setQuantityRaw('')
    setFieldErrors({})
    setBridgeError(null)
    setRequestId(createAdjustmentRequestId(nextType))
    if (nextType === 'wastage' && selectedLotKey === '__new__' && productLots[0]) {
      const first = productLots.find((l) => l.isExpired) ?? productLots[0]
      setSelectedLotKey(lotKey(first.batchNumber, first.expiryDate))
      setBatchNumber(first.batchNumber)
      setExpiryDate(first.expiryDate)
    }
  }

  const handleProductChange = (nextId: string) => {
    setProductId(nextId)
    const next = sortedProducts.find((p) => p.id === nextId)
    setUnitCostRaw(next ? String(next.purchaseCost) : '0')
    setQuantityRaw('')
    setFieldErrors({})
    setBridgeError(null)
    setRequestId(createAdjustmentRequestId(movementType))
  }

  const handleLotChange = (key: string) => {
    setSelectedLotKey(key)
    setFieldErrors({})
    setBridgeError(null)
    if (key === '__new__') {
      setBatchNumber('')
      setExpiryDate('')
      return
    }
    const found = productLots.find((l) => lotKey(l.batchNumber, l.expiryDate) === key)
    if (found) {
      setBatchNumber(found.batchNumber)
      setExpiryDate(found.expiryDate)
      if (found.avgUnitCost > 0) setUnitCostRaw(String(found.avgUnitCost))
    }
  }

  const signedQuantity = useMemo(() => {
    if (quantityRaw.trim() === '') return Number.NaN
    const num = Number(quantityRaw)
    if (!Number.isFinite(num)) return Number.NaN
    if (movementType === 'wastage') {
      return num > 0 ? -num : num === 0 ? 0 : Number.NaN
    }
    if (adjMode === 'decrease') {
      return num > 0 ? -num : Number.NaN
    }
    if (adjMode === 'increase') {
      return num > 0 ? num : Number.NaN
    }
    // Count variance: actual physical count minus expected lot balance
    if (num < 0) return Number.NaN
    const expected = selectedLot?.quantity ?? 0
    return Math.round((num - expected + Number.EPSILON) * 1_000_000) / 1_000_000
  }, [quantityRaw, movementType, adjMode, selectedLot])

  const buildInput = (): StockAdjustmentDraftInput => ({
    requestId,
    movementType,
    productId,
    quantity: signedQuantity,
    unitCost: unitCostRaw.trim() === '' ? 0 : Number(unitCostRaw),
    reason,
    batchNumber: selectedProduct?.batchTracking ? batchNumber : '',
    expiryDate,
    sourceDocumentId,
  })

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault()
    if (!isDesktopHost || submittingRef.current) return

    const draft = buildInput()
    if (movementType === 'adjustment' && adjMode === 'count' && draft.quantity === 0) {
      setFieldErrors({ quantity: 'Actual count matches expected lot balance (zero variance).' })
      return
    }

    const check = validateStockAdjustmentInput(draft, selectedProduct, productLots)
    if (!check.valid || !selectedProduct) {
      setFieldErrors(check.fieldErrors)
      setBridgeError(null)
      return
    }

    submittingRef.current = true
    setSubmitting(true)
    setFieldErrors({})
    setBridgeError(null)

    try {
      const outcome = await service.postAdjustment(draft, selectedProduct)
      if (!outcome.ok) {
        setBridgeError(outcome.error)
        if (Object.keys(outcome.error.fieldErrors).length > 0) {
          setFieldErrors(outcome.error.fieldErrors)
        }
        return
      }

      setLastResult(outcome.result)
      onStockUpdated?.(
        outcome.result.movement.productId,
        outcome.result.productCurrentStock,
        outcome.result.productSellableStock,
        outcome.result.productExpiredStock
      )
      setQuantityRaw('')
      setSourceDocumentId('')
      setRequestId(createAdjustmentRequestId(movementType))
      void refreshLotsAndMovements(productId)
    } finally {
      submittingRef.current = false
      setSubmitting(false)
    }
  }

  const isAddingStock = Number.isFinite(signedQuantity) && signedQuantity > 0
  const canPickNewLot = movementType === 'adjustment' && adjMode === 'increase'

  return (
    <div className="opening-page">
      <header className="opening-page__header">
        <div className="opening-page__heading">
          <div className="opening-page__title-row">
            <h2 className="opening-page__title">Wastage &amp; stock adjustments</h2>
            <Badge variant={isDesktopHost ? 'secondary' : 'neutral'}>
              {effectiveMode === 'browser-http'
                ? 'Connected to desktop SQLite'
                : isDesktopHost
                  ? 'Desktop SQLite'
                  : 'Desktop required'}
            </Badge>
          </div>
          <p className="opening-page__subtitle">
            Write off expired or spoiled stock via wastage, or record count variances via
            append-only stock adjustment movements. Negative resulting balances are blocked.
          </p>
        </div>

        <div className="inventory-mode-toggle" role="tablist" aria-label="Movement type">
          <button
            type="button"
            role="tab"
            aria-selected={movementType === 'wastage'}
            className={`inventory-mode-toggle__btn${
              movementType === 'wastage' ? ' inventory-mode-toggle__btn--active' : ''
            }`}
            onClick={() => handleMovementTypeChange('wastage')}
          >
            Record wastage
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={movementType === 'adjustment'}
            className={`inventory-mode-toggle__btn${
              movementType === 'adjustment' ? ' inventory-mode-toggle__btn--active' : ''
            }`}
            onClick={() => handleMovementTypeChange('adjustment')}
          >
            Stock adjustment
          </button>
        </div>
      </header>

      {!isDesktopHost && (
        <div className="opening-page__banner opening-page__banner--advisory" role="status">
          <p className="opening-page__banner-title">Desktop host required for stock adjustments</p>
          <p className="opening-page__banner-detail">
            Wastage and stock adjustments write directly to the SQLite stock ledger and do not fall
            back to browser storage. Start SmartWeighing.Desktop on this machine to record
            adjustments.
          </p>
          {apiError && (
            <p className="opening-page__banner-detail" style={{ marginTop: 4 }}>
              {apiError}
            </p>
          )}
          {onReconnectDesktop && (
            <div className="opening-page__banner-actions">
              <Button
                type="button"
                variant="secondary"
                size="sm"
                onClick={onReconnectDesktop}
              >
                Reconnect desktop
              </Button>
            </div>
          )}
        </div>
      )}

      {bridgeError && (
        <div className="opening-page__banner opening-page__banner--error" role="alert">
          <p className="opening-page__banner-title">
            {bridgeError.kind === 'conflict' ? 'Request ID conflict' : 'Could not post movement'}
          </p>
          <p className="opening-page__banner-detail">{bridgeError.message}</p>
        </div>
      )}

      {lastResult && (
        <div className="opening-page__banner opening-page__banner--success" role="status">
          <p className="opening-page__banner-title">
            {lastResult.alreadyPosted
              ? 'Already committed (idempotent retry)'
              : `${lastResult.movement.movementType === 'wastage' ? 'Wastage' : 'Stock adjustment'} committed to SQLite ledger`}
          </p>
          <p className="opening-page__banner-detail">
            {lastResult.movement.productName} ({lastResult.movement.sku}):{' '}
            {lastResult.movement.quantity > 0 ? '+' : ''}
            {formatQty(lastResult.movement.quantity, lastResult.movement.unit)} · Sellable:{' '}
            {formatQty(lastResult.productSellableStock, lastResult.movement.unit)} · Expired:{' '}
            {formatQty(lastResult.productExpiredStock, lastResult.movement.unit)} · On-hand:{' '}
            {formatQty(lastResult.productCurrentStock, lastResult.movement.unit)}.
          </p>
        </div>
      )}

      <div className="opening-page__grid">
        <section className="opening-card" aria-label="Stock movement entry">
          <header className="opening-card__header">
            <h3 className="opening-card__title">
              {movementType === 'wastage' ? 'Wastage entry' : 'Stock adjustment entry'}
            </h3>
          </header>

          <form className="opening-form" onSubmit={(e) => void handleSubmit(e)}>
            <div className="opening-form__field">
              <Select
                label="Product"
                value={productId}
                disabled={!isDesktopHost || submitting}
                onChange={(e) => handleProductChange(e.target.value)}
              >
                {sortedProducts.length === 0 ? (
                  <option value="">No active products available</option>
                ) : (
                  sortedProducts.map((p) => (
                    <option key={p.id} value={p.id}>
                      {p.nameEn} ({p.sku}) — Sellable: {p.sellableStock ?? p.currentStock} {p.unit}
                      {(p.expiredStock ?? 0) > 0 ? ` · Expired: ${p.expiredStock} ${p.unit}` : ''}
                    </option>
                  ))
                )}
              </Select>
              {selectedProduct && (
                <p className="opening-form__hint">
                  Sellable: {selectedProduct.sellableStock ?? selectedProduct.currentStock}{' '}
                  {selectedProduct.unit} · Expired: {selectedProduct.expiredStock ?? 0}{' '}
                  {selectedProduct.unit} · Physical on-hand: {selectedProduct.currentStock}{' '}
                  {selectedProduct.unit}
                </p>
              )}
              {fieldErrors.productId && (
                <p className="opening-form__error" role="alert">
                  {fieldErrors.productId}
                </p>
              )}
            </div>

            {movementType === 'adjustment' && (
              <div className="opening-form__field">
                <Select
                  label="Adjustment mode"
                  value={adjMode}
                  disabled={!isDesktopHost || submitting}
                  onChange={(e) => {
                    const nextMode = e.target.value as AdjustmentEntryMode
                    setAdjMode(nextMode)
                    setQuantityRaw('')
                    setFieldErrors({})
                    if (nextMode !== 'increase' && selectedLotKey === '__new__' && productLots[0]) {
                      const first = productLots[0]
                      setSelectedLotKey(lotKey(first.batchNumber, first.expiryDate))
                      setBatchNumber(first.batchNumber)
                      setExpiryDate(first.expiryDate)
                    }
                  }}
                >
                  <option value="count">Physical count variance (Actual vs Expected)</option>
                  <option value="decrease">Decrease stock (−)</option>
                  <option value="increase">Increase stock (+)</option>
                </Select>
              </div>
            )}

            <div className="opening-form__field">
              <Select
                label={loadingLots ? 'Lot balance (loading…)' : 'Target stock lot'}
                value={selectedLotKey}
                disabled={!isDesktopHost || submitting || loadingLots}
                onChange={(e) => handleLotChange(e.target.value)}
              >
                {productLots.map((lot) => {
                  const key = lotKey(lot.batchNumber, lot.expiryDate)
                  const lotLabel = [
                    lot.batchNumber ? `Batch ${lot.batchNumber}` : 'Default lot',
                    lot.expiryDate ? `exp ${lot.expiryDate}` : 'no expiry',
                    lot.isExpired ? 'EXPIRED' : 'sellable',
                    `${lot.quantity} ${selectedProduct?.unit ?? ''}`,
                  ].join(' · ')
                  return (
                    <option key={key} value={key}>
                      {lotLabel}
                    </option>
                  )
                })}
                {canPickNewLot && <option value="__new__">+ New batch / lot</option>}
                {productLots.length === 0 && !canPickNewLot && (
                  <option value="__new__">No positive lots available</option>
                )}
              </Select>
            </div>

            {selectedLotKey === '__new__' && canPickNewLot && (
              <div className="opening-form__row">
                {selectedProduct?.batchTracking && (
                  <div className="opening-form__field">
                    <Input
                      label="Batch number"
                      value={batchNumber}
                      disabled={!isDesktopHost || submitting}
                      onChange={(e) => setBatchNumber(e.target.value)}
                      error={Boolean(fieldErrors.batchNumber)}
                    />
                    {fieldErrors.batchNumber && (
                      <p className="opening-form__error" role="alert">
                        {fieldErrors.batchNumber}
                      </p>
                    )}
                  </div>
                )}
                {selectedProduct?.expiryTracking && (
                  <div className="opening-form__field">
                    <Input
                      label="Expiry date"
                      type="date"
                      value={expiryDate}
                      disabled={!isDesktopHost || submitting}
                      onChange={(e) => setExpiryDate(e.target.value)}
                      error={Boolean(fieldErrors.expiryDate)}
                    />
                    {fieldErrors.expiryDate && (
                      <p className="opening-form__error" role="alert">
                        {fieldErrors.expiryDate}
                      </p>
                    )}
                  </div>
                )}
              </div>
            )}

            <div className="opening-form__row">
              <div className="opening-form__field">
                <Input
                  label={
                    movementType === 'wastage'
                      ? `Wastage qty (${selectedProduct?.unit ?? 'unit'})`
                      : adjMode === 'count'
                        ? `Actual counted qty (${selectedProduct?.unit ?? 'unit'})`
                        : adjMode === 'decrease'
                          ? `Decrease qty (${selectedProduct?.unit ?? 'unit'})`
                          : `Increase qty (${selectedProduct?.unit ?? 'unit'})`
                  }
                  type="number"
                  min={movementType === 'adjustment' && adjMode === 'count' ? '0' : '0.001'}
                  step="0.001"
                  value={quantityRaw}
                  disabled={!isDesktopHost || submitting}
                  onChange={(e) => setQuantityRaw(e.target.value)}
                  error={Boolean(fieldErrors.quantity)}
                />
                {movementType === 'adjustment' && adjMode === 'count' && (
                  <p className="opening-form__hint">
                    Expected lot balance: {selectedLot?.quantity ?? 0}{' '}
                    {selectedProduct?.unit ?? 'unit'}
                    {Number.isFinite(signedQuantity) && signedQuantity !== 0
                      ? ` · Variance: ${signedQuantity > 0 ? '+' : ''}${signedQuantity} ${selectedProduct?.unit ?? ''}`
                      : ''}
                  </p>
                )}
                {fieldErrors.quantity && (
                  <p className="opening-form__error" role="alert">
                    {fieldErrors.quantity}
                  </p>
                )}
              </div>

              {isAddingStock && (
                <div className="opening-form__field">
                  <Input
                    label="Unit cost (₹)"
                    type="number"
                    min="0"
                    step="0.01"
                    value={unitCostRaw}
                    disabled={!isDesktopHost || submitting}
                    onChange={(e) => setUnitCostRaw(e.target.value)}
                    error={Boolean(fieldErrors.unitCost)}
                  />
                  {fieldErrors.unitCost && (
                    <p className="opening-form__error" role="alert">
                      {fieldErrors.unitCost}
                    </p>
                  )}
                </div>
              )}
            </div>

            <div className="opening-form__field">
              <Input
                label="Reason"
                value={reason}
                disabled={!isDesktopHost || submitting}
                onChange={(e) => setReason(e.target.value)}
                error={Boolean(fieldErrors.reason)}
              />
              {fieldErrors.reason && (
                <p className="opening-form__error" role="alert">
                  {fieldErrors.reason}
                </p>
              )}
            </div>

            <div className="opening-form__row">
              <div className="opening-form__field">
                <Input
                  label="Reference doc / sheet (optional)"
                  placeholder="e.g. WASTE-01 or COUNT-04"
                  value={sourceDocumentId}
                  disabled={!isDesktopHost || submitting}
                  onChange={(e) => setSourceDocumentId(e.target.value)}
                />
              </div>
              <div className="opening-form__field">
                <Input
                  label="Request ID (idempotency)"
                  value={requestId}
                  disabled={!isDesktopHost || submitting}
                  onChange={(e) => setRequestId(e.target.value)}
                  error={Boolean(fieldErrors.requestId)}
                />
              </div>
            </div>

            <div className="opening-form__actions">
              <Button
                type="submit"
                variant="primary"
                size="md"
                isLoading={submitting}
                disabled={!isDesktopHost || submitting || !selectedProduct}
              >
                {movementType === 'wastage' ? 'Post wastage deduction' : 'Post stock adjustment'}
              </Button>
            </div>
          </form>
        </section>

        <section className="opening-card" aria-label="Recent wastage and adjustment movements">
          <header className="opening-card__header">
            <h3 className="opening-card__title">Recent wastage &amp; adjustments</h3>
          </header>

          {loadingMovements ? (
            <div className="opening-empty">Loading movements…</div>
          ) : movementsError ? (
            <div className="opening-empty">{movementsError}</div>
          ) : movements.length === 0 ? (
            <div className="opening-empty">No wastage or stock adjustment movements yet</div>
          ) : (
            <ul className="opening-history">
              {movements.map((m) => (
                <li key={m.id} className="opening-history__item">
                  <div className="opening-history__top">
                    <span className="opening-history__name">
                      {m.productName} ·{' '}
                      <Badge variant="neutral">
                        {m.movementType === 'wastage' ? 'Wastage' : 'Adjustment'}
                      </Badge>
                    </span>
                    <span className="opening-history__qty">
                      {m.quantity > 0 ? '+' : ''}
                      {formatQty(m.quantity, m.unit)}
                    </span>
                  </div>
                  <div className="opening-history__meta">
                    <span>{formatTimestamp(m.createdAt)}</span>
                    <span>Value: {formatCurrency(m.totalValue)}</span>
                    {m.batchNumber && <span>Batch {m.batchNumber}</span>}
                    {m.expiryDate && <span>Exp {m.expiryDate}</span>}
                  </div>
                  <div className="opening-history__reason">{m.reason}</div>
                </li>
              ))}
            </ul>
          )}
        </section>
      </div>
    </div>
  )
}

WastageAdjustmentPanel.displayName = 'WastageAdjustmentPanel'
export default WastageAdjustmentPanel
