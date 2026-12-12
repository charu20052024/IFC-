import { useCallback, useEffect, useMemo, useState } from 'react'
import {
  Button,
  Input,
  Select,
  Table,
  type TableColumn,
} from '../../design-system/components'
import { useOptionalAuth } from '../../features/auth/AuthContext'
import {
  buildReportCsv,
  createReportsServiceForMode,
  formatReportDisplay,
  reportCsvFilename,
  resolveReportDatePreset,
  type ReportDatePreset,
  type ReportQuery,
  type ReportResultDto,
  type ReportRowValue,
  type ReportType,
} from '../services/reportsService'
import './reports.css'

interface ReportTypeDefinition {
  value: ReportType
  label: string
  searchPlaceholder: string
}

const REPORT_TYPE_DEFINITIONS: readonly ReportTypeDefinition[] = [
  {
    value: 'sales',
    label: 'Sales',
    searchPlaceholder: 'Bill no., customer, or invoice',
  },
  {
    value: 'purchases',
    label: 'Purchases',
    searchPlaceholder: 'Purchase no., supplier, or invoice',
  },
  {
    value: 'stock',
    label: 'Stock valuation',
    searchPlaceholder: 'Product, SKU, or category',
  },
  {
    value: 'shifts',
    label: 'Shifts',
    searchPlaceholder: 'Cashier or shift notes',
  },
  {
    value: 'returns',
    label: 'Returns',
    searchPlaceholder: 'Return no., product, or customer',
  },
  {
    value: 'discounts',
    label: 'Discounts',
    searchPlaceholder: 'Bill, product, or notes',
  },
  {
    value: 'expiry',
    label: 'Expiry & wastage',
    searchPlaceholder: 'Product, SKU, or category',
  },
]

const DATE_PRESET_OPTIONS: readonly {
  value: ReportDatePreset
  label: string
}[] = [
  { value: 'today', label: 'Today' },
  { value: 'yesterday', label: 'Yesterday' },
  { value: 'this-week', label: 'This week' },
  { value: 'this-month', label: 'This month' },
  { value: 'custom', label: 'Custom range' },
]

const PAYMENT_OPTIONS = [
  { value: '', label: 'All payments' },
  { value: 'cash', label: 'Cash' },
  { value: 'upi', label: 'UPI' },
  { value: 'card', label: 'Card' },
]

const PURCHASE_STATUS_OPTIONS = [
  { value: '', label: 'Received (default)' },
  { value: 'all', label: 'All statuses' },
  { value: 'received', label: 'Received' },
  { value: 'draft', label: 'Draft' },
  { value: 'cancelled', label: 'Cancelled' },
]

const SHIFT_STATUS_OPTIONS = [
  { value: '', label: 'All statuses' },
  { value: 'open', label: 'Open' },
  { value: 'closed', label: 'Closed' },
]

const DISCOUNT_SOURCE_OPTIONS = [
  { value: '', label: 'All sources' },
  { value: 'sales', label: 'Sales' },
  { value: 'purchases', label: 'Purchases' },
]

const EXPIRY_SOURCE_OPTIONS = [
  { value: '', label: 'All movements' },
  { value: 'wastage', label: 'Manual wastage' },
  { value: 'return', label: 'Returned stock' },
  { value: 'expired', label: 'Expired lots' },
]

const dateLabelFormatter = new Intl.DateTimeFormat('en-IN', {
  day: '2-digit',
  month: 'short',
  year: 'numeric',
})

const generatedAtFormatter = new Intl.DateTimeFormat('en-IN', {
  day: '2-digit',
  month: 'short',
  year: 'numeric',
  hour: '2-digit',
  minute: '2-digit',
})

interface ReportFilters {
  type: ReportType
  preset: ReportDatePreset
  dateFrom: string
  dateTo: string
  search: string
  paymentMethod: string
  status: string
  source: string
  category: string
  includeZeroStock: boolean
}

function defaultFilters(type: ReportType): ReportFilters {
  const range = resolveReportDatePreset('this-month')
  return {
    type,
    preset: 'this-month',
    dateFrom: range.dateFrom,
    dateTo: range.dateTo,
    search: '',
    paymentMethod: '',
    status: '',
    source: '',
    category: '',
    includeZeroStock: false,
  }
}

