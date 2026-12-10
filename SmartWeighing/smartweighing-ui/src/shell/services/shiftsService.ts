/* ==========================================================================
   Growth Enzyme WeighPOS — Shifts & Cash Reconciliation Service
   Desktop WebView2 / Loopback HTTP SQLite bridge (zero localStorage fallback).
   ========================================================================== */

import {
  DesktopHttpDomainError,
  type DesktopHttpOptions,
  fetchDesktopApiJson,
  normalizeDesktopBaseUrl,
} from '../desktopApi'
import { callDotnet, isDesktop } from '../../webview'
import { type PosStorageMode, rupeesToPaise } from './posCheckoutService'

export type ShiftStorageMode = PosStorageMode
export type CashMovementType = 'cash_in' | 'cash_out'

export interface CashMovementDto {
  id: string
  shiftId: string
  idempotencyKey: string
  movementType: CashMovementType
  amount: number
  reason: string
  createdAt: string
}

export interface ShiftDto {
  id: string
  shiftNumber: string
  openIdempotencyKey: string
  closeIdempotencyKey: string | null
  openedBy: string
  openingCash: number
  openingNote: string
  status: 'open' | 'closed'
  version: number
  cashSales: number
  upiSales: number
  cardSales: number
  cashRefunds: number
  upiRefunds: number
  cardRefunds: number
  cashIn: number
  cashOut: number
  expectedCash: number
  countedCash: number | null
  discrepancy: number | null
  closingNote: string
  businessDate: string
  openedAt: string
  closedAt: string | null
  cashMovements: CashMovementDto[]
}

export interface OpenShiftRequest {
  idempotencyKey: string
  openingCash: number
  openedBy?: string
  openingNote?: string
}

export interface CashMovementRequest {
  idempotencyKey: string
  shiftId: string
  movementType: CashMovementType
  amount: number
  reason: string
}

export interface CloseShiftRequest {
  idempotencyKey: string
  shiftId: string
  expectedVersion?: number
  countedCash: number
  closingNote?: string
}

export interface ShiftResultDto {
  alreadyCommitted: boolean
  shift: ShiftDto
}

export interface CashMovementResultDto {
  alreadyCommitted: boolean
  movement: CashMovementDto
  shift: ShiftDto
}

export interface ShiftReconciliationPreview {
  expectedPaise: number
  countedPaise: number
  discrepancyPaise: number
  expectedCash: number
  countedCash: number
  discrepancy: number
  outcome: 'exact' | 'over' | 'short'
}

export interface MappedShiftError {
  kind:
    | 'already-open'
    | 'already-closed'
    | 'conflict-version'
    | 'conflict-request'
    | 'not-found'
    | 'validation'
    | 'bridge'
  message: string
}

export interface ShiftsService {
  readonly mode: ShiftStorageMode
  readonly isDesktopAvailable: boolean
  getActiveShift(): Promise<ShiftDto | null>
  listShifts(limit?: number): Promise<ShiftDto[]>
  getShift(idOrNumber: string): Promise<ShiftDto>
  openShift(input: OpenShiftRequest): Promise<ShiftResultDto>
  recordCashMovement(input: CashMovementRequest): Promise<CashMovementResultDto>
  closeShift(input: CloseShiftRequest): Promise<ShiftResultDto>
}

export function createShiftRequestId(prefix = 'shf'): string {
  const ts = Date.now().toString(36)
  const rand = Math.random().toString(36).slice(2, 8)
  return `${prefix}-${ts}-${rand}`
}

export function computeShiftReconciliationPreview(
  expectedCash: number,
  countedCash: number
): ShiftReconciliationPreview {
  const expectedPaise = rupeesToPaise(expectedCash)
  const countedPaise = rupeesToPaise(countedCash)
  const discrepancyPaise = countedPaise - expectedPaise
  const outcome: ShiftReconciliationPreview['outcome'] =
    discrepancyPaise === 0 ? 'exact' : discrepancyPaise > 0 ? 'over' : 'short'
  return {
    expectedPaise,
    countedPaise,
    discrepancyPaise,
    expectedCash: expectedPaise / 100,
    countedCash: countedPaise / 100,
    discrepancy: discrepancyPaise / 100,
    outcome,
  }
}

