/* ==========================================================================
   Growth Enzyme WeighPOS — Orders & Invoices Domain Types
   Read-only SQLite invoice history, detail breakdown, and copy reprint.
   ========================================================================== */

export type OrderPaymentFilter = 'all' | 'cash' | 'upi' | 'card'
export type OrdersStorageMode =
  | 'desktop-webview'
  | 'browser-http'
  | 'desktop-unavailable'

export interface OrderListFilter {
  search?: string
  businessDate?: string
  paymentMethod?: OrderPaymentFilter
  limit?: number
}

export interface OrderSummaryDto {
  id: string
  invoiceNumber: string
  customerId: string
  customerName: string
  subtotal: number
  discount: number
  taxTotal: number
  grandTotal: number
  paymentMethod: 'cash' | 'upi' | 'card'
  status: 'completed'
  businessDate: string
  createdAt: string
  lineCount: number
  returnCount: number
  totalRefunded: number
  netCollected: number
}

export interface OrderLineDto {
  id: string
  lineIndex: number
  productId: string
  productName: string
  sku: string
  unit: string
  quantity: number
  unitPrice: number
  pricingBaseQty: number
  lineTotal: number
}

export interface OrderAllocationDto {
  id: string
  saleLineId: string
  productId: string
  batchNumber: string
  expiryDate: string
  deductedQty: number
  unitCost: number
  totalCostValue: number
}

export interface OrderPaymentDto {
  id: string
  method: 'cash' | 'upi' | 'card'
  amount: number
  receivedAmount: number
  changeAmount: number
  status: string
  createdAt: string
}

export interface OrderSaleDetailDto {
  id: string
  invoiceNumber: string
  idempotencyKey: string
  customerId: string
  customerName: string
  discountPercent: number
  subtotal: number
  discount: number
  taxTotal: number
  grandTotal: number
  paymentMethod: 'cash' | 'upi' | 'card'
  receivedAmount: number
  changeAmount: number
  status: 'completed'
  businessDate: string
  createdAt: string
  payment: OrderPaymentDto
  lines: OrderLineDto[]
  allocations: OrderAllocationDto[]
}

export interface OrderLinkedReturnLineDto {
  id: string
  lineIndex: number
  saleLineId: string
  productId: string
  productName: string
  sku: string
  unit: string
  quantity: number
  unitPrice: number
  refundAmount: number
  condition: 'resellable' | 'spoiled' | 'damaged' | 'expired'
  disposition: 'sellable' | 'waste' | 'quarantine'
  reason: string
}

export interface OrderLinkedReturnDto {
  id: string
  returnNumber: string
  saleId: string
  invoiceNumber: string
  customerName: string
  idempotencyKey: string
  refundMethod: 'cash' | 'upi' | 'card'
  totalRefund: number
  businessDate: string
  createdAt: string
  lines: OrderLinkedReturnLineDto[]
}

export interface OrderDetailContextDto {
  sale: OrderSaleDetailDto
  returns: OrderLinkedReturnDto[]
  totalRefunded: number
  remainingRefundable: number
}

export interface OrdersFilteredTotals {
  count: number
  grossTotal: number
  totalRefunded: number
  netCollected: number
}
