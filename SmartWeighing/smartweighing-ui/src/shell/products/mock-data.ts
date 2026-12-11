/* ==========================================================================
   Growth Enzyme WeighPOS — Product Data & Service
   Desktop: SQLite via WebView bridge (persists across refresh).
   Browser: localStorage (persists across refresh). Seeds demo catalogue once.
   ========================================================================== */

import { isDesktop, callDotnet } from '../../webview'
import {
  DEFAULT_DESKTOP_API_BASE_URL,
  fetchDesktopApiJson,
  normalizeDesktopBaseUrl,
} from '../desktopApi'
import type {
  Product,
  ProductConflicts,
  ProductDraft,
  ProductFilter,
  ProductService,
  ProductSort,
  ProductStats,
} from './types'

export const MOCK_CATEGORIES = [
  'Vegetables',
  'Fruits',
  'Groceries',
  'Dairy',
  'Dry Fruits',
  'Beverages',
]
export const MOCK_BRANDS = [
  'FreshFarm',
  'DailyNeed',
  'PureGold',
  'Homely',
  'NatureBest',
]
export const MOCK_UNITS = ['kg', 'g', 'piece', 'pack', 'litre', 'ml']
export const MOCK_TAX_CATEGORIES: { value: 'inclusive' | 'exclusive'; label: string }[] = [
  { value: 'inclusive', label: 'Tax Inclusive' },
  { value: 'exclusive', label: 'Tax Exclusive' },
]
export const MOCK_SUPPLIERS = [
  { id: 's001', name: 'Green Valley Farms' },
  { id: 's002', name: 'Hillside Orchards' },
  { id: 's003', name: 'Royal Grains' },
  { id: 's004', name: 'Coastal Nuts' },
  { id: 's005', name: 'Green Dairy' },
]

const CATEGORY_PREFIX: Record<string, string> = {
  Vegetables: 'VEG',
  Fruits: 'FRU',
  Groceries: 'GRC',
  Dairy: 'DAI',
  'Dry Fruits': 'DRY',
  Beverages: 'BEV',
}

/** PLU band per category: Fruits → 2000+n (2001, 2002, …). */
const CATEGORY_PLU_BASE: Record<string, number> = {
  Vegetables: 1000,
  Fruits: 2000,
  Groceries: 3000,
  'Dry Fruits': 4000,
  Dairy: 5000,
  Bakery: 6000,
  Meat: 7000,
  Beverages: 8000,
}

/** CATEGORY_PREFIX + SEQUENCE — e.g. FRU003, VEG001. */
export function categoryPrefix(category: string): string {
  const mapped = CATEGORY_PREFIX[category.trim()]
  if (mapped) return mapped
  const letters = category.replace(/[^A-Za-z0-9]/g, '').toUpperCase()
  if (letters.length >= 3) return letters.slice(0, 3)
  if (letters.length > 0) return letters
  return 'PRD'
}

export function categoryPluBase(category: string): number {
  return CATEGORY_PLU_BASE[category.trim()] ?? 9000
}

/** Lowest free sequence for the category — deleted codes are refilled. */
export function nextFreeCodes(
  category: string,
  existing: { sku: string; plu: string }[]
): { sku: string; plu: string } {
  const prefix = categoryPrefix(category)
  const pluBase = categoryPluBase(category)
  const used = new Set<number>()
  const usedPlu = new Set(existing.map((p) => p.plu.trim()))
  const re = new RegExp(`^${prefix}-?(\\d+)$`, 'i')
  for (const p of existing) {
    const m = p.sku.trim().match(re)
    if (m) {
      const n = Number(m[1])
      if (Number.isFinite(n)) used.add(n)
    }
  }
  for (let seq = 1; seq <= 999; seq++) {
    if (used.has(seq)) continue
    const plu = String(pluBase + seq)
    if (pluBase + seq < 1000 || pluBase + seq > 9999) continue
    if (usedPlu.has(plu)) continue
    return {
      sku: `${prefix}${String(seq).padStart(3, '0')}`,
      plu,
    }
  }
  throw new Error(`No free SKU/PLU slot for category '${category}'`)
}

/** Scale window: 4 digits 1000–9999. */
export function validatePluFormat(plu: string): string | null {
  const t = plu.trim()
  if (!t) return 'PLU is required'
  if (!/^\d+$/.test(t)) return 'PLU must be numeric (digits only)'
  if (t.length < 4 || t.length > 5) return 'PLU must be 4 digits (1000–9999) for scale compatibility'
  const n = Number(t)
  if (n < 1000 || n > 9999) return 'PLU must be between 1000 and 9999 for scale compatibility'
  return null
}