export function validateOpenShiftInput(openingCash: number): string | null {
  if (!Number.isFinite(openingCash) || openingCash < 0) {
    return 'Opening cash must be ₹0 or greater.'
  }
  return null
}

export function validateCashMovementInput(
  amount: number,
  reason: string
): string | null {
  if (!Number.isFinite(amount) || amount <= 0) {
    return 'Cash movement amount must be greater than ₹0.'
  }
  if (!reason || !reason.trim()) {
    return 'Enter a reason for the cash movement.'
  }
  return null
}

export function validateCloseShiftInput(countedCash: number): string | null {
  if (!Number.isFinite(countedCash) || countedCash < 0) {
    return 'Counted closing cash must be ₹0 or greater.'
  }
  return null
}

export function mapShiftError(err: unknown): MappedShiftError {
  const raw =
    err instanceof DesktopHttpDomainError
      ? err.message
      : err instanceof Error
        ? err.message
        : ''
  const trimmed = raw.trim()
  const idx = trimmed.indexOf(':')
  const code = idx >= 0 ? trimmed.slice(0, idx).trim() : trimmed
  const detail = idx >= 0 ? trimmed.slice(idx + 1).trim() : trimmed

  switch (code) {
    case 'SHIFT_ALREADY_OPEN':
      return {
        kind: 'already-open',
        message: detail || 'A shift is already open. Close it before opening another.',
      }
    case 'SHIFT_ALREADY_CLOSED':
      return {
        kind: 'already-closed',
        message: detail || 'This shift has already been closed.',
      }
    case 'CONFLICT_VERSION':
      return {
        kind: 'conflict-version',
        message: detail || 'Shift state changed concurrently. Reload before closing.',
      }
    case 'CONFLICT_REQUEST_ID':
      return {
        kind: 'conflict-request',
        message: detail || 'This shift request ID was already used with different values.',
      }
    case 'SHIFT_NOT_FOUND':
      return {
        kind: 'not-found',
        message: 'Shift was not found in SQLite.',
      }
    case 'INVALID_CASH_AMOUNT':
    case 'INVALID_MOVEMENT_TYPE':
    case 'INVALID_REASON':
    case 'INVALID_REQUEST_ID':
      return {
        kind: 'validation',
        message: detail || 'Shift inputs failed validation.',
      }
    default:
      return {
        kind: 'bridge',
        message: trimmed || 'Desktop SQLite shift request failed.',
      }
  }
}

export function createDesktopShiftsService(): ShiftsService {
  return {
    mode: 'desktop-webview',
    isDesktopAvailable: true,

    getActiveShift: async () => {
      const res = await callDotnet<{ shift: ShiftDto | null }>('pos.getActiveShift', {})
      return res?.shift ?? null
    },

    listShifts: async (limit = 50) => {
      const res = await callDotnet<{ shifts: ShiftDto[] }>('pos.listShifts', { limit })
      return Array.isArray(res?.shifts) ? res.shifts : []
    },

    getShift: async (idOrNumber: string) => {
      const res = await callDotnet<{ shift?: ShiftDto }>('pos.getShift', {
        id: idOrNumber.trim(),
      })
      if (!res?.shift) throw new Error('SHIFT_NOT_FOUND')
      return res.shift
    },

    openShift: async (input: OpenShiftRequest) =>
      callDotnet<ShiftResultDto>('pos.openShift', { shift: input }),

    recordCashMovement: async (input: CashMovementRequest) =>
      callDotnet<CashMovementResultDto>('pos.recordCashMovement', { movement: input }),

    closeShift: async (input: CloseShiftRequest) =>
      callDotnet<ShiftResultDto>('pos.closeShift', { close: input }),
  }
}

