/* ==========================================================================
   Growth Enzyme WeighPOS — Opening Stock Types
   Frontend contract matching PurchaseStore.PostOpeningStock and
   InventoryBridgeDispatcher DTO projections.
   ========================================================================== */

export interface OpeningStockProductInfo {
  id: string
  nameEn: string
  sku: string
  unit: string
  purchaseCost: number
  currentStock: number
  sellableStock?: number
  expiredStock?: number
  batchTracking: boolean
  expiryTracking: boolean
}

export interface OpeningStockDraftInput {
  requestId: string
  productId: string
  quantity: number
  unitCost: number
  reason: string
  batchNumber: string
  expiryDate: string
  sourceDocumentId?: string
}

export interface OpeningStockMovementDto {
  id: string
  movementType: string
  productId: string
  productName: string
  sku: string
  unit: string
  quantity: number
  batchNumber: string
  expiryDate: string
  unitCost: number
  totalValue: number
  sourceType: string
  sourceDocumentId: string
  sourceLineId: string
  reason: string
  createdAt: string
}

export interface OpeningStockBalanceDto {
  productId: string
  batchNumber: string
  expiryDate: string
  quantity: number
  avgUnitCost: number
  updatedAt: string
}

export interface OpeningStockPostResult {
  movement: OpeningStockMovementDto
  balance: OpeningStockBalanceDto
  alreadyPosted: boolean
  productCurrentStock: number
  productSellableStock?: number
  productExpiredStock?: number
}

export interface OpeningStockValidation {
  valid: boolean
  fieldErrors: Record<string, string>
  summary: string[]
}