export function validateSkuFormat(sku: string): string | null {
  const t = sku.trim()
  if (!t) return 'SKU is required'
  if (!/^[A-Z0-9]{2,10}\d{3}$/.test(t)) return 'SKU format is PREFIX000 (e.g. FRU003)'
  return null
}

const MOCK_PRODUCTS: Product[] = [
  {
    id: 'p001',
    internalId: 'INT-0001',
    nameEn: 'Tomato',
    nameTamil: 'தக்காளி',
    shortLabel: 'TOMATO',
    sku: 'VEG001',
    plu: '1001',
    brand: 'FreshFarm',
    category: 'Vegetables',
    description: 'Fresh ripe tomatoes',
    isFavorite: true,
    isActive: true,
    images: [{ id: 'img1', url: null, alt: 'Tomato', isPrimary: true }],
    barcodes: [
      { id: 'b1', type: 'plu', value: '1001', isPrimary: true },
      { id: 'b2', type: 'ean', value: '8901234567890', isPrimary: false },
    ],
    sellMode: 'weight',
    unit: 'kg',
    pricingBaseQty: 1,
    minSaleQty: 0.1,
    maxSaleQty: 50,
    weightModeApprovedTare: 0.01,
    purchaseCost: 40,
    sellingPrice: 60,
    mrp: 65,
    taxCategory: 'inclusive',
    hsnCode: '0701',
    reorderThreshold: 20,
    openingStock: 100,
    batchTracking: false,
    expiryTracking: false,
    minStockAlert: 10,
    maxStockAlert: 200,
    supplierMapping: {
      supplierId: 's001',
      supplierName: 'Green Valley Farms',
      supplierProductCode: 'GVF-TOM-001',
      purchaseReference: 'PO-2024-001',
    },
    currentStock: 85,
    createdAt: '2024-11-01T10:00:00Z',
    updatedAt: '2024-11-15T14:30:00Z',
  },
  {
    id: 'p002',
    internalId: 'INT-0002',
    nameEn: 'Onion',
    nameTamil: 'வெங்காயம்',
    shortLabel: 'ONION',
    sku: 'VEG002',
    plu: '1002',
    brand: 'FreshFarm',
    category: 'Vegetables',
    description: 'Fresh red onions',
    isFavorite: true,
    isActive: true,
    images: [{ id: 'img2', url: null, alt: 'Onion', isPrimary: true }],
    barcodes: [
      { id: 'b3', type: 'plu', value: '1002', isPrimary: true },
      { id: 'b4', type: 'ean', value: '8901234567891', isPrimary: false },
    ],
    sellMode: 'weight',
    unit: 'kg',
    pricingBaseQty: 1,
    minSaleQty: 0.1,
    maxSaleQty: 50,
    weightModeApprovedTare: 0.01,
    purchaseCost: 30,
    sellingPrice: 45,
    mrp: 50,
    taxCategory: 'inclusive',
    hsnCode: '0703',
    reorderThreshold: 25,
    openingStock: 150,
    batchTracking: false,
    expiryTracking: false,
    minStockAlert: 15,
    maxStockAlert: 300,
    supplierMapping: {
      supplierId: 's001',
      supplierName: 'Green Valley Farms',
      supplierProductCode: 'GVF-ONI-001',
      purchaseReference: 'PO-2024-002',
    },
    currentStock: 120,
    createdAt: '2024-11-01T10:00:00Z',
    updatedAt: '2024-11-15T14:30:00Z',
  },
  {
    id: 'p003',
    internalId: 'INT-0003',
    nameEn: 'Apple',
    nameTamil: 'ஆப்பிள்',
    shortLabel: 'APPLE',
    sku: 'FRU001',
    plu: '2001',
    brand: 'NatureBest',
    category: 'Fruits',
    description: 'Fresh crisp apples',
    isFavorite: false,
    isActive: true,
    images: [{ id: 'img3', url: null, alt: 'Apple', isPrimary: true }],
    barcodes: [{ id: 'b5', type: 'plu', value: '2001', isPrimary: true }],
    sellMode: 'weight',
    unit: 'kg',
    pricingBaseQty: 1,
    minSaleQty: 0.1,
    maxSaleQty: 25,
    weightModeApprovedTare: 0.01,
    purchaseCost: 150,
    sellingPrice: 180,
    mrp: 190,
    taxCategory: 'inclusive',
    hsnCode: '0808',
    reorderThreshold: 15,
    openingStock: 80,
    batchTracking: false,
    expiryTracking: true,
    minStockAlert: 10,
    maxStockAlert: 150,
    supplierMapping: {
      supplierId: 's002',
      supplierName: 'Hillside Orchards',
      supplierProductCode: 'HSO-APL-001',
    },
    currentStock: 65,
    createdAt: '2024-11-02T11:00:00Z',
    updatedAt: '2024-11-16T09:15:00Z',
  },
  {
    id: 'p004',
    internalId: 'INT-0004',
    nameEn: 'Basmati Rice',
    nameTamil: 'பசுமதி அரிசி',
    shortLabel: 'BASMATI',
    sku: 'GRC001',
    plu: '3001',
    brand: 'PureGold',
    category: 'Groceries',
    description: 'Long grain basmati rice',
    isFavorite: true,
    isActive: true,
    images: [{ id: 'img4', url: null, alt: 'Basmati Rice', isPrimary: true }],
    barcodes: [
      { id: 'b6', type: 'plu', value: '3001', isPrimary: true },
      { id: 'b7', type: 'ean', value: '8901234567892', isPrimary: false },
    ],
    sellMode: 'count',
    unit: 'pack',
    pricingBaseQty: 1,
    minSaleQty: 1,
    maxSaleQty: 100,
    purchaseCost: 100,
    sellingPrice: 120,
    mrp: 125,
    taxCategory: 'inclusive',
    hsnCode: '1006',
    reorderThreshold: 30,
    openingStock: 200,
    batchTracking: true,
    expiryTracking: false,
    minStockAlert: 20,
    maxStockAlert: 500,
    supplierMapping: {
      supplierId: 's003',
      supplierName: 'Royal Grains',
      supplierProductCode: 'RG-BAS-001',
    },
    currentStock: 180,
    createdAt: '2024-11-03T09:00:00Z',
    updatedAt: '2024-11-14T16:45:00Z',
  },
  {
    id: 'p005',
    internalId: 'INT-0005',
    nameEn: 'Cashew',
    nameTamil: 'முந்திரி',
    shortLabel: 'CASHEW',
    sku: 'DRY001',
    plu: '4001',
    brand: 'Homely',
    category: 'Dry Fruits',
    description: 'Premium cashew nuts',
    isFavorite: false,
    isActive: true,
    images: [{ id: 'img5', url: null, alt: 'Cashew', isPrimary: true }],
    barcodes: [{ id: 'b8', type: 'plu', value: '4001', isPrimary: true }],
    sellMode: 'weight',
    unit: 'kg',
    pricingBaseQty: 1,
    minSaleQty: 0.05,
    maxSaleQty: 10,
    weightModeApprovedTare: 0.005,
    purchaseCost: 700,
    sellingPrice: 850,
    mrp: 890,
    taxCategory: 'inclusive',
    hsnCode: '0801',
    reorderThreshold: 5,
    openingStock: 30,
    batchTracking: false,
    expiryTracking: true,
    minStockAlert: 3,
    maxStockAlert: 60,
    supplierMapping: {
      supplierId: 's004',
      supplierName: 'Coastal Nuts',
      supplierProductCode: 'CN-CAS-001',
    },
    currentStock: 22,
    createdAt: '2024-11-04T12:00:00Z',
    updatedAt: '2024-11-13T11:20:00Z',
  },
  {
    id: 'p006',
    internalId: 'INT-0006',
    nameEn: 'Milk',
    nameTamil: 'பால்',
    shortLabel: 'MILK',
    sku: 'DAI001',
    plu: '5001',
    brand: 'DailyNeed',
    category: 'Dairy',
    description: 'Fresh toned milk',
    isFavorite: false,
    isActive: true,
    images: [{ id: 'img6', url: null, alt: 'Milk', isPrimary: true }],
    barcodes: [{ id: 'b9', type: 'plu', value: '5001', isPrimary: true }],
    sellMode: 'prepack',
    unit: 'pack',
    pricingBaseQty: 1,
    minSaleQty: 1,
    maxSaleQty: 20,
    prepackWeight: 1,
    prepackUnit: 'litre',
    pricePerPack: 32,
    nonScaleConversion: { factor: 1, baseUnit: 'litre' },
    purchaseCost: 28,
    sellingPrice: 32,
    mrp: 34,
    taxCategory: 'exclusive',
    hsnCode: '0401',
    reorderThreshold: 50,
    openingStock: 100,
    batchTracking: false,
    expiryTracking: true,
    minStockAlert: 20,
    maxStockAlert: 200,
    supplierMapping: {
      supplierId: 's005',
      supplierName: 'Green Dairy',
      supplierProductCode: 'GD-MLK-001',
    },
    currentStock: 90,
    createdAt: '2024-11-05T08:00:00Z',
    updatedAt: '2024-11-17T07:30:00Z',
  },
  {
    id: 'p007',
    internalId: 'INT-0007',
    nameEn: 'Potato',
    nameTamil: 'உருளைகிழங்கு',
    shortLabel: 'POTATO',
    sku: 'VEG003',
    plu: '1003',
    brand: 'FreshFarm',
    category: 'Vegetables',
    description: 'Fresh potatoes',
    isFavorite: false,
    isActive: true,
    images: [{ id: 'img7', url: null, alt: 'Potato', isPrimary: true }],
    barcodes: [{ id: 'b10', type: 'plu', value: '1003', isPrimary: true }],
    sellMode: 'weight',
    unit: 'kg',
    pricingBaseQty: 1,
    minSaleQty: 0.1,
    maxSaleQty: 50,
    weightModeApprovedTare: 0.01,
    purchaseCost: 25,
    sellingPrice: 35,
    mrp: 40,
    taxCategory: 'inclusive',
    hsnCode: '0701',
    reorderThreshold: 30,
    openingStock: 200,
    batchTracking: false,
    expiryTracking: false,
    minStockAlert: 20,
    maxStockAlert: 400,
    supplierMapping: {
      supplierId: 's001',
      supplierName: 'Green Valley Farms',
      supplierProductCode: 'GVF-POT-001',
    },
    currentStock: 160,
    createdAt: '2024-11-06T10:00:00Z',
    updatedAt: '2024-11-14T15:00:00Z',
  },
  {
    id: 'p008',
    internalId: 'INT-0008',
    nameEn: 'Sugar',
    nameTamil: 'சர்க்கரை',
    shortLabel: 'SUGAR',
    sku: 'GRC002',
    plu: '3002',
    brand: 'PureGold',
    category: 'Groceries',
    description: 'Refined sugar',
    isFavorite: false,
    isActive: true,
    images: [{ id: 'img8', url: null, alt: 'Sugar', isPrimary: true }],
    barcodes: [{ id: 'b11', type: 'plu', value: '3002', isPrimary: true }],
    sellMode: 'count',
    unit: 'pack',
    pricingBaseQty: 1,
    minSaleQty: 1,
    maxSaleQty: 100,
    purchaseCost: 40,
    sellingPrice: 48,
    mrp: 50,
    taxCategory: 'inclusive',
    hsnCode: '1701',
    reorderThreshold: 40,
    openingStock: 150,
    batchTracking: false,
    expiryTracking: false,
    minStockAlert: 25,
    maxStockAlert: 300,
    supplierMapping: {
      supplierId: 's003',
      supplierName: 'Royal Grains',
      supplierProductCode: 'RG-SUG-001',
    },
    currentStock: 130,
    createdAt: '2024-11-07T11:00:00Z',
    updatedAt: '2024-11-16T10:00:00Z',
  },
]

