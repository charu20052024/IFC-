# WeighPOS — Growth Enzyme

Retail weighing POS for produce, dairy, bakery, meat, pantry, and beverages. Desktop shell (WPF + WebView2) hosts a React UI with a **simulated weighing scale** and demo checkout — no physical scale or payment processing.

**Date:** 7 December 2026 · **Status:** local dev build, not pushed to origin/main

---

## 1. Stack

| Layer | Tech |
|--------|------|
| Desktop shell | WPF (.NET 10), WebView2 → bundled `wwwroot` (release) / `http://localhost:5173` (DEBUG) |
| UI | React 19, TypeScript, Vite 8 |
| Lint | Oxlint |
| Bridge | Typed JSON messages (`webview.ts` ↔ `MainWindow.xaml.cs`); frontend never touches SQL |
| Storage | Desktop: SQLite via bridge (`ProductStore.cs`); browser: `localStorage` |
| Styling | Plain CSS design tokens (white / orange `#FF790D` / grey / green `#16A34A`) |

---

## 2. How it runs

```bash
cd smartweighing-ui
npm install
npm run dev            # http://localhost:5173
npm run build          # tsc -b && vite build
npm run build:desktop  # build + sync dist → Desktop/wwwroot
npm run lint
```

Then start **SmartWeighing.Desktop** (Visual Studio or `dotnet run`). Restart the desktop app after `build:desktop` to pick up UI changes.

---

## 3. How the architecture works

```
React UI (Vite)
    │  postMessage { type, payload: { requestId, ... } }
    ▼
webview.ts  →  callDotnet<T>(type, payload)
    │  resolves on { type: 'bridge.result', payload: { requestId, ok, data | error } }
    ▼
MainWindow.xaml.cs  →  handlers (product.list / save / delete / nextCodes / …)
    ▼
ProductStore.cs  →  SQLite (transactional writes, uniqueness checks)
```

Rules:
- Frontend never issues SQL or touches the filesystem — everything goes through the typed bridge.
- Every request carries a `requestId`; responses correlate through a pending-promise map in `webview.ts`.
- Browser fallback: same `productService` API persists to `localStorage` (`weighpos-products-v1`) instead of the bridge.
- Error codes (`DUPLICATE_SKU`, `DUPLICATE_PLU`, `INVALID_SKU`, …) are mapped back to form fields by `mapBackendCodeErrors` in `ProductForm.tsx`.

---

## 4. What is implemented

### 4.1 App shell
- Fixed sidebar + topbar + scrollable content (1366×768 / 1920×1080)
- Nav groups: Main, Management, Operations, System; active item = soft peach + orange icon
- Pages: Dashboard, POS / Billing, Orders, Products, Purchases, Inventory, Sales Returns, Wastage, Reports, Settings

### 4.2 POS / Billing
- **Left:** simulated weighing scale; **right:** billing panel (customer, lines, discount, tax, payment, complete sale)
- Product catalogue loads from shared `productService` — one catalogue for POS and Products (no hardcoded lists)
- Cart lines: piece qty or weighed kg; customer select, % discount, demo tax, Cash / UPI / Card
- Checkout dialog: demo only (no payment, no persistence)

### 4.3 Simulated weighing scale
- Badge: `Simulated value (no scale connected)` · Stability: Simulated / Unverified
- Net / Gross / Tare · increments 10 / 50 / 100 / 500 g · +/−, manual entry, zero, tare, reset, optional auto simulation
- `Net = Gross − Tare` · `Line amount = Net × Price` · Add to bill passes **kg**
- Pure logic in `calculations.ts` — never implies real hardware

### 4.4 Products (premium module)
- **Full-page form**, sections A–F always open: Basic, Barcodes, Selling, Pricing & Tax, Inventory, Supplier
- Table, search, details, bulk import/export
- Sell-mode radio cards (weight / count / fixed-weight prepack) with hints; conditional fields per mode (tare, prepack weight, non-scale conversion)

### 4.5 SKU / PLU gap-fill generation
| | Rule |
|---|---|
| SKU | `PREFIX + 3 digits`, **no dash** — e.g. `FRU003`, `VEG001` |
| PLU | 4 digits, **1000–9999**, category-banded |
| Bands | Veg 1000 · Fruit 2000 · Grocery 3000 · DryFruit 4000 · Dairy 5000 · Bakery 6000 · Meat 7000 · Beverages 8000 · fallback 9000 |
| Sequence | PLU = band base + same sequence number (3rd fruit → `FRU003` / `2003`) |
| Gap-fill | **Lowest free sequence** per category — delete `FRU002` → next fruit gets `FRU002` / `2002` |

Implemented twice, same behaviour:
- C#: `ProductStore.FindNextFreeCodes` (scans stored codes inside the save transaction)
- TS: `nextFreeCodes` in `mock-data.ts` (browser path)

Auto mode: `skuAuto` / `pluAuto` draft flags → backend allocates on create. Edit mode: codes read-only.