function buildReportQuery(filters: ReportFilters): ReportQuery {
  const usesDates = filters.type !== 'stock'
  const usesPayment =
    filters.type === 'sales' || filters.type === 'returns'
  const usesPurchaseStatus =
    filters.type === 'purchases' || filters.type === 'discounts'
  const usesShiftStatus = filters.type === 'shifts'
  const usesDiscountSource = filters.type === 'discounts'
  const usesExpirySource = filters.type === 'expiry'
  const usesCategory = filters.type === 'stock' || filters.type === 'expiry'

  return {
    type: filters.type,
    dateFrom: usesDates ? filters.dateFrom || null : null,
    dateTo: usesDates ? filters.dateTo || null : null,
    search: filters.search.trim() || null,
    paymentMethod: usesPayment ? filters.paymentMethod || null : null,
    status: usesPurchaseStatus || usesShiftStatus ? filters.status || null : null,
    source:
      usesDiscountSource || usesExpirySource ? filters.source || null : null,
    category: usesCategory ? filters.category.trim() || null : null,
    includeZeroStock: filters.type === 'stock' && filters.includeZeroStock,
  }
}

function formatDateLabel(value: string): string {
  const [year, month, day] = value.split('-').map(Number)
  if (!year || !month || !day) return value
  return dateLabelFormatter.format(new Date(year, month - 1, day))
}

function formatGeneratedAt(value: string): string {
  const parsed = new Date(value)
  return Number.isNaN(parsed.getTime())
    ? value
    : generatedAtFormatter.format(parsed)
}

function formatPeriod(report: ReportResultDto): string {
  if (report.dateFrom && report.dateTo) {
    return `${formatDateLabel(report.dateFrom)} to ${formatDateLabel(report.dateTo)}`
  }
  return report.type === 'stock' ? 'Current stock snapshot' : 'All dates'
}

function downloadCsvFile(filename: string, content: string): void {
  const blob = new Blob([`\ufeff${content}`], {
    type: 'text/csv;charset=utf-8;',
  })
  const url = URL.createObjectURL(blob)
  const link = document.createElement('a')
  link.href = url
  link.download = filename
  link.style.display = 'none'
  document.body.appendChild(link)
  link.click()
  link.remove()
  window.setTimeout(() => URL.revokeObjectURL(url), 0)
}

