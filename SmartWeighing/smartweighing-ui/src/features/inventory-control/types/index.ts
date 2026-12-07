/* ==========================================================================
   Growth Enzyme WeighPOS — Inventory Control Types
   Sales returns, refunds, wastage, stock counts and movement audit.
   ========================================================================== */

export type ProductCondition =
  | 'resellable'
  | 'spoiled'
  | 'damaged'
  | 'expired'
  | 'quarantine'

export type ReturnReason =
  | 'changed-mind'
  | 'wrong-product'
  | 'quality-issue'
  | 'damaged-product'
  | 'expired-product'
  | 'other'

export type RefundMethod = 'cash' | 'upi' | 'card' | 'original' | 'store-credit'

export type WastageReason =
  | 'spoiled'
  | 'expired'
  | 'damaged'
  | 'handling-loss'
  | 'quality-rejection'
  | 'other'

export type MovementType =
  | 'purchase-inbound'
  | 'sales-outbound'
  | 'sales-return'
  | 'purchase-return'
  | 'wastage'
  | 'count-adjustment'
  | 'quarantine-transfer'
  | 'quarantine-release'

export type StockBucket = 'sellable' | 'quarantine' | 'waste'
export type MovementStatus = 'posted' | 'pending'

export type CountSessionStatus =
  | 'draft'
  | 'in-progress'
  | 'submitted'
  | 'approved'
  | 'rejected'

export type ReferenceType =
  | 'sales-invoice'
  | 'sales-return'
  | 'purchase-invoice'
  | 'wastage'
  | 'stock-count'
  | 'quarantine'
  | 'manual'

export interface SalesInvoiceLine {
  id: string
  productId: string
  productName: string
  sku: string
  unit: string
  batchNumber: string
  quantity: number
  unitPrice: number
  lineTotal: number
}

export interface SalesInvoice {
  id: string
  invoiceNumber: string
  date: string
  customerName: string
  paymentMethod: string
  status: 'posted'
  lines: SalesInvoiceLine[]
  total: number
}

export interface SalesReturnLine {
  invoiceLineId: string
  productId: string
  productName: string
  sku: string
  unit: string
  batchNumber: string
  quantity: number
  unitPrice: number
  refundAmount: number
  condition: ProductCondition
  reason: ReturnReason
}

export interface SalesReturn {
  id: string
  returnNumber: string
  invoiceId: string
  invoiceNumber: string
  customerName: string
  date: string
  refundMethod: RefundMethod
  refundId: string
  lines: SalesReturnLine[]
  totalRefund: number
  movementIds: string[]
  postedBy: string
}

export interface RefundTransaction {
  id: string
  refundNumber: string
  returnId: string
  invoiceId: string
  invoiceNumber: string
  amount: number
  method: RefundMethod
  date: string
  status: 'posted'
}

export interface CreateReturnLineInput {
  invoiceLineId: string
  quantity: number
  condition: ProductCondition | ''
  reason: ReturnReason | ''
}

export interface CreateReturnInput {
  invoiceId: string
  lines: CreateReturnLineInput[]
  refundMethod: RefundMethod | ''
}

export interface CreateReturnResult {
  returnRecord: SalesReturn
  refund: RefundTransaction
  movements: StockMovement[]
}

export interface InvoiceContext {
  invoice: SalesInvoice
  returns: SalesReturn[]
  refunds: RefundTransaction[]
  previouslyRefunded: number
  lineReturned: Map<string, number>
}

export interface WastageRecord {
  id: string
  recordNumber: string
  date: string
  productId: string
  productName: string
  sku: string
  batchNumber: string
  quantity: number
  unit: string
  reason: WastageReason
  operator: string
  notes: string
  movementId: string
  override: boolean
}

export interface CreateWastageInput {
  productId: string
  productName: string
  sku: string
  unit: string
  batchNumber: string
  quantity: number
  reason: WastageReason | ''
  operator: string
  notes: string
}

export interface StockCountLine {
  id: string
  productId: string
  productName: string
  sku: string
  batchNumber: string
  unit: string
  expectedQty: number
  actualQty: number | null
  note: string
}

export interface StockCountSession {
  id: string
  sessionNumber: string
  createdAt: string
  scope: string
  scopeLabel: string
  status: CountSessionStatus
  lines: StockCountLine[]
  countedBy: string
  submittedAt?: string
  approvedBy?: string
  approvedAt?: string
  rejectedBy?: string
  rejectedAt?: string
  rejectionReason?: string
  adjustmentMovementIds: string[]
}

export interface StockEffect {
  bucket: StockBucket
  delta: number
}

export interface StockMovement {
  id: string
  date: string
  type: MovementType
  productId: string
  productName: string
  sku: string
  unit: string
  quantity: number
  batchNumber: string
  disposition: StockBucket
  effects: StockEffect[]
  referenceType: ReferenceType
  referenceId: string
  referenceNumber: string
  sourceLabel: string
  operator: string
  status: MovementStatus
  notes: string
}

export type StockMovementDraft = Omit<StockMovement, 'id'>

export interface StockBalance {
  productId: string
  batchNumber: string
  expiryDate: string
  sellable: number
  quarantine: number
  waste: number
  updatedAt: string
}

export interface MovementFilter {
  search: string
  type: MovementType | 'all'
  operator: string
  status: MovementStatus | 'all'
  dateFrom: string
  dateTo: string
  productId: string
}

export type InventoryTab = 'returns' | 'wastage' | 'count' | 'movements'
