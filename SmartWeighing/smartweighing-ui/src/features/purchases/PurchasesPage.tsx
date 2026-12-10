/* ==========================================================================
   Growth Enzyme WeighPOS — Purchases Page
   Loads suppliers & receipts asynchronously from PurchaseService and
   provides create/edit/cancel draft flows with explicit error & loading states.
   ========================================================================== */

import { useCallback, useEffect, useMemo, useState } from 'react'
import { Badge, Button } from '../../design-system/components'
import ReceiptForm from './components/ReceiptForm'
import ReceiptList from './components/ReceiptList'
import {
  createPurchaseService,
  type PurchaseProductInfo,
  type PurchaseService,
  type PurchaseStorageMode,
} from './services/purchaseService'
import type { PurchaseReceipt, ReceiptFilter, Supplier } from './types'
import './purchases.css'

export interface PurchasesPageProps {
  service?: PurchaseService
  products?: readonly PurchaseProductInfo[]
  readOnly?: boolean
  onReconnectDesktop?: () => void
  onReceiptConfirmed?: (receipt: PurchaseReceipt) => void
}

const DEFAULT_PURCHASE_PRODUCTS: readonly PurchaseProductInfo[] = [
  { id: 'p001', nameEn: 'Tomato', sku: 'VEG001', unit: 'kg', expiryTracking: false },
  { id: 'p002', nameEn: 'Red Onion', sku: 'VEG002', unit: 'kg', expiryTracking: false },
  { id: 'p003', nameEn: 'Basmati Rice', sku: 'GRC001', unit: 'kg', expiryTracking: false },
  { id: 'p004', nameEn: 'Fresh Milk', sku: 'DAI001', unit: 'litre', expiryTracking: true },
  { id: 'p005', nameEn: 'Whole Cashew', sku: 'DRY001', unit: 'kg', expiryTracking: false },
]

const INITIAL_FILTER: ReceiptFilter = {
  search: '',
  status: 'all',
  supplierId: '',
  dateFrom: '',
  dateTo: '',
}

const STORAGE_STATUS_COPY: Record<
  PurchaseStorageMode,
  { badge: string; variant: 'secondary' | 'neutral'; detail: string }
> = {
  'desktop-webview': {
    badge: 'Desktop SQLite',
    variant: 'secondary',
    detail: 'Desktop SQLite · confirming a receipt commits inbound stock',
  },
  'browser-http': {
    badge: 'Connected to desktop SQLite',
    variant: 'secondary',
    detail: 'Shared with desktop SQLite via 127.0.0.1:5174 · confirming commits inbound stock',
  },
  'browser-memory': {
    badge: 'Browser local storage',
    variant: 'neutral',
    detail: 'Desktop API unavailable · drafts save locally (desktop required to confirm stock)',
  },
}

