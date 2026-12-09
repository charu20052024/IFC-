/* ==========================================================================
   Growth Enzyme WeighPOS — Opening Stock Service
   Pure validation + trusted WebView2 desktop bridge client for
   PurchaseStore.PostOpeningStock.
   ========================================================================== */

import { callDotnet, isDesktop } from '../../../webview'
import type {
  OpeningStockDraftInput,
  OpeningStockMovementDto,
  OpeningStockPostResult,
  OpeningStockProductInfo,
  OpeningStockValidation,
} from '../types/openingStock'

export function createOpeningRequestId(): string {
  const ts = Date.now().toString(36)
  const rand = Math.random().toString(36).slice(2, 8)
  return `open-${ts}-${rand}`
}

export function todayLocalIsoDate(now: Date = new Date()): string {
  const year = now.getFullYear()
  const month = String(now.getMonth() + 1).padStart(2, '0')
  const day = String(now.getDate()).padStart(2, '0')
  return `${year}-${month}-${day}`
}

export function isValidIsoDate(raw: string): boolean {
  const trimmed = raw.trim()
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(trimmed)
  if (!match) return false

  const year = Number(match[1])
  const month = Number(match[2])
  const day = Number(match[3])
  const probe = new Date(Date.UTC(year, month - 1, day))
  return (
    probe.getUTCFullYear() === year &&
    probe.getUTCMonth() === month - 1 &&
    probe.getUTCDate() === day
  )
}

export function isExpiredDate(expiryDate: string, todayIso = todayLocalIsoDate()): boolean {
  const trimmed = expiryDate.trim()
  return Boolean(trimmed) && isValidIsoDate(trimmed) && trimmed < todayIso
}

export function normalizeOpeningStockPayload(
  input: OpeningStockDraftInput,
  product: OpeningStockProductInfo
): OpeningStockDraftInput {
  const sourceDoc = input.sourceDocumentId?.trim()
  return {
    requestId: input.requestId.trim(),
    productId: product.id,
    quantity: input.quantity,
    unitCost: input.unitCost,
    reason: input.reason.trim(),
    batchNumber: product.batchTracking ? input.batchNumber.trim() : '',
    expiryDate: product.expiryTracking ? input.expiryDate.trim() : '',
    ...(sourceDoc ? { sourceDocumentId: sourceDoc } : {}),
  }
}

export function validateOpeningStockInput(
  input: OpeningStockDraftInput,
  product: OpeningStockProductInfo | undefined
): OpeningStockValidation {
  const fieldErrors: Record<string, string> = {}

  if (!input.requestId || !input.requestId.trim()) {
    fieldErrors.requestId = 'Request ID is required before posting'
  }

  if (!input.productId.trim() || !product) {
    fieldErrors.productId = 'Select an existing product'
  }

  if (!Number.isFinite(input.quantity) || input.quantity <= 0) {
    fieldErrors.quantity = 'Enter an opening quantity greater than 0'
  }

  if (!Number.isFinite(input.unitCost) || input.unitCost < 0) {
    fieldErrors.unitCost = 'Unit cost cannot be negative'
  }

  if (!input.reason.trim()) {
    fieldErrors.reason = 'Enter a reason for this opening balance entry'
  }

  if (product) {
    if (product.batchTracking && !input.batchNumber.trim()) {
      fieldErrors.batchNumber = 'Batch number is required for batch-tracked products'
    }

    if (product.expiryTracking) {
      const expiry = input.expiryDate.trim()
      if (!expiry) {
        fieldErrors.expiryDate = 'Expiry date is required for expiry-tracked products'
      } else if (!isValidIsoDate(expiry)) {
        fieldErrors.expiryDate = 'Enter a valid expiry date (YYYY-MM-DD)'
      }
    }
  }

  const summary = Object.values(fieldErrors)
  return {
    valid: summary.length === 0,
    fieldErrors,
    summary,
  }
}

export interface MappedOpeningBridgeError {
  kind: 'conflict' | 'validation' | 'bridge'
  message: string
  fieldErrors: Record<string, string>
}

export function mapOpeningBridgeError(rawMessage: string): MappedOpeningBridgeError {
  const trimmed = rawMessage.trim()
  const colonIdx = trimmed.indexOf(':')
  const code = colonIdx > 0 ? trimmed.slice(0, colonIdx) : ''
  const detail = colonIdx > 0 ? trimmed.slice(colonIdx + 1).trim() : trimmed

  if (code === 'CONFLICT_REQUEST_ID') {
    return {
      kind: 'conflict',
      message:
        'This request ID was already committed with different opening stock data. Stock was not modified. Generate a new request ID if you intend to post a separate opening entry.',
      fieldErrors: { requestId: detail || 'Request ID conflict' },
    }
  }

  const fieldByCode: Record<string, string> = {
    INVALID_REQUEST_ID: 'requestId',
    INVALID_PRODUCT: 'productId',
    PRODUCT_NOT_FOUND: 'productId',
    INVALID_QUANTITY: 'quantity',
    INVALID_COST: 'unitCost',
    INVALID_REASON: 'reason',
    INVALID_BATCH_NUMBER: 'batchNumber',
    INVALID_EXPIRY_DATE: 'expiryDate',
  }

  const field = fieldByCode[code]
  if (field) {
    return {
      kind: 'validation',
      message: detail || trimmed,
      fieldErrors: { [field]: detail || trimmed },
    }
  }

  return {
    kind: 'bridge',
    message: trimmed || 'Desktop bridge call failed',
    fieldErrors: {},
  }
}

export type OpeningPostOutcome =
  | { ok: true; result: OpeningStockPostResult }
  | { ok: false; error: MappedOpeningBridgeError }

export interface OpeningStockService {
  readonly isDesktopAvailable: boolean
  listOpeningMovements: (productId?: string) => Promise<OpeningStockMovementDto[]>
  postOpeningStock: (
    input: OpeningStockDraftInput,
    product: OpeningStockProductInfo
  ) => Promise<OpeningPostOutcome>
}

export interface DesktopOpeningStockServiceOptions {
  invokeDotnet?: typeof callDotnet
  desktopCheck?: () => boolean
}

export function createDesktopOpeningStockService(
  options: DesktopOpeningStockServiceOptions = {}
): OpeningStockService {
  const invoke = options.invokeDotnet ?? callDotnet
  const checkDesktop = options.desktopCheck ?? isDesktop

  return {
    get isDesktopAvailable() {
      return checkDesktop()
    },

    listOpeningMovements: async (productId?: string) => {
      if (!checkDesktop()) {
        throw new Error('Opening stock ledger requires the SmartWeighing desktop application.')
      }
      const res = await invoke<{ movements?: OpeningStockMovementDto[] }>(
        'inventory.listOpeningMovements',
        productId ? { productId, limit: 25 } : { limit: 25 }
      )
      return Array.isArray(res?.movements) ? res.movements : []
    },

    postOpeningStock: async (input, product) => {
      if (!checkDesktop()) {
        return {
          ok: false,
          error: {
            kind: 'bridge',
            message:
              'Opening stock ledger posting is only available inside SmartWeighing.Desktop.',
            fieldErrors: {},
          },
        }
      }

      const normalized = normalizeOpeningStockPayload(input, product)
      try {
        const result = await invoke<OpeningStockPostResult>(
          'inventory.postOpeningStock',
          { openingStock: normalized }
        )
        return { ok: true, result }
      } catch (err) {
        const raw = err instanceof Error ? err.message : 'Desktop bridge call failed'
        return { ok: false, error: mapOpeningBridgeError(raw) }
      }
    },
  }
}
