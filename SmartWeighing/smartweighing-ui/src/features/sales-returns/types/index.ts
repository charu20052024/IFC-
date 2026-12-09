/* ==========================================================================
   Growth Enzyme WeighPOS — Sales Returns Domain Types
   Matches PosBridgeDispatcher + LocalPurchaseApiServer contracts.
   ========================================================================== */

export type ReturnCondition = 'resellable' | 'spoiled' | 'damaged' | 'expired'
export type ReturnDisposition = 'sellable' | 'waste'
export type RefundMethod = 'original' | 'cash' | 'upi' | 'card'
export type SalesReturnStorageMode =
  | 'desktop-webview'
  | 'browser-http'
  | 'desktop-unavailable'

export interface SaleSummaryDto {
  id: string
  invoiceNumber: string
  customerId: string
  customerName: string
  subtotal: number
  discount: number
  taxTotal: number
  grandTotal: number
  paymentMethod: string
  businessDate: string
  createdAt: string
  lineCount: number
  returnCount: number
  totalRefunded: number
}

export interface SaleLineStateDto {
  saleLineId: string
  productId: string
  productName: string
  sku: string
  unit: string
  soldQty: number
  unitPrice: number
  pricingBaseQty: number
  grossLineTotal: number
  netPaidLineTotal: number
  returnedQty: number
  returnableQty: number
  refundedAmount: number
  remainingRefundable: number
}

export interface SaleReturnLineDto {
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
  condition: ReturnCondition
  disposition: ReturnDisposition
  reason: string
}

export interface SaleReturnDto {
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
  lines: SaleReturnLineDto[]
}

export interface SaleReturnContextDto {
  sale: SaleSummaryDto
  lineStates: SaleLineStateDto[]
  returns: SaleReturnDto[]
  totalRefunded: number
  remainingRefundable: number
}

export interface ReturnRestockDto {
  saleLineId: string
  batchNumber: string
  expiryDate: string
  quantity: number
  unitCost: number
  lineValue: number
}

export interface ReturnUpdatedStockDto {
  productId: string
  currentStock: number
  sellableStock: number
  expiredStock: number
}

export interface SaleReturnLineInput {
  saleLineId: string
  quantity: number
  condition: ReturnCondition
  reason: string
}

export interface PostSaleReturnInput {
  idempotencyKey: string
  saleId: string
  refundMethod: RefundMethod
  lines: SaleReturnLineInput[]
}

export interface PostSaleReturnResult {
  alreadyCommitted: boolean
  returnRecord: SaleReturnDto
  restockedAllocations: ReturnRestockDto[]
  context: SaleReturnContextDto
  updatedStocks: ReturnUpdatedStockDto[]
}

export interface ReturnLineRefundPreview {
  saleLineId: string
  refundPaise: number
  refundRupees: number
}

export interface ReturnRefundPreview {
  totalRefundPaise: number
  totalRefundRupees: number
  byLineId: Record<string, ReturnLineRefundPreview>
}

export interface SaleReturnValidation {
  valid: boolean
  errors: string[]
  lineErrors: Record<string, string>
}

export interface MappedReturnBridgeError {
  kind: 'conflict' | 'over-return' | 'not-found' | 'validation' | 'bridge'
  message: string
}

export type PostSaleReturnOutcome =
  | { ok: true; result: PostSaleReturnResult }
  | { ok: false; error: MappedReturnBridgeError }
