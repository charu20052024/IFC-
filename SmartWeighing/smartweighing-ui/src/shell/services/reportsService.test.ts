import { describe, expect, it, vi } from 'vitest'
import {
  buildReportCsv,
  buildReportQueryString,
  createDesktopReportsService,
  createHttpReportsService,
  createReportsServiceForMode,
  createUnavailableReportsService,
  formatReportDisplay,
  formatReportValue,
  normalizeReportResult,
  reportCsvFilename,
  resolveReportDatePreset,
  type ReportResultDto,
} from './reportsService'

const SALES_REPORT: ReportResultDto = {
  type: 'sales',
  title: 'Sales register',
  subtitle: 'Completed sales',
  dateFrom: '2026-12-01',
  dateTo: '2026-12-09',
  columns: [
    { key: 'billNumber', label: 'Bill', kind: 'text' },
    { key: 'totalPaise', label: 'Total', kind: 'money' },
    { key: 'quantityMicros', label: 'Quantity', kind: 'quantity' },
  ],
  rows: [
    ['WP-0001', 12_345, 1_500_000],
    [null, 0, null],
  ],
  metrics: [
    {
      key: 'netPaise',
      label: 'Net sales',
      kind: 'money',
      value: 12_345,
      text: null,
    },
  ],
  truncated: false,
  generatedAt: '2026-12-09T10:30:00.000Z',
  note: null,
}