const ReportsPage = () => {
  const auth = useOptionalAuth()

  const canRunReport = useCallback(
    (type: ReportType) => {
      if (!auth) return true
      if (type === 'purchases') return auth.can('reports.read_all')
      if (type === 'stock' || type === 'expiry') {
        return auth.canAny(['reports.read_all', 'reports.read_stock'])
      }
      return auth.canAny(['reports.read_all', 'reports.read_own'])
    },
    [auth]
  )

  const availableTypes = useMemo(
    () =>
      REPORT_TYPE_DEFINITIONS.filter((definition) =>
        canRunReport(definition.value)
      ),
    [canRunReport]
  )

  const initialType = availableTypes[0]?.value ?? 'sales'

  const [filters, setFilters] = useState<ReportFilters>(() =>
    defaultFilters(initialType)
  )
  const [query, setQuery] = useState<ReportQuery>(() =>
    buildReportQuery(defaultFilters(initialType))
  )
  const [report, setReport] = useState<ReportResultDto | null>(null)
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState<string | null>(null)

  const service = useMemo(
    () =>
      createReportsServiceForMode(
        auth?.transport ?? 'desktop-unavailable',
        auth?.connectionError
      ),
    [auth?.transport, auth?.connectionError]
  )

  useEffect(() => {
    if (availableTypes.length === 0) return

    let active = true

    service
      .getReport(query)
      .then((next) => {
        if (!active) return
        setReport(next)
        setError(null)
      })
      .catch((err: unknown) => {
        if (!active) return
        setReport(null)
        setError(
          err instanceof Error
            ? err.message
            : 'Report data could not be loaded from the desktop database.'
        )
      })
      .finally(() => {
        if (active) setLoading(false)
      })

    return () => {
      active = false
    }
  }, [availableTypes.length, query, service])

  const applyFilters = useCallback((next: ReportFilters) => {
    setFilters(next)
    setReport(null)
    setError(null)
    setLoading(true)
    setQuery(buildReportQuery(next))
  }, [])

  const handleTypeChange = (type: ReportType) => {
    if (type === filters.type) return
    applyFilters({
      ...filters,
      type,
      paymentMethod: '',
      status: '',
      source: '',
    })
  }

  const handlePresetChange = (preset: ReportDatePreset) => {
    if (preset === 'custom') {
      setFilters({ ...filters, preset })
      return
    }
    const range = resolveReportDatePreset(preset)
    applyFilters({
      ...filters,
      preset,
      dateFrom: range.dateFrom,
      dateTo: range.dateTo,
    })
  }

  const handleDraftChange = (
    field: keyof ReportFilters,
    value: string | boolean
  ) => {
    setFilters((current) => ({ ...current, [field]: value }))
  }

  const handleSelectFilterChange = (
    field: 'paymentMethod' | 'status' | 'source',
    value: string
  ) => {
    applyFilters({ ...filters, [field]: value })
  }

  const handleIncludeZeroChange = (checked: boolean) => {
    applyFilters({ ...filters, includeZeroStock: checked })
  }

  const runReport = () => {
    applyFilters(filters)
  }

  const exportCsv = () => {
    if (!report) return
    downloadCsvFile(reportCsvFilename(report), buildReportCsv(report))
  }

  const usesDates = filters.type !== 'stock'
  const usesPayment =
    filters.type === 'sales' || filters.type === 'returns'
  const usesPurchaseStatus =
    filters.type === 'purchases' || filters.type === 'discounts'
  const usesShiftStatus = filters.type === 'shifts'
  const usesDiscountSource = filters.type === 'discounts'
  const usesExpirySource = filters.type === 'expiry'
  const usesCategory = filters.type === 'stock' || filters.type === 'expiry'
  const typeDefinition =
    REPORT_TYPE_DEFINITIONS.find((definition) => definition.value === filters.type) ??
    REPORT_TYPE_DEFINITIONS[0]

  const tableColumns = useMemo<TableColumn[]>(() => {
    if (!report) return []
    return report.columns.map((column) => ({
      key: column.key,
      label: column.label,
      numeric:
        column.kind === 'money' ||
        column.kind === 'quantity' ||
        column.kind === 'count',
      render: (value: unknown) =>
        value === null || value === undefined || value === ''
          ? '\u2014'
          : formatReportDisplay(value as ReportRowValue, column.kind),
    }))
  }, [report])

  const tableRows = useMemo(() => {
    if (!report) return []
    return report.rows.map((row) => {
      const record: Record<string, ReportRowValue> = {}
      report.columns.forEach((column, index) => {
        record[column.key] = row[index] ?? null
      })
      return record
    })
  }, [report])

  if (availableTypes.length === 0) {
    return (
      <div className="reports-page">
        <div className="reports-panel reports-empty" role="alert">
          <p className="reports-empty__title">No report access</p>
          <p className="reports-empty__detail">
            Your account does not have permission to view business reports.
            Ask an owner or administrator to grant reports access.
          </p>
        </div>
      </div>
    )
  }

  const statusOptions = usesShiftStatus
    ? SHIFT_STATUS_OPTIONS
    : PURCHASE_STATUS_OPTIONS
  const sourceOptions = usesDiscountSource
    ? auth && !auth.can('reports.read_all')
      ? [{ value: '', label: 'Sales (own records)' }]
      : DISCOUNT_SOURCE_OPTIONS
    : EXPIRY_SOURCE_OPTIONS
  const showStatus = usesPurchaseStatus || usesShiftStatus
  const showSource = usesDiscountSource || usesExpirySource

  return (
    <div className="reports-page" aria-busy={loading}>
      <section className="reports-panel reports-filters">
        <div
          className="reports-tabs"
          role="group"
          aria-label="Report type"
        >
          {availableTypes.map((definition) => (
            <button
              key={definition.value}
              type="button"
              className={`reports-tab${
                filters.type === definition.value ? ' reports-tab--active' : ''
              }`}
              aria-pressed={filters.type === definition.value}
              onClick={() => handleTypeChange(definition.value)}
            >
              {definition.label}
            </button>
          ))}
        </div>

        <div className="reports-filter-grid">
          <div className="reports-filter">
            <Select
              label="Date range"
              value={filters.preset}
              disabled={!usesDates}
              onChange={(event) =>
                handlePresetChange(event.target.value as ReportDatePreset)
              }
            >
              {DATE_PRESET_OPTIONS.map((option) => (
                <option key={option.value} value={option.value}>
                  {option.label}
                </option>
              ))}
            </Select>
          </div>

          {usesDates && (
            <>
              <div className="reports-filter">
                <Input
                  label="From"
                  type="date"
                  value={filters.dateFrom}
                  max={filters.dateTo || undefined}
                  onChange={(event) => {
                    setFilters({
                      ...filters,
                      preset: 'custom',
                      dateFrom: event.target.value,
                    })
                  }}
                />
              </div>
              <div className="reports-filter">
                <Input
                  label="To"
                  type="date"
                  value={filters.dateTo}
                  min={filters.dateFrom || undefined}
                  onChange={(event) => {
                    setFilters({
                      ...filters,
                      preset: 'custom',
                      dateTo: event.target.value,
                    })
                  }}
                />
              </div>
            </>
          )}

          <div className="reports-filter reports-filter--search">
            <Input
              label="Search"
              type="search"
              value={filters.search}
              placeholder={typeDefinition.searchPlaceholder}
              onChange={(event) =>
                handleDraftChange('search', event.target.value)
              }
              onKeyDown={(event) => {
                if (event.key === 'Enter') runReport()
              }}
            />
          </div>

          {usesPayment && (
            <div className="reports-filter">
              <Select
                label="Payment"
                value={filters.paymentMethod}
                onChange={(event) =>
                  handleSelectFilterChange('paymentMethod', event.target.value)
                }
              >
                {PAYMENT_OPTIONS.map((option) => (
                  <option key={option.value} value={option.value}>
                    {option.label}
                  </option>
                ))}
              </Select>
            </div>
          )}

          {showStatus && (
            <div className="reports-filter">
              <Select
                label="Status"
                value={filters.status}
                onChange={(event) =>
                  handleSelectFilterChange('status', event.target.value)
                }
              >
                {statusOptions.map((option) => (
                  <option key={option.value} value={option.value}>
                    {option.label}
                  </option>
                ))}
              </Select>
            </div>
          )}

          {showSource && (
            <div className="reports-filter">
              <Select
                label="Source"
                value={filters.source}
                onChange={(event) =>
                  handleSelectFilterChange('source', event.target.value)
                }
              >
                {sourceOptions.map((option) => (
                  <option key={option.value} value={option.value}>
                    {option.label}
                  </option>
                ))}
              </Select>
            </div>
          )}

          {usesCategory && (
            <div className="reports-filter">
              <Input
                label="Category"
                value={filters.category}
                placeholder="All categories"
                onChange={(event) =>
                  handleDraftChange('category', event.target.value)
                }
                onKeyDown={(event) => {
                  if (event.key === 'Enter') runReport()
                }}
              />
            </div>
          )}

          {filters.type === 'stock' && (
            <label className="reports-check">
              <input
                type="checkbox"
                checked={filters.includeZeroStock}
                onChange={(event) =>
                  handleIncludeZeroChange(event.target.checked)
                }
              />
              Include zero-stock products
            </label>
          )}

          <div className="reports-filter-actions">
            <Button size="sm" onClick={runReport} isLoading={loading}>
              Run report
            </Button>
            <Button
              variant="secondary"
              size="sm"
              onClick={exportCsv}
              disabled={!report || loading}
            >
              Export CSV
            </Button>
          </div>
        </div>

        <p className="reports-filter-note">
          {filters.type === 'stock'
            ? 'Stock valuation is a current on-hand snapshot and ignores the date range.'
            : 'Business dates follow the store ledger. Manual wastage timestamps use UTC ledger dates.'}
        </p>
      </section>

      {error && (
        <div className="reports-error" role="alert">
          <div>
            <p className="reports-error__title">Report unavailable</p>
            <p className="reports-error__detail">{error}</p>
          </div>
          <Button
            variant="secondary"
            size="sm"
            onClick={runReport}
            disabled={loading}
          >
            Retry
          </Button>
        </div>
      )}

      {report && report.metrics.length > 0 && (
        <section className="reports-metrics" aria-label="Report totals">
          {report.metrics.map((metric) => (
            <article className="reports-metric" key={metric.key}>
              <p className="reports-metric__label">{metric.label}</p>
              <p className="reports-metric__value">
                {metric.value !== null
                  ? formatReportDisplay(metric.value, metric.kind)
                  : metric.text ?? '\u2014'}
              </p>
            </article>
          ))}
        </section>
      )}

      {report ? (
        <section className="reports-panel reports-result">
          <header className="reports-result__header">
            <div>
              <h2 className="reports-result__title">{report.title}</h2>
              <p className="reports-result__subtitle">{report.subtitle}</p>
            </div>
            <div className="reports-result__meta">
              <span className="reports-period">{formatPeriod(report)}</span>
              <span className="reports-row-count">
                {report.rows.length.toLocaleString('en-IN')}{' '}
                {report.rows.length === 1 ? 'row' : 'rows'}
              </span>
            </div>
          </header>

          {report.truncated && (
            <div className="reports-warning" role="note">
              Showing the first 2,000 rows. The totals above cover the full
              filtered report, but the table and CSV export show only the first
              2,000 rows. Narrow the filters for a complete list.
            </div>
          )}

          {report.note && <p className="reports-note">{report.note}</p>}

          {report.rows.length > 0 ? (
            <div className="reports-table-scroll">
              <Table columns={tableColumns} data={tableRows} />
            </div>
          ) : (
            <div className="reports-empty">
              <p className="reports-empty__title">No matching records</p>
              <p className="reports-empty__detail">
                Adjust the date range or filters and run the report again.
              </p>
            </div>
          )}

          <footer className="reports-result__footer">
            <span>
              Generated{' '}
              {report.generatedAt
                ? formatGeneratedAt(report.generatedAt)
                : 'just now'}
            </span>
            <span>Exports reflect the current filtered result.</span>
          </footer>
        </section>
      ) : (
        !error && (
          <section className="reports-panel reports-loading" role="status">
            <p className="reports-loading__title">Loading report</p>
            <p className="reports-loading__detail">
              Reading filtered records from the desktop database.
            </p>
          </section>
        )
      )}
    </div>
  )
}

export default ReportsPage