const PurchasesPage = ({
  service: externalService,
  products = DEFAULT_PURCHASE_PRODUCTS,
  readOnly = false,
  onReconnectDesktop,
  onReceiptConfirmed,
}: PurchasesPageProps) => {
  const service = useMemo(
    () => externalService ?? createPurchaseService({ products }),
    [externalService, products]
  )

  const [filter, setFilter] = useState<ReceiptFilter>(INITIAL_FILTER)
  const [viewMode, setViewMode] = useState<'list' | 'form'>('list')
  const [suppliers, setSuppliers] = useState<Supplier[]>([])
  const [allReceiptsCount, setAllReceiptsCount] = useState(0)
  const [filteredReceipts, setFilteredReceipts] = useState<PurchaseReceipt[]>([])
  const [activeReceipt, setActiveReceipt] = useState<PurchaseReceipt | null>(null)
  const [loadingList, setLoadingList] = useState(true)
  const [openingReceipt, setOpeningReceipt] = useState(false)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [notice, setNotice] = useState('')
  const [revision, setRevision] = useState(0)

  const refreshData = useCallback(async () => {
    setLoadError(null)
    try {
      const [supList, allList, filteredList] = await Promise.all([
        service.getSuppliers(),
        service.listReceipts(),
        service.listReceipts(filter),
      ])
      setSuppliers(supList)
      setAllReceiptsCount(allList.length)
      setFilteredReceipts(filteredList)
    } catch (err) {
      setLoadError(
        err instanceof Error ? err.message : 'Failed to load purchases from storage'
      )
    } finally {
      setLoadingList(false)
    }
  }, [service, filter])

  useEffect(() => {
    let active = true
    void (async () => {
      try {
        const [supList, allList, filteredList] = await Promise.all([
          service.getSuppliers(),
          service.listReceipts(),
          service.listReceipts(filter),
        ])
        if (!active) return
        setSuppliers(supList)
        setAllReceiptsCount(allList.length)
        setFilteredReceipts(filteredList)
        setLoadError(null)
      } catch (err) {
        if (!active) return
        setLoadError(
          err instanceof Error ? err.message : 'Failed to load purchases from storage'
        )
      } finally {
        if (active) setLoadingList(false)
      }
    })()
    return () => {
      active = false
    }
  }, [service, filter, revision])

  const handleCreateDraft = () => {
    setActiveReceipt(null)
    setViewMode('form')
  }

  const handleOpenReceipt = async (receipt: PurchaseReceipt) => {
    if (openingReceipt) return
    setOpeningReceipt(true)
    setLoadError(null)
    try {
      const latest = await service.getReceipt(receipt.id)
      setActiveReceipt(latest ?? receipt)
      setViewMode('form')
    } catch (err) {
      setLoadError(
        err instanceof Error ? err.message : 'Failed to load receipt details'
      )
    } finally {
      setOpeningReceipt(false)
    }
  }

  const handleSaved = (savedReceipt: PurchaseReceipt, message: string) => {
    if (savedReceipt.status === 'received') {
      onReceiptConfirmed?.(savedReceipt)
    }
    setRevision((n) => n + 1)
    setNotice(message)
    setActiveReceipt(null)
    setViewMode('list')
  }

  if (viewMode === 'form') {
    return (
      <div className="purchases-page">
        <ReceiptForm
          key={activeReceipt?.id ?? 'new-draft'}
          receipt={activeReceipt}
          suppliers={suppliers}
          products={[...products]}
          service={service}
          onBack={() => {
            setActiveReceipt(null)
            setViewMode('list')
          }}
          onSaved={handleSaved}
        />
      </div>
    )
  }

  const storageMeta = STORAGE_STATUS_COPY[service.mode]

  return (
    <div className="purchases-page">
      <header className="purchases-page__header">
        <div className="purchases-page__heading">
          <div className="receipt-form__title-row">
            <h2 className="purchases-page__title">Goods receipts</h2>
            <Badge variant={storageMeta.variant}>{storageMeta.badge}</Badge>
          </div>
          <p className="purchases-page__subtitle">
            {storageMeta.detail} · {allReceiptsCount}{' '}
            {allReceiptsCount === 1 ? 'receipt' : 'receipts'}
          </p>
        </div>
        <div className="purchases-page__actions">
          {service.mode === 'browser-memory' && onReconnectDesktop && (
            <Button
              variant="secondary"
              size="md"
              disabled={loadingList || openingReceipt}
              onClick={onReconnectDesktop}
            >
              Reconnect desktop
            </Button>
          )}
          <Button
            variant="primary"
            size="md"
            disabled={readOnly || loadingList || openingReceipt || Boolean(loadError)}
            onClick={handleCreateDraft}
          >
            New receipt draft
          </Button>
        </div>
      </header>

      {notice && (
        <div className="purchases-page__notice" role="status" aria-live="polite">
          {notice}
        </div>
      )}

      {loadError && (
        <div className="receipt-form__validation" role="alert">
          <p className="receipt-form__validation-title">Failed to load purchases</p>
          <p className="receipt-form__scope-note">{loadError}</p>
          <div className="purchases-page__actions" style={{ marginTop: 8 }}>
            <Button
              type="button"
              variant="secondary"
              size="sm"
              onClick={() => {
                setLoadingList(true)
                void refreshData()
              }}
            >
              Retry
            </Button>
          </div>
        </div>
      )}

      {loadingList ? (
        <div className="purchases-list">
          <div className="purchases-list__empty" role="status" aria-busy="true">
            <p className="purchases-list__empty-title">Loading purchase receipts…</p>
            <p className="purchases-list__empty-detail">
              Reading suppliers and saved drafts
            </p>
          </div>
        </div>
      ) : (
        <ReceiptList
          receipts={filteredReceipts}
          suppliers={suppliers}
          filter={filter}
          hasAnyReceipts={allReceiptsCount > 0}
          onFilterChange={(updates) =>
            setFilter((prev) => ({ ...prev, ...updates }))
          }
          onClearFilters={() => setFilter(INITIAL_FILTER)}
          onCreateDraft={handleCreateDraft}
          onOpenReceipt={(receipt) => void handleOpenReceipt(receipt)}
        />
      )}
    </div>
  )
}

PurchasesPage.displayName = 'PurchasesPage'
export default PurchasesPage