/** Compact seed for the remaining demo catalogue (shared with POS). */
function seedProduct(
  n: number,
  nameEn: string,
  shortLabel: string,
  sku: string,
  plu: string,
  category: string,
  brand: string,
  unit: string,
  cost: number,
  price: number,
  extra: Partial<Product> = {}
): Product {
  const now = '2024-11-08T10:00:00Z'
  return {
    id: `p${String(n).padStart(3, '0')}`,
    internalId: `INT-${String(n).padStart(4, '0')}`,
    nameEn,
    shortLabel,
    sku,
    plu,
    brand,
    category,
    isFavorite: false,
    isActive: true,
    images: [{ id: `img${n}`, url: null, alt: nameEn, isPrimary: true }],
    barcodes: [{ id: `b${n}`, type: 'plu', value: plu, isPrimary: true }],
    sellMode: unit === 'kg' || unit === 'g' ? 'weight' : 'count',
    unit,
    pricingBaseQty: 1,
    minSaleQty: unit === 'kg' || unit === 'g' ? 0.1 : 1,
    maxSaleQty: 100,
    purchaseCost: cost,
    sellingPrice: price,
    mrp: Math.round(price * 1.1),
    taxCategory: 'inclusive',
    reorderThreshold: 20,
    openingStock: 100,
    batchTracking: false,
    expiryTracking: false,
    currentStock: 80,
    createdAt: now,
    updatedAt: now,
    ...extra,
  }
}

