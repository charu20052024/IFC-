/* ==========================================================================
   Growth Enzyme WeighPOS — Purchases Page (Isolated Slice)
   Lists purchase receipts and provides create/edit draft and confirm flows
   using the in-memory purchaseService. Not wired into shell navigation yet.
   ========================================================================== */

import { useMemo, useState } from 'react'
import { Button } from '../../design-system/components'
import ReceiptForm from './components/ReceiptForm'
import ReceiptList from './components/ReceiptList'
import {
  createPurchaseService,
  type PurchaseProductInfo,
  type PurchaseService,
} from './services/purchaseService'
import type { PurchaseReceipt, ReceiptFilter } from './types'
import './purchases.css'

export interface PurchasesPageProps {
  service?: PurchaseService
  products?: readonly PurchaseProductInfo[]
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

const PurchasesPage = ({
  service: externalService,
  products = DEFAULT_PURCHASE_PRODUCTS,
}: PurchasesPageProps) => {
  const service = useMemo(
    () => externalService ?? createPurchaseService({ products }),
    [externalService, products]
  )

  const [filter, setFilter] = useState<ReceiptFilter>(INITIAL_FILTER)
  const [viewMode, setViewMode] = useState<'list' | 'form'>('list')
  const [activeReceiptId, setActiveReceiptId] = useState<string | null>(null)
  const [revision, setRevision] = useState(0)
  const [notice, setNotice] = useState('')

  const suppliers = useMemo(() => service.getSuppliers(), [service])
  const allReceipts = useMemo(() => {
    void revision
    return service.listReceipts()
  }, [service, revision])

  const filteredReceipts = useMemo(() => {
    void revision
    return service.listReceipts(filter)
  }, [service, filter, revision])

  const activeReceipt = useMemo(() => {
    void revision
    return activeReceiptId ? service.getReceipt(activeReceiptId) : null
  }, [service, activeReceiptId, revision])

  const handleCreateDraft = () => {
    setActiveReceiptId(null)
    setViewMode('form')
  }

  const handleOpenReceipt = (receipt: PurchaseReceipt) => {
    setActiveReceiptId(receipt.id)
    setViewMode('form')
  }

  const handleSaved = (_receipt: PurchaseReceipt, message: string) => {
    setRevision((n) => n + 1)
    setNotice(message)
    setActiveReceiptId(null)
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
            setActiveReceiptId(null)
            setViewMode('list')
          }}
          onSaved={handleSaved}
        />
      </div>
    )
  }

  return (
    <div className="purchases-page">
      <header className="purchases-page__header">
        <div className="purchases-page__heading">
          <h2 className="purchases-page__title">Goods receipts</h2>
          <p className="purchases-page__subtitle">
            In-memory draft and confirmation slice · {allReceipts.length}{' '}
            {allReceipts.length === 1 ? 'receipt' : 'receipts'} in session
          </p>
        </div>
        <div className="purchases-page__actions">
          <Button variant="primary" size="md" onClick={handleCreateDraft}>
            New receipt draft
          </Button>
        </div>
      </header>

      {notice && (
        <div className="purchases-page__notice" role="status" aria-live="polite">
          {notice}
        </div>
      )}

      <ReceiptList
        receipts={filteredReceipts}
        suppliers={suppliers}
        filter={filter}
        hasAnyReceipts={allReceipts.length > 0}
        onFilterChange={(updates) =>
          setFilter((prev) => ({ ...prev, ...updates }))
        }
        onClearFilters={() => setFilter(INITIAL_FILTER)}
        onCreateDraft={handleCreateDraft}
        onOpenReceipt={handleOpenReceipt}
      />
    </div>
  )
}

PurchasesPage.displayName = 'PurchasesPage'
export default PurchasesPage
