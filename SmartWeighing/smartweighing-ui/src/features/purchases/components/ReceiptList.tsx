/* ==========================================================================
   Growth Enzyme WeighPOS — Purchase Receipt List
   Displays receipts with status, supplier info, filters, and draft/view actions.
   ========================================================================== */

import { Badge, Button, Input, Select } from '../../../design-system/components'
import { formatCurrency } from '../../../shell/formatCurrency'
import type {
  PurchaseReceipt,
  ReceiptFilter,
  ReceiptStatus,
  Supplier,
} from '../types'

export interface ReceiptListProps {
  receipts: PurchaseReceipt[]
  suppliers: Supplier[]
  filter: ReceiptFilter
  hasAnyReceipts: boolean
  onFilterChange: (updates: Partial<ReceiptFilter>) => void
  onClearFilters: () => void
  onCreateDraft: () => void
  onOpenReceipt: (receipt: PurchaseReceipt) => void
}

const STATUS_BADGE: Record<
  ReceiptStatus,
  { label: string; variant: 'neutral' | 'secondary' | 'danger' }
> = {
  draft: { label: 'Draft', variant: 'neutral' },
  received: { label: 'Received', variant: 'secondary' },
  cancelled: { label: 'Cancelled', variant: 'danger' },
}

const ReceiptList = ({
  receipts,
  suppliers,
  filter,
  hasAnyReceipts,
  onFilterChange,
  onClearFilters,
  onCreateDraft,
  onOpenReceipt,
}: ReceiptListProps) => {
  return (
    <section className="purchases-list" aria-label="Purchase receipts">
      <div className="purchases-list__filters">
        <Input
          label="Search"
          placeholder="Receipt no., invoice or supplier"
          aria-label="Search purchase receipts"
          value={filter.search}
          onChange={(e) => onFilterChange({ search: e.target.value })}
        />
        <Select
          label="Status"
          aria-label="Filter by status"
          value={filter.status}
          onChange={(e) =>
            onFilterChange({ status: e.target.value as ReceiptFilter['status'] })
          }
        >
          <option value="all">All statuses</option>
          <option value="draft">Draft</option>
          <option value="received">Received</option>
          <option value="cancelled">Cancelled</option>
        </Select>
        <Select
          label="Supplier"
          aria-label="Filter by supplier"
          value={filter.supplierId}
          onChange={(e) => onFilterChange({ supplierId: e.target.value })}
        >
          <option value="">All suppliers</option>
          {suppliers.map((s) => (
            <option key={s.id} value={s.id}>
              {s.name} ({s.code})
            </option>
          ))}
        </Select>
      </div>

      {receipts.length === 0 ? (
        <div className="purchases-list__empty" role="status">
          <p className="purchases-list__empty-title">
            {hasAnyReceipts
              ? 'No receipts match these filters'
              : 'No purchase receipts yet'}
          </p>
          <p className="purchases-list__empty-detail">
            {hasAnyReceipts
              ? 'Adjust your search, status or supplier filter'
              : 'Create a purchase receipt draft to record a supplier delivery'}
          </p>
          {hasAnyReceipts ? (
            <Button variant="ghost" size="md" onClick={onClearFilters}>
              Clear filters
            </Button>
          ) : (
            <Button variant="primary" size="md" onClick={onCreateDraft}>
              New receipt draft
            </Button>
          )}
        </div>
      ) : (
        <div className="table-wrapper">
          <table className="table">
            <thead>
              <tr>
                <th>Receipt</th>
                <th>Supplier</th>
                <th>Supplier invoice</th>
                <th>Received date</th>
                <th className="numeric">Items</th>
                <th>Status</th>
                <th className="numeric">Grand total</th>
                <th>Action</th>
              </tr>
            </thead>
            <tbody>
              {receipts.map((receipt) => {
                const badge = STATUS_BADGE[receipt.status]
                const supplier = suppliers.find((s) => s.id === receipt.supplierId)
                return (
                  <tr key={receipt.id}>
                    <td className="purchases-table__mono">{receipt.receiptNumber}</td>
                    <td>
                      <div className="purchases-table__primary">
                        {receipt.supplierName}
                      </div>
                      {supplier && (
                        <div className="purchases-table__secondary">
                          {supplier.code}
                          {supplier.city ? ` · ${supplier.city}` : ''}
                        </div>
                      )}
                    </td>
                    <td>
                      {receipt.supplierInvoiceNo ? (
                        <span className="purchases-table__mono">
                          {receipt.supplierInvoiceNo}
                        </span>
                      ) : (
                        <span className="purchases-table__secondary">
                          Not entered
                        </span>
                      )}
                    </td>
                    <td className="purchases-table__mono">{receipt.receivedDate}</td>
                    <td className="numeric">
                      {receipt.totalItems}{' '}
                      {receipt.totalItems === 1 ? 'line' : 'lines'}
                    </td>
                    <td>
                      <Badge variant={badge.variant}>{badge.label}</Badge>
                    </td>
                    <td className="numeric purchases-table__primary">
                      {formatCurrency(receipt.grandTotal)}
                    </td>
                    <td>
                      <Button
                        variant={receipt.status === 'draft' ? 'secondary' : 'ghost'}
                        size="sm"
                        onClick={() => onOpenReceipt(receipt)}
                      >
                        {receipt.status === 'draft' ? 'Edit draft' : 'View'}
                      </Button>
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        </div>
      )}
    </section>
  )
}

ReceiptList.displayName = 'ReceiptList'
export default ReceiptList
