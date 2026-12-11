/* ==========================================================================
   Growth Enzyme WeighPOS — Product Form
   Add/Edit product with sections A–F: Basic, Barcode Manager, Selling
   Configuration, Pricing & Tax, Inventory, Supplier Mapping.
   ========================================================================== */

import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react'
import { Button, Input, Select } from '../../design-system/components'
import {
  productService,
  MOCK_CATEGORIES,
  MOCK_BRANDS,
  MOCK_SUPPLIERS,
  MOCK_UNITS,
  validatePluFormat,
  validateSkuFormat,
} from './mock-data'
import {
  isDesktopProductMode,
  resolveProductFormStock,
} from './desktopStockMode'
import { rupeesToPaise } from '../formatCurrency'
import type {
  Barcode,
  BarcodeType,
  NonScaleConversion,
  Product,
  ProductDraft,
  SellMode,
  TaxCategory,
} from './types'

interface ProductFormProps {
  product?: Product | null
  onSave: (product: ProductDraft) => Promise<void> | void
  onSaveAndAdd: (product: ProductDraft) => Promise<void> | void
  onCancel: () => void
  isLoading?: boolean
  isDesktopMode?: boolean
}

const SELL_MODES: { value: SellMode; label: string; hint: string }[] = [
  { value: 'weight', label: 'Weight (kg/g)', hint: 'Scale-measured at the counter' },
  { value: 'count', label: 'Count (piece/pack)', hint: 'Sold by quantity, no scale' },
  { value: 'prepack', label: 'Fixed-weight prepack', hint: 'Sealed pack sold at a set price' },
]

const BARCODE_TYPES: { value: BarcodeType; label: string }[] = [
  { value: 'ean', label: 'EAN' },
  { value: 'upc', label: 'UPC' },
  { value: 'plu', label: 'PLU' },
  { value: 'internal', label: 'Internal' },
]

const TAX_CATEGORIES: { value: TaxCategory; label: string }[] = [
  { value: 'inclusive', label: 'Tax inclusive' },
  { value: 'exclusive', label: 'Tax exclusive' },
]

const SCALE_UNITS = ['kg', 'g']
const NON_SCALE_HINT =
  'Non-scale unit. Requires an explicit conversion to the base unit — never treated as scale-measured weight.'

const uid = (prefix: string) =>
  `${prefix}-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 7)}`

const toNumber = (value: string): number | undefined => {
  if (value.trim() === '') return undefined
  const n = Number(value)
  return Number.isFinite(n) ? n : undefined
}

/** Map native bridge error codes to field-level messages. */
function mapBackendCodeErrors(message: string): Record<string, string> {
  if (message.includes('DUPLICATE_SKU')) return { sku: 'SKU already used by another product' }
  if (message.includes('DUPLICATE_PLU')) return { plu: 'PLU already used by another product' }
  if (message.includes('DUPLICATE_BARCODE')) {
    const values = message.split('DUPLICATE_BARCODE:')[1]?.trim()
    return {
      barcodes: values
        ? `Barcode already used: ${values}`
        : 'Barcode already used by another product',
    }
  }
  if (message.includes('INVALID_SKU:')) {
    return { sku: message.split('INVALID_SKU:')[1].trim() }
  }
  if (message.includes('INVALID_PLU:')) {
    return { plu: message.split('INVALID_PLU:')[1].trim() }
  }
  if (message.includes('DUPLICATE_CODE')) {
    return { form: 'SKU or PLU already used by another product' }
  }
  return {}
}

const Section = ({
  id,
  title,
  meta,
  headerAction,
  children,
  single = false,
}: {
  id: string
  title: string
  meta?: ReactNode
  headerAction?: ReactNode
  children: ReactNode
  single?: boolean
}) => (
  <section className="product-form__section product-form__section--open" aria-labelledby={`sec-${id}`}>
    <div className="product-form__section-header">
      <span className="product-form__section-title" id={`sec-${id}`}>{title}</span>
      <span className="product-form__section-header-end">
        {meta}
        {headerAction}
      </span>
    </div>
    <div
      id={`panel-${id}`}
      className={`product-form__section-body${single ? ' product-form__section-body--single' : ''}`}
    >
      {children}
    </div>
  </section>
)

