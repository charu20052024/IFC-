import { createElement } from 'react'
import { renderToStaticMarkup } from 'react-dom/server'
import { describe, expect, it, vi } from 'vitest'
import ShiftDialog from '../components/ShiftDialog'
import {
  computeShiftReconciliationPreview,
  createDesktopShiftsService,
  createHttpShiftsService,
  createShiftsServiceForMode,
  createUnavailableShiftsService,
  mapShiftError,
  validateCashMovementInput,
  validateCloseShiftInput,
  validateOpenShiftInput,
  type ShiftDto,
} from './shiftsService'

const OPEN_SHIFT: ShiftDto = {
  id: 'shf-1',
  shiftNumber: 'SHF-0001',
  openIdempotencyKey: 'open-k1',
  closeIdempotencyKey: null,
  openedBy: 'Counter 01',
  openingCash: 500,
  openingNote: 'Morning float',
  status: 'open',
  version: 2,
  cashSales: 200,
  upiSales: 150,
  cardSales: 100,
  cashRefunds: 50,
  upiRefunds: 0,
  cardRefunds: 0,
  cashIn: 100,
  cashOut: 40,
  expectedCash: 710,
  countedCash: null,
  discrepancy: null,
  closingNote: '',
  businessDate: '2026-12-10',
  openedAt: '2026-12-10T09:00:00.000Z',
  closedAt: null,
  cashMovements: [
    {
      id: 'cmov-1',
      shiftId: 'shf-1',
      idempotencyKey: 'cmov-k1',
      movementType: 'cash_in',
      amount: 100,
      reason: 'Change coins',
      createdAt: '2026-12-10T09:15:00.000Z',
    },
  ],
}

const CLOSED_SHIFT: ShiftDto = {
  ...OPEN_SHIFT,
  id: 'shf-0',
  shiftNumber: 'SHF-0000',
  status: 'closed',
  countedCash: 695,
  discrepancy: -15,
  closingNote: 'Short ₹15',
  closedAt: '2026-12-09T21:00:00.000Z',
}

