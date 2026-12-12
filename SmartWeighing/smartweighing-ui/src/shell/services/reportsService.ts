/* ==========================================================================
   Growth Enzyme WeighPOS - Reports Service
   WebView2 / loopback HTTP bridge for the generic, column-driven report DTO.
   Money stays in integer paise; quantities stay in integer micros.
   ========================================================================== */

import {
  fetchDesktopApiJson,
  normalizeDesktopBaseUrl,
  type DesktopHttpOptions,
} from '../desktopApi'
import { callDotnet } from '../../webview'
import { formatCurrency } from '../formatCurrency'

export type ReportType =
  | 'sales'
  | 'purchases'
  | 'stock'
  | 'shifts'
  | 'returns'
  | 'discounts'
  | 'expiry'

export type ReportValueKind = 'text' | 'money' | 'quantity' | 'count' | 'date'

export type ReportsStorageMode =
  | 'desktop-webview'
  | 'browser-http'
  | 'desktop-unavailable'

export type ReportRowValue = string | number | boolean | null

export interface ReportColumnDto {
  key: string
  label: string
  kind: ReportValueKind
}

export interface ReportMetricDto {
  key: string
  label: string
  kind: ReportValueKind
  value: number | null
  text: string | null
}

export interface ReportResultDto {
  type: ReportType
  title: string
  subtitle: string
  dateFrom: string | null
  dateTo: string | null
  columns: ReportColumnDto[]
  rows: ReportRowValue[][]
  metrics: ReportMetricDto[]
  truncated: boolean
  generatedAt: string
  note: string | null
}

export interface ReportQuery {
  type: ReportType
  dateFrom?: string | null
  dateTo?: string | null
  search?: string | null
  paymentMethod?: string | null
  status?: string | null
  source?: string | null
  category?: string | null
  includeZeroStock?: boolean
}

export interface ReportsService {
  readonly mode: ReportsStorageMode
  readonly isDesktopAvailable: boolean
  getReport(query: ReportQuery): Promise<ReportResultDto>
}

export type ReportDatePreset =
  | 'today'
  | 'yesterday'
  | 'this-week'
  | 'this-month'
  | 'custom'

export interface ReportDateRange {
  dateFrom: string
  dateTo: string
}

const REPORT_TYPES: readonly ReportType[] = [
  'sales',
  'purchases',
  'stock',
  'shifts',
  'returns',
  'discounts',
  'expiry',
]

const VALUE_KINDS: readonly ReportValueKind[] = [
  'text',
  'money',
  'quantity',
  'count',
  'date',
]

const quantityFormatter = new Intl.NumberFormat('en-IN', {
  maximumFractionDigits: 3,
})

export function toDateInputValue(date: Date): string {
  const year = date.getFullYear()
  const month = String(date.getMonth() + 1).padStart(2, '0')
  const day = String(date.getDate()).padStart(2, '0')
  return `${year}-${month}-${day}`
}

export function resolveReportDatePreset(
  preset: Exclude<ReportDatePreset, 'custom'>,
  now: Date = new Date()
): ReportDateRange {
  const today = new Date(now.getFullYear(), now.getMonth(), now.getDate())

  switch (preset) {
    case 'today':
      return { dateFrom: toDateInputValue(today), dateTo: toDateInputValue(today) }
    case 'yesterday': {
      const yesterday = new Date(today)
      yesterday.setDate(today.getDate() - 1)
      return {
        dateFrom: toDateInputValue(yesterday),
        dateTo: toDateInputValue(yesterday),
      }
    }
    case 'this-week': {
      const mondayOffset = (today.getDay() + 6) % 7
      const monday = new Date(today)
      monday.setDate(today.getDate() - mondayOffset)
      return { dateFrom: toDateInputValue(monday), dateTo: toDateInputValue(today) }
    }
    case 'this-month': {
      const first = new Date(today.getFullYear(), today.getMonth(), 1)
      return { dateFrom: toDateInputValue(first), dateTo: toDateInputValue(today) }
    }
  }
}