const EXTRA_SEED: Product[] = [
  seedProduct(9, 'Banana', 'BANANA', 'FRU002', '2002', 'Fruits', 'FreshFarm', 'kg', 50, 65),
  seedProduct(10, 'Carrot', 'CARROT', 'VEG004', '1004', 'Vegetables', 'FreshFarm', 'kg', 35, 55),
  seedProduct(11, 'Spinach', 'SPINACH', 'VEG005', '1005', 'Vegetables', 'FreshFarm', 'kg', 15, 25),
  seedProduct(12, 'Cucumber', 'CUCUMBER', 'VEG006', '1006', 'Vegetables', 'FreshFarm', 'kg', 25, 40),
  seedProduct(13, 'Curd', 'CURD', 'DAI002', '5002', 'Dairy', 'DailyNeed', 'pack', 28, 38, {
    sellMode: 'prepack',
    prepackWeight: 500,
    prepackUnit: 'g',
    pricePerPack: 38,
  }),
  seedProduct(14, 'Eggs', 'EGGS', 'DAI003', '5003', 'Dairy', 'DailyNeed', 'piece', 5, 8),
  seedProduct(15, 'Paneer', 'PANEER', 'DAI004', '5004', 'Dairy', 'DailyNeed', 'pack', 80, 100),
  seedProduct(16, 'Butter', 'BUTTER', 'DAI005', '5005', 'Dairy', 'DailyNeed', 'pack', 45, 60),
  seedProduct(17, 'Bread', 'BREAD', 'GRC003', '6001', 'Groceries', 'Homely', 'pack', 32, 42),
  seedProduct(18, 'Wheat Bread', 'WHEATBRD', 'GRC004', '6002', 'Groceries', 'Homely', 'pack', 40, 52),
  seedProduct(19, 'Croissant', 'CROISSANT', 'GRC005', '6003', 'Groceries', 'Homely', 'piece', 30, 45),
  seedProduct(20, 'Chicken', 'CHICKEN', 'GRC006', '7001', 'Groceries', 'NatureBest', 'kg', 240, 320),
  seedProduct(21, 'Chicken Mince', 'CHKMINCE', 'GRC007', '7002', 'Groceries', 'NatureBest', 'kg', 220, 290),
  seedProduct(22, 'Fish', 'FISH', 'GRC008', '7003', 'Groceries', 'NatureBest', 'kg', 180, 240),
  seedProduct(23, 'Raw Rice', 'RAWRICE', 'GRC009', '3003', 'Groceries', 'PureGold', 'kg', 50, 70),
  seedProduct(24, 'Pasta', 'PASTA', 'GRC010', '3004', 'Groceries', 'PureGold', 'pack', 70, 95),
  seedProduct(25, 'Sunflower Oil', 'SUNOIL', 'GRC011', '3005', 'Groceries', 'PureGold', 'litre', 120, 160),
  seedProduct(26, 'Tea', 'TEA', 'BEV001', '8001', 'Beverages', 'DailyNeed', 'pack', 90, 120),
  seedProduct(27, 'Coffee', 'COFFEE', 'BEV002', '8002', 'Beverages', 'DailyNeed', 'pack', 140, 180),
  seedProduct(28, 'Orange Juice', 'ORJUICE', 'BEV003', '8003', 'Beverages', 'NatureBest', 'litre', 70, 95),
  seedProduct(29, 'Soda', 'SODA', 'BEV004', '8004', 'Beverages', 'Homely', 'pack', 25, 40),
]

