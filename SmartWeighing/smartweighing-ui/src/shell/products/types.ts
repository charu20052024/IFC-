/* ==========================================================================
   Growth Enzyme WeighPOS — Product Types
   Type definitions for product catalogue management.
   ========================================================================== */

export type SellMode = 'weight' | 'count' | 'prepack'
export type ProductStatus = 'active' | 'inactive'
export type TaxCategory = 'inclusive' | 'exclusive'
export type BarcodeType = 'ean' | 'upc' | 'plu' | 'internal'

export interface Barcode {
  id: string
  type: BarcodeType
  value: string
  isPrimary: boolean
}

export interface ProductImage {
  id: string
  url: string | null
  alt: string
  isPrimary: boolean
}

export interface SupplierMapping {
  supplierId: string
  supplierName: string
  supplierProductCode: string
  purchaseReference?: string
}

/** Explicit conversion used when a unit is not scale-measured (litre, ml, piece…). */
export interface NonScaleConversion {
  factor: number
  baseUnit: string
}

export interface Product {
  id: string
  internalId: string
  nameEn: string
  nameTamil?: string
  shortLabel: string
  sku: string
  plu: string
  brand: string
  category: string
  description?: string
  isFavorite: boolean
  isActive: boolean
  images: ProductImage[]
  barcodes: Barcode[]
  sellMode: SellMode
  unit: string
  pricingBaseQty: number
  minSaleQty: number
  maxSaleQty?: number
  weightModeApprovedTare?: number
  prepackWeight?: number
  prepackUnit?: string
  pricePerPack?: number
  nonScaleConversion?: NonScaleConversion
  purchaseCost: number
  sellingPrice: number
  sellingPricePaise?: number
  mrp?: number
  taxCategory: TaxCategory
  hsnCode?: string
  reorderThreshold: number
  openingStock?: number
  batchTracking: boolean
  expiryTracking: boolean
  minStockAlert?: number
  maxStockAlert?: number
  supplierMapping?: SupplierMapping
  currentStock?: number
  sellableStock?: number
  expiredStock?: number
  createdAt: string
  updatedAt: string
}

export type ProductSortField =
  | 'name'
  | 'sku'
  | 'plu'
  | 'category'
  | 'sellMode'
  | 'unit'
  | 'purchaseCost'
  | 'sellingPrice'
  | 'mrp'
  | 'stock'
  | 'expiredStock'
  | 'status'
  | 'createdAt'

export interface ProductFilter {
  search: string
  category: string
  brand: string
  sellMode: SellMode | 'all'
  status: ProductStatus | 'all'
  favorite: boolean | 'all'
}

export interface ProductSort {
  field: ProductSortField
  direction: 'asc' | 'desc'
}

export interface PaginationState {
  page: number
  pageSize: number
  total: number
}

export interface ProductStats {
  total: number
  active: number
  inactive: number
  favorites: number
}

/** Fields that may collide across products and must be unique. */
export interface ProductConflicts {
  sku: boolean
  plu: boolean
  barcodes: string[]
}

export interface ProductDraft
  extends Omit<
    Product,
    | 'id'
    | 'internalId'
    | 'createdAt'
    | 'updatedAt'
    | 'currentStock'
    | 'sellableStock'
    | 'expiredStock'
  > {
  currentStock?: number
  sellableStock?: number
  expiredStock?: number
  /** Create-only: allocate SKU/PLU from backend sequences. */
  skuAuto?: boolean
  pluAuto?: boolean
}

export interface ProductService {
  getProducts: (params: {
    filter: ProductFilter
    sort: ProductSort
    pagination: PaginationState
  }) => Promise<{ products: Product[]; total: number }>
  /** All products matching the filter, ignoring pagination — for export and conflict checks. */
  listAll: (filter?: Partial<ProductFilter>) => Promise<Product[]>
  getStats: (filter?: Partial<ProductFilter>) => Promise<ProductStats>
  getProductById: (id: string) => Promise<Product | null>
  /** Preview of next unique SKU/PLU for a category (allocated for real on save). */
  getNextCodes: (category: string) => Promise<{ sku: string; plu: string }>
  /** Duplicate check against products other than `excludeId`. */
  checkConflicts: (params: {
    sku: string
    plu: string
    barcodeValues: string[]
    excludeId?: string
  }) => Promise<ProductConflicts>
  createProduct: (product: ProductDraft) => Promise<Product>
  /** Transactional import: inserts every draft, never overwrites existing rows. */
  createMany: (drafts: ProductDraft[]) => Promise<Product[]>
  updateProduct: (id: string, product: Partial<Product>) => Promise<Product | null>
  deleteProduct: (id: string) => Promise<boolean>
  exportProducts: (products: Product[]) => Promise<Blob>
}