function asTrimmedString(value: unknown): string | null {
  return typeof value === 'string' && value.trim().length > 0
    ? value.trim()
    : null
}

function asReportType(value: unknown): ReportType {
  return typeof value === 'string' &&
    (REPORT_TYPES as readonly string[]).includes(value)
    ? (value as ReportType)
    : 'sales'
}

function asKind(value: unknown): ReportValueKind {
  return typeof value === 'string' &&
    (VALUE_KINDS as readonly string[]).includes(value)
    ? (value as ReportValueKind)
    : 'text'
}

function asNumberOrNull(value: unknown): number | null {
  return typeof value === 'number' && Number.isFinite(value) ? value : null
}

function normalizeRowValue(value: unknown): ReportRowValue {
  if (
    value === null ||
    typeof value === 'string' ||
    typeof value === 'boolean'
  ) {
    return value
  }
  if (typeof value === 'number' && Number.isFinite(value)) return value
  return null
}

export function normalizeReportResult(raw: unknown): ReportResultDto {
  if (!raw || typeof raw !== 'object') {
    throw new Error('REPORTS_UNAVAILABLE:Report data was not returned.')
  }

  const source = raw as Partial<ReportResultDto>
  const columns = Array.isArray(source.columns)
    ? source.columns
        .filter(
          (column): column is ReportColumnDto =>
            Boolean(column) &&
            typeof column.key === 'string' &&
            column.key.length > 0 &&
            typeof column.label === 'string'
        )
        .map((column) => ({
          key: column.key,
          label: column.label,
          kind: asKind(column.kind),
        }))
    : []

  if (columns.length === 0) {
    throw new Error('REPORTS_UNAVAILABLE:The report returned no columns.')
  }

  const rawRows: unknown = source.rows
  const rows = Array.isArray(rawRows)
    ? rawRows
        .filter((row): row is unknown[] => Array.isArray(row))
        .map((row) => columns.map((_, index) => normalizeRowValue(row[index])))
    : []

  const metrics = Array.isArray(source.metrics)
    ? source.metrics
        .filter(
          (metric): metric is ReportMetricDto =>
            Boolean(metric) &&
            typeof metric.key === 'string' &&
            typeof metric.label === 'string'
        )
        .map((metric) => ({
          key: metric.key,
          label: metric.label,
          kind: asKind(metric.kind),
          value: asNumberOrNull(metric.value),
          text: asTrimmedString(metric.text),
        }))
    : []

  return {
    type: asReportType(source.type),
    title: asTrimmedString(source.title) ?? 'Report',
    subtitle: asTrimmedString(source.subtitle) ?? '',
    dateFrom: asTrimmedString(source.dateFrom),
    dateTo: asTrimmedString(source.dateTo),
    columns,
    rows,
    metrics,
    truncated: source.truncated === true,
    generatedAt: asTrimmedString(source.generatedAt) ?? '',
    note: asTrimmedString(source.note),
  }
}

export function buildReportQueryString(query: ReportQuery): string {
  const params = new URLSearchParams()
  params.set('type', query.type)

  const optionalKeys: (keyof ReportQuery)[] = [
    'dateFrom',
    'dateTo',
    'search',
    'paymentMethod',
    'status',
    'source',
    'category',
  ]

  for (const key of optionalKeys) {
    const value = query[key]
    if (typeof value === 'string' && value.trim().length > 0) {
      params.set(key, value.trim())
    }
  }

  if (query.includeZeroStock) params.set('includeZeroStock', 'true')
  return params.toString()
}