const SEED_PRODUCTS: Product[] = [...MOCK_PRODUCTS, ...EXTRA_SEED].map((p) => ({ ...p }))

export const BROWSER_SEED_FLAG_KEY = 'weighpos-catalogue-seeded-v1'
export const DESKTOP_SEED_FLAG_KEY = 'weighpos-desktop-catalogue-seeded-v1'

let products: Product[] = []
let idCounter = 0
let internalCounter = 0
let loadPromise: Promise<void> | null = null

function mapHttpProduct(raw: Record<string, unknown>): Product {
  const id = String(raw.id ?? '')
  const sku = String(raw.sku ?? '')
  const sellModeRaw = String(raw.sellMode ?? 'weight')
  const sellMode =
    sellModeRaw === 'count' || sellModeRaw === 'prepack' ? sellModeRaw : 'weight'
  const currentStock =
    typeof raw.currentStock === 'number' && Number.isFinite(raw.currentStock)
      ? raw.currentStock
      : 0
  const sellableStock =
    typeof raw.sellableStock === 'number' && Number.isFinite(raw.sellableStock)
      ? raw.sellableStock
      : currentStock
  const expiredStock =
    typeof raw.expiredStock === 'number' && Number.isFinite(raw.expiredStock)
      ? raw.expiredStock
      : 0

  return {
    id,
    internalId: typeof raw.internalId === 'string' && raw.internalId ? raw.internalId : sku || id,
    nameEn: String(raw.nameEn ?? ''),
    nameTamil: typeof raw.nameTamil === 'string' ? raw.nameTamil : undefined,
    shortLabel: String(raw.shortLabel ?? raw.nameEn ?? ''),
    sku,
    plu: String(raw.plu ?? ''),
    brand: typeof raw.brand === 'string' ? raw.brand : '',
    category: String(raw.category ?? ''),
    description: typeof raw.description === 'string' ? raw.description : undefined,
    isFavorite: Boolean(raw.isFavorite),
    isActive: raw.isActive !== false,
    images: [],
    barcodes: Array.isArray(raw.barcodes) ? (raw.barcodes as Product['barcodes']) : [],
    sellMode,
    unit: String(raw.unit ?? 'kg'),
    pricingBaseQty:
      typeof raw.pricingBaseQty === 'number' && Number.isFinite(raw.pricingBaseQty)
        ? raw.pricingBaseQty
        : 1,
    prepackWeight:
      typeof raw.prepackWeight === 'number' && Number.isFinite(raw.prepackWeight)
        ? raw.prepackWeight
        : undefined,
    prepackUnit: typeof raw.prepackUnit === 'string' ? raw.prepackUnit : undefined,
    pricePerPack:
      typeof raw.pricePerPack === 'number' && Number.isFinite(raw.pricePerPack)
        ? raw.pricePerPack
        : undefined,
    minSaleQty: 0.1,
    purchaseCost:
      typeof raw.purchaseCost === 'number' && Number.isFinite(raw.purchaseCost)
        ? raw.purchaseCost
        : 0,
    sellingPrice:
      typeof raw.sellingPrice === 'number' && Number.isFinite(raw.sellingPrice)
        ? raw.sellingPrice
        : 0,
    sellingPricePaise:
      typeof raw.sellingPricePaise === 'number' && Number.isSafeInteger(raw.sellingPricePaise)
        ? raw.sellingPricePaise
        : undefined,
    taxCategory: 'exclusive',
    reorderThreshold: 0,
    batchTracking: Boolean(raw.batchTracking),
    expiryTracking: Boolean(raw.expiryTracking),
    currentStock,
    sellableStock,
    expiredStock,
    createdAt: '',
    updatedAt: '',
  }
}