describe('shiftsService', () => {
  it('computes integer-paise cash reconciliation discrepancies and validates inputs', () => {
    expect(computeShiftReconciliationPreview(710.1, 710.1)).toEqual({
      expectedPaise: 71010,
      countedPaise: 71010,
      discrepancyPaise: 0,
      expectedCash: 710.1,
      countedCash: 710.1,
      discrepancy: 0,
      outcome: 'exact',
    })

    const over = computeShiftReconciliationPreview(710, 735.5)
    expect(over.outcome).toBe('over')
    expect(over.discrepancy).toBe(25.5)

    const short = computeShiftReconciliationPreview(710, 695)
    expect(short.outcome).toBe('short')
    expect(short.discrepancy).toBe(-15)

    expect(validateOpenShiftInput(-1)).toContain('₹0 or greater')
    expect(validateOpenShiftInput(0)).toBeNull()
    expect(validateCashMovementInput(0, 'Note')).toContain('greater than ₹0')
    expect(validateCashMovementInput(25, '  ')).toContain('reason')
    expect(validateCloseShiftInput(-5)).toContain('₹0 or greater')
  })

  it('dispatches WebView2 bridge operations via createDesktopShiftsService', async () => {
    const sent: string[] = []
    const originalWindow = (globalThis as unknown as { window?: unknown }).window
    ;(globalThis as unknown as { window: unknown }).window = {
      chrome: {
        webview: {
          addEventListener: (_ev: string, listener: (e: MessageEvent) => void) => {
            ;(globalThis as unknown as { __shfWv?: (e: MessageEvent) => void }).__shfWv = listener
          },
          postMessage: (raw: string) => {
            const parsed = JSON.parse(raw) as { type: string; payload: { requestId: string } }
            sent.push(parsed.type)
            const listener = (globalThis as unknown as { __shfWv?: (e: MessageEvent) => void }).__shfWv!
            listener({
              data: JSON.stringify({
                type: 'bridge.result',
                payload: {
                  requestId: parsed.payload.requestId,
                  ok: true,
                  data:
                    parsed.type === 'pos.listShifts'
                      ? { shifts: [OPEN_SHIFT, CLOSED_SHIFT] }
                      : parsed.type === 'pos.recordCashMovement'
                        ? { alreadyCommitted: false, movement: OPEN_SHIFT.cashMovements[0], shift: OPEN_SHIFT }
                        : { alreadyCommitted: false, shift: OPEN_SHIFT },
                },
              }),
            } as MessageEvent)
          },
        },
      },
    }

    try {
      const svc = createDesktopShiftsService()
      expect((await svc.getActiveShift())?.shiftNumber).toBe('SHF-0001')
      expect(await svc.listShifts()).toHaveLength(2)
      await svc.openShift({ idempotencyKey: 'o1', openingCash: 500 })
      await svc.recordCashMovement({
        idempotencyKey: 'm1',
        shiftId: 'shf-1',
        movementType: 'cash_in',
        amount: 100,
        reason: 'Float',
      })
      await svc.closeShift({
        idempotencyKey: 'c1',
        shiftId: 'shf-1',
        expectedVersion: 2,
        countedCash: 710,
      })
      expect(sent).toEqual([
        'pos.getActiveShift',
        'pos.listShifts',
        'pos.openShift',
        'pos.recordCashMovement',
        'pos.closeShift',
      ])
    } finally {
      if (originalWindow === undefined) {
        delete (globalThis as unknown as { window?: unknown }).window
      } else {
        ;(globalThis as unknown as { window?: unknown }).window = originalWindow
      }
      delete (globalThis as unknown as { __shfWv?: unknown }).__shfWv
    }
  })

  it('calls HTTP API routes, maps concurrency errors, and blocks when desktop unavailable', async () => {
    const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
      if (url.endsWith('/api/pos/shifts/active') && init?.method === 'GET') {
        return new Response(JSON.stringify({ shift: OPEN_SHIFT }), { status: 200 })
      }
      if (url.endsWith('/api/pos/shifts/open') && init?.method === 'POST') {
        return new Response(
          JSON.stringify({ ok: false, error: 'SHIFT_ALREADY_OPEN:Shift SHF-0001 is already open.' }),
          { status: 409 }
        )
      }
      if (url.endsWith('/api/pos/shifts/shf-1/close') && init?.method === 'POST') {
        return new Response(
          JSON.stringify({ alreadyCommitted: false, shift: CLOSED_SHIFT }),
          { status: 200 }
        )
      }
      return new Response(JSON.stringify({ ok: false, error: 'SHIFT_NOT_FOUND' }), { status: 404 })
    }) as unknown as typeof fetch

    const http = createHttpShiftsService({ fetchFn: fetchMock })
    expect((await http.getActiveShift())?.shiftNumber).toBe('SHF-0001')

    let dupErr: unknown = null
    try {
      await http.openShift({ idempotencyKey: 'o2', openingCash: 100 })
    } catch (err) {
      dupErr = err
    }
    expect(mapShiftError(dupErr).kind).toBe('already-open')

    const closed = await http.closeShift({
      idempotencyKey: 'c1',
      shiftId: 'shf-1',
      expectedVersion: 2,
      countedCash: 695,
    })
    expect(closed.shift.status).toBe('closed')
    expect(closed.shift.discrepancy).toBe(-15)

    const unavailable = createUnavailableShiftsService('Desktop offline')
    expect(unavailable.isDesktopAvailable).toBe(false)
    await expect(unavailable.openShift({ idempotencyKey: 'x', openingCash: 0 })).rejects.toThrow('Desktop offline')
    expect(createShiftsServiceForMode('desktop-unavailable', 'No host').isDesktopAvailable).toBe(false)
  })

  it('renders ShiftDialog cleanly for active shift, open-shift form, and history reconciliation', () => {
    const activeHtml = renderToStaticMarkup(
      createElement(ShiftDialog, {
        open: true,
        activeShift: OPEN_SHIFT,
        shifts: [OPEN_SHIFT, CLOSED_SHIFT],
        service: createDesktopShiftsService(),
        initialTab: 'active',
        onClose: () => undefined,
        onShiftUpdated: () => undefined,
      })
    )
    expect(activeHtml).toContain('SHF-0001')
    expect(activeHtml).toContain('Non-cash tender (excluded from cash drawer)')
    expect(activeHtml).toContain('Close &amp; reconcile shift')

    const openFormHtml = renderToStaticMarkup(
      createElement(ShiftDialog, {
        open: true,
        activeShift: null,
        shifts: [CLOSED_SHIFT],
        service: createDesktopShiftsService(),
        initialTab: 'active',
        onClose: () => undefined,
        onShiftUpdated: () => undefined,
      })
    )
    expect(openFormHtml).toContain('Open a register shift')

    const historyHtml = renderToStaticMarkup(
      createElement(ShiftDialog, {
        open: true,
        activeShift: null,
        shifts: [CLOSED_SHIFT],
        service: createDesktopShiftsService(),
        initialTab: 'history',
        onClose: () => undefined,
        onShiftUpdated: () => undefined,
      })
    )
    expect(historyHtml).toContain('SHF-0000')
    expect(historyHtml).toContain('(Short)')
  })
})