describe('reportsService', () => {
  it('normalizes generic report rows without losing integer money or quantities', () => {
    const normalized = normalizeReportResult(SALES_REPORT)

    expect(normalized.type).toBe('sales')
    expect(normalized.columns).toHaveLength(3)
    expect(normalized.rows).toEqual(SALES_REPORT.rows)
    expect(normalized.metrics[0].value).toBe(12_345)
    expect(formatReportValue(12_345, 'money')).toBe('123.45')
    expect(formatReportValue(1_500_000, 'quantity')).toBe('1.5')
    expect(formatReportDisplay(12_345, 'money')).toContain('123.45')

    const padded = normalizeReportResult({
      ...SALES_REPORT,
      rows: [['WP-0002']],
      metrics: [{ key: 'netPaise', label: 'Net sales', kind: 'money' }],
    })
    expect(padded.rows[0]).toEqual(['WP-0002', null, null])
    expect(padded.metrics[0].value).toBeNull()

    expect(() => normalizeReportResult({ ...SALES_REPORT, columns: [] })).toThrow(
      'REPORTS_UNAVAILABLE'
    )
  })

  it('builds filtered query strings and export files from the same result', () => {
    const queryString = buildReportQueryString({
      type: 'stock',
      dateFrom: '',
      dateTo: null,
      search: '  rice  ',
      category: 'Grains',
      includeZeroStock: true,
    })
    const params = new URLSearchParams(queryString)
    expect(params.get('type')).toBe('stock')
    expect(params.get('search')).toBe('rice')
    expect(params.get('category')).toBe('Grains')
    expect(params.get('includeZeroStock')).toBe('true')
    expect(params.has('dateFrom')).toBe(false)

    const csv = buildReportCsv(SALES_REPORT)
    expect(csv.split('\r\n')[0]).toBe('Bill,Total,Quantity')
    expect(csv.split('\r\n')[1]).toBe('WP-0001,123.45,1.5')
    expect(csv.split('\r\n')[2]).toBe(',0.00,')
    expect(reportCsvFilename(SALES_REPORT)).toBe(
      'report-sales-2026-12-01-to-2026-12-09.csv'
    )
  })

  it('escapes CSV delimiters and spreadsheet formulas in text cells', () => {
    const csv = buildReportCsv({
      ...SALES_REPORT,
      columns: [
        { key: 'note', label: 'Note', kind: 'text' },
        { key: 'totalPaise', label: 'Total', kind: 'money' },
      ],
      rows: [
        ['=HYPERLINK("x","y")', -500],
        ['plain, text', 0],
      ],
    })

    expect(csv).toContain('"\'=HYPERLINK(""x"",""y"")"')
    expect(csv).toContain('-5.00')
    expect(csv).toContain('"plain, text"')
  })

  it('dispatches reports.get through the desktop WebView2 bridge', async () => {
    const sent: string[] = []
    const originalWindow = (globalThis as unknown as { window?: unknown }).window
    ;(globalThis as unknown as { window: unknown }).window = {
      chrome: {
        webview: {
          addEventListener: (_event: string, listener: (e: MessageEvent) => void) => {
            ;(globalThis as unknown as { __reportsWv?: (e: MessageEvent) => void }).__reportsWv =
              listener
          },
          postMessage: (raw: string) => {
            const parsed = JSON.parse(raw) as {
              type: string
              payload: { requestId: string; type: string }
            }
            sent.push(parsed.type)
            expect(parsed.payload.type).toBe('sales')
            const listener = (
              globalThis as unknown as {
                __reportsWv?: (e: MessageEvent) => void
              }
            ).__reportsWv!
            listener({
              data: JSON.stringify({
                type: 'bridge.result',
                payload: {
                  requestId: parsed.payload.requestId,
                  ok: true,
                  data: SALES_REPORT,
                },
              }),
            } as MessageEvent)
          },
        },
      },
    }

    try {
      const service = createDesktopReportsService()
      const report = await service.getReport({ type: 'sales' })
      expect(sent).toEqual(['reports.get'])
      expect(report.title).toBe('Sales register')
      expect(report.rows).toHaveLength(2)
    } finally {
      if (originalWindow === undefined) {
        delete (globalThis as unknown as { window?: unknown }).window
      } else {
        ;(globalThis as unknown as { window?: unknown }).window = originalWindow
      }
      delete (globalThis as unknown as { __reportsWv?: unknown }).__reportsWv
    }
  })

  it('loads GET /api/reports over loopback HTTP and fails clearly offline', async () => {
    const fetchMock = vi.fn(async (url: string, init?: RequestInit) => {
      expect(url).toBe(
        'http://127.0.0.1:5174/api/reports?type=sales&dateFrom=2026-12-01&dateTo=2026-12-09'
      )
      expect(init?.method).toBe('GET')
      return new Response(JSON.stringify(SALES_REPORT), { status: 200 })
    }) as unknown as typeof fetch

    const service = createHttpReportsService({ fetchFn: fetchMock })
    const report = await service.getReport({
      type: 'sales',
      dateFrom: '2026-12-01',
      dateTo: '2026-12-09',
    })
    expect(report.metrics[0].value).toBe(12_345)

    const unavailable = createUnavailableReportsService('Desktop offline')
    expect(unavailable.isDesktopAvailable).toBe(false)
    await expect(unavailable.getReport({ type: 'sales' })).rejects.toThrow(
      'Desktop offline'
    )

    const fromMode = createReportsServiceForMode('desktop-unavailable', 'No host')
    expect(fromMode.mode).toBe('desktop-unavailable')
    await expect(fromMode.getReport({ type: 'sales' })).rejects.toThrow('No host')
  })

  it('resolves business-date presets without timezone drift', () => {
    const now = new Date(2026, 11, 9, 15, 30)

    expect(resolveReportDatePreset('today', now)).toEqual({
      dateFrom: '2026-12-09',
      dateTo: '2026-12-09',
    })
    expect(resolveReportDatePreset('yesterday', now)).toEqual({
      dateFrom: '2026-12-08',
      dateTo: '2026-12-08',
    })
    expect(resolveReportDatePreset('this-week', now)).toEqual({
      dateFrom: '2026-12-07',
      dateTo: '2026-12-09',
    })
    expect(resolveReportDatePreset('this-month', now)).toEqual({
      dateFrom: '2026-12-01',
      dateTo: '2026-12-09',
    })
  })
})