export function formatReportValue(
  value: ReportRowValue,
  kind: ReportValueKind
): string {
  if (value === null) return ''

  switch (kind) {
    case 'money':
      return typeof value === 'number' ? (value / 100).toFixed(2) : String(value)
    case 'quantity':
      return typeof value === 'number'
        ? quantityFormatter.format(value / 1_000_000)
        : String(value)
    case 'count':
      return typeof value === 'number' ? String(Math.trunc(value)) : String(value)
    case 'date':
    case 'text':
    default:
      return String(value)
  }
}

export function formatReportDisplay(
  value: ReportRowValue,
  kind: ReportValueKind
): string {
  if (kind === 'money' && typeof value === 'number') {
    return formatCurrency(value / 100)
  }
  return formatReportValue(value, kind)
}

function csvCell(raw: string, escapeFormula: boolean): string {
  let value = raw
  if (escapeFormula && /^[=+\-@\t\r]/.test(value)) {
    value = `'${value}`
  }
  if (/[",\r\n]/.test(value)) {
    return `"${value.replace(/"/g, '""')}"`
  }
  return value
}

function formatCsvValue(value: ReportRowValue, kind: ReportValueKind): string {
  if (value === null) return ''
  if (kind === 'money' && typeof value === 'number') {
    return (value / 100).toFixed(2)
  }
  if (kind === 'quantity' && typeof value === 'number') {
    return (value / 1_000_000)
      .toFixed(6)
      .replace(/(\.\d*?[1-9])0+$/, '$1')
      .replace(/\.0+$/, '')
  }
  if (kind === 'count' && typeof value === 'number') {
    return String(Math.trunc(value))
  }
  return String(value)
}

export function buildReportCsv(result: ReportResultDto): string {
  const header = result.columns
    .map((column) => csvCell(column.label, false))
    .join(',')

  const rows = result.rows.map((row) =>
    result.columns
      .map((column, index) =>
        csvCell(
          formatCsvValue(row[index] ?? null, column.kind),
          column.kind === 'text' || column.kind === 'date'
        )
      )
      .join(',')
  )

  return [header, ...rows].join('\r\n')
}

export function reportCsvFilename(result: ReportResultDto): string {
  const range =
    result.dateFrom && result.dateTo
      ? `${result.dateFrom}-to-${result.dateTo}`
      : 'current'
  return `report-${result.type}-${range}.csv`
}

export function createDesktopReportsService(): ReportsService {
  return {
    mode: 'desktop-webview',
    isDesktopAvailable: true,

    getReport: async (query) => {
      const res = await callDotnet<unknown>('reports.get', query)
      return normalizeReportResult(res)
    },
  }
}

export function createHttpReportsService(
  options: DesktopHttpOptions = {}
): ReportsService {
  const baseUrl = normalizeDesktopBaseUrl(options.baseUrl)
  const fetchFn = options.fetchFn ?? fetch
  const timeoutMs = options.timeoutMs ?? 12000

  return {
    mode: 'browser-http',
    isDesktopAvailable: true,

    getReport: async (query) => {
      const queryString = buildReportQueryString(query)
      const { data } = await fetchDesktopApiJson<unknown>(
        baseUrl,
        `/api/reports?${queryString}`,
        { method: 'GET', headers: { Accept: 'application/json' } },
        { fetchFn, timeoutMs }
      )
      return normalizeReportResult(data)
    },
  }
}

export function createUnavailableReportsService(
  apiError?: string | null
): ReportsService {
  const reason =
    apiError?.trim() ||
    'SmartWeighing.Desktop must be running on this machine to load live reports from SQLite.'

  return {
    mode: 'desktop-unavailable',
    isDesktopAvailable: false,

    getReport: async () => {
      throw new Error(reason)
    },
  }
}

export function createReportsServiceForMode(
  mode: ReportsStorageMode,
  apiError?: string | null,
  options: DesktopHttpOptions = {}
): ReportsService {
  if (mode === 'desktop-webview') return createDesktopReportsService()
  if (mode === 'browser-http') return createHttpReportsService(options)
  return createUnavailableReportsService(apiError)
}