function syncCounters(): void {
  let maxId = 0
  let maxInternal = 0
  for (const p of products) {
    const m = p.id.match(/(\d+)$/)
    if (m) {
      const n = Number(m[1])
      if (Number.isFinite(n) && n > maxId) maxId = n
    }
    const im = (p.internalId || '').match(/(\d+)$/)
    if (im) {
      const n = Number(im[1])
      if (Number.isFinite(n) && n > maxInternal) maxInternal = n
    }
  }
  idCounter = Math.max(idCounter, maxId)
  internalCounter = Math.max(internalCounter, maxInternal)
}

async function loadDesktop(): Promise<void> {
  const res = await callDotnet<{ products: Product[] }>('product.list')
  let list = Array.isArray(res.products) ? res.products : []

  // First run only: push the demo catalogue into SQLite once.
  const alreadySeeded = (() => {
    try {
      return localStorage.getItem(DESKTOP_SEED_FLAG_KEY) === '1'
    } catch {
      return false
    }
  })()

  if (list.length === 0 && !alreadySeeded) {
    let savedCount = 0
    for (const p of SEED_PRODUCTS) {
      const body: Record<string, unknown> = { ...p }
      delete body.id
      body.skuAuto = false
      body.pluAuto = false
      try {
        await callDotnet('product.save', { product: body })
        savedCount += 1
      } catch {
        // Skip conflicting seed row; keep going.
      }
    }
    const again = await callDotnet<{ products: Product[] }>('product.list')
    list = Array.isArray(again.products) ? again.products : []
    if (savedCount > 0 || list.length > 0) {
      try {
        localStorage.setItem(DESKTOP_SEED_FLAG_KEY, '1')
      } catch {
        // ignore
      }
    }
  }

  products = list
  syncCounters()
}

async function loadDesktopHttp(): Promise<void> {
  const baseUrl = normalizeDesktopBaseUrl(DEFAULT_DESKTOP_API_BASE_URL)
  const { data } = await fetchDesktopApiJson<{ products?: Record<string, unknown>[] }>(
    baseUrl,
    '/api/products',
    { method: 'GET', headers: { Accept: 'application/json' } },
    { fetchFn: fetch, timeoutMs: 4000 }
  )
  products = Array.isArray(data?.products) ? data.products.map(mapHttpProduct) : []
  syncCounters()
}

/** Load catalogue once per page session strictly from Desktop SQLite (WebView2 or HTTP API). */
function ensureLoaded(): Promise<void> {
  if (!loadPromise) {
    loadPromise = (isDesktop() ? loadDesktop() : loadDesktopHttp()).catch((err) => {
      loadPromise = null
      throw err
    })
  }
  return loadPromise
}

