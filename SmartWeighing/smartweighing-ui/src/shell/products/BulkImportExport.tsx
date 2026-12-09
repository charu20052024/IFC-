/* ==========================================================================
   Growth Enzyme WeighPOS — Bulk Import / Export
   CSV upload → field mapping → row validation → transactional import.
   Never overwrites or replaces existing products; invalid rows are skipped
   and reported in a downloadable error file.
   ========================================================================== */

import { useCallback, useMemo, useState } from 'react'
import { Button, Select, Badge } from '../../design-system/components'
import {
  buildCsvImportDraft,
  getCsvImportStockNotice,
  isDesktopProductMode,
  parseCsvNumber,
} from './desktopStockMode'
import type { Product, ProductDraft } from './types'

interface BulkImportExportProps {
  open: boolean
  onClose: () => void
  /** Called with validated drafts; performs the transactional insert. */
  onImport: (drafts: ProductDraft[]) => Promise<void>
  /** Exports the given rows (usually the current filtered set). */
  onExport: (scope: 'all' | 'filtered') => void
  /** Known products for duplicate detection. */
  products: Product[]
  filteredCount: number
  isDesktopMode?: boolean
}

type Step = 'upload' | 'map' | 'preview' | 'result'

interface ParsedRow {
  row: number
  values: Record<string, string>
  errors: string[]
}

const TARGET_FIELDS: { key: string; label: string; required: boolean }[] = [
  { key: 'nameEn', label: 'Product name (English)', required: true },
  { key: 'nameTamil', label: 'Product name (Tamil)', required: false },
  { key: 'shortLabel', label: 'Short label', required: false },
  { key: 'sku', label: 'SKU', required: true },
  { key: 'plu', label: 'PLU', required: true },
  { key: 'brand', label: 'Brand', required: false },
  { key: 'category', label: 'Category', required: true },
  { key: 'sellMode', label: 'Sell mode', required: false },
  { key: 'unit', label: 'Unit', required: false },
  { key: 'purchaseCost', label: 'Purchase cost', required: false },
  { key: 'sellingPrice', label: 'Selling price', required: true },
  { key: 'mrp', label: 'MRP', required: false },
  { key: 'taxCategory', label: 'Tax category', required: false },
  { key: 'hsnCode', label: 'HSN code', required: false },
  { key: 'reorderThreshold', label: 'Reorder threshold', required: false },
  { key: 'currentStock', label: 'Current stock', required: false },
  { key: 'isActive', label: 'Active (true/false)', required: false },
]

const CSV_HEADERS = TARGET_FIELDS.map((f) => f.key)

const stepLabels: { key: Step; label: string }[] = [
  { key: 'upload', label: '1 · Upload' },
  { key: 'map', label: '2 · Map fields' },
  { key: 'preview', label: '3 · Preview' },
  { key: 'result', label: '4 · Import' },
]

/** RFC4180-ish CSV parser: handles quoted fields, escaped quotes, CRLF. */
const parseCsv = (text: string): string[][] => {
  const rows: string[][] = []
  let row: string[] = []
  let field = ''
  let inQuotes = false
  const src = text.replace(/^\uFEFF/, '')
  for (let i = 0; i < src.length; i += 1) {
    const ch = src[i]
    if (inQuotes) {
      if (ch === '"') {
        if (src[i + 1] === '"') {
          field += '"'
          i += 1
        } else {
          inQuotes = false
        }
      } else {
        field += ch
      }
    } else if (ch === '"') {
      inQuotes = true
    } else if (ch === ',') {
      row.push(field)
      field = ''
    } else if (ch === '\n') {
      row.push(field)
      rows.push(row)
      row = []
      field = ''
    } else if (ch !== '\r') {
      field += ch
    }
  }
  if (field.length > 0 || row.length > 0) {
    row.push(field)
    rows.push(row)
  }
  return rows.filter((r) => r.some((c) => c.trim() !== ''))
}

