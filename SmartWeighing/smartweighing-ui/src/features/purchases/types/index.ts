/* ==========================================================================
   Growth Enzyme WeighPOS — Purchase & Inventory Receipt Types
   Domain model for purchase receipts, returns and stock movements.
   ========================================================================== */

export type ReceiptStatus = 'draft' | 'received' | 'cancelled'
export type TaxMode = 'inclusive' | 'exclusive'
export type MovementType = 'inbound' | 'purchase-return' | 'correction'
export type QuantityStatus = 'short' | 'exact' | 'excess' | 'none'

export interface Supplier {
  id: string
  name: string
  code: string
  gstin?: string
  phone?: string
  city?: string
}

export interface ReceiptItem {
  id: string
  productId: string
  productName: string
  sku: string
  unit: string
  orderedQty: number
  receivedQty: number
  unitCost: number
  taxRate: number
  batchNumber: string
  expiryDate: string
  lineTotal: number
  taxAmount: number
}

export interface PurchaseReceipt {
  id: string
  receiptNumber: string
  supplierId: string
  supplierName: string
  supplierInvoiceNo: string
  invoiceDate: string
  receivedDate: string
  purchaseOrderRef: string
  notes: string
  taxMode: TaxMode
  discount: number
  status: ReceiptStatus
  items: ReceiptItem[]
  totalItems: number
  totalOrderedQty: number
  totalReceivedQty: number
  subtotal: number
  taxTotal: number
  grandTotal: number
  createdAt: string
  updatedAt: string
  confirmedAt?: string
  cancelledAt?: string
}

export interface ReceiptFilter {
  search: string
  status: ReceiptStatus | 'all'
  supplierId: string
  dateFrom: string
  dateTo: string
}

export interface ReceiptLineInput {
  productId: string
  orderedQty: number
  receivedQty: number
  unitCost: number
  taxRate: number
  batchNumber: string
  expiryDate: string
}

export interface ReceiptDraftInput {
  supplierId: string
  supplierInvoiceNo: string
  invoiceDate: string
  receivedDate: string
  purchaseOrderRef: string
  notes: string
  taxMode: TaxMode
  discount: number
  items: ReceiptLineInput[]
}

export interface InventoryMovement {
  id: string
  date: string
  type: MovementType
  productId: string
  productName: string
  sku: string
  unit: string
  quantity: number
  batchNumber: string
  expiryDate: string
  referenceReceipt: string
  referenceReturn: string
  notes: string
  unitCost: number
  value: number
}

export interface StockLevel {
  productId: string
  batchNumber: string
  expiryDate: string
  quantity: number
  updatedAt: string
}

export interface PurchaseReturnLine {
  receiptItemId: string
  productId: string
  productName: string
  sku: string
  unit: string
  quantity: number
  unitCost: number
  batchNumber: string
  expiryDate: string
  lineValue: number
}

export interface PurchaseReturn {
  id: string
  returnNumber: string
  date: string
  receiptId: string
  receiptNumber: string
  supplierName: string
  reason: string
  lines: PurchaseReturnLine[]
  totalQuantity: number
  totalValue: number
  movementIds: string[]
}

export interface ReturnableLine {
  item: ReceiptItem
  returnedQty: number
  returnableQty: number
}

export interface ReturnInput {
  receiptId: string
  lines: { receiptItemId: string; quantity: number }[]
  reason: string
}

export interface PurchaseReturnLineState {
  item: ReceiptItem
  line: ReceiptItem
  returnedQty: number
  onHandQty: number
  returnableQty: number
}

export interface PurchaseReturnContext {
  receipt: PurchaseReceipt
  lineStates: PurchaseReturnLineState[]
  returns: PurchaseReturn[]
  totalReturnedQuantity: number
  totalReturnedValue: number
}

export interface PostPurchaseReturnResult {
  returnRecord: PurchaseReturn
  alreadyCommitted: boolean
  context: PurchaseReturnContext
}

export interface MovementFilter {
  search: string
  type: MovementType | 'all'
  dateFrom: string
  dateTo: string
}

export interface ReceiptValidation {
  valid: boolean
  fieldErrors: Record<string, string>
  summary: string[]
}

/* ── P1 future-ready (not wired in this phase) ───────────────────────────
   Purchase orders, supplier payables, outstanding balances and payment
   history stay out of the core receipt workflow until the backend lands. */

export type PurchaseOrderStatus = 'open' | 'partial' | 'closed' | 'cancelled'

export interface PurchaseOrder {
  id: string
  orderNumber: string
  supplierId: string
  supplierName: string
  orderDate: string
  expectedDate: string
  status: PurchaseOrderStatus
  notes: string
  totalAmount: number
}

export interface SupplierPayable {
  supplierId: string
  supplierName: string
  outstandingBalance: number
  lastPaymentDate: string
}

export interface PurchasePayment {
  id: string
  supplierId: string
  receiptId: string
  amount: number
  date: string
  method: string
  reference: string
}