/**
 * Keeps desktop in-memory product cache aligned after an explicit ledger write
 * (e.g. Opening Stock, Wastage, Adjustment, POS Sale) so navigating back to
 * Products shows committed stock without stale cached balances.
 */
export function refreshDesktopProductStock(
  productId: string,
  currentStock: number,
  sellableStock?: number,
  expiredStock?: number
): void {
  products = products.map((p) =>
    p.id === productId
      ? {
          ...p,
          currentStock,
          ...(sellableStock !== undefined ? { sellableStock } : {}),
          ...(expiredStock !== undefined ? { expiredStock } : {}),
        }
      : p
  )
  loadPromise = null
}

export function invalidateDesktopProductCache(): void {
  products = []
  loadPromise = null
}

function stripAutoFlags(draft: ProductDraft | Product): Record<string, unknown> {
  const body = { ...(draft as unknown as Record<string, unknown>) }
  delete body.skuAuto
  delete body.pluAuto
  return body
}

const delay = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms))

const matchesFilter = (p: Product, filter: ProductFilter): boolean => {
  const search = filter.search.trim().toLowerCase()
  const matchesSearch =
    !search ||
    p.nameEn.toLowerCase().includes(search) ||
    (p.nameTamil ?? '').toLowerCase().includes(search) ||
    (p.shortLabel ?? '').toLowerCase().includes(search) ||
    p.sku.toLowerCase().includes(search) ||
    p.plu.includes(search) ||
    p.barcodes.some((b) => b.value.toLowerCase().includes(search))
  const matchesCategory = filter.category === 'all' || p.category === filter.category
  const matchesBrand = filter.brand === 'all' || p.brand === filter.brand
  const matchesSellMode = filter.sellMode === 'all' || p.sellMode === filter.sellMode
  const matchesStatus =
    filter.status === 'all' || p.isActive === (filter.status === 'active')
  const matchesFavorite =
    filter.favorite === 'all' || p.isFavorite === filter.favorite
  return (
    matchesSearch &&
    matchesCategory &&
    matchesBrand &&
    matchesSellMode &&
    matchesStatus &&
    matchesFavorite
  )
}

const sortValue = (p: Product, field: ProductSort['field']): string | number => {
  switch (field) {
    case 'name':
      return p.nameEn.toLowerCase()
    case 'stock':
      return p.sellableStock ?? p.currentStock ?? 0
    case 'expiredStock':
      return p.expiredStock ?? 0
    case 'status':
      return p.isActive ? 1 : 0
    case 'sellingPrice':
      return p.sellingPrice
    case 'sku':
      return p.sku
    case 'category':
      return p.category
    default:
      return p.nameEn.toLowerCase()
  }
}

const sortProducts = (list: Product[], sort: ProductSort): Product[] => {
  return [...list].sort((a, b) => {
    const aVal = sortValue(a, sort.field)
    const bVal = sortValue(b, sort.field)
    if (aVal < bVal) return sort.direction === 'asc' ? -1 : 1
    if (aVal > bVal) return sort.direction === 'asc' ? 1 : -1
    return 0
  })
}