export function createHttpShiftsService(
  options: DesktopHttpOptions = {}
): ShiftsService {
  const baseUrl = normalizeDesktopBaseUrl(options.baseUrl)
  const fetchFn = options.fetchFn ?? fetch
  const timeoutMs = options.timeoutMs ?? 8000

  return {
    mode: 'browser-http',
    isDesktopAvailable: true,

    getActiveShift: async () => {
      const { data } = await fetchDesktopApiJson<{ shift: ShiftDto | null }>(
        baseUrl,
        '/api/pos/shifts/active',
        { method: 'GET', headers: { Accept: 'application/json' } },
        { fetchFn, timeoutMs }
      )
      return data?.shift ?? null
    },

    listShifts: async (limit = 50) => {
      const { data } = await fetchDesktopApiJson<{ shifts?: ShiftDto[] }>(
        baseUrl,
        `/api/pos/shifts?limit=${encodeURIComponent(String(limit))}`,
        { method: 'GET', headers: { Accept: 'application/json' } },
        { fetchFn, timeoutMs }
      )
      return Array.isArray(data?.shifts) ? data.shifts : []
    },

    getShift: async (idOrNumber: string) => {
      const { data } = await fetchDesktopApiJson<{ shift?: ShiftDto }>(
        baseUrl,
        `/api/pos/shifts/${encodeURIComponent(idOrNumber.trim())}`,
        { method: 'GET', headers: { Accept: 'application/json' } },
        { fetchFn, timeoutMs }
      )
      if (!data?.shift) throw new Error('SHIFT_NOT_FOUND')
      return data.shift
    },

    openShift: async (input: OpenShiftRequest) => {
      const { data } = await fetchDesktopApiJson<ShiftResultDto>(
        baseUrl,
        '/api/pos/shifts/open',
        {
          method: 'POST',
          headers: { Accept: 'application/json', 'Content-Type': 'application/json' },
          body: JSON.stringify({ shift: input }),
        },
        { fetchFn, timeoutMs }
      )
      return data
    },

    recordCashMovement: async (input: CashMovementRequest) => {
      const { data } = await fetchDesktopApiJson<CashMovementResultDto>(
        baseUrl,
        `/api/pos/shifts/${encodeURIComponent(input.shiftId.trim())}/cash-movements`,
        {
          method: 'POST',
          headers: { Accept: 'application/json', 'Content-Type': 'application/json' },
          body: JSON.stringify({ movement: input }),
        },
        { fetchFn, timeoutMs }
      )
      return data
    },

    closeShift: async (input: CloseShiftRequest) => {
      const { data } = await fetchDesktopApiJson<ShiftResultDto>(
        baseUrl,
        `/api/pos/shifts/${encodeURIComponent(input.shiftId.trim())}/close`,
        {
          method: 'POST',
          headers: { Accept: 'application/json', 'Content-Type': 'application/json' },
          body: JSON.stringify({ close: input }),
        },
        { fetchFn, timeoutMs }
      )
      return data
    },
  }
}

export function createUnavailableShiftsService(apiError?: string | null): ShiftsService {
  const reason =
    apiError?.trim() ||
    'SmartWeighing.Desktop must be running on this machine to open, track, or reconcile cash shifts in SQLite.'

  return {
    mode: 'desktop-unavailable',
    isDesktopAvailable: false,

    getActiveShift: async () => {
      throw new Error(reason)
    },
    listShifts: async () => {
      throw new Error(reason)
    },
    getShift: async () => {
      throw new Error(reason)
    },
    openShift: async () => {
      throw new Error(reason)
    },
    recordCashMovement: async () => {
      throw new Error(reason)
    },
    closeShift: async () => {
      throw new Error(reason)
    },
  }
}

export function createShiftsServiceForMode(
  mode: ShiftStorageMode,
  apiError?: string | null,
  options: DesktopHttpOptions = {}
): ShiftsService {
  if (mode === 'desktop-webview' && isDesktop()) {
    return createDesktopShiftsService()
  }
  if (mode === 'desktop-webview') {
    return createDesktopShiftsService()
  }
  if (mode === 'browser-http') {
    return createHttpShiftsService(options)
  }
  return createUnavailableShiftsService(apiError)
}