const ProductForm = ({
  product,
  onSave,
  onSaveAndAdd,
  onCancel,
  isLoading = false,
  isDesktopMode,
}: ProductFormProps) => {
  const isEdit = !!product
  const desktopMode = isDesktopProductMode(isDesktopMode)


  const [nameEn, setNameEn] = useState(product?.nameEn ?? '')
  const [nameTamil, setNameTamil] = useState(product?.nameTamil ?? '')
  const [shortLabel, setShortLabel] = useState(product?.shortLabel ?? '')
  const [sku, setSku] = useState(product?.sku ?? '')
  const [plu, setPlu] = useState(product?.plu ?? '')
  const [autoIds, setAutoIds] = useState(!product)
  const autoIdsRef = useRef(!product)
  const [brand, setBrand] = useState(product?.brand ?? '')
  const [category, setCategory] = useState(product?.category ?? '')
  const [description, setDescription] = useState(product?.description ?? '')
  const [isFavorite, setIsFavorite] = useState(product?.isFavorite ?? false)
  const [isActive, setIsActive] = useState(product?.isActive ?? true)
  const [image, setImage] = useState<{ url: string | null; alt: string }>({
    url: product?.images.find((i) => i.isPrimary)?.url ?? null,
    alt: product?.nameEn ?? '',
  })

  const [barcodes, setBarcodes] = useState<Barcode[]>(
    product?.barcodes?.length
      ? product.barcodes
      : [{ id: uid('bc'), type: 'plu', value: '', isPrimary: true }]
  )

  // Preview next backend-allocated codes for new products (final alloc on save).
  const previewCodes = useCallback(
    async (cat: string) => {
      if (product || !cat) return
      try {
        const next = await productService.getNextCodes(cat)
        setSku((prev) => (autoIdsRef.current ? next.sku : prev))
        setPlu((prev) => (autoIdsRef.current ? next.plu : prev))
        setBarcodes((rows) =>
          rows.map((b, i) => {
            if (i !== 0 || b.type !== 'plu') return b
            if (!b.value.trim() || autoIdsRef.current) return { ...b, value: next.plu }
            return b
          })
        )
      } catch {
        // Preview is best-effort; save still allocates server-side.
      }
    },
    [product]
  )

  useEffect(() => {
    if (product) return
    void previewCodes(category)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [product])

  // Refresh SKU prefix preview when category changes while still auto.
  useEffect(() => {
    if (product || !autoIds) return
    void previewCodes(category)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [category, autoIds, product])

  // Keep primary PLU barcode aligned while codes are still auto-assigned.
  const lastAutoPluRef = useRef(product?.plu ?? '')
  useEffect(() => {
    if (product || !autoIds) return
    const prev = lastAutoPluRef.current
    lastAutoPluRef.current = plu
    if (!plu) return
    setBarcodes((rows) =>
      rows.map((b, i) => {
        if (i !== 0 || b.type !== 'plu') return b
        if (!b.value.trim() || b.value === prev) return { ...b, value: plu }
        return b
      })
    )
  }, [plu, product, autoIds])

  const [sellMode, setSellMode] = useState<SellMode>(product?.sellMode ?? 'weight')
  const [unit, setUnit] = useState(product?.unit ?? 'kg')
  const [pricingBaseQty, setPricingBaseQty] = useState(product?.pricingBaseQty ?? 1)
  const [minSaleQty, setMinSaleQty] = useState(product?.minSaleQty ?? 0.1)
  const [maxSaleQty, setMaxSaleQty] = useState(product?.maxSaleQty)
  const [weightTare, setWeightTare] = useState(product?.weightModeApprovedTare)
  const [prepackWeight, setPrepackWeight] = useState(product?.prepackWeight)
  const [prepackUnit, setPrepackUnit] = useState(product?.prepackUnit ?? 'g')
  const [pricePerPack, setPricePerPack] = useState(product?.pricePerPack)
  const [convFactor, setConvFactor] = useState(product?.nonScaleConversion?.factor)
  const [convBaseUnit, setConvBaseUnit] = useState(product?.nonScaleConversion?.baseUnit ?? '')

  const [purchaseCost, setPurchaseCost] = useState(product?.purchaseCost ?? 0)
  const [sellingPrice, setSellingPrice] = useState(product?.sellingPrice ?? 0)
  const [mrp, setMrp] = useState(product?.mrp)
  const [taxCategory, setTaxCategory] = useState<TaxCategory>(product?.taxCategory ?? 'inclusive')
  const [hsnCode, setHsnCode] = useState(product?.hsnCode ?? '')

  const [reorderThreshold, setReorderThreshold] = useState(product?.reorderThreshold ?? 0)
  const [openingStock, setOpeningStock] = useState(product?.openingStock)
  const [batchTracking, setBatchTracking] = useState(product?.batchTracking ?? false)
  const [expiryTracking, setExpiryTracking] = useState(product?.expiryTracking ?? false)
  const [minStockAlert, setMinStockAlert] = useState(product?.minStockAlert)
  const [maxStockAlert, setMaxStockAlert] = useState(product?.maxStockAlert)

  const [supplierId, setSupplierId] = useState(product?.supplierMapping?.supplierId ?? '')
  const [supplierProductCode, setSupplierProductCode] = useState(
    product?.supplierMapping?.supplierProductCode ?? ''
  )
  const [purchaseReference, setPurchaseReference] = useState(
    product?.supplierMapping?.purchaseReference ?? ''
  )

  const [errors, setErrors] = useState<Record<string, string>>({})
  const [saving, setSaving] = useState(false)

  const stockResolution = useMemo(
    () =>
      resolveProductFormStock({
        desktopMode,
        existingProduct: product,
        openingStockInput: openingStock,
      }),
    [desktopMode, product, openingStock]
  )

  const isScaleUnit = SCALE_UNITS.includes(unit.toLowerCase())
  const isNonScale = !isScaleUnit
  const unitOptions = useMemo(() => {
    if (sellMode === 'weight') return ['kg', 'g']
    if (sellMode === 'count') return ['piece', 'pack']
    return ['pack', ...MOCK_UNITS.filter((u) => !['kg', 'g'].includes(u))]
  }, [sellMode])

  const handleSellModeChange = useCallback((mode: SellMode) => {
    setSellMode(mode)
    setUnit((prev) => {
      const options =
        mode === 'weight'
          ? ['kg', 'g']
          : mode === 'count'
            ? ['piece', 'pack']
            : ['pack', ...MOCK_UNITS.filter((u) => !['kg', 'g'].includes(u))]
      return options.includes(prev) ? prev : options[0]
    })
  }, [])

  const setPrimaryBarcode = useCallback((id: string) => {
    setBarcodes((prev) => prev.map((b) => ({ ...b, isPrimary: b.id === id })))
  }, [])

  const addBarcode = useCallback(() => {
    setBarcodes((prev) => [
      ...prev,
      { id: uid('bc'), type: 'ean', value: '', isPrimary: prev.length === 0 },
    ])
  }, [])

  const removeBarcode = useCallback(
    (id: string) => {
      setBarcodes((prev) => {
        const next = prev.filter((b) => b.id !== id)
        if (next.length > 0 && !next.some((b) => b.isPrimary)) {
          next[0] = { ...next[0], isPrimary: true }
        }
        return next
      })
    },
    []
  )

  const handleImageChange = useCallback((e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0]
    if (!file) return
    if (!file.type.startsWith('image/')) {
      setErrors((prev) => ({ ...prev, image: 'Select an image file' }))
      return
    }
    const url = URL.createObjectURL(file)
    setImage({ url, alt: file.name.replace(/\.[^.]+$/, '') })
    setErrors((prev) => {
      const next = { ...prev }
      delete next.image
      return next
    })
  }, [])

  const clearImage = useCallback(() => {
    setImage({ url: null, alt: '' })
    setErrors((prev) => {
      const next = { ...prev }
      delete next.image
      return next
    })
  }, [])

  const validateLocal = useCallback((): Record<string, string> => {
    const next: Record<string, string> = {}
    if (!nameEn.trim()) next.nameEn = 'Product name is required'
    if (!shortLabel.trim()) next.shortLabel = 'Short label is required'
    if (!product) {
      // New product: codes may be blank — backend allocates on save.
      if (sku.trim()) {
        const skuErr = validateSkuFormat(sku)
        if (skuErr) next.sku = skuErr
      }
      if (plu.trim()) {
        const pluErr = validatePluFormat(plu)
        if (pluErr) next.plu = pluErr
      }
    } else {
      const skuErr = validateSkuFormat(sku)
      if (skuErr) next.sku = skuErr
      const pluErr = validatePluFormat(plu)
      if (pluErr) next.plu = pluErr
    }
    if (!category) next.category = 'Category is required'
    if (!unit) next.unit = 'Unit is required'
    if (!(sellingPrice >= 0) || sellingPrice === 0) next.sellingPrice = 'Selling price must be greater than 0'
    if (purchaseCost < 0) next.purchaseCost = 'Purchase cost cannot be negative'
    if (mrp != null && sellingPrice > 0 && mrp < sellingPrice) {
      next.mrp = 'MRP cannot be below the selling price'
    }
    if (minSaleQty <= 0) next.minSaleQty = 'Minimum sale quantity must be greater than 0'
    if (maxSaleQty != null && maxSaleQty < minSaleQty) {
      next.maxSaleQty = 'Maximum must be at least the minimum'
    }
    if (pricingBaseQty <= 0) next.pricingBaseQty = 'Pricing base quantity must be greater than 0'
    if (sellMode === 'prepack') {
      if (prepackWeight == null || prepackWeight <= 0) {
        next.prepackWeight = 'Prepack weight is required'
      }
      if (pricePerPack == null || pricePerPack <= 0) {
        next.pricePerPack = 'Price per pack is required'
      }
    }
    if (isNonScale && (convFactor == null || convFactor <= 0 || !convBaseUnit.trim())) {
      next.nonScaleConversion = 'Conversion factor and base unit are required for non-scale units'
    }

    const filled = barcodes.filter((b) => b.value.trim())
    if (filled.length !== barcodes.length) {
      next.barcodes = 'Every barcode needs a value, or remove the empty row'
    }
    const values = filled.map((b) => b.value.trim().toLowerCase())
    if (new Set(values).size !== values.length) {
      next.barcodes = 'Duplicate barcode values within this product'
    }
    if (filled.length > 0 && !filled.some((b) => b.isPrimary)) {
      next.barcodes = 'Mark one barcode as primary'
    }
    return next
  }, [
    nameEn, shortLabel, sku, plu, product, category, unit, sellingPrice, purchaseCost, mrp,
    minSaleQty, maxSaleQty, pricingBaseQty, sellMode, prepackWeight, pricePerPack,
    isNonScale, convFactor, convBaseUnit, barcodes,
  ])

  const buildDraft = useCallback((): ProductDraft => {
    const supplier = MOCK_SUPPLIERS.find((s) => s.id === supplierId)
    const nonScale: NonScaleConversion | undefined =
      isNonScale && convFactor != null && convBaseUnit.trim()
        ? { factor: convFactor, baseUnit: convBaseUnit.trim() }
        : undefined
    return {
      nameEn: nameEn.trim(),
      nameTamil: nameTamil.trim() || undefined,
      shortLabel: shortLabel.trim(),
      sku: sku.trim(),
      plu: plu.trim(),
      brand: brand.trim(),
      category,
      description: description.trim() || undefined,
      isFavorite,
      isActive,
      images: [{ id: uid('img'), url: image.url, alt: image.alt || nameEn.trim(), isPrimary: true }],
      barcodes: barcodes.map((b) => ({ ...b, value: b.value.trim() })),
      sellMode,
      unit,
      pricingBaseQty,
      minSaleQty,
      maxSaleQty,
      weightModeApprovedTare: sellMode === 'weight' ? weightTare : undefined,
      prepackWeight: sellMode === 'prepack' ? prepackWeight : undefined,
      prepackUnit: sellMode === 'prepack' ? prepackUnit : undefined,
      pricePerPack: sellMode === 'prepack' ? pricePerPack : undefined,
      nonScaleConversion: nonScale,
      purchaseCost,
      sellingPrice,
      sellingPricePaise: rupeesToPaise(sellingPrice),
      mrp,
      taxCategory,
      hsnCode: hsnCode.trim() || undefined,
      reorderThreshold,
      openingStock: stockResolution.openingStock,
      batchTracking,
      expiryTracking,
      minStockAlert,
      maxStockAlert,
      supplierMapping: supplier
        ? {
            supplierId: supplier.id,
            supplierName: supplier.name,
            supplierProductCode: supplierProductCode.trim(),
            purchaseReference: purchaseReference.trim() || undefined,
          }
        : undefined,
      ...(stockResolution.currentStock !== undefined
        ? { currentStock: stockResolution.currentStock }
        : {}),
      // Backend allocates final codes when the field is still on auto (create only).
      ...(product
        ? {}
        : {
            skuAuto: autoIdsRef.current,
            pluAuto: autoIdsRef.current,
          }),
    }
  }, [
    nameEn, nameTamil, shortLabel, sku, plu, brand, category, description, isFavorite,
    isActive, image, barcodes, sellMode, unit, pricingBaseQty, minSaleQty, maxSaleQty,
    weightTare, prepackWeight, prepackUnit, pricePerPack, isNonScale, convFactor,
    convBaseUnit, purchaseCost, sellingPrice, mrp, taxCategory, hsnCode,
    reorderThreshold, stockResolution, batchTracking, expiryTracking, minStockAlert,
    maxStockAlert, supplierId, supplierProductCode, purchaseReference, product,
  ])

  const submit = useCallback(
    async (andAdd: boolean) => {
      if (saving || isLoading) return
      const local = validateLocal()
      if (Object.keys(local).length > 0) {
        setErrors(local)
        return
      }
      setSaving(true)
      try {
        const draft = buildDraft()
        const conflicts = await productService.checkConflicts({
          sku: draft.sku,
          plu: draft.plu,
          barcodeValues: draft.barcodes.map((b) => b.value),
          excludeId: product?.id,
        })
        const conflictErrors: Record<string, string> = {}
        if (conflicts.sku) conflictErrors.sku = 'SKU already used by another product'
        if (conflicts.plu) conflictErrors.plu = 'PLU already used by another product'
        if (conflicts.barcodes.length > 0) {
          conflictErrors.barcodes = `Barcode already used: ${conflicts.barcodes.join(', ')}`
        }
        if (Object.keys(conflictErrors).length > 0) {
          setErrors((prev) => ({ ...prev, ...conflictErrors }))
          return
        }
        setErrors({})
        if (andAdd) await onSaveAndAdd(draft)
        else await onSave(draft)
      } catch (err) {
        const message = err instanceof Error ? err.message : String(err)
        const mapped = mapBackendCodeErrors(message)
        if (Object.keys(mapped).length > 0) {
          setErrors((prev) => ({ ...prev, ...mapped }))
        } else {
          setErrors((prev) => ({
            ...prev,
            form: message || 'Could not save product',
          }))
        }
      } finally {
        setSaving(false)
      }
    },
    [saving, isLoading, validateLocal, buildDraft, product, onSave, onSaveAndAdd]
  )

  const busy = saving || isLoading

  const errorFor = (key: string) =>
    errors[key] ? <span className="product-form__field-error" role="alert">{errors[key]}</span> : null

  return (
    <form
      className="product-form-page"
      onSubmit={(e) => {
        e.preventDefault()
        void submit(false)
      }}
      noValidate
    >
      <div className="product-form-page__header">
        <div>
          <h2 className="product-form__title">{isEdit ? 'Edit product' : 'Add product'}</h2>
          <p className="product-form__subtitle">
            {isEdit
              ? `Editing ${product?.internalId} · last updated ${new Date(product!.updatedAt).toLocaleDateString('en-IN')}`
              : 'Internal ID is generated when the product is saved'}
          </p>
          {errors.form && (
            <p className="product-form__field-error" role="alert">
              {errors.form}
            </p>
          )}
        </div>
        <Button type="button" variant="ghost" size="md" onClick={onCancel} disabled={busy}>
          ← Back to products
        </Button>
      </div>

      <div className="product-form-page__body">
        {/* A. Basic */}
        <Section id="basic" title="A · Basic information">
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-internal">Internal ID</label>
                  <Input
                    id="pf-internal"
                    value={product?.internalId ?? ''}
                    readOnly
                    placeholder="Generated on save"
                    disabled={!isEdit}
                  />
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-name">Product name (English) *</label>
                  <Input
                    id="pf-name"
                    value={nameEn}
                    onChange={(e) => setNameEn(e.target.value)}
                    error={!!errors.nameEn}
                    aria-invalid={!!errors.nameEn}
                  />
                  {errorFor('nameEn')}
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-tamil">Product name (Tamil)</label>
                  <Input
                    id="pf-tamil"
                    value={nameTamil}
                    onChange={(e) => setNameTamil(e.target.value)}
                    lang="ta"
                  />
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-short">Short label *</label>
                  <Input
                    id="pf-short"
                    value={shortLabel}
                    onChange={(e) => setShortLabel(e.target.value.toUpperCase())}
                    error={!!errors.shortLabel}
                    placeholder="TOMATO"
                  />
                  {errorFor('shortLabel')}
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-sku">
                    SKU *{autoIds && !product ? ' · auto' : ''}
                  </label>
                  <div className="product-form__code-row">
                    <Input
                      id="pf-sku"
                      value={sku}
                      onChange={(e) => {
                        setSku(e.target.value.toUpperCase())
                        autoIdsRef.current = false
                        setAutoIds(false)
                      }}
                      error={!!errors.sku}
                      aria-invalid={!!errors.sku}
                      placeholder="FRU003"
                      readOnly={!!product}
                    />
                    {!product && (
                      <button
                        type="button"
                        className={`product-form__auto-toggle${autoIds ? ' product-form__auto-toggle--on' : ''}`}
                        onClick={() => {
                          autoIdsRef.current = !autoIds
                          setAutoIds(!autoIds)
                          if (!autoIds) void previewCodes(category)
                        }}
                        title={autoIds ? 'Switch to manual SKU' : 'Use next auto SKU'}
                      >
                        auto
                      </button>
                    )}
                  </div>
                  {errorFor('sku')}
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-plu">
                    PLU *{autoIds && !product ? ' · auto' : ''}
                  </label>
                  <div className="product-form__code-row">
                    <Input
                      id="pf-plu"
                      value={plu}
                      onChange={(e) => {
                        setPlu(e.target.value)
                        autoIdsRef.current = false
                        setAutoIds(false)
                      }}
                      error={!!errors.plu}
                      aria-invalid={!!errors.plu}
                      placeholder="1001"
                      readOnly={!!product}
                    />
                    {!product && (
                      <button
                        type="button"
                        className={`product-form__auto-toggle${autoIds ? ' product-form__auto-toggle--on' : ''}`}
                        onClick={() => {
                          autoIdsRef.current = !autoIds
                          setAutoIds(!autoIds)
                          if (!autoIds) void previewCodes(category)
                        }}
                        title={autoIds ? 'Switch to manual PLU' : 'Use next auto PLU'}
                      >
                        auto
                      </button>
                    )}
                  </div>
                  {errorFor('plu')}
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-brand">Brand</label>
                  <Select id="pf-brand" value={brand} onChange={(e) => setBrand(e.target.value)}>
                    <option value="">No brand</option>
                    {MOCK_BRANDS.map((b) => (
                      <option key={b} value={b}>{b}</option>
                    ))}
                  </Select>
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-category">Category *</label>
                  <Select
                    id="pf-category"
                    value={category}
                    onChange={(e) => setCategory(e.target.value)}
                    aria-invalid={!!errors.category}
                  >
                    <option value="">Select category</option>
                    {MOCK_CATEGORIES.map((c) => (
                      <option key={c} value={c}>{c}</option>
                    ))}
                  </Select>
                  {errorFor('category')}
                </div>
                <div className="product-form__field product-form__field-full">
                  <label className="product-form__field-label" htmlFor="pf-desc">Description</label>
                  <textarea
                    id="pf-desc"
                    className="input product-form__textarea"
                    rows={2}
                    value={description}
                    onChange={(e) => setDescription(e.target.value)}
                  />
                </div>
                <div className="product-form__field product-form__field-full">
                  <span className="product-form__field-label">Product image</span>
                  <div className="product-form__image-row">
                    <div className="product-form__image-preview" aria-hidden={!image.url}>
                      {image.url ? (
                        <img src={image.url} alt={image.alt || 'Product preview'} />
                      ) : (
                        <span className="product-form__image-empty">
                          {nameEn.trim().charAt(0).toUpperCase() || '—'}
                        </span>
                      )}
                    </div>
                    <div className="product-form__image-actions">
                      <input
                        type="file"
                        accept="image/*"
                        id="pf-image"
                        className="input"
                        onChange={handleImageChange}
                      />
                      {image.url && (
                        <Button type="button" variant="ghost" size="sm" onClick={clearImage}>
                          Remove image
                        </Button>
                      )}
                    </div>
                  </div>
                  {errorFor('image')}
                </div>
                <div className="product-form__field product-form__field-full product-form__toggles">
                  <label className="product-form__toggle">
                    <input
                      type="checkbox"
                      checked={isFavorite}
                      onChange={(e) => setIsFavorite(e.target.checked)}
                    />
                    <span>Favorite</span>
                  </label>
                  <label className="product-form__toggle">
                    <input
                      type="checkbox"
                      checked={isActive}
                      onChange={(e) => setIsActive(e.target.checked)}
                    />
                    <span>Active</span>
                  </label>
                </div>
            </Section>

            {/* B. Barcode manager */}
        <Section
          id="barcode"
          title="B · Barcode manager"
          single
          headerAction={
            <Button type="button" variant="ghost" size="sm" onClick={addBarcode}>
              Add barcode
            </Button>
          }
        >
                <div className="barcode-manager">
                  <div className="barcode-row barcode-row--head" aria-hidden>
                    <span>Type</span>
                    <span>Value</span>
                    <span>Primary</span>
                    <span />
                  </div>
                  {barcodes.map((barcode, index) => (
                    <div key={barcode.id} className="barcode-row">
                      <Select
                        aria-label={`Barcode ${index + 1} type`}
                        value={barcode.type}
                        onChange={(e) =>
                          setBarcodes((prev) =>
                            prev.map((b, i) =>
                              i === index ? { ...b, type: e.target.value as BarcodeType } : b
                            )
                          )
                        }
                      >
                        {BARCODE_TYPES.map((bt) => (
                          <option key={bt.value} value={bt.value}>{bt.label}</option>
                        ))}
                      </Select>
                      <Input
                        aria-label={`Barcode ${index + 1} value`}
                        value={barcode.value}
                        onChange={(e) =>
                          setBarcodes((prev) =>
                            prev.map((b, i) => (i === index ? { ...b, value: e.target.value } : b))
                          )
                        }
                        placeholder={barcode.type === 'plu' ? 'e.g. 1001' : 'e.g. 8901234567890'}
                        inputMode="numeric"
                      />
                      <input
                        type="radio"
                        name="primary-barcode"
                        aria-label={`Mark barcode ${index + 1} as primary`}
                        checked={barcode.isPrimary}
                        onChange={() => setPrimaryBarcode(barcode.id)}
                      />
                      <button
                        type="button"
                        className="barcode-remove"
                        aria-label={`Remove barcode ${index + 1}`}
                        onClick={() => removeBarcode(barcode.id)}
                        disabled={barcodes.length === 1}
                      >
                        ×
                      </button>
                    </div>
                  ))}
                </div>
                {errorFor('barcodes')}
            </Section>

            {/* C. Selling configuration */}
        <Section id="selling" title="C · Selling configuration">
                <div className="product-form__field product-form__field-full">
                  <span className="product-form__field-label">Sell mode *</span>
                  <div className="sell-mode-options" role="radiogroup" aria-label="Sell mode">
                    {SELL_MODES.map((mode) => (
                      <label
                        key={mode.value}
                        className={`sell-mode-option${sellMode === mode.value ? ' sell-mode-option--active' : ''}`}
                      >
                        <input
                          type="radio"
                          name="sell-mode"
                          value={mode.value}
                          checked={sellMode === mode.value}
                          onChange={() => handleSellModeChange(mode.value)}
                        />
                        <span className="sell-mode-option__label">{mode.label}</span>
                        <span className="sell-mode-option__hint">{mode.hint}</span>
                      </label>
                    ))}
                  </div>
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-unit">Unit *</label>
                  <Select id="pf-unit" value={unit} onChange={(e) => setUnit(e.target.value)}>
                    {unitOptions.map((u) => (
                      <option key={u} value={u}>{u}</option>
                    ))}
                  </Select>
                  {isNonScale && (
                    <span className="product-form__note">{NON_SCALE_HINT}</span>
                  )}
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-baseqty">
                    Pricing base quantity *
                  </label>
                  <Input
                    id="pf-baseqty"
                    type="number"
                    min="0.001"
                    step="any"
                    value={pricingBaseQty}
                    onChange={(e) => setPricingBaseQty(Number(e.target.value))}
                    error={!!errors.pricingBaseQty}
                  />
                  {errorFor('pricingBaseQty')}
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-minsale">
                    Minimum sale quantity *
                  </label>
                  <Input
                    id="pf-minsale"
                    type="number"
                    min="0.001"
                    step="any"
                    value={minSaleQty}
                    onChange={(e) => setMinSaleQty(Number(e.target.value))}
                    error={!!errors.minSaleQty}
                  />
                  {errorFor('minSaleQty')}
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-maxsale">
                    Maximum sale quantity
                  </label>
                  <Input
                    id="pf-maxsale"
                    type="number"
                    min="0"
                    step="any"
                    value={maxSaleQty ?? ''}
                    placeholder="No maximum"
                    onChange={(e) => setMaxSaleQty(toNumber(e.target.value))}
                    error={!!errors.maxSaleQty}
                  />
                  {errorFor('maxSaleQty')}
                </div>

                {sellMode === 'weight' && (
                  <div className="product-form__field">
                    <label className="product-form__field-label" htmlFor="pf-tare">
                      Approved tare preset (kg)
                    </label>
                    <Input
                      id="pf-tare"
                      type="number"
                      min="0"
                      step="0.001"
                      value={weightTare ?? ''}
                      placeholder="e.g. 0.010"
                      onChange={(e) => setWeightTare(toNumber(e.target.value))}
                    />
                    <span className="product-form__note">
                      Container tare approved for scale measurement
                    </span>
                  </div>
                )}

                {sellMode === 'prepack' && (
                  <>
                    <div className="product-form__field">
                      <label className="product-form__field-label" htmlFor="pf-preweight">
                        Prepack weight *
                      </label>
                      <Input
                        id="pf-preweight"
                        type="number"
                        min="0.001"
                        step="any"
                        value={prepackWeight ?? ''}
                        onChange={(e) => setPrepackWeight(toNumber(e.target.value))}
                        error={!!errors.prepackWeight}
                      />
                      {errorFor('prepackWeight')}
                    </div>
                    <div className="product-form__field">
                      <label className="product-form__field-label" htmlFor="pf-preunit">
                        Prepack unit *
                      </label>
                      <Select
                        id="pf-preunit"
                        value={prepackUnit}
                        onChange={(e) => setPrepackUnit(e.target.value)}
                      >
                        {MOCK_UNITS.map((u) => (
                          <option key={u} value={u}>{u}</option>
                        ))}
                      </Select>
                    </div>
                    <div className="product-form__field">
                      <label className="product-form__field-label" htmlFor="pf-perpack">
                        Price per pack (₹) *
                      </label>
                      <Input
                        id="pf-perpack"
                        type="number"
                        min="0"
                        step="0.01"
                        value={pricePerPack ?? ''}
                        onChange={(e) => setPricePerPack(toNumber(e.target.value))}
                        error={!!errors.pricePerPack}
                      />
                      {errorFor('pricePerPack')}
                    </div>
                  </>
                )}

                {isNonScale && (
                  <>
                    <div className="product-form__field">
                      <label className="product-form__field-label" htmlFor="pf-convfactor">
                        Conversion factor *
                      </label>
                      <Input
                        id="pf-convfactor"
                        type="number"
                        min="0.001"
                        step="any"
                        value={convFactor ?? ''}
                        placeholder="e.g. 1000"
                        onChange={(e) => setConvFactor(toNumber(e.target.value))}
                        error={!!errors.nonScaleConversion}
                      />
                    </div>
                    <div className="product-form__field">
                      <label className="product-form__field-label" htmlFor="pf-convbase">
                        Base unit *
                      </label>
                      <Input
                        id="pf-convbase"
                        value={convBaseUnit}
                        placeholder="e.g. ml"
                        onChange={(e) => setConvBaseUnit(e.target.value)}
                        error={!!errors.nonScaleConversion}
                      />
                    </div>
                    {errorFor('nonScaleConversion')}
                  </>
                )}
            </Section>

            {/* D. Pricing & tax */}
        <Section
          id="pricing"
          title="D · Pricing & tax"
          meta={<span className="product-form__section-meta">INR (₹)</span>}
        >
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-cost">
                    Purchase cost (₹) *
                  </label>
                  <Input
                    id="pf-cost"
                    type="number"
                    min="0"
                    step="0.01"
                    value={purchaseCost}
                    onChange={(e) => setPurchaseCost(Number(e.target.value))}
                    error={!!errors.purchaseCost}
                  />
                  {errorFor('purchaseCost')}
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-price">
                    Selling price (₹) *
                  </label>
                  <Input
                    id="pf-price"
                    type="number"
                    min="0"
                    step="0.01"
                    value={sellingPrice}
                    onChange={(e) => setSellingPrice(Number(e.target.value))}
                    error={!!errors.sellingPrice}
                    aria-invalid={!!errors.sellingPrice}
                  />
                  {errorFor('sellingPrice')}
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-mrp">
                    MRP (₹)
                  </label>
                  <Input
                    id="pf-mrp"
                    type="number"
                    min="0"
                    step="0.01"
                    value={mrp ?? ''}
                    placeholder="Optional"
                    onChange={(e) => setMrp(toNumber(e.target.value))}
                    error={!!errors.mrp}
                  />
                  {errorFor('mrp')}
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-hsn">HSN code</label>
                  <Input
                    id="pf-hsn"
                    value={hsnCode}
                    onChange={(e) => setHsnCode(e.target.value)}
                    placeholder="e.g. 0701"
                  />
                </div>
                <div className="product-form__field">
                  <span className="product-form__field-label">Tax treatment *</span>
                  <div className="segmented" role="radiogroup" aria-label="Tax treatment">
                    {TAX_CATEGORIES.map((tc) => (
                      <label
                        key={tc.value}
                        className={`segmented__option${taxCategory === tc.value ? ' segmented__option--active' : ''}`}
                      >
                        <input
                          type="radio"
                          name="tax-category"
                          value={tc.value}
                          checked={taxCategory === tc.value}
                          onChange={() => setTaxCategory(tc.value)}
                        />
                        <span>{tc.label}</span>
                      </label>
                    ))}
                  </div>
                </div>
            </Section>

            {/* E. Inventory */}
        <Section id="inventory" title="E · Inventory">
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-reorder">
                    Reorder threshold
                  </label>
                  <Input
                    id="pf-reorder"
                    type="number"
                    min="0"
                    step="any"
                    value={reorderThreshold}
                    onChange={(e) => setReorderThreshold(Number(e.target.value))}
                  />
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-opening">
                    {desktopMode ? 'Ledger stock (opening stock)' : 'Opening stock'}
                  </label>
                  <Input
                    id="pf-opening"
                    type="number"
                    min="0"
                    step="any"
                    value={desktopMode ? '' : (openingStock ?? '')}
                    placeholder={stockResolution.placeholder}
                    onChange={(e) => setOpeningStock(toNumber(e.target.value))}
                    disabled={stockResolution.openingStockDisabled}
                  />
                  {stockResolution.note && (
                    <span className="product-form__field-label">{stockResolution.note}</span>
                  )}
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-minalert">
                    Minimum stock alert
                  </label>
                  <Input
                    id="pf-minalert"
                    type="number"
                    min="0"
                    step="any"
                    value={minStockAlert ?? ''}
                    onChange={(e) => setMinStockAlert(toNumber(e.target.value))}
                  />
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-maxalert">
                    Maximum stock alert
                  </label>
                  <Input
                    id="pf-maxalert"
                    type="number"
                    min="0"
                    step="any"
                    value={maxStockAlert ?? ''}
                    onChange={(e) => setMaxStockAlert(toNumber(e.target.value))}
                  />
                </div>
                <div className="product-form__field product-form__field-full product-form__toggles">
                  <label className="product-form__toggle">
                    <input
                      type="checkbox"
                      checked={batchTracking}
                      onChange={(e) => setBatchTracking(e.target.checked)}
                    />
                    <span>Batch tracking</span>
                  </label>
                  <label className="product-form__toggle">
                    <input
                      type="checkbox"
                      checked={expiryTracking}
                      onChange={(e) => setExpiryTracking(e.target.checked)}
                    />
                    <span>Expiry tracking</span>
                  </label>
                </div>
            </Section>

            {/* F. Supplier mapping */}
        <Section id="supplier" title="F · Supplier mapping">
                <div className="product-form__field product-form__field-full">
                  <label className="product-form__field-label" htmlFor="pf-supplier">Supplier</label>
                  <Select
                    id="pf-supplier"
                    value={supplierId}
                    onChange={(e) => setSupplierId(e.target.value)}
                  >
                    <option value="">No supplier mapped</option>
                    {MOCK_SUPPLIERS.map((s) => (
                      <option key={s.id} value={s.id}>{s.name}</option>
                    ))}
                  </Select>
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-supcode">
                    Supplier product code
                  </label>
                  <Input
                    id="pf-supcode"
                    value={supplierProductCode}
                    onChange={(e) => setSupplierProductCode(e.target.value)}
                    disabled={!supplierId}
                    placeholder={supplierId ? 'e.g. GVF-TOM-001' : 'Select a supplier first'}
                  />
                </div>
                <div className="product-form__field">
                  <label className="product-form__field-label" htmlFor="pf-poref">
                    Purchase reference
                  </label>
                  <Input
                    id="pf-poref"
                    value={purchaseReference}
                    onChange={(e) => setPurchaseReference(e.target.value)}
                    disabled={!supplierId}
                    placeholder="Optional"
                  />
                </div>
            </Section>
      </div>

      <div className="product-form-page__actions">
        <span className="product-form__actions-hint">
          * required fields
        </span>
        <div className="product-form__actions-buttons">
          <Button type="button" variant="ghost" size="md" onClick={onCancel} disabled={busy}>
            Cancel
          </Button>
          <Button
            type="button"
            variant="secondary"
            size="md"
            onClick={() => void submit(true)}
            disabled={busy}
          >
            Save &amp; add another
          </Button>
          <Button type="submit" variant="primary" size="md" isLoading={busy}>
            Save product
          </Button>
        </div>
      </div>
    </form>
  )
}

ProductForm.displayName = 'ProductForm'
export default ProductForm