const guessMapping = (headers: string[]): Record<string, string> => {
  const mapping: Record<string, string> = {}
  const normalized = headers.map((h) => h.trim().toLowerCase().replace(/[\s_-]+/g, ''))
  for (const field of TARGET_FIELDS) {
    const idx = normalized.indexOf(field.key.toLowerCase())
    if (idx !== -1) mapping[field.key] = headers[idx]
  }
  return mapping
}

const BulkImportExport = ({
  open,
  onClose,
  onImport,
  onExport,
  products,
  filteredCount,
  isDesktopMode,
}: BulkImportExportProps) => {
  const desktopMode = isDesktopProductMode(isDesktopMode)
  const [step, setStep] = useState<Step>('upload')
  const [fileName, setFileName] = useState('')
  const [headers, setHeaders] = useState<string[]>([])
  const [rawRows, setRawRows] = useState<string[][]>([])
  const [mapping, setMapping] = useState<Record<string, string>>({})
  const [preview, setPreview] = useState<ParsedRow[]>([])
  const [result, setResult] = useState<{ imported: number; skipped: number } | null>(null)
  const [busy, setBusy] = useState(false)
  const [parseError, setParseError] = useState('')

  const reset = useCallback(() => {
    setStep('upload')
    setFileName('')
    setHeaders([])
    setRawRows([])
    setMapping({})
    setPreview([])
    setResult(null)
    setParseError('')
  }, [])

  const handleFile = useCallback(
    (file: File) => {
      setParseError('')
      if (!/\.(csv|txt)$/i.test(file.name)) {
        setParseError('Only CSV files are supported. Save Excel workbooks as CSV first.')
        return
      }
      const reader = new FileReader()
      reader.onload = (evt) => {
        const text = String(evt.target?.result ?? '')
        const rows = parseCsv(text)
        if (rows.length < 2) {
          setParseError('The file needs a header row and at least one data row')
          return
        }
        setFileName(file.name)
        setHeaders(rows[0].map((h) => h.trim()))
        setRawRows(rows.slice(1))
        setMapping(guessMapping(rows[0]))
        setStep('map')
      }
      reader.onerror = () => setParseError('Could not read the file')
      reader.readAsText(file)
    },
    []
  )

  const requiredMapped = useMemo(
    () => TARGET_FIELDS.filter((f) => f.required).every((f) => mapping[f.key]),
    [mapping]
  )

  const runValidation = useCallback(() => {
    const mapped: ParsedRow[] = []
    const seenSku = new Set<string>()
    const seenPlu = new Set<string>()
    const seenBarcodes = new Set<string>()
    const existingSku = new Set(products.map((p) => p.sku.trim().toLowerCase()))
    const existingPlu = new Set(products.map((p) => p.plu.trim()))
    const existingBarcodes = new Set(
      products.flatMap((p) => p.barcodes.map((b) => b.value.trim()))
    )

    rawRows.forEach((raw, index) => {
      const values: Record<string, string> = {}
      for (const field of TARGET_FIELDS) {
        const header = mapping[field.key]
        if (!header) continue
        const col = headers.indexOf(header)
        values[field.key] = col !== -1 ? (raw[col] ?? '').trim() : ''
      }
      const errors: string[] = []
      if (!values.nameEn) errors.push('Product name is required')
      if (!values.sku) errors.push('SKU is required')
      else {
        const key = values.sku.toLowerCase()
        if (existingSku.has(key)) errors.push(`SKU ${values.sku} already exists — row will be skipped, never overwritten`)
        else if (seenSku.has(key)) errors.push(`Duplicate SKU ${values.sku} within this file`)
        seenSku.add(key)
      }
      if (!values.plu) errors.push('PLU is required')
      else {
        if (existingPlu.has(values.plu)) errors.push(`PLU ${values.plu} already exists`)
        else if (seenPlu.has(values.plu)) errors.push(`Duplicate PLU ${values.plu} within this file`)
        seenPlu.add(values.plu)
      }
      if (!values.category) errors.push('Category is required')
      if (!values.sellingPrice || parseCsvNumber(values.sellingPrice) == null) {
        errors.push('A numeric selling price is required')
      }
      if (values.sellMode && !['weight', 'count', 'prepack'].includes(values.sellMode.toLowerCase())) {
        errors.push('Sell mode must be weight, count or prepack')
      }
      const barcodeKey = values.sku ? values.sku.toLowerCase() : ''
      if (barcodeKey && existingBarcodes.has(values.plu)) {
        errors.push(`Barcode ${values.plu} already in use`)
      } else if (barcodeKey && seenBarcodes.has(values.plu)) {
        errors.push(`Duplicate barcode ${values.plu} within this file`)
      } else if (barcodeKey) {
        seenBarcodes.add(values.plu)
      }
      mapped.push({ row: index + 2, values, errors })
    })

    setPreview(mapped)
    setStep('preview')
  }, [headers, mapping, products, rawRows])

  const validRows = useMemo(() => preview.filter((r) => r.errors.length === 0), [preview])
  const invalidRows = useMemo(() => preview.filter((r) => r.errors.length > 0), [preview])
  const visibleTemplateHeaders = useMemo(
    () => (desktopMode ? CSV_HEADERS.filter((h) => h !== 'currentStock') : CSV_HEADERS),
    [desktopMode]
  )
  const importStockNotice = useMemo(
    () =>
      getCsvImportStockNotice({
        desktopMode,
        mappedCurrentStockHeader: mapping.currentStock,
        rows: preview,
      }),
    [desktopMode, mapping.currentStock, preview]
  )

  const downloadErrorReport = useCallback(() => {
    const lines = ['row,field,message']
    for (const r of invalidRows) {
      for (const err of r.errors) {
        lines.push(`${r.row},"general","${err.replace(/"/g, '""')}"`)
      }
    }
    const csv = '\uFEFF' + lines.join('\r\n')
    const blob = new Blob([csv], { type: 'text/csv;charset=utf-8' })
    const url = URL.createObjectURL(blob)
    const a = document.createElement('a')
    a.href = url
    a.download = `import-errors-${new Date().toISOString().slice(0, 10)}.csv`
    document.body.appendChild(a)
    a.click()
    document.body.removeChild(a)
    URL.revokeObjectURL(url)
  }, [invalidRows])

  const downloadTemplate = useCallback(() => {
    const sample = desktopMode
      ? [
          'nameEn,nameTamil,shortLabel,sku,plu,brand,category,sellMode,unit,purchaseCost,sellingPrice,mrp,taxCategory,hsnCode,reorderThreshold,isActive',
          'Carrot,கேரட்,CARROT,VEG004,1004,FreshFarm,Vegetables,weight,kg,28,42,45,inclusive,0706,20,true',
        ]
      : [
          'nameEn,nameTamil,shortLabel,sku,plu,brand,category,sellMode,unit,purchaseCost,sellingPrice,mrp,taxCategory,hsnCode,reorderThreshold,currentStock,isActive',
          'Carrot,கேரட்,CARROT,VEG004,1004,FreshFarm,Vegetables,weight,kg,28,42,45,inclusive,0706,20,60,true',
        ]
    const blob = new Blob(['\uFEFF' + sample.join('\r\n')], { type: 'text/csv;charset=utf-8' })
    const url = URL.createObjectURL(blob)
    const a = document.createElement('a')
    a.href = url
    a.download = 'product-import-template.csv'
    document.body.appendChild(a)
    a.click()
    document.body.removeChild(a)
    URL.revokeObjectURL(url)
  }, [desktopMode])

  const confirmImport = useCallback(async () => {
    if (validRows.length === 0) return
    setBusy(true)
    try {
      // Transactional: every valid row is inserted; existing products are untouched.
      await onImport(validRows.map((r) => buildCsvImportDraft(r.values, r.row, { desktopMode })))
      setResult({ imported: validRows.length, skipped: invalidRows.length })
      setStep('result')
    } finally {
      setBusy(false)
    }
  }, [validRows, invalidRows, onImport, desktopMode])

  if (!open) return null

  return (
    <div className="overlay" role="dialog" aria-modal="true" aria-label="Import products" onClick={onClose}>
      <div
        className="dialog import-export-dialog"
        onClick={(e) => e.stopPropagation()}
      >
        <div className="dialog-header">
          <div>
            <h2 className="dialog-title">
              {step === 'upload' && 'Import products'}
              {step === 'map' && 'Map fields'}
              {step === 'preview' && 'Preview & validate'}
              {step === 'result' && 'Import complete'}
            </h2>
            <p className="dialog-description">
              {step === 'upload'
                ? 'CSV upload with validation before anything is written'
                : fileName}
            </p>
          </div>
          <button className="dialog-close" aria-label="Close" onClick={onClose}>
            <svg xmlns="http://www.w3.org/2000/svg" width="16" height="16" viewBox="0 0 16 16" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round">
              <path d="M2 2l12 12M12 2l-12 12" />
            </svg>
          </button>
        </div>

        <div className="dialog-content">
          <ol className="import-export__steps" aria-label="Import progress">
            {stepLabels.map((s) => (
              <li
                key={s.key}
                className={`import-export__step-label${step === s.key ? ' import-export__step-label--active' : ''}`}
                aria-current={step === s.key ? 'step' : undefined}
              >
                {s.label}
              </li>
            ))}
          </ol>

          {step === 'upload' && (
            <>
              <label className="import-export__drop-zone">
                <input
                  type="file"
                  accept=".csv,.txt"
                  className="visually-hidden"
                  onChange={(e) => {
                    const f = e.target.files?.[0]
                    if (f) handleFile(f)
                  }}
                />
                <span className="import-export__drop-zone-title">Choose a CSV file</span>
                <span className="import-export__drop-zone-sub">
                  Or drop it here · headers: {visibleTemplateHeaders.join(', ')}
                </span>
              </label>
              {parseError && (
                <p className="product-form__field-error" role="alert">{parseError}</p>
              )}
              <div className="import-export__actions">
                <Button variant="ghost" size="md" onClick={downloadTemplate}>
                  Download template
                </Button>
                <Button variant="ghost" size="md" onClick={() => onExport('all')}>
                  Export all products
                </Button>
                <Button variant="ghost" size="md" onClick={() => onExport('filtered')}>
                  Export filtered ({filteredCount})
                </Button>
              </div>
            </>
          )}

          {step === 'map' && (
            <>
              <p className="import-export__hint">
                Match each product field to a column from your file. Required fields are marked.
              </p>
              {importStockNotice && (
                <p className="import-export__hint" role="status">
                  {importStockNotice}
                </p>
              )}
              <div className="import-export__mapping">
                {TARGET_FIELDS.map((field) => (
                  <div key={field.key} className="import-export__map-row">
                    <label htmlFor={`map-${field.key}`} className="import-export__map-label">
                      {desktopMode && field.key === 'currentStock'
                        ? 'Current stock (ignored on desktop)'
                        : field.label}
                      {field.required && <span aria-hidden> *</span>}
                    </label>
                    <Select
                      id={`map-${field.key}`}
                      value={mapping[field.key] ?? ''}
                      onChange={(e) =>
                        setMapping((prev) => ({ ...prev, [field.key]: e.target.value }))
                      }
                    >
                      <option value="">— Not mapped —</option>
                      {headers.map((h) => (
                        <option key={h} value={h}>{h}</option>
                      ))}
                    </Select>
                  </div>
                ))}
              </div>
              <div className="import-export__actions">
                <Button variant="ghost" size="md" onClick={() => setStep('upload')}>
                  Back
                </Button>
                <Button
                  variant="primary"
                  size="md"
                  disabled={!requiredMapped}
                  onClick={runValidation}
                >
                  Validate {rawRows.length} rows
                </Button>
              </div>
              {!requiredMapped && (
                <p className="import-export__hint" role="status">
                  Map all required fields (name, SKU, PLU, category, selling price) to continue
                </p>
              )}
            </>
          )}

          {step === 'preview' && (
            <>
              <div className="import-export__summary" role="status">
                <div className="import-export__summary-item">
                  <span className="import-export__summary-label">Valid</span>
                  <span className="import-export__summary-value import-export__summary-value--valid">
                    {validRows.length}
                  </span>
                </div>
                <div className="import-export__summary-item">
                  <span className="import-export__summary-label">Invalid</span>
                  <span className="import-export__summary-value import-export__summary-value--invalid">
                    {invalidRows.length}
                  </span>
                </div>
                <div className="import-export__summary-item">
                  <span className="import-export__summary-label">Existing untouched</span>
                  <span className="import-export__summary-value">{products.length}</span>
                </div>
              </div>

              {importStockNotice && (
                <p className="import-export__hint" role="status">
                  {importStockNotice}
                </p>
              )}

              {invalidRows.length > 0 && (
                <div className="import-export__error-block">
                  <p className="import-export__hint">
                    Invalid rows are skipped. Nothing already in the catalogue is replaced.
                  </p>
                  <ul className="import-export__error-list">
                    {invalidRows.slice(0, 8).map((r) => (
                      <li key={r.row}>
                        <strong>Row {r.row}</strong> — {r.errors.join('; ')}
                      </li>
                    ))}
                    {invalidRows.length > 8 && (
                      <li>…and {invalidRows.length - 8} more rows</li>
                    )}
                  </ul>
                  <Button variant="ghost" size="sm" onClick={downloadErrorReport}>
                    Download error report
                  </Button>
                </div>
              )}

              <div className="import-export__table">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Row</th>
                      <th>Name</th>
                      <th>SKU</th>
                      <th>PLU</th>
                      <th>Category</th>
                      <th>Price</th>
                      <th>Status</th>
                    </tr>
                  </thead>
                  <tbody>
                    {preview.map((r) => (
                      <tr key={r.row} className={r.errors.length ? 'import-export__row--invalid' : undefined}>
                        <td className="product-details__mono">{r.row}</td>
                        <td>{r.values.nameEn || '—'}</td>
                        <td className="product-details__mono">{r.values.sku || '—'}</td>
                        <td className="product-details__mono">{r.values.plu || '—'}</td>
                        <td>{r.values.category || '—'}</td>
                        <td className="numeric">{r.values.sellingPrice || '—'}</td>
                        <td>
                          {r.errors.length === 0 ? (
                            <Badge variant="primary">Valid</Badge>
                          ) : (
                            <Badge variant="danger">Invalid</Badge>
                          )}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>

              <div className="import-export__actions">
                <Button variant="ghost" size="md" onClick={() => setStep('map')}>
                  Back to mapping
                </Button>
                <Button
                  variant="primary"
                  size="md"
                  disabled={validRows.length === 0 || busy}
                  isLoading={busy}
                  onClick={() => void confirmImport()}
                >
                  Import {validRows.length} product{validRows.length !== 1 ? 's' : ''}
                  {invalidRows.length > 0 ? `, skip ${invalidRows.length}` : ''}
                </Button>
              </div>
            </>
          )}

          {step === 'result' && result && (
            <>
              <div className="import-export__summary" role="status">
                <div className="import-export__summary-item">
                  <span className="import-export__summary-label">Imported</span>
                  <span className="import-export__summary-value import-export__summary-value--valid">
                    {result.imported}
                  </span>
                </div>
                <div className="import-export__summary-item">
                  <span className="import-export__summary-label">Skipped</span>
                  <span className="import-export__summary-value import-export__summary-value--invalid">
                    {result.skipped}
                  </span>
                </div>
              </div>
              <p className="import-export__hint">
                New products were added with fresh internal IDs. Existing products were not modified.
                {desktopMode
                  ? ' Imported products start with 0 ledger stock; enter initial stock through the opening-stock workflow or purchase receipts.'
                  : ''}
              </p>
              <div className="import-export__actions">
                <Button variant="ghost" size="md" onClick={reset}>
                  Import another file
                </Button>
                <Button variant="primary" size="md" onClick={onClose}>
                  Done
                </Button>
              </div>
            </>
          )}
        </div>
      </div>
    </div>
  )
}

BulkImportExport.displayName = 'BulkImportExport'
export default BulkImportExport
