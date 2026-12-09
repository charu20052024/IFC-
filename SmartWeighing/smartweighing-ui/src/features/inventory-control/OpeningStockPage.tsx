/* ==========================================================================
   Growth Enzyme WeighPOS — Opening Stock Page
   Records explicit 'opening' stock_movements via the trusted desktop
   SQLite bridge (PurchaseStore.PostOpeningStock).
   ========================================================================== */

import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Badge, Button, Input, Select } from '../../design-system/components'
import { formatCurrency } from '../../shell/formatCurrency'
import {
  createDesktopOpeningStockService,
  createOpeningRequestId,
  isExpiredDate,
  todayLocalIsoDate,
  validateOpeningStockInput,
  type MappedOpeningBridgeError,
  type OpeningStockService,
  type OpeningStorageMode,
} from './services/openingStockService'
import type {
  OpeningStockDraftInput,
  OpeningStockMovementDto,
  OpeningStockPostResult,
  OpeningStockProductInfo,
} from './types/openingStock'
import './openingStock.css'

export interface OpeningStockPageProps {
  products: readonly OpeningStockProductInfo[]
  service?: OpeningStockService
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

const DEFAULT_REASON = 'Opening stock count'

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

const OpeningStockPage = ({
  products,
  service: externalService,
  desktopMode: desktopModeOverride,
  apiError,
  onReconnectDesktop,
  onStockUpdated,
}: OpeningStockPageProps) => {
  const service = useMemo(
    () => externalService ?? createDesktopOpeningStockService(),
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

  const [productId, setProductId] = useState<string>(() => sortedProducts[0]?.id ?? '')
  const selectedProduct = useMemo(
    () => sortedProducts.find((p) => p.id === productId),
    [sortedProducts, productId]
  )

  const [quantityRaw, setQuantityRaw] = useState('')
  const [unitCostRaw, setUnitCostRaw] = useState(() =>
    sortedProducts[0] ? String(sortedProducts[0].purchaseCost) : '0'
  )
  const [batchNumber, setBatchNumber] = useState('')
  const [expiryDate, setExpiryDate] = useState('')
  const [reason, setReason] = useState(DEFAULT_REASON)
  const [sourceDocumentId, setSourceDocumentId] = useState('')
  const [requestId, setRequestId] = useState(() => createOpeningRequestId())

  const [fieldErrors, setFieldErrors] = useState<Record<string, string>>({})
  const [bridgeError, setBridgeError] = useState<MappedOpeningBridgeError | null>(null)
  const [submitting, setSubmitting] = useState(false)
  const submittingRef = useRef(false)

  const [lastResult, setLastResult] = useState<OpeningStockPostResult | null>(null)
  const [movements, setMovements] = useState<OpeningStockMovementDto[]>([])
  const [loadingMovements, setLoadingMovements] = useState(isDesktopHost)
  const [movementsError, setMovementsError] = useState<string | null>(null)

  const refreshMovements = useCallback(async () => {
    if (!isDesktopHost) {
      setMovements([])
      setLoadingMovements(false)
      setMovementsError(null)
      return
    }
    setLoadingMovements(true)
    setMovementsError(null)
    try {
      const list = await service.listOpeningMovements()
      setMovements(list)
    } catch (err) {
      setMovementsError(
        err instanceof Error ? err.message : 'Failed to load opening stock movements'
      )
    } finally {
      setLoadingMovements(false)
    }
  }, [isDesktopHost, service])

  useEffect(() => {
    if (!isDesktopHost) return
    let active = true
    void (async () => {
      try {
        const list = await service.listOpeningMovements()
        if (!active) return
        setMovements(list)
        setMovementsError(null)
      } catch (err) {
        if (!active) return
        setMovementsError(
          err instanceof Error ? err.message : 'Failed to load opening stock movements'
        )
      } finally {
        if (active) setLoadingMovements(false)
      }
    })()
    return () => {
      active = false
    }
  }, [isDesktopHost, service])

  const handleProductChange = (nextId: string) => {
    setProductId(nextId)
    const next = sortedProducts.find((p) => p.id === nextId)
    setUnitCostRaw(next ? String(next.purchaseCost) : '0')
    setBatchNumber('')
    setExpiryDate('')
    setFieldErrors({})
    setBridgeError(null)
    setRequestId(createOpeningRequestId())
  }

  const handleResetRequestId = () => {
    if (submitting) return
    setRequestId(createOpeningRequestId())
    setBridgeError(null)
    setFieldErrors((prev) => {
      const next = { ...prev }
      delete next.requestId
      return next
    })
  }

  const handlePrepareAnother = () => {
    setQuantityRaw('')
    setBatchNumber('')
    setExpiryDate('')
    setSourceDocumentId('')
    setReason(DEFAULT_REASON)
    setUnitCostRaw(selectedProduct ? String(selectedProduct.purchaseCost) : '0')
    setFieldErrors({})
    setBridgeError(null)
    setLastResult(null)
    setRequestId(createOpeningRequestId())
  }

  const buildInput = (): OpeningStockDraftInput => ({
    requestId,
    productId,
    quantity: quantityRaw.trim() === '' ? Number.NaN : Number(quantityRaw),
    unitCost: unitCostRaw.trim() === '' ? Number.NaN : Number(unitCostRaw),
    reason,
    batchNumber: selectedProduct?.batchTracking ? batchNumber : '',
    expiryDate: selectedProduct?.expiryTracking ? expiryDate : '',
    sourceDocumentId,
  })

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault()
    if (!isDesktopHost || submittingRef.current) return

    const draft = buildInput()
    const check = validateOpeningStockInput(draft, selectedProduct)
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
      const outcome = await service.postOpeningStock(draft, selectedProduct)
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
      setBatchNumber('')
      setExpiryDate('')
      setSourceDocumentId('')
      setRequestId(createOpeningRequestId())
      void refreshMovements()
    } finally {
      submittingRef.current = false
      setSubmitting(false)
    }
  }