export const productService: ProductService = {
  getProducts: async ({ filter, sort, pagination }) => {
    await ensureLoaded()
    await delay(80)
    const filtered = sortProducts(
      products.filter((p) => matchesFilter(p, filter)),
      sort
    )
    const total = filtered.length
    const start = (pagination.page - 1) * pagination.pageSize
    return { products: filtered.slice(start, start + pagination.pageSize), total }
  },

  listAll: async (filter) => {
    await ensureLoaded()
    await delay(40)
    const all: ProductFilter = {
      search: '',
      category: 'all',
      brand: 'all',
      sellMode: 'all',
      status: 'all',
      favorite: 'all',
      ...filter,
    }
    return products.filter((p) => matchesFilter(p, all))
  },

  getStats: async (filter) => {
    await ensureLoaded()
    await delay(30)
    const base: ProductFilter = {
      search: '',
      category: 'all',
      brand: 'all',
      sellMode: 'all',
      status: 'all',
      favorite: 'all',
      ...filter,
    }
    const scope = products.filter((p) => matchesFilter(p, base))
    const stats: ProductStats = {
      total: scope.length,
      active: scope.filter((p) => p.isActive).length,
      inactive: scope.filter((p) => !p.isActive).length,
      favorites: scope.filter((p) => p.isFavorite).length,
    }
    return stats
  },

  getProductById: async (id) => {
    await ensureLoaded()
    await delay(40)
    return products.find((p) => p.id === id) ?? null
  },

  getNextCodes: async (category) => {
    await ensureLoaded()
    if (isDesktop()) {
      return callDotnet<{ sku: string; plu: string }>('product.nextCodes', { category })
    }
    return nextFreeCodes(category, products)
  },

  checkConflicts: async ({ sku, plu, barcodeValues, excludeId }) => {
    await ensureLoaded()
    if (isDesktop()) {
      return callDotnet<ProductConflicts>('product.checkConflicts', {
        sku,
        plu,
        barcodeValues,
        excludeId,
      })
    }
    const cleanSku = sku.trim().toLowerCase()
    const cleanPlu = plu.trim()
    const values = barcodeValues.map((v) => v.trim()).filter(Boolean)
    const conflicts: ProductConflicts = { sku: false, plu: false, barcodes: [] }
    for (const p of products) {
      if (excludeId && p.id === excludeId) continue
      if (p.sku.trim().toLowerCase() === cleanSku) conflicts.sku = true
      if (p.plu.trim() === cleanPlu) conflicts.plu = true
      for (const value of values) {
        if (p.barcodes.some((b) => b.value.trim() === value)) {
          conflicts.barcodes.push(value)
        }
      }
    }
    conflicts.barcodes = Array.from(new Set(conflicts.barcodes))
    return conflicts
  },

  createProduct: async (draft) => {
    await ensureLoaded()

    if (!isDesktop()) {
      throw new Error('Product creation is only supported inside SmartWeighing Desktop.')
    }

    const skuAuto = draft.skuAuto ?? draft.sku.trim().length === 0
    const pluAuto = draft.pluAuto ?? draft.plu.trim().length === 0

    // Final allocation happens in the SQLite transaction.
    const body = {
      ...stripAutoFlags(draft),
      skuAuto,
      pluAuto,
      barcodes: draft.barcodes.map((b, i) =>
        i === 0 && !b.value.trim() && pluAuto
          ? { ...b, value: draft.plu.trim() || b.value }
          : b
      ),
    }
    const saved = await callDotnet<{ product: Product }>('product.save', {
      product: body,
    })
    products = [saved.product, ...products]
    syncCounters()
    return saved.product
  },

  createMany: async (drafts) => {
    await ensureLoaded()
    const created: Product[] = []
    for (const draft of drafts) {
      // Reuse createProduct so desktop validation stays consistent.
      // eslint-disable-next-line no-await-in-loop
      const p = await productService.createProduct(draft)
      created.push(p)
    }
    return created
  },

  updateProduct: async (id, updates) => {
    await ensureLoaded()
    if (!isDesktop()) {
      throw new Error('Product updates are only supported inside SmartWeighing Desktop.')
    }
    const idx = products.findIndex((p) => p.id === id)
    if (idx === -1) return null

    const merged: Product = {
      ...products[idx],
      ...updates,
      id: products[idx].id,
      internalId: products[idx].internalId,
      createdAt: products[idx].createdAt,
      updatedAt: new Date().toISOString(),
    }

    const saved = await callDotnet<{ product: Product }>('product.save', {
      product: stripAutoFlags(merged),
    })
    products = products.map((p, i) => (i === idx ? saved.product : p))
    return saved.product
  },

  deleteProduct: async (id) => {
    await ensureLoaded()
    if (!isDesktop()) {
      throw new Error('Product deletion is only supported inside SmartWeighing Desktop.')
    }
    const res = await callDotnet<{ deleted: boolean }>('product.delete', { id })
    const before = products.length
    products = products.filter((p) => p.id !== id)
    return res.deleted || products.length < before
  },

  exportProducts: async (rows) => {
    await delay(200)
    const headers = [
      'nameEn',
      'nameTamil',
      'shortLabel',
      'sku',
      'plu',
      'brand',
      'category',
      'sellMode',
      'unit',
      'purchaseCost',
      'sellingPrice',
      'mrp',
      'taxCategory',
      'hsnCode',
      'reorderThreshold',
      'currentStock',
      'isActive',
      'isFavorite',
    ]
    const escape = (v: unknown) => `"${String(v ?? '').replace(/"/g, '""')}"`
    const lines = rows.map((p) =>
      [
        p.nameEn,
        p.nameTamil ?? '',
        p.shortLabel,
        p.sku,
        p.plu,
        p.brand,
        p.category,
        p.sellMode,
        p.unit,
        p.purchaseCost,
        p.sellingPrice,
        p.mrp ?? '',
        p.taxCategory,
        p.hsnCode ?? '',
        p.reorderThreshold,
        p.currentStock ?? 0,
        p.isActive,
        p.isFavorite,
      ]
        .map(escape)
        .join(',')
    )
    const csv = '\uFEFF' + [headers.join(','), ...lines].join('\r\n')
    return new Blob([csv], { type: 'text/csv;charset=utf-8' })
  },
}