### 4.6 Persistence
| Environment | Where | Details |
|---|---|---|
| Desktop | SQLite via bridge | `ProductStore.cs` — schema, transactional Save/Delete, `DUPLICATE_SKU` / `DUPLICATE_PLU` / `DUPLICATE_BARCODE` checks |
| Browser | `localStorage` | key `weighpos-products-v1`; demo catalogue seeded once via flag `weighpos-catalogue-seeded-v1` (won't re-seed after user deletes everything) |

Create and delete **survive refresh** in both environments.

### 4.7 Validation
- SKU: `^[A-Z0-9]{2,10}\d{3}$` — message *"SKU format is PREFIX000 (e.g. FRU003)"*
- PLU: integer 1000–9999
- New product: blank codes allowed (backend allocates); manual codes checked for uniqueness
- Backend error codes mapped to field errors on save

### 4.8 Unified catalogue
- POS and Products share `productService` (~29 seed items: `MOCK_PRODUCTS` + `EXTRA_SEED`)
- `toPosProduct` mapper converts full `Product` → lightweight POS shape (prepack uses `pricePerPack`)
- `ProductCatalogue` derives category chips dynamically from loaded products

---

## 5. Design

### Direction
Quiet **orange / white / grey** retail chrome. No gradients, glassmorphism, dark mode, or decorative logos. Green reserved for success/stable feedback.

### Tokens (`tokens.css`)
| Token | Value | Use |
|---|---|---|
| Primary | `#FF790D` (hover `#E86A00` / `#CC5E00`) | Actions, active states |
| Text | `#252525` | Headings, values |
| Muted | `#777777` | Labels, hints |
| Canvas | `#FFFFFF` | Page / cards |
| Sidebar | `#FAFAFA` | Nav, subtle fills |
| Border | `#E8E8E8` | Dividers, inputs |
| Light | `#F5F5F5` | Hover fills |
| Success | `#16A34A` (soft `#ECFDF5`) | Stable, saved |
| Danger | `#EF4444` | Errors, destructive |

### Patterns
- **Sell mode:** 3-column radio cards — bold label, muted hint on its own line, radio top-right; active card gets orange border + `#fff7ed` tint
- **Segmented controls** (tax category etc.): pill options, same active tint
- **Section cards:** lettered A–F, 2-column field grid, always open (no accordions)
- **Auto SKU/PLU:** ghost toggle button (`· auto`) + live preview from `getNextCodes`
- Inter font, tabular numerals for money/weight, 12px muted field labels

### Key CSS locations
| Concern | File |
|---|---|
| Design tokens | `src/design-system/tokens.css` |
| Components + product form | `src/design-system/components.css` |
| POS layout | `src/shell/pages/pos-billing.css` |
| Scale UI | `src/features/weighing-scale/weighing-scale.css` |

---

## 6. Project layout

```
SmartWeighing/
├── PROJECT.md                  # this file
├── SmartWeighing.Desktop/      # WPF WebView2 host
│   ├── MainWindow.xaml.cs      # bridge handlers
│   ├── Data/ProductStore.cs    # SQLite store
│   └── wwwroot/                # synced UI build (build:desktop)
└── smartweighing-ui/
    ├── src/
    │   ├── design-system/      # tokens, components, CSS
    │   ├── shell/
    │   │   ├── pages/          # Dashboard, pos-billing, products
    │   │   ├── components/     # BillingPanel, ProductCatalogue, …
    │   │   └── products/       # ProductForm, ProductTable, mock-data, types
    │   ├── features/
    │   │   ├── weighing-scale/ # SimulatedScale + calcs
    │   │   ├── purchases/      # scaffold
    │   │   └── inventory-control/ # scaffold
    │   └── webview.ts          # bridge callDotnet
    └── package.json
```

## 7. Key paths

| Concern | Path |
|---------|------|
| POS page | `src/shell/pages/pos-billing.tsx` |
| Billing panel | `src/shell/components/BillingPanel.tsx` |
| Scale | `src/features/weighing-scale/SimulatedScale.tsx` |
| Weight math | `src/features/weighing-scale/calculations.ts` |
| Product form | `src/shell/products/ProductForm.tsx` |
| Product service / seeds / gap-fill | `src/shell/products/mock-data.ts` |
| SQLite store | `SmartWeighing.Desktop/Data/ProductStore.cs` |
| Bridge (frontend) | `src/webview.ts` |
| Bridge (host) | `SmartWeighing.Desktop/MainWindow.xaml.cs` |
| Tokens | `src/design-system/tokens.css` |
| Nav registry | `src/shell/pages.tsx` |

---

## 8. Not built yet

- Real scale hardware, payments
- ProductTable: Deactivate / Activate action
- POS quantity dialog for weight/count/prepack flows
- Orders, Sales Returns, Wastage, Reports, Settings → placeholder pages
- Purchases / inventory type scaffolds only

## 9. Scripts

| Command | Purpose |
|---------|---------|
| `npm run dev` | Vite dev server |
| `npm run build` | Typecheck + production build |
| `npm run build:desktop` | Build + sync to Desktop/wwwroot |
| `npm run lint` | Oxlint |
| `npm run preview` | Preview production build |