  const todayIso = todayLocalIsoDate()
  const showsExpiredAdvisory =
    Boolean(selectedProduct?.expiryTracking) && isExpiredDate(expiryDate, todayIso)

  return (
    <div className="opening-page">
      <header className="opening-page__header">
        <div className="opening-page__heading">
          <div className="opening-page__title-row">
            <h2 className="opening-page__title">Opening stock</h2>
            <Badge variant={isDesktopHost ? 'secondary' : 'neutral'}>
              {effectiveMode === 'browser-http'
                ? 'Connected to desktop SQLite'
                : isDesktopHost
                  ? 'Desktop SQLite'
                  : 'Desktop required'}
            </Badge>
          </div>
          <p className="opening-page__subtitle">
            Post opening physical stock into the append-only desktop SQLite ledger. Corrections after
            posting require adjustment movements.
          </p>
        </div>
      </header>

      {!isDesktopHost && (
        <div className="opening-page__banner opening-page__banner--advisory" role="status">
          <p className="opening-page__banner-title">Desktop host required for opening stock</p>
          <p className="opening-page__banner-detail">
            Browser preview cannot write directly to the desktop SQLite stock ledger and does not
            fall back to product JSON or local storage. Open SmartWeighing.Desktop on this machine
            to post opening balances from localhost or directly in the desktop window.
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

      {isDesktopHost && sortedProducts.length === 0 && (
        <div className="opening-page__banner" role="status">
          <p className="opening-page__banner-title">No active products available</p>
          <p className="opening-page__banner-detail">
            Create or activate at least one product in Products before posting opening stock.
          </p>
        </div>
      )}

      <div className="opening-page__grid">
        <section className="opening-card" aria-label="Post opening stock entry">
          <div className="opening-card__header">
            <h3 className="opening-card__title">Opening stock entry</h3>
            <span className="opening-card__meta">Ledger movement: opening</span>
          </div>

          <form className="opening-form" onSubmit={(e) => void handleSubmit(e)} noValidate>
            <div className="opening-form__field">
              <Select
                id="opening-product"
                label="Product *"
                disabled={!isDesktopHost || submitting || sortedProducts.length === 0}
                value={productId}
                onChange={(e) => handleProductChange(e.target.value)}
              >
                <option value="">Select product</option>
                {sortedProducts.map((p) => (
                  <option key={p.id} value={p.id}>
                    {p.nameEn} ({p.sku}) · {p.unit}
                  </option>
                ))}
              </Select>
              {fieldErrors.productId && (
                <span className="opening-form__error" role="alert">
                  {fieldErrors.productId}
                </span>
              )}
            </div>

            {selectedProduct && (
              <div className="opening-product-summary">
                <div className="opening-product-summary__item">
                  <span className="opening-product-summary__label">Current on-hand (physical)</span>
                  <span className="opening-product-summary__value">
                    {formatQty(selectedProduct.currentStock, selectedProduct.unit)}
                  </span>
                </div>
                <div className="opening-product-summary__item">
                  <span className="opening-product-summary__label">Batch tracking</span>
                  <span className="opening-product-summary__value">
                    {selectedProduct.batchTracking ? 'Required' : 'Off'}
                  </span>
                </div>
                <div className="opening-product-summary__item">
                  <span className="opening-product-summary__label">Expiry tracking</span>
                  <span className="opening-product-summary__value">
                    {selectedProduct.expiryTracking ? 'Required' : 'Off'}
                  </span>
                </div>
              </div>
            )}

            <div className="opening-form__row">
              <div className="opening-form__field">
                <Input
                  id="opening-quantity"
                  label={
                    selectedProduct
                      ? `Opening quantity (${selectedProduct.unit}) *`
                      : 'Opening quantity *'
                  }
                  type="number"
                  min="0"
                  step="0.001"
                  disabled={!isDesktopHost || submitting || !selectedProduct}
                  error={Boolean(fieldErrors.quantity)}
                  value={quantityRaw}
                  placeholder="0.000"
                  onChange={(e) => {
                    setQuantityRaw(e.target.value)
                    setBridgeError(null)
                  }}
                />
                {fieldErrors.quantity && (
                  <span className="opening-form__error" role="alert">
                    {fieldErrors.quantity}
                  </span>
                )}
              </div>

              <div className="opening-form__field">
                <Input
                  id="opening-unit-cost"
                  label={
                    selectedProduct
                      ? `Unit cost (₹ per ${selectedProduct.unit}) *`
                      : 'Unit cost (₹) *'
                  }
                  type="number"
                  min="0"
                  step="0.01"
                  disabled={!isDesktopHost || submitting || !selectedProduct}
                  error={Boolean(fieldErrors.unitCost)}
                  value={unitCostRaw}
                  placeholder="0.00"
                  onChange={(e) => {
                    setUnitCostRaw(e.target.value)
                    setBridgeError(null)
                  }}
                />
                <span className="opening-form__hint">
                  Pre-filled from product purchase cost; stored as entered without tax conversion.
                </span>
                {fieldErrors.unitCost && (
                  <span className="opening-form__error" role="alert">
                    {fieldErrors.unitCost}
                  </span>
                )}
              </div>
            </div>

            {selectedProduct && (selectedProduct.batchTracking || selectedProduct.expiryTracking) && (
              <div className="opening-form__row">
                {selectedProduct.batchTracking && (
                  <div className="opening-form__field">
                    <Input
                      id="opening-batch"
                      label="Batch number *"
                      disabled={!isDesktopHost || submitting}
                      error={Boolean(fieldErrors.batchNumber)}
                      value={batchNumber}
                      placeholder="e.g. LOT-2026-01"
                      onChange={(e) => {
                        setBatchNumber(e.target.value)
                        setBridgeError(null)
                      }}
                    />
                    {fieldErrors.batchNumber && (
                      <span className="opening-form__error" role="alert">
                        {fieldErrors.batchNumber}
                      </span>
                    )}
                  </div>
                )}

                {selectedProduct.expiryTracking && (
                  <div className="opening-form__field">
                    <Input
                      id="opening-expiry"
                      label="Expiry date *"
                      type="date"
                      disabled={!isDesktopHost || submitting}
                      error={Boolean(fieldErrors.expiryDate)}
                      value={expiryDate}
                      onChange={(e) => {
                        setExpiryDate(e.target.value)
                        setBridgeError(null)
                      }}
                    />
                    {fieldErrors.expiryDate && (
                      <span className="opening-form__error" role="alert">
                        {fieldErrors.expiryDate}
                      </span>
                    )}
                  </div>
                )}
              </div>
            )}

            {showsExpiredAdvisory && (
              <div className="opening-page__banner opening-page__banner--advisory" role="note">
                <p className="opening-page__banner-title">Past expiry date</p>
                <p className="opening-page__banner-detail">
                  Opening stock permits recording expired physical stock into on-hand balances. POS
                  expired-lot sellability checks are not enabled yet.
                </p>
              </div>
            )}

            <div className="opening-form__row">
              <div className="opening-form__field">
                <Input
                  id="opening-reason"
                  label="Reason *"
                  disabled={!isDesktopHost || submitting || !selectedProduct}
                  error={Boolean(fieldErrors.reason)}
                  value={reason}
                  placeholder="Opening stock count"
                  onChange={(e) => {
                    setReason(e.target.value)
                    setBridgeError(null)
                  }}
                />
                {fieldErrors.reason && (
                  <span className="opening-form__error" role="alert">
                    {fieldErrors.reason}
                  </span>
                )}
              </div>

              <div className="opening-form__field">
                <Input
                  id="opening-source-doc"
                  label="Source document / reference"
                  disabled={!isDesktopHost || submitting || !selectedProduct}
                  value={sourceDocumentId}
                  placeholder="Optional count sheet or reference"
                  onChange={(e) => {
                    setSourceDocumentId(e.target.value)
                    setBridgeError(null)
                  }}
                />
              </div>
            </div>

            {bridgeError && (
              <div className="opening-page__banner opening-page__banner--error" role="alert">
                <p className="opening-page__banner-title">
                  {bridgeError.kind === 'conflict'
                    ? 'Request ID conflict'
                    : bridgeError.kind === 'validation'
                      ? 'Validation failed'
                      : 'Opening stock post did not confirm'}
                </p>
                <p className="opening-page__banner-detail">{bridgeError.message}</p>
                {bridgeError.kind === 'bridge' && (
                  <p className="opening-page__banner-detail">
                    Request ID <span className="opening-mono">{requestId}</span> is retained so
                    retrying will not credit stock twice if the earlier attempt succeeded.
                  </p>
                )}
                <div className="opening-page__banner-actions">
                  {bridgeError.kind === 'conflict' && (
                    <Button
                      type="button"
                      variant="secondary"
                      size="sm"
                      disabled={submitting}
                      onClick={handleResetRequestId}
                    >
                      Generate new request ID
                    </Button>
                  )}
                </div>
              </div>
            )}

            <div className="opening-form__footer">
              <div className="opening-form__request-meta">
                <span>
                  Request ID: <span className="opening-mono">{requestId}</span>
                </span>
                <Button
                  type="button"
                  variant="ghost"
                  size="sm"
                  disabled={!isDesktopHost || submitting}
                  onClick={handleResetRequestId}
                >
                  New ID
                </Button>
              </div>
              <Button
                type="submit"
                variant="primary"
                size="md"
                disabled={!isDesktopHost || submitting || !selectedProduct}
              >
                {submitting ? 'Posting…' : 'Post opening stock'}
              </Button>
            </div>
          </form>
        </section>

        <aside className="opening-card" aria-label="Opening stock confirmation and ledger history">
          {lastResult && (
            <div className="opening-page__banner opening-page__banner--success" role="status">
              <div className="opening-page__title-row">
                <p className="opening-page__banner-title">
                  {lastResult.alreadyPosted
                    ? 'Already posted (retry confirmed)'
                    : 'Opening stock posted'}
                </p>
                <Badge variant="secondary">
                  {lastResult.alreadyPosted ? 'Idempotent retry' : 'Committed'}
                </Badge>
              </div>
              <p className="opening-page__banner-detail">
                {lastResult.movement.productName} ({lastResult.movement.sku}) ·{' '}
                <span className="opening-mono">{lastResult.movement.id}</span>
              </p>
              <dl className="opening-result-dl">
                <dt>Posted quantity</dt>
                <dd className="opening-mono">
                  +{formatQty(lastResult.movement.quantity, lastResult.movement.unit)}
                </dd>
                <dt>Unit cost</dt>
                <dd className="opening-mono">{formatCurrency(lastResult.movement.unitCost)}</dd>
                <dt>Entry value</dt>
                <dd className="opening-mono">{formatCurrency(lastResult.movement.totalValue)}</dd>
                {lastResult.balance.batchNumber && (
                  <>
                    <dt>Batch</dt>
                    <dd className="opening-mono">{lastResult.balance.batchNumber}</dd>
                  </>
                )}
                {lastResult.balance.expiryDate && (
                  <>
                    <dt>Expiry date</dt>
                    <dd className="opening-mono">{lastResult.balance.expiryDate}</dd>
                  </>
                )}
                <dt>Lot balance</dt>
                <dd className="opening-mono">
                  {formatQty(lastResult.balance.quantity, lastResult.movement.unit)} (avg{' '}
                  {formatCurrency(lastResult.balance.avgUnitCost)})
                </dd>
                <dt>Total physical on-hand</dt>
                <dd className="opening-mono">
                  {formatQty(lastResult.productCurrentStock, lastResult.movement.unit)}
                </dd>
              </dl>
              <div className="opening-page__banner-actions">
                <Button
                  type="button"
                  variant="secondary"
                  size="sm"
                  onClick={handlePrepareAnother}
                >
                  Record another entry
                </Button>
              </div>
            </div>
          )}

          <div className="opening-card__header">
            <h3 className="opening-card__title">Recent opening entries</h3>
            <Button
              type="button"
              variant="ghost"
              size="sm"
              disabled={!isDesktopHost || loadingMovements}
              onClick={() => void refreshMovements()}
            >
              Refresh
            </Button>
          </div>

          {movementsError && (
            <div className="opening-page__banner opening-page__banner--error" role="alert">
              <p className="opening-page__banner-detail">{movementsError}</p>
            </div>
          )}

          {loadingMovements ? (
            <div className="opening-empty" role="status" aria-busy="true">
              Loading opening stock entries…
            </div>
          ) : movements.length === 0 ? (
            <div className="opening-empty">
              {isDesktopHost
                ? 'No opening stock entries recorded in SQLite yet.'
                : 'Ledger history is shown when running in SmartWeighing.Desktop.'}
            </div>
          ) : (
            <div className="opening-movements">
              {movements.map((mov) => (
                <div key={mov.id} className="opening-movement-row">
                  <div className="opening-movement-row__top">
                    <span>
                      {mov.productName} ({mov.sku})
                    </span>
                    <span className="opening-mono">+{formatQty(mov.quantity, mov.unit)}</span>
                  </div>
                  <div className="opening-movement-row__meta">
                    <span>
                      {formatCurrency(mov.unitCost)} / {mov.unit} · {mov.reason}
                    </span>
                    <span>{formatTimestamp(mov.createdAt)}</span>
                  </div>
                  {(mov.batchNumber || mov.expiryDate || mov.sourceDocumentId !== mov.sourceLineId) && (
                    <div className="opening-movement-row__meta">
                      <span>
                        {mov.batchNumber ? `Batch: ${mov.batchNumber}` : ''}
                        {mov.batchNumber && mov.expiryDate ? ' · ' : ''}
                        {mov.expiryDate ? `Exp: ${mov.expiryDate}` : ''}
                      </span>
                      {mov.sourceDocumentId !== mov.sourceLineId && (
                        <span>Ref: {mov.sourceDocumentId}</span>
                      )}
                    </div>
                  )}
                </div>
              ))}
            </div>
          )}
        </aside>
      </div>
    </div>
  )
}

OpeningStockPage.displayName = 'OpeningStockPage'
export default OpeningStockPage
