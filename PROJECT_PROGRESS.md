# Project Progress

**Last Updated:** 2026-12-12<br>
**Repository Root:** `IFC-` (confirmed project root; no nested `weighpos/` directory)  
**Blueprint Source of Truth:** [Growth_Enzyme_Weighing_Scale_Product_Blueprint.md](./Growth_Enzyme_Weighing_Scale_Product_Blueprint.md)

---

## 1. Project Purpose & Target Platform

- **Purpose:** Build an offline-first desktop weighing, inventory, and retail POS application for Indian weighing-based retail businesses (supermarkets, produce, meat/fish/dairy, bakery, sweets, dry fruits, and bulk retail), connecting to commercial weighing scales, printers, and scanners without requiring internet connectivity or cloud subscriptions.
- **Confirmed Windows Target (Project Owner):** **Windows desktop (`net10.0-windows`)** is confirmed by the project owner as the target platform, with the active native WPF UI spike located at `src/WeighPOS/` (`.NET SDK 10.0.404` installed on this workstation).
- **Internal Host & UI Architecture Status (`PROPOSED` / `UNCONFIRMED`):** Per [ADR-001](./docs/decisions/ADR-001-desktop-architecture.md) and Blueprint §3/§19, the final production UI/host split (`WPF + WebView2 + React` vs. `pure WPF`) remains **PROPOSED / UNCONFIRMED** pending M0 hardware and store discovery. The current `src/WeighPOS` app is a native WPF UI spike, not a finalized architecture commitment.

---

## 2. Current WPF App Status & Verified Build / UIA Result

- **App Entry Point:** `src/WeighPOS/App.xaml` (`StartupUri="MainWindow.xaml"`), `net10.0-windows`, `Microsoft.Web.WebView2` NuGet added, zero database, zero hardware integration.
- **UI Bridge:** `MainWindow.xaml` embeds `WebView2` (x:Name="ReactWebView") spanning the entire outer `Grid` (`Grid.RowSpan="4"`). `MainWindow.xaml.cs` constructor sets `ReactWebView.Source` with a millisecond timestamp cache-buster (`http://localhost:5173?v=<ticks>`) so WPF fetches fresh from the Vite dev server on every `dotnet run`. React renders full-screen, replacing the WPF columns.
- **Dev workflow:** Edit React files in `smartweighing-ui/src/` → Vite hot-reloads browser → WPF `FileSystemWatcher` detects source changes (800ms debounce) and auto-refreshes WebView2 with a fresh `localhost:5173?v=<ticks>` URL. No manual restart needed.
- **Verified Status Checklist (`2026-12-08`):**
  - **Windows desktop target:** **CONFIRMED** (`net10.0-windows`).
  - **Build (`dotnet build`):** **PASSED** (`0 Warning(s)`, `0 Error(s)`).
  - **App launch (`dotnet run`):** **PASSED** — WPF window opens (detached process).
  - **WebView2 overlay behavior:** **FIXED** — Previously `WebView2` was first child of outer Grid with `Grid.RowSpan="4"`, covering all WPF content. Moved into center column inner Grid only. Left column, right column, top bar, banner, and shortcut bar are no longer hidden behind WebView2.
  - **First interactive slice (in-memory sample catalog search, sell-mode filtering, and active-item preview):** **IMPLEMENTED** in `src/WeighPOS/`.
  - **App launch & Windows UI Automation (UIA) checks:** **PASSED** (previous run):
    - **Search filtering (`ValuePattern`):** `"tom"` → `1 of 6 shown` (`Tomato (Sample)`).
    - **Combined search + sell-mode filter:** `Weight (kg/g)` + `"pack"` → `0 of 6 shown`; `Count (piece/pack)` + `"pack"` → `1 of 6 shown`.
    - **`Prepack` empty state:** `0 of 6 shown`, `"No matching sample items"`, `ClearFiltersButton` visible.
    - **`Clear filters` (`InvokePattern`):** Restored `6 of 6 shown`, `Search=''`, `All items` checked.
    - **Item previews:** `Tomato (Sample)` → `₹60.00 / kg (Example)`, `₹75.00`; `Rice (Sample)` → `Rate TBD (Placeholder)`, `TBD`; `Packaged item (Placeholder)` → `Price TBD (Placeholder)`, `"Count-mode placeholder (not scale-priced)"`, `TBD`.
    - **Disabled billing controls:** `Add to bill F4`, `Print label F6`, `Complete sale (Unavailable) F9` all `IsEnabled=False`.
    - **UIA keyboard focusability:** All items, Weight/Count/Prepack chips, SearchInputBox, Tomato ListBoxItem all `IsKeyboardFocusable=True`.
  - **Visual & Physical Keyboard Checks (Not Directly Observed):** **PENDING** — requires manual visual inspection of running window:
    - 1366×768 layout fit at window size.
    - Text clipping and wrapping (notably simulated banner text at line ~113 has no `TextWrapping`).
    - Keyboard focus ring (`2 px` `PosFocusVisualStyle`) visibility.
    - Physical `Tab` / arrow-key traversal order.
    - WebView2 runtime behavior with `npm run dev` serving `localhost:5173`.

---

## 3. Work Completed So Far

1. **Repository & Blueprint Inspection:** Audited repository state, local toolchain (`.NET 10.0.404` SDK, `Node v24.16.0`, `npm 11.13.0`, Edge WebView2 Runtime), and `Growth_Enzyme_Weighing_Scale_Product_Blueprint.md`.
2. **M0 Discovery & Architecture Documentation (`docs/`):**
   - Created primary M0 deliverables ([ADR-001-desktop-architecture.md](./docs/decisions/ADR-001-desktop-architecture.md) and [hardware-discovery-checklist.md](./docs/hardware-discovery-checklist.md)) and supporting M0 documents ([hardware-compatibility.md](./docs/hardware-compatibility.md), [compliance-checklist.md](./docs/compliance-checklist.md), [ui-direction.md](./docs/ui-direction.md)).
   - Audited and refined all five documents to separate confirmed choices from `PROPOSED` / `UNCONFIRMED` / `TBD` items, add blocking hardware and compliance gates, and enforce accessible amber/muted text contrast rules.
3. **Static Counter-First POS Screen (`src/WeighPOS/`):**
   - Replaced the initial `800×450` splash shell with a `1366×768` counter-first three-column WPF layout aligned with Blueprint §10 and `docs/ui-direction.md`.
   - Aligned `F4` (`Add to bill`) and `F9` (`Complete sale (Unavailable)`) bottom shortcut bar labels with their disabled buttons and marked shortcuts explicitly as illustrative/inactive.
4. **First Interactive UI Slice (`src/WeighPOS/`):**
   - Implemented in-memory sample catalog search (case-insensitive across name and sell-mode labels) combined (`AND`) with keyboard-accessible sell-mode filter `RadioButton` chips (`All items`, `Weight (kg/g)`, `Count (piece/pack)`, `Prepack`).
   - Made sample item tiles selectable in a `ListBox` with keyboard focus rings and distinct selected styling.
   - Wired selection to the `Active item preview (Placeholder)` card using exact integer/decimal math for the `Tomato (Sample)` example only (`₹60.00 / kg` × `1.250 kg` = `₹75.00`), preserving `TBD` on all unpriced items and showing a count-mode placeholder note for `Packaged item (Placeholder)` without deriving price from weight.
   - Added an empty-filter state (`"No matching sample items"`) with a working `Clear filters` button and a search `Clear` button.
5. **Unslop UI Craft Review of Current WPF Files (`src/WeighPOS/` & `docs/ui-direction.md`):**
   - Verified adherence to the preliminary UI baseline: neutral light ramp (`#FAFAFA`/`#FFFFFF`/`#F4F4F5`), `#29382F` accent, 4 px spacing rhythm, `Typography.NumeralAlignment="Tabular"`, contrast-safe amber (`#92400E` text with `#D97706` dot only), keyboard focus visuals, high-contrast disabled buttons, and zero emojis/gradients/glows.
   - Noted open UI items: visual focus-ring appearance, layout/wrapping at `1366×768`, and physical `Tab`/arrow-key traversal remain **`PENDING`** (not directly observed during UIA testing); `Prepack` currently shows the empty-filter state (no sample prepack item defined); Tamil/English typography + touch ergonomics remain `UNCONFIRMED`.

---

## 4. Files Created or Changed

### M0 Documentation (Created & Refined)
- `docs/decisions/ADR-001-desktop-architecture.md` — Primary M0 ADR (repo root layout confirmed; stack/topology `PROPOSED`)
- `docs/hardware-discovery-checklist.md` — Primary M0 hardware & store workflow discovery checklist (`UNCONFIRMED` / `TBD`)
- `docs/hardware-compatibility.md` — Supporting M0 compatibility matrix (0 verified devices; `Simulator` planned `TEST ONLY`)
- `docs/compliance-checklist.md` — Supporting M0 India Legal Metrology, GST, security, backup, update, and licensing checklist
- `docs/ui-direction.md` — Supporting M0 preliminary UI/UX craft baseline (`PRELIMINARY BASELINE` / `PROPOSED`)

### WPF UI Spike (`src/WeighPOS/`)
- `src/WeighPOS/WeighPOS.csproj` — Modified: added `Microsoft.Web.WebView2` NuGet (`1.0.3065.39`) for WebView2 bridge to React dev server.
- `src/WeighPOS/App.xaml.cs` — Existing WPF app code-behind (unmodified by agent)
- `src/WeighPOS/AssemblyInfo.cs` — Existing assembly metadata (unmodified by agent)
- `src/WeighPOS/App.xaml` — Modified: light neutral/semantic brushes, `#29382F` brand accent, focus ring style, filter chip, sample tile, and disabled button styles
- `src/WeighPOS/MainWindow.xaml` — Modified: counter-first POS layout, simulated weight readout, search + filter chips + sample tile grid + empty-filter state, active-item preview bindings, empty bill/totals, inactive shortcut bar; **WebView2 moved from center column to span the entire outer Grid (`Grid.RowSpan="4"`) so React (`localhost:5173`) renders full-screen, replacing the WPF columns**.
- `src/WeighPOS/MainWindow.xaml.cs` — Modified: in-memory placeholder catalog, combined search/sell-mode filtering, selection state, and exact Tomato example calculation

### Progress Tracking
- `PROJECT_PROGRESS.md` — Created in repository root (this file)

*(Untouched: `Growth_Enzyme_Weighing_Scale_Product_Blueprint.md`. Nothing has been staged, committed, or pushed in Git beyond the initial blueprint commit `9501eba`.)*

---

## 5. Features Still Static / Placeholders

- **WebView2 → React Dev Bridge (`Dev mode only`):** `WebView2` in `MainWindow.xaml` loads `http://localhost:5173`; run `npm run dev` in `SmartWeighing/smartweighing-ui` alongside `dotnet run` in `src/WeighPOS`. Production build will point at bundled `wwwroot` instead of localhost.

- **Store & Session Header (`Placeholder`):** `Store: Placeholder`, `Counter 01 (Placeholder)`, `Operator: Placeholder`, `Shift: Not opened (Static preview)`.
- **Weighing Scale & Weight Readout (`SIMULATED · NOT CONNECTED`):**
  - `Scale: Disconnected (No hardware)` and non-dismissible `TEST / SIMULATED PREVIEW` banner.
  - Static simulated values: `1.250 kg` net, `1.300 kg` gross (`Gross (Sim.)`), `0.050 kg` tare (`Tare (Sim.)`), `Stability: Unverified`.
  - No serial, TCP, HID, or simulator adapter/background loop exists yet.
- **Catalog & Pricing (`Placeholder` / `Sample`):**
  - 6 hardcoded in-memory sample items (`Tomato (Sample)` at Blueprint §6.2 example `₹60.00 / kg`; `Rice (Sample)`, `Apple (Sample)`, `Onion (Sample)`, `Cashew (Sample)`, `Packaged item (Placeholder)` all marked `Rate TBD (Placeholder)` / `Price TBD (Placeholder)`).
  - No `Prepack` sample item exists (`Prepack` chip displays the empty-filter state).
  - No numeric SKUs, PLUs, barcodes, local database (`SQLite`/`EF Core`), or barcode wedge scanner input.
- **Billing, Checkout, Printing & Shortcuts (`Disabled` / `Unavailable`):**
  - `Add to bill (F4)`, `Print label (F6)`, and `Complete sale (Unavailable) (F9)` are disabled (`IsEnabled="False"`).
  - `Current bill` is static/empty (`0 items`, `Subtotal ₹0.00`, `Tax / Discount (Rules TBD) ₹0.00`, `Total ₹0.00`).
  - Bottom shortcut bar keys (`F2`, `F4`, `F6`, `F9`, `ESC`) are illustrative only; no keyboard command handlers are wired.
  - Remaining blueprint §10 screens (`Dashboard`, `Weigh & Label`, `Products`, `Inventory`, `Purchases`, `Sales`, `Reports`, `Hardware` diagnostics, `Settings`) are not implemented.

---

## 8. UI Inspection & Fix Log (`2026-12-08`)

### Tests Performed
- `dotnet build src/WeighPOS/WeighPOS.csproj` → **PASSED** (`0 Warning(s)`, `0 Error(s)`)
- `dotnet run src/WeighPOS/WeighPOS.csproj` (detached) → **PASSED** — WPF window launches
- Static XAML review for layout, clipping, wrapping, focus ring, tab navigation, WebView2 overlay

### Issues Discovered
1. **WebView2 overlay (initially):** `<wv2:WebView2 Source="http://localhost:5173" Grid.RowSpan="4"/>` was first child of outer `Grid` spanning all 4 rows, covering all WPF content. Fixed by moving WebView2 into center column, then finally to span entire outer Grid for full-screen React.
2. **Simulated banner text wrapping (PENDING visual):** Banner text at `MainWindow.xaml:~113` (`— No weighing scale, database, or printer is connected...`) has no `TextWrapping`; may clip horizontally at `MinWidth="1024"`.
3. **Keyboard focus ring visibility (PENDING visual):** `PosFocusVisualStyle` (`2 px` border) defined in `App.xaml`; cannot confirm visibility without running window inspection.
4. **Tab / arrow-key navigation (PENDING visual):** Standard WPF focus traversal expected; cannot confirm without physical keyboard testing.

### Fixes Completed
1. **WebView2 full-screen React:** Removed WebView2 from center column inner Grid; re-added to outer `Grid` spanning all 4 rows (`Grid.RowSpan="4"`). React (`localhost:5173`) now renders full-screen, replacing the WPF columns (status bar, catalog, bill, shortcut bar hidden behind WebView2).
2. **WebView2 cache-buster:** `MainWindow.xaml.cs` constructor sets `ReactWebView.Source` with `DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()` query param, so WPF fetches fresh from `localhost:5173` on every `dotnet run` — no manual `v=` bump needed.

### Remaining Issues
1. **Banner text clipping:** Verify `TextWrapping` on simulated banner `TextBlock` at narrow window widths (`MinWidth="1024"`).
2. **Focus ring visibility:** Visually confirm `2 px` focus ring appears on focused controls.
3. **Tab / arrow-key navigation:** Physically test keyboard traversal through chips, search box, list items, and buttons.
4. **WebView2 + localhost:** Run `npm run dev` in `SmartWeighing/smartweighing-ui` and confirm React UI renders inside WPF center column.

---

## 6. Decisions & Hardware Details Still Awaiting Confirmation

- **Hardware (All `UNCONFIRMED` in `docs/hardware-discovery-checklist.md`):**
  - Weighing scale manufacturer, model, firmware, Legal Metrology stamp, `Max`/`Min`/`e`/`d`, port/pinout (RS232 vs. TTL), USB VID/PID/serial identity, protocol framing, gross/net/tare semantics, stability flag/window, stale timeouts, and raw frame samples.
  - Receipt printer & label printer models, media widths/DPI, command languages (ESC/POS, ZPL, TSPL, Windows driver), status readback capability, and Tamil Unicode/raster support.
  - Barcode scanner model, interface mode, terminators, and store variable-measure barcode layout (plus standalone label-scale PLU sync needs, if any).
  - Cash drawer and customer-facing display presence/protocols; counter touchscreen vs. physical keyboard availability; `1366×768` vs. `1920×1080` DPI scaling.
- **Platform & Architecture (`PROPOSED` / `UNCONFIRMED` in `ADR-001`):**
  - Final Windows UI host approach (`WPF + WebView2 + React` vs. `pure WPF`), pending M0 hardware/driver and Tamil printing discovery.
  - `SQLCipher` DB encryption vs. Windows disk encryption + `ProgramData` ACLs; portable backup credential/destination strategy.
- **Compliance & Store Policy (`UNCONFIRMED` in `docs/compliance-checklist.md` & `hardware-discovery-checklist.md`):**
  - Legal Metrology approval for external PC display/tare/price-computing and loose vs. prepacked/food label declarations.
  - GST registration/HSN/invoice series/e-invoicing scope and accountant sign-off on proposed midpoint-away-from-zero paise rounding.
  - Store policies for batch/expiry tracking, returns/spoilage, negative-stock overrides, manual-weight contingency governance, and Tamil/English UI copy & typography (`docs/ui-direction.md`).

---

## 7. Next Planned Step

1. **Complete Pending Visual & Physical Keyboard Checks:** Visually spot-check `WeighPOS.exe` (`PENDING`: `2 px` focus-ring appearance, `1366×768` layout/wrapping, and physical `Tab`/arrow-key traversal order).
2. **Complete M0 Field Discovery & Confirm Architecture Gate:** Fill in [hardware-discovery-checklist.md](./docs/hardware-discovery-checklist.md) and [compliance-checklist.md](./docs/compliance-checklist.md) with real store/hardware details and confirm the V1 host architecture in [ADR-001](./docs/decisions/ADR-001-desktop-architecture.md) before scaffolding `Domain`, `Infrastructure` (`SQLite`), or real hardware adapters.

---

## 9. Purchases Browser Preview `localStorage` Persistence (`2026-12-08`)

- **Summary of Change:** Replaced volatile in-memory-only `Map` storage in `createPurchaseService()` with `localStorage` persistence under `BROWSER_PURCHASE_STORAGE_KEY` (`'weighpos-purchases-v1'`) for the localhost browser-preview fallback (`mode: 'browser-memory'`). Desktop SQLite (`createDesktopPurchaseService`, `createHttpPurchaseService`, `MainWindow.xaml.cs`, `PurchaseStore.cs`, and SQLite schema) was kept unchanged.
- **Behavior Implemented:**
  - Persists `createDraft`, `updateDraft`, `confirmReceipt`, and `cancelDraft` mutations in `localStorage` and hydrates `listReceipts` / `getReceipt` plus monotonic `receiptSeq` (`GRN-000N`) across reloads.
  - Validates and sanitizes stored entries (`sanitizeStoredReceipt`, `sanitizeStoredItem`); safely ignores malformed JSON, unexpected payloads, or corrupt entries and catches `localStorage` quota/private-mode errors without crashing.
  - Updated browser-preview labels in `PurchasesPage.tsx` (`Browser local storage`) and `ReceiptForm.tsx` to state clearly that fallback drafts are saved in this browser only and are not synced with desktop SQLite.
- **Files Modified:**
  - `SmartWeighing/smartweighing-ui/src/features/purchases/services/purchaseService.ts`
  - `SmartWeighing/smartweighing-ui/src/features/purchases/services/purchaseService.test.ts`
  - `SmartWeighing/smartweighing-ui/src/features/purchases/PurchasesPage.tsx`
  - `SmartWeighing/smartweighing-ui/src/features/purchases/components/ReceiptForm.tsx`
  - `SmartWeighing/smartweighing-ui/src/shell/pages/purchases.tsx`
  - `PROJECT_PROGRESS.md`
- **Verified Frontend Checks (post-edit):**
  - `npm test` (`vitest run`): **28 passed, 0 failed** across 3 files (`calculations.test.ts`: 13, `purchaseService.test.ts`: 11 including reload & corrupt/quota `localStorage` tests, `mock-data.test.ts`: 4).
  - `npm run lint` (`oxlint`): **0 errors** (12 pre-existing warnings in unrelated shell components).
  - `npm run build` (`tsc -b && vite build`): **PASSED** in 437 ms.
- **Remaining Limitations:**
  - Browser-preview `localStorage` drafts (`weighpos-purchases-v1`) live per browser origin/profile only and are **not** synced to `%LOCALAPPDATA%\SmartWeighing\weighpos.db` when the desktop app is offline.
  - `SmartWeighing.Desktop/wwwroot` was left untouched since desktop SQLite code was excluded from this change.
- **Live Browser Verification (`2026-12-08`, `http://localhost:5173`):** **BLOCKED / NOT EXECUTED.**
  - Prepared isolated standalone localhost mode (stopped background `SmartWeighing.Desktop.exe` `task-683` so `127.0.0.1:5174` was offline and localhost would exercise `Browser local storage` / `localStorage` fallback).
  - Browser automation (`chrome_devtools` MCP) could not attach to Google Chrome (`ENOENT: no such file or directory, open 'C:\Users\LOQ\AppData\Local\Google\Chrome\User Data\DevToolsActivePort'`).
  - As a result, live draft creation, page reload persistence, post-refresh editing, and cancellation in Chrome could not be executed or confirmed; reload persistence remains verified only by Vitest unit tests (`28 passed, 0 failed`).

---

## 10. Architecture Decision: Desktop vs. Localhost Data Sharing (`2026-12-08`)

- **Decision:** **Shared purchase data between standalone `localhost` browsers and the desktop application is NOT required for V1.** Keep the desktop WPF/WebView2 + local SQLite bridge as the sole authoritative production persistence path, and treat standalone `localhost` browser persistence (`localStorage` / dev-only loopback HTTP) as non-production development/preview behavior.
- **Confirmed Requirements (`Growth_Enzyme_Weighing_Scale_Product_Blueprint.md` & `ADR-001`):**
  - **V1 Single-Terminal Desktop App (Blueprint §3, §3.1, §18; ADR-001 §2.2, §2.4):** Runs locally on Windows (`C# .NET 10`, `WPF`, `WebView2`, bundled `React` assets, local NTFS `SQLite`). One desktop process owns the local database (`%LOCALAPPDATA%\SmartWeighing\weighpos.db`).
  - **No Local HTTP Server in V1 Production (Blueprint §3 L101; ADR-001 §2.2 L36–L37):** *"No local HTTP server is needed for the single-terminal version"* and WebView2 must not navigate to remote content in production builds.
  - **Purchases P0 Functional Requirement (Blueprint §4 L120, §8.4, §9, M3):** Purchases must support goods receipt confirmation that atomically creates `stock_movements` and updates `stock_balances` in SQLite inside one transaction.
- **Assumptions & Unconfirmed / Non-Blueprint Items:**
  - `http://localhost:5173` is assumed to be a developer-only Vite preview (`PROJECT_PROGRESS.md` §2, §5), not an end-user deployment surface.
  - The already-implemented `LocalPurchaseApiServer` (`127.0.0.1:5174`) and `localStorage` fallback (`weighpos-purchases-v1`) are **dev/preview conveniences**, not Blueprint requirements. If shared browser/desktop access during development is still desired by the project owner, **assumption:** keeping `LocalPurchaseApiServer` restricted to debug/dev builds (`#if DEBUG`) avoids conflicting with Blueprint §3's single-terminal production boundary.
  - Multi-counter / multi-client HTTP API access belongs to **Multi-counter LAN (`M6` / P2, Blueprint §3 L82 & §3.1 L106)** and remains out of V1 scope.
- **Smallest Next Step:**
  - **Default V1 path (per Blueprint):** Implement **atomic purchase receipt confirmation (`received` status + `stock_movements` / `stock_balances` updates)** in desktop `PurchaseStore` / WebView2 bridge + `ReceiptForm` (while gating `LocalPurchaseApiServer` to `#if DEBUG` if retained for dev).
  - **If owner explicitly keeps dev-time browser/desktop sharing:** Enable Chrome remote debugging (`chrome://inspect/#remote-debugging`) and run one live side-by-side verification pass between `SmartWeighing.Desktop.exe` (`127.0.0.1:5174`) and `http://localhost:5173` before adding confirmation.

---

## 11. Atomic Receipt Confirmation & Inventory Ledger (`PurchaseStore`, `2026-12-08`)

- **Summary of Implementation:** Implemented atomic draft-to-received receipt confirmation in `PurchaseStore.Confirm(string id)` backed by `stock_movements` and `stock_balances` inside a single `SqliteDatabase.Write` transaction (migration `003_purchases_confirmation_stock`).
- **Blueprint Alignment (§6.2, §8.4, §9, §11):**
  - Additive schema migration `003_purchases_confirmation_stock`: adds `confirmed_at TEXT` to `purchases` (checked via `PRAGMA table_info` so existing DBs preserve data), creates `stock_movements` (`signed_qty_micros <> 0`, integer paise cost/value snapshots, and `UNIQUE (movement_type, source_type, source_line_id)` preventing duplicate stock postings), and creates `stock_balances` keyed by `(product_id, batch_number, expiry_date)` with `quantity_micros >= 0` and weighted-average `avg_unit_cost_paise`.
  - Native confirmation validation in `PurchaseStore.Confirm`: requires `'draft'` status (`INVALID_STATUS` on duplicate/cancelled confirmation), non-empty `supplier_invoice_no` (`INVALID_INVOICE_NO`), valid dates, `received_qty_micros > 0` (`INVALID_QUANTITY`), `discount_paise <= subtotal_paise` (`INVALID_DISCOUNT`), and non-empty valid `expiry_date` (`INVALID_EXPIRY_DATE`) when `products.data.expiryTracking` is `true`.
  - Executes receipt status update (`status = 'received'`, `confirmed_at`), `'inbound'` `stock_movements` inserts (`source_type = 'purchase_receipt'`), and `stock_balances` upserts (`RoundDivHalfAwayFromZero` weighted-average cost) in one SQLite transaction with automatic rollback on failure.
  - Added read queries `PurchaseStore.ListMovements(...)` and `PurchaseStore.ListBalances(...)` plus `confirmedAt` mapping in `PurchaseBridgeMapper.ToReceiptDto`.
- **Files Modified:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/PurchaseStore.cs`
  - `SmartWeighing/SmartWeighing.Desktop/Data/PurchaseBridgeMapper.cs`
  - `SmartWeighing/SmartWeighing.Desktop.Tests/PurchaseStoreTests.cs`
  - `SmartWeighing/SmartWeighing.Desktop.Tests/Program.cs`
  - `PROJECT_PROGRESS.md`
- **Verification Results (post-edit):**
  - `dotnet build SmartWeighing/SmartWeighing.Desktop.Tests/SmartWeighing.Desktop.Tests.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (Release): **18 passed, 0 failed** (including `Confirm_UpdatesStatusRecordsMovementsAndComputesWeightedAverageBalances`, `Confirm_RejectsDuplicateOrCancelledConfirmationWithoutDoublePosting`, `Confirm_RejectsInvalidDraftsWithoutPartialUpdates`, and `Confirm_RollsBackReceiptStatusAndEarlierMovements_WhenLaterSqlWriteFails`).
  - `dotnet build SmartWeighing/SmartWeighing.Desktop.Tests/SmartWeighing.Desktop.Tests.csproj --no-restore` (Debug): **FAILED (`MSB3027`/`MSB3021`)** because an already-running `bin\Debug\net10.0-windows\SmartWeighing.Desktop.exe` process holds a file lock on the Debug executable.
  - Frontend (`SmartWeighing/smartweighing-ui`, run before final C# test adjustment; no frontend files edited after): `vitest run` **28 passed, 0 failed**, `oxlint` **0 errors** (12 pre-existing warnings), `tsc -b && vite build` **PASSED**.
- **Remaining Work & Clarifications Needed:**
  - Wire `purchase.confirm` through `MainWindow.xaml.cs`, `createDesktopPurchaseService` (`supportsConfirmation: true` + `confirmReceipt`), and `ReceiptForm.tsx` UI.
  - **Clarification — Weighted-average valuation basis (Blueprint §9 / §14):** Currently `avg_unit_cost_paise` weights `line.UnitCostPaise` by `received_qty_micros` (while `stock_movements.total_value_paise` records `line.LineTotalPaise`); confirm with accountant whether invoice-level discounts and GST (`exclusive` pre-tax vs ITC-ineligible tax-inclusive) should adjust `avg_unit_cost_paise`.
  - **Clarification — Inventory consumption & UI sync:** Confirm how `Products` (`currentStock`) / `POS / Billing` will aggregate sellable quantity from `stock_balances` (e.g., expired batch exclusion) and whether `inventory.changed` WebView2 events should be emitted on `Confirm`.

---

## 12. Audit: Purchase Stock Integration with `ProductStore` & POS (`2026-12-08`)

- **Current Stock Handling Trace:**
  - **POS (`pos-billing.tsx`, `productTypes.ts`, `CheckoutDialog.tsx`):** `toPosProduct` strips `currentStock`, `openingStock`, `reorderThreshold`, and `expiryTracking`. Neither `ProductCatalogue`, `WeighInterface`, `BillingPanel`, nor `CheckoutDialog` reads, checks, or deducts stock; `handleCheckoutComplete` only clears `sessionStorage` cart state and increments a `sessionStorage` invoice sequence (`weighpos-invoice-seq`).
  - **Catalog (`ProductStore.cs`, `ProductTable.tsx`, `ProductDetails.tsx`, `mock-data.ts`):** `ProductStore` stores `currentStock` only as a static JSON field inside `products.data` (initially from `SEED_PRODUCTS`). It never queries `stock_balances` and never writes `stock_movements`. `DashboardPage` shows static `'Low stock': '—'`.
- **Blueprint Source of Truth & Rules (`Growth_Enzyme_Weighing_Scale_Product_Blueprint.md` §9, §11, §11.1, §12):**
  - Append-only `stock_movements` ledger + transactionally updated `stock_balances` projection is the authoritative source of stock (`available = on-hand - reservations`; `quarantine`/damaged separate).
  - Negative stock is blocked by default (`INSUFFICIENT_STOCK`) and enforced atomically in SQLite during `finalize-sale` (§11.1), unless manager-authorized override with reason/audit is configured.
  - Batch/expiry and FIFO/FEFO picking apply to expiry-tracked products and are separate from weighted-average valuation. Draft carts do not deduct stock.
- **Consistency Assessment:**
  - `POS / Billing` itself is unaffected right now only because desktop sales checkout is not yet wired to SQLite.
  - However, **`products.data.currentStock` and `stock_balances` are currently disconnected**: `PurchaseStore.Confirm` writes `stock_balances`, whereas `Products` displays static `products.data.currentStock` — meaning confirmed receipts do not update displayed product stock, and seeded mock quantities (e.g., `85` for Tomato) have no backing `stock_movements`.
- **Open Decisions Requiring Store/Accountant Confirmation:**
  - Whether expired batches (`expiry_date < business_date` for `expiryTracking` products) must be excluded from sellable `stock_balances` and blocked at POS checkout.
  - Whether initial catalog `openingStock` / `currentStock` requires an explicit `'opening'` `stock_movements` workflow (instead of static JSON `currentStock`), and whether negative-stock override is allowed in V1.
  - Confirm weighted-average cost basis (`avg_unit_cost_paise`: pre-tax vs GST-inclusive / discount-adjusted).
- **Smallest Safe Next Step:**
  1. Wire `purchase.confirm` across `MainWindow.xaml.cs` → `purchaseService.ts` → `ReceiptForm.tsx` so desktop users can confirm receipts into `stock_movements`/`stock_balances`.
  2. Derive read-only product `currentStock` by querying `stock_balances` (aggregating `SUM(quantity_micros)` per `product_id` instead of dual-writing `products.data` JSON) so `Products` and `PurchaseStore.Confirm` read the same authoritative stock projection before implementing §11.1 `sale.finalize`.

---

## 13. Audit: Opening / Seeded Stock Representation & `currentStock` Projection (`2026-12-08`)

- **Application Code Status:** **No application code modified** (Blueprint is silent on migrating pre-existing `products.data` JSON / `SEED_PRODUCTS` stock into the ledger).
- **What the Blueprint Explicitly Defines (`Growth_Enzyme_Weighing_Scale_Product_Blueprint.md`):**
  - **Operational opening stock (§4 L118, §9 L265–L266, §11 L359, §14 L422, §17 IN01):** New store/initial stock enters the append-only ledger via an `'opening'` (`Opening balance`) `stock_movements` entry (with unique source identity to prevent duplicates), updating `stock_balances` transactionally; Setup Wizard handles production opening stock separately from test/demo data (*"test vs production mode"*).
- **Where the Blueprint Is Silent (Decisions Required Before Migration):**
  1. **Existing `products.data` JSON / `SEED_PRODUCTS` backfill:** No rule exists for whether pre-existing `products.data.currentStock` or `openingStock` values (e.g., `SEED_PRODUCTS` Tomato `openingStock: 100`, `currentStock: 85` with zero transactions) should be migrated to `'opening'` `stock_movements`, skipped so balances start at `0`, or cleared for demo items.
  2. **Cost & batch/expiry for any migrated opening balance:** `stock_balances` and `stock_movements` require `unit_cost_paise` / `avg_unit_cost_paise` and `(batch_number, expiry_date)`; the Blueprint does not specify whether legacy `products.data` rows should use `purchaseCost` or `0`, or how `expiryTracking = true` products without batch/expiry metadata should be backfilled.
  3. **`ProductForm` / `BulkImportExport` write behavior:** Unclear whether creating/importing a product with `openingStock` / `currentStock` in desktop mode should post an audited `'opening'` `stock_movements` row or be removed in favor of a dedicated Setup Wizard / Opening Stock screen.
- **Identified Smallest Safe Change (Blocked on Decisions Above):**
  - Keep `stock_balances` updated solely by transactional `stock_movements` (never write back to `products.data.currentStock` JSON).
  - Have `ProductStore.List()` / `Get()` compute `currentStock` read-only via `LEFT JOIN (SELECT product_id, COALESCE(SUM(quantity_micros), 0) AS total_micros FROM stock_balances GROUP BY product_id)` and drop static `currentStock` persistence from `products.data` once the opening-stock migration rule is confirmed.
- **Files Modified:** `PROJECT_PROGRESS.md` only (no tests/builds required or re-run).

---

## 14. Opening Stock Decision & Next Implementation Step (`2026-12-09`)

- **Application Code Status:** **No application code modified** (decision recording only; UI purchase confirmation and code changes deferred).
- **Recorded Decision & Reason:**
  - **Existing seeded/demo values in `products.data` (`currentStock` / `openingStock`) are NOT automatically migrated into `stock_movements`.**
  - **Ledger stock starts at zero (`0`)** until posted via real transactional inventory movements (`PurchaseStore.Confirm` or an explicit opening-stock workflow).
  - **Real opening stock must be entered through an explicit opening-stock workflow** (per Blueprint §4, §9, §11, and §14 *"opening stock, test vs production mode"*).
  - **Reason:** Seeded/demo `products.data` numbers (e.g., Tomato `openingStock: 100`, `currentStock: 85`) have no backing transactions, cost basis, batch, or expiry metadata; promoting synthetic demo quantities into `stock_movements` would violate ledger integrity and risk polluting production accounting with test data.
- **Impact on Seeded Products & `currentStock` Display:**
  - Once `ProductStore` projects `currentStock` from `stock_balances`, previously seeded desktop products with no `stock_movements` will display `0` (`Low` if `reorderThreshold > 0`) instead of stale static `products.data.currentStock` numbers (`85`, `120`, etc.).
  - Confirmed purchase receipts (`PurchaseStore.Confirm`) and future explicit `'opening'` ledger entries will be the sole drivers increasing displayed `currentStock`.
  - Browser-only fallback (`mock-data.ts` when SQLite is absent) remains separate demo preview state.
- **Remaining Decisions Needed Before Writing Opening-Stock Entry (`stock_movements` / `stock_balances`):**
  1. **Batch number:** Whether opening-stock entry defaults `batch_number` to `''` for non-batched goods or requires/accepts an explicit batch identifier.
  2. **Expiry date:** For `expiryTracking = true` products, whether opening-stock entry must require a valid `yyyy-MM-dd` `expiry_date` (matching receipt confirmation rules) and whether expired lots are excluded from sellable/displayed stock.
  3. **Unit cost:** Whether `unit_cost_paise` on an `'opening'` movement defaults from the product's `purchaseCost`, requires explicit operator input, and updates `stock_balances.avg_unit_cost_paise` (and whether GST applies).
  4. **`ProductForm` / `BulkImportExport` fields:** Whether editable `currentStock` / `openingStock` inputs on the Products form/CSV import are removed/made read-only in desktop mode or routed explicitly into the opening-stock ledger workflow (with role/reason capture).
- **Next Implementation Step:**
  - Update `ProductStore` (`List` / `Get` / `Save`) so `Products.currentStock` derives read-only from `stock_balances` (`SUM(quantity_micros)` per `product_id`, eliminating competing `products.data.currentStock` persistence), while preserving an explicit `'opening'` `stock_movements` path so real opening stock can be added cleanly in a subsequent slice once batch/expiry/cost rules are confirmed.

---

## 15. `ProductStore` Ledger-Derived `currentStock` Projection (`2026-12-09`)

- **Summary of Implementation:** Made desktop `ProductStore.List()` and `ProductStore.Get()` compute `currentStock` read-only from `stock_balances` (`SUM(quantity_micros) / PurchaseStore.QtyMicrosPerUnit`), and stopped `ProductStore.Save()` from storing a separate `currentStock` value inside `products.data`.
- **Implementation Details (`ProductStore.cs`):**
  - Ensured `stock_balances` exists in `ProductStore.EnsureSchema` so `List()` / `Get()` work safely even if `ProductStore` is initialized before `PurchaseStore`.
  - Updated `List()` and `Get()` (now synchronized under `lock (_gate)`) to `LEFT JOIN stock_balances` per `product_id`, setting `node["currentStock"]` from `COALESCE(SUM(sb.quantity_micros), 0) / 1_000_000m` (`0` when no ledger movements exist, overriding any stale legacy JSON `currentStock` without inventing a migration).
  - Updated `Save()` to strip `currentStock` from `products.data` before `INSERT`/`UPDATE` while preserving unrelated product fields (`openingStock`, `reorderThreshold`, `purchaseCost`, etc.) and attaching the ledger-derived `currentStock` to the returned DTO.
- **`ProductForm` & CSV Import Inspection Findings (`ProductForm.tsx`, `BulkImportExport.tsx`):**
  - `ProductForm.tsx` (`L410, L423, L1071-L1084`) still renders an `Opening stock` input on create and sends `openingStock` + `currentStock` on submit; `BulkImportExport.tsx` (`L48, L265, L268, L293`) maps a CSV `Current stock` column into both `openingStock` and `currentStock`.
  - Desktop `ProductStore.Save()` strips `currentStock` and does **not** post `stock_movements` or `stock_balances` from `openingStock`/`currentStock`, so neither UI can silently create or overwrite ledger stock.
  - **Smallest Safe Follow-up Needed:** Disable/hide `Opening stock` on desktop `ProductForm` (with a clear note directing operators to the opening-stock ledger workflow) and reject/skip `Current stock` ledger mutation during desktop CSV import until the explicit `'opening'` workflow rules are confirmed.
- **Files Modified:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/ProductStore.cs`
  - `SmartWeighing/SmartWeighing.Desktop.Tests/ProductStoreTests.cs` (created)
  - `SmartWeighing/SmartWeighing.Desktop.Tests/Program.cs`
  - `PROJECT_PROGRESS.md`
- **Verification Results (post-edit):**
  - `dotnet build SmartWeighing/SmartWeighing.Desktop.Tests/SmartWeighing.Desktop.Tests.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (Release): **21 passed, 0 failed** (including `Save_StripsCurrentStockFromStoredJsonAndDefaultsDerivedStockToZero`, `ListAndGet_DeriveCurrentStockFromStockBalancesAcrossBatchesAndEdits`, and `ListAndGet_OverrideLegacyJsonCurrentStockWithLedgerBalance`).
  - Frontend (`SmartWeighing/smartweighing-ui`): `npm test` **28 passed, 0 failed**, `npm run lint` **0 errors** (12 pre-existing warnings), `npm run build` **PASSED**.
- **Remaining Decisions:** Opening-stock batch/expiry/unit-cost rules (Section 14), expired-lot sellable exclusion rules, `ProductForm`/`BulkImportExport` desktop opening-stock UX follow-up, and wiring `purchase.confirm` into the desktop UI.

---

## 16. Desktop Product Entry & CSV Import Stock Guard (`2026-12-09`)

- **Summary of Implementation:** Updated desktop `ProductForm` and `BulkImportExport` (`isDesktop()`) so neither product creation/editing nor CSV import implies that stock was added to SQLite, while preserving standalone browser `localStorage` preview behavior unchanged.
- **Changes Made (`SmartWeighing/smartweighing-ui/`):**
  - Added `src/shell/products/desktopStockMode.ts` (`isDesktopProductMode`, `resolveProductFormStock`, `buildCsvImportDraft`, `getCsvImportStockNotice`, `parseCsvNumber`).
  - Updated `ProductForm.tsx`: in desktop mode, disables the `Opening stock` field on both create and edit (`0 (ledger starts at zero)` / `<N> in ledger`), displays an explicit note that product details do not add stock (directing operators to the opening-stock workflow or purchase receipts), and omits `currentStock` / new `openingStock` from submitted `ProductDraft` payloads. Browser mode (`!isDesktop()`) remains unchanged.
  - Updated `BulkImportExport.tsx`: in desktop mode, omits `currentStock` from the CSV upload hint and template download, labels mapped `Current stock (ignored on desktop)`, shows clear status notices on Map, Preview, and Result steps stating that imported products start at `0` ledger stock and any mapped `Current stock` values are ignored, and strips `openingStock`/`currentStock` via `buildCsvImportDraft`. Browser mode (`!isDesktop()`) preserves CSV `currentStock` import.
  - Added `src/shell/products/desktopStockMode.test.ts` (4 focused Vitest tests covering desktop vs. browser detection, `ProductForm` stock resolution, CSV draft building, and CSV notices) and synced `SmartWeighing.Desktop/wwwroot` via `npm run build:desktop`.
- **Verification Results (post-edit):**
  - `npm test` (`vitest run`): **32 passed, 0 failed** across 4 test files (`calculations.test.ts`: 13, `purchaseService.test.ts`: 11, `mock-data.test.ts`: 4, `desktopStockMode.test.ts`: 4).
  - `npm run lint` (`oxlint`): **0 errors** (12 pre-existing warnings in unrelated shell files).
  - `npm run build:desktop` (`tsc -b && vite build` + sync to `SmartWeighing.Desktop/wwwroot`): **PASSED** (536 ms).
- **Remaining Decisions (Before Implementing Explicit Opening-Stock Workflow):**
  - Open business rules audited in Section 17 below (all four policy items marked **Pending Approval**).
  - Wiring `purchase.confirm` (`PurchaseStore.Confirm`) into the desktop Purchases UI (`MainWindow.xaml.cs`, `purchaseService.ts`, `ReceiptForm.tsx`).

---

## 17. Opening-Stock Workflow Rules Audit & Recommendations (`2026-12-09`)

- **Purpose:** Pre-implementation audit of `Growth_Enzyme_Weighing_Scale_Product_Blueprint.md`, `docs/hardware-discovery-checklist.md`, desktop SQLite ledger schema/stores (`PurchaseStore.cs`, `ProductStore.cs`), and POS/inventory frontend files to isolate confirmed requirements from open policy decisions before coding the explicit opening-stock workflow. No application code or UI wiring was modified.
- **Confirmed Baselines (Blueprint & Existing Desktop Ledger):**
  - **Opening stock is explicit & ledger-backed:** Blueprint `§4`, `§9`, `§14`, and `§17` (`IN01`) specify `'opening'` (`Opening balance`) as an append-only `stock_movements` entry that updates `stock_balances` transactionally after commit only, storing quantities in fixed integer micro-units (`1,000,000` per base unit in `PurchaseStore.QtyMicrosPerUnit`) and currency in integer paise (`§6.2`).
  - **Existing SQLite schema already supports `'opening'`:** `stock_movements` (`PurchaseStore.cs`) permits `movement_type = 'opening'`, `signed_qty_micros <> 0`, `batch_number` (`DEFAULT ''`), `expiry_date` (`DEFAULT ''`), `unit_cost_paise >= 0`, `total_value_paise`, `source_type`, `source_document_id`, `source_line_id`, `reason`, `created_at`, and `UNIQUE (movement_type, source_type, source_line_id)`. `stock_balances` is keyed on `(product_id, batch_number, expiry_date)` with `quantity_micros >= 0` and `avg_unit_cost_paise >= 0`.
  - **Auditability & access control:** Blueprint `§5` limits inventory/purchase adjustments to `Owner/Admin`, `Manager`, and `Assigned` inventory roles, and requires reason capture plus user/terminal attribution on important actions (`§5`, `§11`).
  - **Costing & tracking baseline:** Blueprint `§9` proposes weighted-average costing for V1 (with `PurchaseStore.UpsertStockBalance` already applying half-away-from-zero weighted-average updates on `avg_unit_cost_paise`), and `§6.1` makes batch/expiry tracking optional per product (`batchTracking`, `expiryTracking`). However, `docs/hardware-discovery-checklist.md` still lists `Batch / Lot & Expiry Tracking Required?` as `TBD` / `UNCONFIRMED`, and Blueprint `§18` requires batch needs to be confirmed at discovery.
  - **Current `Confirm`, `ProductStore`, and POS gaps:** `PurchaseStore.ValidateConfirmation` enforces non-empty valid `yyyy-MM-dd` `expiryDate` when `products.data.expiryTracking == true` (allowing optional valid `yyyy-MM-dd` when `false`), but does **not** enforce `batchTracking`. `ProductStore.List()`/`Get()` project `currentStock` from `COALESCE(SUM(stock_balances.quantity_micros), 0)` across all rows regardless of `expiry_date`, while `pos-billing.tsx` (`toPosProduct` in `productTypes.ts`) does not yet read `currentStock`, `batchTracking`, `expiryTracking`, or deduct stock.
- **Unresolved Decisions (All Marked `Pending Approval` — Recommendations Only, Not Established Requirements):**
  1. **`batch_number` when `batchTracking` is on/off (`Pending Approval`):**
     - *Gap:* Blueprint notes optional batch tracking and FEFO/batch picking, but neither the Blueprint nor `PurchaseStore.Confirm` enforces whether `batch_number` is mandatory when `batchTracking = true` or prohibited/normalized when `batchTracking = false`.
     - *Recommendation:* Require trimmed non-empty `batch_number` when `batchTracking = true`; normalize to `''` (disabling lot split) when `batchTracking = false` so unbatched opening stock consolidates in `(product_id, '', expiry_date)`. Decide separately whether `PurchaseStore.ValidateConfirmation` should adopt the same `batchTracking` check.
  2. **`expiry_date` when `expiryTracking` is on/off (`Pending Approval`):**
     - *Gap:* Blueprint does not specify opening-stock expiry validation or whether already-expired goods (`expiry_date < today`) can be entered as opening stock.
     - *Recommendation:* Match `PurchaseStore.ValidateConfirmation`: require valid `yyyy-MM-dd` `expiry_date` when `expiryTracking = true`, and allow optional valid `yyyy-MM-dd` (default `''`) when `expiryTracking = false`. Additionally reject `expiry_date < today` on opening-stock entry so expired goods go to wastage/disposal rather than sellable stock.
  3. **Expired stock in displayed on-hand `currentStock` vs. POS sellability (`Pending Approval`):**
     - *Gap:* Blueprint `§9` separates `quarantine/damaged` from `sellable` (`Available = on-hand - reservations`) and calls for FEFO picking, but does not define whether un-wasted expired rows (`expiry_date < today`) stay included in `Products.currentStock` or are strictly excluded at POS checkout. Currently `ProductStore` sums all `stock_balances` rows without date filtering.
     - *Recommendation:* Keep all physical lots in `stock_balances`, block expired lots (`expiry_date <> '' AND expiry_date < today`) from POS FEFO sale allocation once POS ledger deduction is wired, and confirm whether `Products.currentStock` should continue showing total physical on-hand stock (with an expiry warning) or switch to unexpired sellable stock only.
  4. **Opening-stock `unit_cost_paise` source & validation (`Pending Approval`):**
     - *Gap:* Blueprint does not state whether opening stock pre-fills from `Product.purchaseCost` or requires manual entry, whether `0` unit cost is permitted (`CHECK >= 0`), or whether `purchaseCost` represents ex-tax vs tax-inclusive valuation for weighted-average `avg_unit_cost_paise`.
     - *Recommendation:* Pre-fill from `Product.purchaseCost` (converted to integer paise) with operator override allowed, validate `unit_cost_paise >= 0` (matching schema `CHECK`, with optional UI warning if `0` when `purchaseCost > 0`), and compute `total_value_paise = RoundDivHalfAwayFromZero(qtyMicros * unitCostPaise, QtyMicrosPerUnit)`.
  5. **Business-level duplicate-opening policy (`Pending Approval`):**
     - *Gap:* Technical idempotency is covered by `stock_movements` `UNIQUE (movement_type, source_type, source_line_id)`, but product policy is needed on whether a `(product_id, batch_number, expiry_date)` key can receive only one `'opening'` entry (`strict once-per-lot`, later fixes via `'adjustment'`) vs additive `'opening'` entries with an existing-stock warning.
- **Recommended Smallest Consistent Opening-Stock Form & Ledger Transaction:**
  - **UI Form (Desktop-only):** Focused Opening Stock action/dialog (launched from Products or Inventory, disabled/hidden in browser preview or clearly browser-separate) capturing `productId` (showing `sku`, `unit`, `batchTracking`, `expiryTracking`, current ledger `currentStock`), `quantity > 0`, `unitCost` (INR pre-filled per approved rule), conditional `batchNumber` / `expiryDate`, `reason` (default `"Opening balance entry"`), and an explicit review/confirm action with a submit-in-flight guard and client-generated `clientRequestId`.
  - **C# Ledger Transaction (`_db.Write`):** Inside one SQLite transaction, re-read the product from `products`, apply the approved `batchTracking` / `expiryTracking` / `unitCostPaise` rules, insert into `stock_movements` (`movement_type = 'opening'`, `signed_qty_micros > 0`, `source_type = 'opening_stock'`, `source_document_id`, `source_line_id = clientRequestId`), upsert `stock_balances` on `(product_id, batch_number, expiry_date)` using the same weighted-average formula as `PurchaseStore.UpsertStockBalance`, and enforce the approved duplicate-post prevention (unique `source_line_id` + optional one-opening-per-lot guard).
- **Proposed Next Implementation Step:**
  - Refined into the concrete plan and `PENDING APPROVAL` rules in **Section 18** below.

---

## 18. Opening-Stock Proposed Rules & Backend Implementation Plan (`2026-12-09`)

- **Confirmed Blueprint Requirements (Already Established):**
  - Opening stock is an explicit `'opening'` (`Opening balance`) ledger entry (`Blueprint §4, §9, §14, §17 IN01`), not a silent product-record field.
  - Ledger is append-only (`stock_movements`) with transactional balance projection updates (`stock_balances`, `Blueprint §9`), storing quantities in fixed integer micro-units (`PurchaseStore.QtyMicrosPerUnit = 1_000_000L`) and currency in integer paise (`Blueprint §6.2`).
  - Unique source line/movement identity must prevent duplicate stock postings (`Blueprint §11`; schema enforces `UNIQUE (movement_type, source_type, source_line_id)` on `stock_movements`).
  - Reason capture, authenticated user/terminal attribution, and role restrictions apply (`Blueprint §5, §11`; Owner/Admin, Manager, Assigned inventory clerk).
  - Weighted-average costing is proposed for V1 (`Blueprint §9`; `PurchaseStore.UpsertStockBalance` computes weighted-average `avg_unit_cost_paise` via `RoundDivHalfAwayFromZero`).
  - Quarantine/spoiled stock is kept separate from sellable availability, and FEFO picking applies where appropriate (`Blueprint §8.5, §9`).
- **Proposed Opening-Stock Rules (`PENDING APPROVAL` — Not Yet Enacted or Coded):**
  1. **Batch number (`PENDING APPROVAL`):** Require a non-empty `batch_number` when `batchTracking` is enabled on the product; otherwise normalize/store `''`. *(Note: `PurchaseStore.ValidateConfirmation` does not yet enforce `batchTracking`; whether receipts should align later is a separate decision.)*
  2. **Expiry date (`PENDING APPROVAL`):** Require a valid `yyyy-MM-dd` `expiry_date` when `expiryTracking` is enabled; otherwise allow blank `''` (and validate format if supplied).
  3. **Expired physical stock (`PENDING APPROVAL`):** Allow recording already-expired physical stock during opening-stock entry, but exclude expired lots (`expiry_date <> '' AND expiry_date < today`) from POS sellable stock when POS inventory deduction is implemented.
  4. **Product stock display (`PENDING APPROVAL`):** `Products` should display total physical on-hand stock (`currentStock` continues summing all `stock_balances` rows), and expired quantity should be distinguishable in the UI/projection (e.g., an `expiredStock` indicator/projection in a subsequent Products/UI slice).
  5. **Opening unit cost (`PENDING APPROVAL`):** Pre-fill opening unit cost from `Product.purchaseCost` and allow operator correction; leave **tax-inclusive vs. ex-tax cost basis unresolved** (`UNRESOLVED`).
  6. **Multiple entries & retry prevention (`PENDING APPROVAL`):** Allow multiple legitimate `'opening'` entries for the same `(product_id, batch_number, expiry_date)` lot; prevent duplicate retries using a unique request identity (`source_type = 'opening_stock'`, `source_line_id = requestId` backed by `UNIQUE (movement_type, source_type, source_line_id)`). Corrections to posted stock must use explicit `'adjustment'` movements rather than editing or overwriting opening movements.
- **Smallest Backend-Only Implementation Slice (`PostOpeningStock` — Deferred Until Approval):**
  - **Scope:** Desktop C# SQLite layer and unit tests only (`SmartWeighing/SmartWeighing.Desktop` + `SmartWeighing/SmartWeighing.Desktop.Tests`). Do **not** build the Opening Stock UI, add WebView2/HTTP handlers, modify POS, or wire `purchase.confirm` into the UI in this slice.
  - **Schema Reuse (No SQLite migrations required):**
    - `products`: read `id`, `name_en`, `sku`, and `data` JSON (`unit`, `batchTracking`, `expiryTracking`).
    - `stock_movements`: insert `movement_type = 'opening'`, `signed_qty_micros > 0`, `batch_number`, `expiry_date`, `unit_cost_paise`, `total_value_paise`, `source_type = 'opening_stock'`, `source_document_id`, `source_line_id` (unique `requestId`), `reason`, `created_at`.
    - `stock_balances`: upsert `(product_id, batch_number, expiry_date)` using the same weighted-average `avg_unit_cost_paise` logic already implemented in `PurchaseStore.UpsertStockBalance`.
    - `ProductStore.List()` / `Get()`: continues projecting total physical `currentStock` from `SUM(stock_balances.quantity_micros)` with no changes required for this first backend slice.
  - **Transaction & Validation (`PurchaseStore.PostOpeningStock` inside `_db.Write`):**
    - Validate required non-empty `requestId`, `productId` (must exist in `products`), `quantityMicros > 0`, `unitCostPaise >= 0`, `reason`, `batchTracking` rule (`batch_number` required vs normalized `''`), and `expiryTracking` rule (valid `yyyy-MM-dd` required vs optional `''`, allowing expired dates).
    - Compute `total_value_paise = RoundDivHalfAwayFromZero((BigInteger)quantityMicros * unitCostPaise, QtyMicrosPerUnit)`.
    - Insert `'opening'` movement + upsert `stock_balances` inside one `_db.Write` transaction so any constraint or validation failure rolls back atomically.
    - Enforce duplicate-retry prevention via `UNIQUE (movement_type, source_type, source_line_id)` using `source_line_id = requestId`, while permitting multiple distinct `requestId` opening posts on the same `(product_id, batch_number, expiry_date)`.
  - **Focused C# Unit Tests (`SmartWeighing.Desktop.Tests`):**
    - Valid opening entry writes `'opening'` movement, updates `stock_balances`, and updates `ProductStore.Get()`/`List()` `currentStock`.
    - `batchTracking = true` rejects blank `batch_number`; `batchTracking = false` stores `''`.
    - `expiryTracking = true` rejects missing/invalid `expiry_date`; `expiryTracking = false` allows blank; past (`expired`) `expiry_date` succeeds.
    - Two legitimate opening entries with different `requestId` values on the same `(product_id, batch_number, expiry_date)` accumulate `quantity_micros` and update weighted-average `avg_unit_cost_paise`.
    - Retry with the same `requestId` fails/idempotently avoids double-crediting `stock_balances`.
    - Invalid input or SQL error rolls back the entire transaction cleanly.
- **Unresolved Decisions Blocking Implementation:**
  1. **Product-owner sign-off on all 6 `PENDING APPROVAL` rules above.**
  2. **Tax-inclusive vs. ex-tax `unit_cost_paise` cost basis (Explicitly Unresolved):** Determines what valuation `unit_cost_paise` represents in `stock_movements` and weighted-average `stock_balances.avg_unit_cost_paise` (and whether `Product.purchaseCost` needs net/tax conversion or matches direct input).
  3. **Minor backend semantics to confirm before coding `PostOpeningStock`:**
     - Whether duplicate `requestId` retries should **throw a conflict error** vs. **return the existing movement idempotently**.
     - Whether `unit_cost_paise == 0` is permitted (`>= 0`, matching SQLite `CHECK`) or blocked (`> 0`).
  *(Non-blocking for this backend slice, deferred to UI/POS slices: how `expiredStock` is exposed alongside `currentStock` on Products, and FEFO expired-lot blocking in POS.)*
- **Next Step:**
  - Rules approved in **Section 19** for backend `PostOpeningStock` (with tax cost basis explicitly remaining **UNRESOLVED**). See **Section 19** below for implementation and remaining work.

---

## 19. Backend `PostOpeningStock` Implementation (`2026-12-09`)

- **Summary of Implementation:** Implemented the backend-only `PostOpeningStock` ledger slice in `PurchaseStore` using the approved Section 18 opening-stock rules, existing SQLite schema (`002`/`003`), and `_db.Write` single-transaction guarantees. No UI, WebView2/HTTP handlers, POS deduction, `ProductStore` display changes, or `purchase.confirm` UI wiring were modified.
- **Verified Cost & Tax Semantics (`PurchaseStore.Confirm` Inspection):**
  - Inspected `PurchaseStore.ComputeTotalsPaise`, `PurchaseStore.Confirm`, `PurchaseStore.UpsertStockBalance` (`SmartWeighing.Desktop/Data/PurchaseStore.cs`), and `computeReceiptTotalsPaise` (`smartweighing-ui/src/features/purchases/services/calculations.ts`).
  - `PurchaseStore.Confirm` persists caller-supplied `line.UnitCostPaise` verbatim into `stock_movements.unit_cost_paise` and blends it into `stock_balances.avg_unit_cost_paise` regardless of receipt `taxMode` (`inclusive` vs. `exclusive`) or invoice discount (`total_value_paise` holds `line.LineTotalPaise`).
  - `PostOpeningStock` reuses those exact pass-through semantics: it validates `UnitCostPaise >= 0` (allowing `0`, matching SQLite `CHECK`), writes `UnitCostPaise` verbatim to `stock_movements.unit_cost_paise`, computes `total_value_paise = RoundDivHalfAwayFromZero((BigInteger)QuantityMicros * UnitCostPaise, QtyMicrosPerUnit)`, and updates `stock_balances.avg_unit_cost_paise` via `UpsertStockBalance`.
  - **Unresolved Cost Basis:** Existing code does **not** establish a normalized tax-inclusive vs. ex-tax valuation basis across `Product.purchaseCost` and `stock_balances.avg_unit_cost_paise`; that policy decision remains **UNRESOLVED**.
- **Changes Made:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/PurchaseStore.cs`:
    - Added `OpeningStockInput` (`RequestId`, `ProductId`, `QuantityMicros`, `UnitCostPaise`, `Reason`, `BatchNumber`, `ExpiryDate`, `SourceDocumentId`) and `OpeningStockResult` (`Movement`, `Balance`, `AlreadyPosted`).
    - Added `PostOpeningStock(OpeningStockInput)` inside `_db.Write`: validates required `RequestId`, existing `ProductId`, `QuantityMicros > 0`, `UnitCostPaise >= 0`, required `Reason`; enforces `batchTracking` (`batch_number` required when `true`, normalized to `''` when `false`) and `expiryTracking` (`yyyy-MM-dd` required when `true`, optional valid `yyyy-MM-dd` or blank `''` when `false`, allowing past/expired dates).
    - Enforces idempotent retry via `UNIQUE (movement_type, source_type, source_line_id)` with `source_type = 'opening_stock'` and `source_line_id = requestId` (`ReadMovementBySource` + `ReadBalance` return the original posted `Movement`, live `Balance`, and `AlreadyPosted = true` without double-crediting), while allowing multiple distinct `RequestId` entries on the same `(product_id, batch_number, expiry_date)`.
    - Refactored `UpsertStockBalance` cleanly to share the exact weighted-average balance update between `Confirm` and `PostOpeningStock`, and added `ReadProductOpeningMetadata`.
  - `SmartWeighing/SmartWeighing.Desktop.Tests/PurchaseStoreTests.cs` & `Program.cs`:
    - Added and registered 5 focused tests covering: valid posting + `unit_cost_paise == 0` + `ProductStore.Get()`/`List()` `currentStock` projection across reopen; `batchTracking` / `expiryTracking` enforcement + normalization + expired-date acceptance; multiple legitimate entries accumulating on the same lot with weighted-average cost; idempotent `requestId` retry without double-crediting; and invalid input + trigger-induced SQLite rollback atomicity.
  - `PROJECT_PROGRESS.md`.
- **Verification Results (post-edit):**
  - `dotnet build IFC-/SmartWeighing/SmartWeighing.Desktop/SmartWeighing.Desktop.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `dotnet build IFC-/SmartWeighing/SmartWeighing.Desktop.Tests/SmartWeighing.Desktop.Tests.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` inside sandbox: `25 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` blocked by sandbox port-binding restriction).
  - `SmartWeighing.Desktop.Tests.exe` outside sandbox (`BypassSandbox: true`): **26 passed, 0 failed** (all 5 new `PostOpeningStock_*` tests + all 21 existing tests).
- **Remaining Work:**
  - Decide the unresolved tax-inclusive vs. ex-tax valuation basis for `unit_cost_paise` / `avg_unit_cost_paise` / `Product.purchaseCost`.
  - Implement Desktop Opening Stock UI + WebView2/HTTP bridge wiring (pre-filling `unitCost` from `Product.purchaseCost` and making expired quantity distinguishable alongside total physical `Products.currentStock`).
  - Wire `purchase.confirm` (`PurchaseStore.Confirm`) into the desktop Purchases UI (`MainWindow.xaml.cs`, `purchaseService.ts`, `ReceiptForm.tsx`).
  - Implement explicit `'adjustment'` / `'wastage'` ledger operations and POS inventory deduction (`pos-billing.tsx` / `sale.finalize`) excluding expired lots (`expiry_date <> '' AND expiry_date < today`) from sellable FEFO allocation.

---

## 20. `PostOpeningStock` Idempotency Conflict Guard (`2026-12-09`)

- **Review Finding:** In Section 19's initial `PostOpeningStock`, `ReadMovementBySource(conn, tx, "opening", "opening_stock", requestId)` returned `AlreadyPosted = true` with the earlier movement whenever `requestId` matched an existing `'opening'` row, without verifying whether `ProductId`, `QuantityMicros`, `UnitCostPaise`, normalized `BatchNumber`/`ExpiryDate`, `Reason`, or `SourceDocumentId` matched the original request. Reusing an existing `requestId` with different payload data could therefore silently mask a caller conflict as a successful idempotent retry.
- **Fix Implemented:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/PurchaseStore.cs`:
    - Updated `PostOpeningStock(OpeningStockInput)` to check `ReadMovementBySource(conn, tx, "opening", "opening_stock", requestId)` inside `_db.Write` and compare the normalized incoming payload against the stored movement via `MatchesOpeningPayload` (`ProductId`, `QuantityMicros`, `UnitCostPaise`, normalized `BatchNumber`, `ExpiryDate`, `Reason`, and `SourceDocumentId`).
    - Same `RequestId` + matching payload returns `(existingMovement, currentBalance, AlreadyPosted: true)` idempotently without modifying stock.
    - Same `RequestId` + mismatched payload (including a different or unknown `ProductId`, quantity, cost, batch, expiry, reason, or source document ID) throws `InvalidOperationException("CONFLICT_REQUEST_ID:...")` and leaves `stock_movements` and `stock_balances` untouched.
  - `SmartWeighing/SmartWeighing.Desktop.Tests/PurchaseStoreTests.cs` & `Program.cs`:
    - Updated `PostOpeningStock_RetriesWithSameRequestId_ReturnIdempotentlyWithoutDoubleCrediting` to verify whitespace-trimmed same-payload retries on a batch-tracked item return `AlreadyPosted = true` without double-crediting.
    - Added and registered `PostOpeningStock_RejectsMismatchedRequestIdReuseWithoutAlteringStock` verifying `CONFLICT_REQUEST_ID:` rejection across mismatched `ProductId` (existing and unknown), quantity, unit cost, batch number (changed or blank), expiry date, reason, and `SourceDocumentId`, and asserting zero movement/balance/stock mutations.
  - `PROJECT_PROGRESS.md`.
- **Verification Results (post-edit):**
  - `dotnet build IFC-/SmartWeighing/SmartWeighing.Desktop/SmartWeighing.Desktop.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `dotnet build IFC-/SmartWeighing/SmartWeighing.Desktop.Tests/SmartWeighing.Desktop.Tests.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` inside sandbox: `26 passed, 1 failed` — `HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely from sandbox socket/port-binding restrictions (`The handle is invalid`); all 26 non-socket tests (including all 6 `PostOpeningStock_*` tests) passed.
  - `SmartWeighing.Desktop.Tests.exe` outside sandbox (`BypassSandbox: true`): **27 passed, 0 failed**.
- **Unchanged / Remaining Work:** Same as Section 19 (recorded and extended by the Section 21 audit below; no UI, WebView/HTTP handlers, POS deduction, or `purchase.confirm` UI wiring modified).

---

## 21. Unit-Cost Basis Investigation (Opening Stock & Purchase Receipts) (`2026-12-09`)

- **Audit Scope & Constraint:** Read-only code trace across Products, Purchases, and `PurchaseStore`. **No application code was changed.**
- **Trace 1 — `Product.purchaseCost` Lifecycle:**
  - *Entry & Import:* Entered as numeric `purchaseCost >= 0` (`Purchase cost (₹) *`) in `ProductForm.tsx` alongside `taxCategory` (`'inclusive' | 'exclusive'`, defaulting `'inclusive'`), or imported via CSV in `BulkImportExport.tsx` / `desktopStockMode.ts`. Neither the form nor schema defines whether `purchaseCost` itself includes tax.
  - *Storage & Display:* Stored verbatim inside `products.data` JSON (`ProductStore.Save`) and formatted as currency (`Cost` / `Purchase cost`) in `ProductTable.tsx` and `ProductDetails.tsx`.
  - *Not passed into Purchases:* `purchases.tsx` (`mapProducts`) passes only `{ id, nameEn, sku, unit, expiryTracking }` into `PurchaseProductInfo`; `ReceiptForm.tsx` initializes new lines with `unitCost: '0'`, `taxMode: 'exclusive'`, and does not copy `Product.purchaseCost` when selecting a product.
- **Trace 2 — Purchase Tax Mode, Discounts, Line Totals & Actual `UnitCostPaise` Meaning:**
  - In `calculations.ts` (`computeReceiptTotalsPaise`) and `PurchaseStore.cs` (`ComputeTotalsPaise`), `gross = ReceivedQtyMicros * UnitCostPaise / QtyMicrosPerUnit`, invoice `DiscountPaise` is allocated across lines to yield `basePaise = gross - lineDiscount`, and then:
    - Under `taxMode = 'exclusive'`: `taxPaise = base * taxRate`, `lineTotalPaise = base + taxPaise` (`UnitCostPaise` is ex-tax before discount).
    - Under `taxMode = 'inclusive'`: `taxPaise = base * taxRate / (1 + taxRate)`, `lineTotalPaise = base` (`UnitCostPaise` is tax-inclusive before discount).
  - In `PurchaseStore.Confirm`, `stock_movements.unit_cost_paise` stores `line.UnitCostPaise` verbatim, `stock_movements.total_value_paise` stores `line.LineTotalPaise` (post-discount, tax-inclusive total), and `stock_balances.avg_unit_cost_paise` blends `line.UnitCostPaise` directly via `UpsertStockBalance`.
  - **Resulting Ambiguity:** Actual behavior neither normalizes `UnitCostPaise` to ex-tax nor to tax-inclusive across receipts; mixing an `'exclusive'` receipt and an `'inclusive'` receipt for the same `(product_id, batch_number, expiry_date)` averages ex-tax and tax-inclusive rates together while ignoring invoice-level discounts.
- **Trace 3 — Comparison with `PostOpeningStock`:**
  - `PostOpeningStock` takes caller-supplied `UnitCostPaise >= 0` with no `taxMode`, `taxRate`, or `discount` parameters, stores `UnitCostPaise` verbatim in `stock_movements.unit_cost_paise`, sets `total_value_paise = Qty * UnitCostPaise`, and blends `UnitCostPaise` into `avg_unit_cost_paise` via `UpsertStockBalance`.
  - Both `Confirm` and `PostOpeningStock` therefore treat `unit_cost_paise` / `avg_unit_cost_paise` identically as pass-through caller cost (until a single store-wide tax valuation convention is enacted).
- **Recommended Meaning (`PENDING APPROVAL`):**
  - Keep `PostOpeningStock` pass-through (no invented tax conversion from `Product.taxCategory`), label the Opening Stock form field clearly (pre-filling from `Product.purchaseCost` with operator override), and confirm **one store-wide valuation basis** (`net ex-tax cost` vs. `tax-inclusive landed cost`) before building stock valuation reports or modifying `PurchaseStore.Confirm` / `ProductForm` labels.

---

## 22. Opening Stock Vertical Slice (`2026-12-09`)

- **Summary of Implementation:** Wired the end-to-end desktop Opening Stock workflow from **Inventory** navigation (`pages.tsx` / `inventory.tsx`) through a dedicated `OpeningStockPage` and trusted WebView2 native bridge (`InventoryBridgeDispatcher` + `MainWindow.xaml.cs` + `PurchaseBridgeMapper`) to `PurchaseStore.PostOpeningStock`. Preserved pass-through unit-cost semantics without GST/tax conversion or tax-inclusive/exclusive labels, added no local HTTP server or browser `localStorage` fallback writes, and left `purchase.confirm`, POS stock deduction, and adjustments untouched.
- **Exact Files Changed / Created:**
  - *Desktop C# (`SmartWeighing.Desktop`):*
    - `Data/PurchaseBridgeMapper.cs`: added `ParseOpeningStockInput`, `ToStockMovementDto`, `ToStockBalanceDto`, and `ToOpeningStockResultDto`.
    - `Data/InventoryBridgeDispatcher.cs` *(new)*: routes `inventory.postOpeningStock` (nested `openingStock` payload so per-RPC transport `requestId` stays separate from the idempotent `openingStock.requestId`, returning authoritative `productCurrentStock` from `ProductStore.Get`) and `inventory.listOpeningMovements` (filtered to `movement_type = 'opening'`).
    - `MainWindow.xaml.cs`: dispatches `inventory.*` WebView2 messages through `HandleInventoryMessageAsync` → `InventoryBridgeDispatcher.Dispatch`.
  - *Desktop C# Tests (`SmartWeighing.Desktop.Tests`):*
    - `OpeningStockBridgeTests.cs` *(new)* & `Program.cs`: added 2 tests verifying decimal conversion, transport vs. opening `requestId` separation on idempotent retries, `CONFLICT_REQUEST_ID` rejection, non-numeric input rejection, and `'opening'`-only movement filtering.
  - *Frontend (`SmartWeighing/smartweighing-ui`):*
    - `src/features/inventory-control/types/openingStock.ts` *(new)*: opening-stock DTO, validation, and product contracts.
    - `src/features/inventory-control/services/openingStockService.ts` *(new)*: `validateOpeningStockInput`, `normalizeOpeningStockPayload`, `isExpiredDate`, `mapOpeningBridgeError`, `createOpeningRequestId`, and `createDesktopOpeningStockService` (`callDotnet('inventory.postOpeningStock' | 'inventory.listOpeningMovements')`, blocking standalone browser writes).
    - `src/features/inventory-control/OpeningStockPage.tsx` & `openingStock.css` *(new)*: product picker, physical stock/tracking summary strip, quantity, neutral pass-through `Unit cost` (pre-filled from `purchaseCost`), conditional batch/expiry inputs rendered only when enabled, past-expiry advisory note (without claiming POS sellability), required reason + optional source document/reference, retained `requestId` across uncertain failures, clear `CONFLICT_REQUEST_ID` recovery, in-flight submit lock, post-success balance/total-stock summary (`productCurrentStock`), and recent opening entries ledger view.
    - `src/shell/pages/inventory.tsx` *(new)* & `src/shell/pages.tsx`: replaced `InventoryPage` placeholder with `InventoryShellPage` wired to `productService.listAll({ status: 'active' })`.
    - `src/features/inventory-control/services/openingStockService.test.ts` *(new)*: 3 Vitest suites covering validation, bridge invocation/conflict mapping, browser-mode gating, conditional batch/expiry field rendering, neutral cost copy, and disabled controls outside desktop.
    - `SmartWeighing.Desktop/wwwroot/*` refreshed via `npm run build:desktop`.
  - `PROJECT_PROGRESS.md`.
- **Verification Results (post-final-edit):**
  - `npm test` (`vitest run`): **35 passed, 0 failed** across 5 test files (`calculations.test.ts`: 13, `purchaseService.test.ts`: 11, `mock-data.test.ts`: 4, `desktopStockMode.test.ts`: 4, `openingStockService.test.ts`: 3).
  - `npm run lint` (`oxlint`): **0 errors** (`12` pre-existing warnings in other shell files; `0` new warnings).
  - `npm run build:desktop` (`tsc -b && vite build` + sync to `SmartWeighing.Desktop/wwwroot`): **PASSED** (`574 ms`).
  - `dotnet build IFC-/SmartWeighing/SmartWeighing.Desktop/SmartWeighing.Desktop.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `dotnet build IFC-/SmartWeighing/SmartWeighing.Desktop.Tests/SmartWeighing.Desktop.Tests.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `28 passed, 1 failed` — `HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely due to sandbox port-binding restriction (`The handle is invalid`); all 28 non-socket tests passed.
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **29 passed, 0 failed**.
- **Remaining Work:**
  - Superseded/updated by **Section 23** below (`Localhost Opening Stock Loopback Integration`).

---

## 23. Localhost Opening Stock Loopback Integration (`2026-12-09`)

- **Problem Resolved:** Opening Stock was previously disabled in a standalone localhost browser (`http://localhost:5173`) because `isDesktop()` (`window.chrome?.webview != null`) was `false` and the loopback HTTP API (`127.0.0.1:5174`) exposed only Purchases/Suppliers/Products endpoints.
- **No Unnecessary Core Changes:** `ProductStore.cs`, `MainWindow.xaml.cs`, `SqliteDatabase.cs`, and the WebView2 bridge contract (`InventoryBridgeDispatcher`) required **no** changes because `MainWindow.xaml.cs` already passes `Products.List()` and `Purchases` into `LocalPurchaseApiServer`.
- **Verified Implementation:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/LocalPurchaseApiServer.cs`:
    - Added `GET /api/inventory/opening-movements` (filtered to `movement_type = 'opening'`, newest first) and `POST /api/inventory/opening-stock` (delegating to `PurchaseStore.PostOpeningStock` and `PurchaseBridgeMapper`, computing `productCurrentStock` from `PurchaseStore.ListBalances`, returning `201` on commit and `200` on idempotent retry).
    - Mapped `CONFLICT_REQUEST_ID:` to HTTP `409` while preserving `PRODUCT_NOT_FOUND:` at `400` and guarding `OverflowException` (`400 INVALID_NUMERIC_RANGE`).
    - Extended `ReadPurchaseProducts` (`GET /api/products`) additively with `purchaseCost`, `currentStock` (ledger-derived from `ProductStore.List()`), and `batchTracking`.
  - `SmartWeighing/smartweighing-ui/src/shell/desktopApi.ts` *(new)* & `src/features/purchases/services/purchaseService.ts`:
    - Extracted shared loopback `fetchDesktopApiJson` / `DesktopHttpDomainError` client helper to avoid duplicating HTTP timeout/error handling across Purchases and Inventory.
  - `SmartWeighing/smartweighing-ui/src/features/inventory-control/services/openingStockService.ts`:
    - Added `OpeningStorageMode` (`'desktop-webview' | 'browser-http' | 'desktop-unavailable'`), `fetchDesktopOpeningProducts`, `createHttpOpeningStockService`, `createUnavailableOpeningStockService`, and `resolveBrowserOpeningStockSession`. Added **no** browser `localStorage` or `products.data` fallback for inventory.
  - `SmartWeighing/smartweighing-ui/src/features/inventory-control/OpeningStockPage.tsx` & `src/shell/pages/inventory.tsx`:
    - Standalone localhost connects to `127.0.0.1:5174` when `SmartWeighing.Desktop` is running (`Connected to desktop SQLite` badge, enabling SQLite posting and movement history). When Desktop is unreachable, controls stay disabled under `Desktop required` with `apiError` details and a `Reconnect desktop` action.
  - `SmartWeighing/smartweighing-ui/src/shell/products/mock-data.ts`:
    - Added `refreshDesktopProductStock(productId, currentStock)` (desktop-only) so navigating from `Inventory` to `Products` inside `SmartWeighing.Desktop` immediately reflects committed ledger `currentStock` without a page reload, while leaving browser `Products` preview separate.
  - *Tests:*
    - Added `LocalPurchaseApiTests.HttpApi_PostsOpeningStockListMovementsAndUpdatesProductsStock` (registered in `Program.cs`) verifying `GET /api/products` fields, `201` commit, `ProductStore.Get()` & `GET /api/products` `currentStock` update, `200` idempotent retry, `409` mismatched `requestId` conflict, `400`/`403`/`405` validation/origin/method checks, and `'opening'`-only history filtering.
    - Added HTTP connected/retry/conflict/offline tests, `OpeningStockPage` HTTP/unavailable UI checks, and `refreshDesktopProductStock` test in `src/features/inventory-control/services/openingStockService.test.ts`.
  - Refreshed `SmartWeighing.Desktop/wwwroot` via `npm run build:desktop`.
- **Verification Results (post-final-edit):**
  - `npm test` (`vitest run`): **37 passed, 0 failed** across 5 test files (`calculations.test.ts`: 13, `purchaseService.test.ts`: 11, `mock-data.test.ts`: 4, `desktopStockMode.test.ts`: 4, `openingStockService.test.ts`: 5).
  - `npm run lint` (`oxlint`): **0 errors** (`12` pre-existing warnings in other shell files; `0` new warnings).
  - `npm run build:desktop`: **PASSED** (`612 ms`).
  - `dotnet build` (`SmartWeighing.Desktop` & `SmartWeighing.Desktop.Tests`, `-c Release --no-restore`): **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `29 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely on sandbox port-binding restriction).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **30 passed, 0 failed**.
- **Remaining Gaps & Next Requirement-Backed Slice:**
  - **Live end-to-end verification in running Windows desktop + Chrome localhost** remains pending manual check (opening `SmartWeighing.Desktop.exe` + `http://localhost:5173` together).
  - Standalone localhost **Products** page (`mock-data.ts`) still uses browser `localStorage` preview rather than reading/editing Desktop SQLite over HTTP (Desktop **Products** and loopback `GET /api/products` reflect SQLite ledger stock).
  - Unresolved store-wide GST/tax valuation basis for `unit_cost_paise` / `avg_unit_cost_paise` (`Section 21`), distinguishable expired quantity display on Products, POS stock deduction + expired-lot FEFO exclusion, `'adjustment'` / `'wastage'` / stock-count workflows, and role/auth checks.
  - **Next Slice (Blueprint §8.4):** Wire existing `PurchaseStore.Confirm` into the desktop & loopback HTTP **Purchases** UI (`purchase.confirm` bridge handler, `POST /api/purchases/{id}/confirm`, `purchaseService.confirmReceipt`, `ReceiptForm.tsx`, and `refreshDesktopProductStock` refresh) so confirmed purchase receipts update ledger `stock_movements` and `Products.currentStock` end-to-end.

---

## 24. Purchase Confirmation Vertical Slice (`2026-12-09`)

- **Scope & Blueprint Basis (§8.4 & §11):** Connected the existing atomic SQLite confirmation transaction (`PurchaseStore.Confirm`, writing `'inbound'` `stock_movements` and weighted-average `stock_balances` rows) through the Desktop WebView2 bridge, loopback HTTP API, frontend service, and Purchases UI so confirming a saved purchase draft updates inventory ledger stock in both Desktop and connected localhost mode without allowing offline browser confirmation into `localStorage` or `products.data`.
- **Verified Implementation:**
  - `SmartWeighing/SmartWeighing.Desktop/MainWindow.xaml.cs`:
    - Added the `"purchase.confirm"` arm in `HandlePurchaseMessageAsync`, reading `payload.id`, calling `Purchases.Confirm(id)`, and returning `{ receipt = PurchaseBridgeMapper.ToReceiptDto(confirmed) }` (propagating `RECEIPT_NOT_FOUND`, `INVALID_STATUS:`, `INVALID_INVOICE_NO:`, `INVALID_DATE:`, `EMPTY_ITEMS:`, `NEGATIVE_DISCOUNT:`, `INVALID_DISCOUNT:`, `INVALID_QUANTITY:`, and `INVALID_EXPIRY_DATE:` via the existing bridge error response).
  - `SmartWeighing/SmartWeighing.Desktop/Data/LocalPurchaseApiServer.cs`:
    - Added `POST /api/purchases/{id}/confirm` in `RouteRequest`, delegating to `_getPurchases().Confirm(confirmId)` and returning HTTP `200 { receipt }`, `404 RECEIPT_NOT_FOUND` for missing/malformed confirm targets, `405` on non-`POST`, `403` on disallowed origins, `400` on domain validation errors, and `409 INVALID_STATUS:` on repeated/non-draft confirmation.
  - `SmartWeighing/smartweighing-ui/src/features/purchases/services/purchaseService.ts`:
    - Enabled `supportsConfirmation: true`, shared confirmation validation (`validateTargetForConfirmation`), and `confirmReceipt(id)` in both `createDesktopPurchaseService` (`callDotnet('purchase.confirm', { id })`) and `createHttpPurchaseService` (`POST /api/purchases/${encodeURIComponent(id)}/confirm`), mapping `INVALID_INVOICE_NO` and `INVALID_DISCOUNT` in `mapBridgeError`.
    - Passed `supportsConfirmation: false` in `resolveBrowserPurchaseSession`'s `'browser-memory'` offline fallback and rejected `validateForConfirmation`/`confirmReceipt` when `!allowConfirmation` so disconnected localhost never confirms receipts into `localStorage` or browser stock.
  - `SmartWeighing/smartweighing-ui/src/shell/products/mock-data.ts` & `src/shell/pages/purchases.tsx`:
    - Added `invalidateDesktopProductCache()` (desktop-only) and wired `onReceiptConfirmed` in `PurchasesShellPage` so navigating to **Products** inside `SmartWeighing.Desktop` reloads committed ledger `currentStock` from SQLite without touching standalone browser preview data.
  - `SmartWeighing/smartweighing-ui/src/features/purchases/PurchasesPage.tsx` & `components/ReceiptForm.tsx`:
    - Updated `STORAGE_STATUS_COPY`, `ReceiptForm` scope notes, footer hints, confirmation dialog copy, and confirmation success message to reflect live SQLite + inbound ledger commits, guarded `handleRequestConfirm`/`handleConfirmApproved` with `submittingRef` against duplicate submissions, and forwarded `onReceiptConfirmed` when a saved receipt reaches `status === 'received'`.
  - *Tests & Static Web Assets:*
    - Added `LocalPurchaseApiTests.HttpApi_ConfirmsPurchaseReceiptUpdatesLedgerStockAndHandlesErrors` (registered in `Program.cs`) verifying `200` confirmation, `'received'` status, `ProductStore.Get()` & `GET /api/products` `currentStock` ledger projection, `409 INVALID_STATUS:` duplicate confirm idempotency/safety, `404 RECEIPT_NOT_FOUND`, `400 INVALID_EXPIRY_DATE:` rollback, `403` origin check, and `405` method check.
    - Updated `src/features/purchases/services/purchaseService.test.ts` (desktop WebView2 `purchase.confirm` mock + outside-WebView2 rejection, HTTP `POST /api/purchases/:id/confirm` success/`409`/`404`/disconnect checks, offline fallback `supportsConfirmation === false`, and `ReceiptForm`/`PurchasesPage` SSR rendering checks) and added `invalidateDesktopProductCache` test in `src/shell/products/mock-data.test.ts`.
    - Rebuilt `SmartWeighing.Desktop/wwwroot` via `npm run build:desktop`.
- **Verification Results (post-final-edit):**
  - `npm test` (`vitest run`): **39 passed, 0 failed** across 5 test files (`calculations.test.ts`: 13, `purchaseService.test.ts`: 12, `mock-data.test.ts`: 5, `desktopStockMode.test.ts`: 4, `openingStockService.test.ts`: 5).
  - `npm run lint` (`oxlint`): **0 errors** (`12` pre-existing warnings in other shell files; `0` new warnings).
  - `npm run build:desktop`: **PASSED** (`439 ms`).
  - `dotnet build` (`SmartWeighing.Desktop` & `SmartWeighing.Desktop.Tests`, `-c Release --no-restore`): **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `30 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely on sandbox socket/port-binding restriction: `The handle is invalid`).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **31 passed, 0 failed**.
- **Remaining Gaps & Next Requirement-Backed Slice:**
  - **Live end-to-end verification in running Windows desktop + Chrome localhost** remains pending manual verification (creating and confirming a receipt in Desktop & `http://localhost:5173`, then verifying **Products** stock).
  - `PurchaseStore.ValidateConfirmation` enforces `expiryTracking` on receipt confirmation per existing C# rules and leaves `batchTracking` optional on purchase receipt lines (unlike `PostOpeningStock`, which requires `batchNumber` when `batchTracking` is enabled); keep or align only after product confirmation if required.
  - Standalone localhost **Products** page (`mock-data.ts`) still uses browser `localStorage` preview rather than reading/editing Desktop SQLite over HTTP (`GET /api/products` and Desktop **Products** reflect SQLite ledger stock).
  - Unresolved store-wide GST/tax valuation basis (`Section 21`), distinguishable expired quantity display on Products, POS cart stock deduction + expired-lot FEFO exclusion (`Blueprint §8.5` / `§9`), stock adjustments/wastage/counts, and role/auth enforcement.
  - **Next Slice:** Implement **POS stock validation and checkout deduction** (or **expired-lot FEFO filtering + distinguishable expired quantity display on Products**, per Blueprint `§8.5` / `§9`) so POS sales consume sellable SQLite `stock_balances` transactionally without modifying unrelated features.

---

## 25. POS Stock Validation & FEFO Checkout Deduction (`2026-12-09`)

- **Scope & Blueprint Basis (§6.2, §8.1, §8.5, §9, §11, §11.1):** Implemented transactional POS checkout stock validation and FEFO lot deduction across the SQLite ledger, Desktop WebView2 bridge, loopback HTTP API, POS service, and POS UI without inventing hard-coded tax rates or falling back to browser `localStorage` stock.
- **Verified Implementation:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/PurchaseStore.cs` & `ProductStore.cs`:
    - Extracted shared `PurchaseStore.EnsureStockLedgerSchema(conn)` so `SaleStore`, `PurchaseStore`, and `ProductStore` share one `stock_movements` / `stock_balances` schema.
    - Updated `ProductStore.List`, `ProductStore.Get`, and `ProductStore.Save` to project `sellableStock` (non-expired lots) and `expiredStock` (`expiry_date <> ''` invalid or `< today`) alongside physical total `currentStock`, and strip projected fields before persisting `products.data` (`ReadDouble` handles numeric JSON variants safely).
  - `SmartWeighing/SmartWeighing.Desktop/Data/SaleStore.cs` *(new)*:
    - Added migration `004_pos_sales_fefo` creating `sales`, `sale_lines`, and `payments` tables (`idempotency_key UNIQUE`, atomic `WP-0001` invoice allocation via `meta.sale_seq`, and integer paise / `QtyMicrosPerUnit` math).
    - `SaleStore.FinalizeSale` enforces non-empty active products, `QuantityMicros > 0`, valid payment method (`cash | upi | card`), cash tendered coverage (`PAYMENT_MISMATCH`), idempotent replay (`AlreadyCommitted`) and conflicting key rejection (`CONFLICT_REQUEST_ID`), cumulative non-expired sellable availability (`INSUFFICIENT_STOCK`), deterministic FEFO lot ordering (dated non-expired lots `expiry_date ASC`, then undated lots, `updated_at ASC, batch_number ASC, rowid ASC`), and atomic `'sale'` ledger movements (`signed_qty_micros < 0`, historical `avg_unit_cost_paise` snapshots) with full SQLite transaction rollback on failure. `tax_total_paise` stays `0` per existing POS rules and Blueprint §6.2 (*"No hard-coded universal GST rate"*).
  - `SmartWeighing/SmartWeighing.Desktop/Data/PosBridgeDispatcher.cs` *(new)*, `MainWindow.xaml.cs`, & `LocalPurchaseApiServer.cs`:
    - Added `pos.checkout` WebView2 bridge dispatch in `MainWindow.xaml.cs` and `POST /api/pos/checkout` in `LocalPurchaseApiServer.cs` (`201` on new commit, `200` on idempotent retry, `409` on `INSUFFICIENT_STOCK:` / `PRODUCT_INACTIVE:` / `CONFLICT_REQUEST_ID:`, `400` on domain/validation errors), returning committed `sale` (with FEFO `allocations`) and `updatedStocks`.
    - Extended `GET /api/products` in `LocalPurchaseApiServer.cs` additively with `sellingPrice`, `shortLabel`, `category`, `plu`, `barcodes`, `sellMode`, `pricingBaseQty`, `prepackWeight`, `prepackUnit`, `pricePerPack`, `sellableStock`, and `expiredStock`.
  - `SmartWeighing/smartweighing-ui/src/shell/services/posCheckoutService.ts` *(new)* & POS components (`productTypes.ts`, `ProductCard.tsx`, `WeighInterface.tsx`, `BillingPanel.tsx`, `CheckoutDialog.tsx`, `pos-billing.tsx`, `pos-billing.css`):
    - Added integer-paise `computePosTotalsPaise`, cumulative `validatePosCartStock`, `createSaleRequestId`, and `resolvePosSession` supporting `'desktop-webview'` and `'browser-http'` while blocking POS checkout under `'desktop-unavailable'` without writing stock to `localStorage`.
    - Surfaced sellable/expired stock badges and cumulative cart stock errors across `ProductCard`, `WeighInterface`, and `BillingPanel`; updated `CheckoutDialog` & `PosBilling` to commit atomically before rendering the committed SQLite receipt (with server invoice number and FEFO lot breakdown), preserve `idempotencyKey` across retries on failed attempts, and call `refreshDesktopProductStock` / `invalidateDesktopProductCache` so **Products** reflects updated ledger balances.
    - Rebuilt `SmartWeighing.Desktop/wwwroot` via `npm run build:desktop`.
- **Verification Results (post-final-code-edit):**
  - `npm test` (`vitest run`): **44 passed, 0 failed** across 6 test files (`calculations.test.ts`: 13, `desktopStockMode.test.ts`: 4, `mock-data.test.ts`: 5, `purchaseService.test.ts`: 12, `openingStockService.test.ts`: 5, `posCheckoutService.test.ts`: 5).
  - `npm run lint` (`oxlint`): **0 errors** (`12` pre-existing warnings).
  - `npm run build:desktop`: **PASSED** (`424 ms`).
  - `dotnet build` (`SmartWeighing.Desktop.csproj` and `SmartWeighing.Desktop.Tests.csproj`, `-c Release --no-restore`): **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `35 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely on sandbox socket/port-binding restriction: `The handle is invalid`).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **36 passed, 0 failed** (including `ProductStoreTests.ListAndGet_DistinguishSellableAndExpiredStockWhilePreservingPhysicalTotal`, 3 `SaleStoreTests`, and `LocalPurchaseApiTests.HttpApi_PosCheckoutValidatesStockAppliesFefoHandlesRetryAndUpdatesProductsStock`).
- **Remaining Gaps & Next Requirement-Backed Slice:**
  - **Live interactive verification** inside running `SmartWeighing.Desktop.exe` + Chrome `http://localhost:5173` remains pending manual check.
  - **Unslop / UI follow-up:** `Products` table (`ProductTable.tsx` / `ProductDetails.tsx`) does not yet render the distinguishable `expiredStock` / `sellableStock` breakdown exposed by `ProductStore` (`Section 18`), and localhost **Products** preview (`mock-data.ts`) still uses browser `localStorage`.
  - **Remaining domain slices:** Wastage write-off for expired/spoiled lots, physical stock count adjustments (`Blueprint §8.5`), sales history/returns (`sale-return` / refund & restock policy), purchase returns, configurable store GST/tax rates (`Blueprint §6.2`), and user roles/open cash shifts (`§5`, `§9`, `§11.1`).
  - **Next Slice:** Surface **distinguishable expired vs sellable stock on Products** and implement **Wastage & Stock Adjustment workflows** (`wastage` / `adjustment` ledger movements in `Blueprint §8.5`) so expired lots excluded from POS sellable stock can be inspected and written off cleanly in SQLite.

---

## 26. Products Expired-Stock Visibility, Wastage & Stock Adjustments (`2026-12-09`)

- **Scope & Blueprint Basis (§8.5, §9, §11):** Surfaced ledger-derived sellable vs expired stock in the **Products** UI, added append-only `'wastage'` and `'adjustment'` stock ledger operations (`PurchaseStore.PostStockAdjustment`), lot/movement query endpoints, and the **Wastage & stock adjustments** workflow under **Inventory**, while preserving POS FEFO expired-lot exclusion.
- **Verified Implementation:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/PurchaseStore.cs`, `PurchaseBridgeMapper.cs`, `InventoryBridgeDispatcher.cs`, & `LocalPurchaseApiServer.cs`:
    - Added `PurchaseStore.PostStockAdjustment(StockAdjustmentInput)` using `_db.Write` SQLite transactions: restricts `movementType` strictly to `'wastage'` (negative deduction only) or `'adjustment'` (non-zero positive or negative variance), enforces non-empty reason, `batchTracking`/`expiryTracking`, request-ID idempotency/conflict protection (`CONFLICT_REQUEST_ID`), and blocks deductions that would drive any `stock_balances` lot negative (`INSUFFICIENT_STOCK`). Negative movements preserve historical lot `avg_unit_cost_paise`; positive adjustments update weighted average via `UpsertStockBalance`.
    - Added `inventory.postAdjustment`, `inventory.listMovements`, and `inventory.listBalances` in `InventoryBridgeDispatcher` (automatically routed by existing `MainWindow.xaml.cs` `inventory.*` handler) and exposed `GET /api/inventory/balances`, `GET /api/inventory/movements`, and `POST /api/inventory/adjustments` on `127.0.0.1:5174`.
    - Extended `PostOpeningStock` and `PostStockAdjustment` responses with `productSellableStock` and `productExpiredStock` alongside `productCurrentStock`.
  - `SmartWeighing/smartweighing-ui/src/shell/products/` (`types.ts`, `mock-data.ts`, `ProductTable.tsx`, `ProductDetails.tsx`, `src/design-system/components.css`):
    - Added `sellableStock` and `expiredStock` to `Product` (omitted from `ProductDraft`), split **Products** table into separate **Sellable** (with `Low` alert evaluated against sellable stock and `On-hand` total note when expired stock exists) and **Expired** columns, and added separate **Sellable stock**, **Expired stock**, and **Total on-hand** rows in `ProductDetails`.
    - Updated `refreshDesktopProductStock(productId, currentStock, sellableStock?, expiredStock?)` so committed Opening Stock, Wastage, Adjustments, and POS sales refresh desktop **Products** cache cleanly.
  - `SmartWeighing/smartweighing-ui/src/features/inventory-control/` (`stockAdjustmentService.ts` *(new)*, `WastageAdjustmentPanel.tsx` *(new)*, `OpeningStockPage.tsx`, `openingStock.css`, `types/openingStock.ts`, `services/openingStockService.ts`, `src/shell/pages/inventory.tsx`):
    - Added `Opening stock | Wastage & adjustments` tabs in `InventoryShellPage`, lot selector showing expired vs sellable lots from SQLite, **Wastage (−)** and **Stock adjustment** (physical count actual vs expected variance, manual increase/decrease), retry-safe `requestId` retention, and recent wastage/adjustment ledger history. Blocked offline localhost submissions cleanly under `Desktop required` without browser `localStorage` fallback.
    - Rebuilt `SmartWeighing.Desktop/wwwroot` via `npm run build:desktop`.
- **Verification Results (post-final-code-edit):**
  - `npm test` (`vitest run`): **47 passed, 0 failed** across 7 test files (`calculations.test.ts`: 13, `desktopStockMode.test.ts`: 4, `mock-data.test.ts`: 5, `openingStockService.test.ts`: 5, `stockAdjustmentService.test.ts`: 3, `purchaseService.test.ts`: 12, `posCheckoutService.test.ts`: 5).
  - `npm run lint` (`oxlint`): **0 errors** (`12` pre-existing warnings).
  - `npm run build:desktop`: **PASSED** (`719 ms`).
  - `dotnet build` (`SmartWeighing.Desktop.csproj` and `SmartWeighing.Desktop.Tests.csproj`, `-c Release --no-restore`): **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `37 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely on sandbox port-binding restriction: `The handle is invalid`).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **38 passed, 0 failed** (including `PurchaseStoreTests.PostStockAdjustment_WritesOffExpiredLotViaWastageAndAppliesCountVarianceWithRollbackAndIdempotency` and `LocalPurchaseApiTests.HttpApi_InventoryBalancesWastageAndAdjustmentsUpdateStocksSafely`).
- **Remaining Gaps & Next Requirement-Backed Slice:**
  - **Live interactive verification** inside running `SmartWeighing.Desktop.exe` + Chrome `http://localhost:5173` remains pending manual check.
  - Standalone localhost **Products** page (`mock-data.ts`) still uses browser `localStorage` rather than reading live SQLite over HTTP (`GET /api/products`, Desktop **Products**, POS, and Inventory reflect SQLite ledger balances).
  - **Next Slice (`Blueprint §8.5` / `§9`):** **Sales History & POS Returns** (viewing committed `sales`/`sale_lines`, partial/full returns with resellable vs spoiled disposition, proportional refund & `'sale-return'` / `'wastage'` ledger entries) or **User Roles, Shift Open/Close & Configurable Tax Rules** (`Blueprint §§5, 6.2, 9`).

---

## 27. Sales Returns Vertical Slice (`2026-12-09`)

- **Scope & Blueprint Basis (§4, §6.2, §8.5, §9, §11, §16, §17):** Implemented end-to-end **Sales Returns** across SQLite (`returns` / `return_lines` migration `005_pos_sales_returns`), `SaleStore`, `PosBridgeDispatcher`, `LocalPurchaseApiServer`, `salesReturnService.ts`, `SalesReturnsPage`, and navigation wiring (`pages.tsx`), replacing the Sales Returns placeholder.
- **Policy Defaults Applied (explicitly confirmed before implementation):**
  1. **Proportional net refund:** Allocates invoice `discount_paise` and `tax_total_paise` deterministically across `sale_lines` in integer paise (largest-remainder distribution) so each line has a fixed `NetPaidLinePaise`; partial returns use `RoundDivHalfAwayFromZero` and returning the remaining returnable quantity reconciles the exact remaining net-paid paise (`sum == grand_total_paise`).
  2. **Resellable vs non-resellable disposition:** Only `'resellable'` lines restock into original sold non-expired lots (LIFO-reverse within original sale allocations via `PurchaseStore.UpsertStockBalance`, preserving original `avg_unit_cost_paise`) and write positive `'sale-return'` (`source_type = 'pos_return'`) rows. Resellable restock is rejected (`INVALID_CONDITION`) if the sold lot has already expired as of the return business date. `'spoiled'`, `'damaged'`, and `'expired'` record refunds and `'waste'` disposition without incrementing `stock_balances` or emitting synthetic inventory movements.
- **Verified Implementation:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/PurchaseStore.cs`: Exposed `UpsertStockBalance` as `internal static` for shared lot restocking in `SaleStore`.
  - `SmartWeighing/SmartWeighing.Desktop/Data/SaleStore.cs`:
    - Added migration `005_pos_sales_returns` creating `returns` (unique `return_number` `RET-0001+` and `idempotency_key`) and `return_lines` tables + indexes.
    - Added `ListSales(search?, limit?)`, `GetSaleReturnContext(saleIdOrInvoice)`, and `PostReturn(PostSaleReturnInput)` in `_db.Write` SQLite transactions: validates invoice existence (`SALE_NOT_FOUND`), idempotent retries vs `CONFLICT_REQUEST_ID`, cumulative `OVER_RETURN`, lot restocking + `'sale-return'` ledger writes for `'resellable'` lines, and `'waste'` disposition for non-resellable lines with full rollback on error.
  - `SmartWeighing/SmartWeighing.Desktop/Data/PosBridgeDispatcher.cs` & `LocalPurchaseApiServer.cs`:
    - Added `pos.listSales`, `pos.getSale`, and `pos.postReturn` bridge handlers and `GET /api/pos/sales`, `GET /api/pos/sales/{id}`, and `POST /api/pos/returns` (`201`/`200`/`400`/`404`/`409`) returning committed return receipts, restocked allocations, updated return context, and fresh `updatedStocks` from `ProductStore.Get`.
  - `SmartWeighing/smartweighing-ui/src/features/sales-returns/` (`types/index.ts`, `services/salesReturnService.ts`, `services/salesReturnService.test.ts`, `SalesReturnsPage.tsx`, `salesReturns.css`), `src/shell/pages/sales-returns.tsx`, & `src/shell/pages.tsx`:
    - Built invoice lookup (`WP-xxxx` or customer name), per-line Sold / Already Returned / Remaining / Net Paid table, integer-paise proportional refund preview, condition selector (`resellable | damaged | spoiled | expired`), required reason & quantity validation, retry-safe `idempotencyKey` retention, double-submit guard, Desktop stock cache invalidation (`refreshDesktopProductStock` + `invalidateDesktopProductCache`), visible/printable return receipt, prior return history, and explicit `Desktop required` / `Reconnect desktop` state when disconnected (zero `localStorage` fallback).
    - Rebuilt `SmartWeighing.Desktop/wwwroot` via `npm run build:desktop`.
- **Verification Results (post-final-code-edit):**
  - `npm test` (`vitest run`): **53 passed, 0 failed** across 8 test files (`calculations.test.ts`: 13, `desktopStockMode.test.ts`: 4, `mock-data.test.ts`: 5, `openingStockService.test.ts`: 5, `stockAdjustmentService.test.ts`: 3, `purchaseService.test.ts`: 12, `posCheckoutService.test.ts`: 5, `salesReturnService.test.ts`: 6).
  - `npm run lint` (`oxlint`): **0 errors** (`12` pre-existing warnings; `0` new warnings).
  - `npm run build:desktop`: **PASSED** (`552 ms`).
  - `dotnet build` (`SmartWeighing.Desktop.csproj` and `SmartWeighing.Desktop.Tests.csproj`, `-c Release --no-restore`): **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `42 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely on sandbox socket/port-binding restriction: `The handle is invalid`).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **43 passed, 0 failed** (including 4 new `SaleStoreTests` return/restock/proportional-paise/waste/rollback tests and `LocalPurchaseApiTests.HttpApi_PosSalesReturnsListContextPostRetryConflictAndErrors`).
- **Remaining Gaps & Next Requirement-Backed Slice:**
  - **Live interactive verification** inside running `SmartWeighing.Desktop.exe` + Chrome `http://localhost:5173` remains pending manual check.
  - Standalone localhost **Products** page (`mock-data.ts`) still uses browser `localStorage` rather than reading live SQLite over HTTP (`GET /api/products`, Desktop **Products**, POS, Inventory, and Sales Returns all read/write desktop SQLite).
  - **Next Slices (`Blueprint §§5, 6.2, 8.4, 8.6, 16, 17`):** **Purchase Returns** (`purchase-return` from received supplier bills), **Stock Counts / Transfers**, **Reports** (`Blueprint §8.6`), and **Settings / Roles / Shifts / Configurable Tax** (`Blueprint §§5, 6.2`).

---

## 28. Orders & Invoices History + Copy Reprint Vertical Slice (`2026-12-09`)

- **Scope & Blueprint Basis (§4 POS P0 `invoices, receipts`, §8.1, §9 L274, §10 L301–302, §17 PT01):** Implemented read-only **Orders & Invoices** lookup, filtering, full invoice inspection, and copy-marked receipt reprint across `SaleStore`, `PosBridgeDispatcher`, `LocalPurchaseApiServer`, `ordersService.ts`, `OrdersPage`, and shell navigation (`pages.tsx`), replacing `<PlaceholderPage title="Orders" ... />`.
- **Verified Implementation:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/SaleStore.cs`, `PosBridgeDispatcher.cs`, & `LocalPurchaseApiServer.cs`:
    - Extended `SaleStore.ListSales` with optional parameterized `businessDate` and `paymentMethod` filters alongside `search` (invoice number / customer name), and added `Status` (`'completed'`) to `SaleSummaryRecord`.
    - Exposed `status` and `netCollected` in `PosBridgeDispatcher.ToSaleSummaryDto`, exposed the `payment` record (`id`, `method`, `amount`, `receivedAmount`, `changeAmount`, `status`, `createdAt`) inside `PosBridgeDispatcher.ToSaleDto`, and forwarded `businessDate` and `paymentMethod` through both `pos.listSales` and `GET /api/pos/sales`.
    - Kept every invoice lookup, detail, and reprint path strictly read-only (`_db.Read` only; never creates sales, issues invoice numbers, or modifies stock).
  - `SmartWeighing/smartweighing-ui/src/features/orders/` (`types/index.ts`, `services/ordersService.ts`, `services/ordersService.test.ts`, `OrdersPage.tsx`, `orders.css`), `src/shell/pages/orders.tsx`, & `src/shell/pages.tsx`:
    - Built search (`WP-xxxx` / customer name), business date, and payment-method (`all | cash | upi | card`) filters, integer-paise `computeFilteredOrdersTotals` summary strip (`Matching invoices`, `Gross billed`, `Refunded via returns`, `Net collected`), and master-detail committed invoice view showing line snapshots, FEFO lot deductions, discount/tax breakdown, payment tender/change, and linked returns (`RET-xxxx`).
    - Added single `Reprint receipt` CTA rendering a print-ready copy receipt explicitly marked **`REPRINT · COPY — <invoiceNumber>`** (`Read-only duplicate · No new sale or stock deduction`) with `@media print` styling.
    - Supported Desktop WebView2 and connected localhost (`127.0.0.1:5174`), showing explicit `Desktop required` and `Reconnect desktop` when disconnected with zero `localStorage` fallback.
    - Rebuilt `SmartWeighing.Desktop/wwwroot` via `npm run build:desktop`.
- **Verification Results (post-final-code-edit):**
  - `npm test` (`vitest run`): **57 passed, 0 failed** across 9 test files (including 4 new tests in `ordersService.test.ts`).
  - `npm run lint` (`oxlint`): **0 errors** (`12` pre-existing warnings; `0` new warnings).
  - `npm run build:desktop`: **PASSED** (`539 ms`).
  - `dotnet build` (`SmartWeighing.Desktop.csproj` and `SmartWeighing.Desktop.Tests.csproj`, `-c Release --no-restore`): **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `44 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely on sandbox port-binding restriction: `The handle is invalid`).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **45 passed, 0 failed** (including `SaleStoreTests.ListSalesAndGetContext_FilterBySearchDatePaymentAndReturnCompleteSnapshotWithoutStockMutation` and `LocalPurchaseApiTests.HttpApi_OrdersFiltersStatusDetailAndBridgeParity_DoNotMutateStock`).
- **Remaining Limitations:**
  - Live interactive desktop + browser run (`SmartWeighing.Desktop.exe` + Chrome `http://localhost:5173`) has not yet been manually tested for `OrdersPage`.
  - **Held Bills**, **Void Invoice**, **Shifts**, **Purchase Returns**, **Wastage route deduplication**, **Reports**, **Dashboard live metrics**, and **Settings / Users & Roles** remain pending.

---

## 29. Held Bills Vertical Slice (`2026-12-10`)

- **Scope & Blueprint Basis (§4 POS P1 `Held bills`, §6.2 L162, §9 L266 & L274, §11 L346, §17 PR03):** Implemented durable SQLite **Held Bills** with price-snapshot preservation, explicit catalogue repricing, optimistic concurrency control, atomic completion on checkout, zero stock deduction/reservation on hold/discard, and POS / Billing UI integration across Desktop WebView2 and connected localhost (`127.0.0.1:5174`).
- **Database Migration & Schema Changes (`006_pos_held_bills` in `SaleStore.cs`):**
  - Added `carts` table (`id`, unique `hold_number` `HLD-0001+`, unique `idempotency_key`, `customer_id`, `customer_name`, `discount_percent_bps`, `payment_method`, `note`, `status` IN `'held' | 'completed' | 'discarded'`, `version` integer optimistic concurrency counter, `converted_sale_id` FK -> `sales(id)`, `business_date`, `created_at`, `updated_at`) + index `ix_carts_status_updated`.
  - Added `cart_lines` table (`id`, `cart_id` ON DELETE CASCADE, `line_index`, `product_id` FK -> `products(id)`, `product_name`, `sku`, `unit`, `sell_mode`, `quantity_micros`, held snapshot `unit_price_paise`, `pricing_base_qty_micros`, `line_total_paise`) + index `ix_cart_lines_cart`.
- **Files Changed:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/SaleStore.cs`: Recorded migration `006_pos_held_bills`; added `HoldBill`, `ListHeldBills`, `GetHeldBill`, `DiscardHeldBill`, live catalogue comparison (`ProductExists`, `ProductActive`, `CurrentUnitPricePaise`, `CurrentPricingBaseQtyMicros`, `PriceChanged`, `CurrentSellableMicros`, `StockInsufficient`), optimistic `ExpectedVersion` checks (`CONFLICT_VERSION`), idempotency handling (`CONFLICT_REQUEST_ID`), preserved held-line price snapshots on update/checkout unless `RepriceToCurrent = true`, and atomic `held -> completed` transition (`converted_sale_id`) inside `FinalizeSale`.
  - `SmartWeighing/SmartWeighing.Desktop/Data/PosBridgeDispatcher.cs`: Added `pos.holdBill`, `pos.listHeldBills`, `pos.getHeldBill`, `pos.discardHeldBill`, and parsed optional `heldBillId`, `expectedHeldBillVersion`, and line `sourceCartLineId` in `ParseFinalizeSaleInput`.
  - `SmartWeighing/SmartWeighing.Desktop/Data/LocalPurchaseApiServer.cs`: Added `GET/POST /api/pos/held-bills`, `GET/PUT /api/pos/held-bills/{id}`, and `POST /api/pos/held-bills/{id}/discard`, plus `404` (`HELD_BILL_NOT_FOUND`) and `409` (`CONFLICT_VERSION`, `HELD_BILL_NOT_ACTIVE`) status mapping.
  - `SmartWeighing/smartweighing-ui/src/shell/services/heldBillsService.ts` *(new)*, `posCheckoutService.ts`, `components/BillingPanel.tsx`, `components/HeldBillsDialog.tsx` *(new)*, `pages/pos-billing.tsx`, `pages/pos-billing.css`: Added Desktop WebView2 / HTTP loopback / `desktop-unavailable` client (zero `localStorage` fallback), `Hold bill` / `Update HLD-xxxx` and `Held bills (N)` controls, held-bill details/resume/discard drawer, active-cart collision guard (`Hold current cart & resume` vs `Replace current cart`), stale-price & low-stock warnings, explicit `Reprice to current price` action, and updated `SmartWeighing.Desktop/wwwroot`.
  - `SmartWeighing/SmartWeighing.Desktop.Tests/SaleStoreTests.cs`, `LocalPurchaseApiTests.cs`, `Program.cs`, & `SmartWeighing/smartweighing-ui/src/shell/services/heldBillsService.test.ts` *(new)*: Added 3 C# integration/API tests and 4 Vitest/SSR tests.
- **Verification Results (post-final-code-edit):**
  - `npm test` (`vitest run`): **61 passed, 0 failed** across 10 test files (including 4 tests in `heldBillsService.test.ts` and 5 in `posCheckoutService.test.ts`).
  - `npm run lint` (`oxlint`): **0 errors** (`12` pre-existing warnings; `0` new warnings).
  - `npm run build:desktop`: **PASSED** (`528 ms`, synced `dist` -> `SmartWeighing.Desktop/wwwroot`).
  - `dotnet build "SmartWeighing.Desktop.Tests.csproj" -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `47 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely on sandbox socket/port-binding restriction: `The handle is invalid`).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **48 passed, 0 failed** (`HeldBills_PersistAcrossReopenIdempotencyUpdateDiscardAndZeroStockMutation`, `HeldBills_PreservesPriceSnapshotSupportsExplicitRepriceAndPreventsConcurrentOrDoubleCheckout`, and `HttpApi_HeldBillsCrudRepriceConcurrencyAndAtomicCheckout` all passed).
- **Remaining Limitations & Unresolved Decisions:**
  - Live interactive desktop + browser smoke testing in running `SmartWeighing.Desktop.exe` + Chrome `http://localhost:5173` has not yet been performed for Held Bills.
  - Per user rule for this slice, held bills do not auto-expire and do not live in a separate `OrdersPage` tab (`HeldBills` drawer lives inside `POS / Billing`); cross-user/cashier isolation awaits `users`/`roles` (Administration P0).
  - **Shifts / Cash Register (`shifts`, `cash_movements`)**, **Void Invoice**, **Purchase Returns**, **Reports**, **Dashboard live metrics**, and **Settings / Users & Roles** remain pending.

---

## 30. Shifts & Cash Reconciliation Vertical Slice (`2026-12-10`)

- **Scope & Blueprint Basis (§4 POS P1 `shift reconciliation` & Reports P0 `daily cash`, §9 L275, §10 L302 & L314, §11 L345 & L366):** Implemented SQLite-persisted register **Shifts & Cash Reconciliation** across `SaleStore`, `PosBridgeDispatcher`, `LocalPurchaseApiServer`, `shiftsService.ts`, `ShiftDialog`, and `POS / Billing` status bar (`pos-billing.tsx` & `pos-billing.css`), preserving existing checkout and sales-return functionality.
- **Database Migration & Schema Changes (`007_pos_shifts_cash` in `SaleStore.cs`):**
  - Added `shifts` table (`id`, unique `shift_number` `SHF-0001+`, unique `open_idempotency_key`, unique nullable `close_idempotency_key`, `opened_by`, `opening_cash_paise`, `opening_note`, `status` IN `'open' | 'closed'`, `version`, preserved tender/cash totals `cash_sales_paise`, `upi_sales_paise`, `card_sales_paise`, `cash_refunds_paise`, `upi_refunds_paise`, `card_refunds_paise`, `cash_in_paise`, `cash_out_paise`, `expected_cash_paise`, `counted_cash_paise`, `discrepancy_paise`, `closing_note`, `business_date`, `opened_at`, `closed_at`) plus `ux_shifts_single_open` (`UNIQUE INDEX ... WHERE status = 'open'`) enforcing single active shift in V1 single-terminal mode.
  - Added `cash_movements` table (`id`, `shift_id` ON DELETE CASCADE, unique `idempotency_key`, `movement_type` IN `'cash_in' | 'cash_out'`, `amount_paise > 0`, `reason`, `created_at`) + index `ix_cash_movements_shift`.
  - Safely added nullable `shift_id` FK (`REFERENCES shifts(id)`) + index onto `sales` and `returns` via `EnsureColumnExists` so sales and returns committed while a shift is open link atomically inside `_db.Write`.
- **Files Changed:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/SaleStore.cs`: Recorded migration `007_pos_shifts_cash`; implemented `OpenShift`, `GetActiveShift`, `GetShift`, `ListShifts`, `RecordCashMovement`, and `CloseShift`; updated `FinalizeSale` and `PostReturn` to attach `ReadOpenShiftId` when a shift is open; computed exact integer-paise cash reconciliation (`Expected = Opening + CashSales + CashIn − CashRefunds − CashOut`, `Discrepancy = Counted − Expected`) while keeping UPI/Card sales and refunds separate from drawer cash.
  - `SmartWeighing/SmartWeighing.Desktop/Data/PosBridgeDispatcher.cs`: Added `pos.getActiveShift`, `pos.listShifts`, `pos.getShift`, `pos.openShift`, `pos.recordCashMovement`, and `pos.closeShift`.
  - `SmartWeighing/SmartWeighing.Desktop/Data/LocalPurchaseApiServer.cs`: Added `GET /api/pos/shifts`, `GET /api/pos/shifts/active`, `GET /api/pos/shifts/{id}`, `POST /api/pos/shifts/open`, `POST /api/pos/shifts/{id}/cash-movements`, and `POST /api/pos/shifts/{id}/close`, mapping `SHIFT_NOT_FOUND` -> `404` and `SHIFT_ALREADY_OPEN` / `SHIFT_ALREADY_CLOSED` / `CONFLICT_VERSION` / `CONFLICT_REQUEST_ID` -> `409`.
  - `SmartWeighing/smartweighing-ui/src/shell/services/shiftsService.ts` *(new)*, `components/ShiftDialog.tsx` *(new)*, `pages/pos-billing.tsx`, `pages/pos-billing.css`: Added Desktop WebView2, loopback HTTP, and `desktop-unavailable` service clients (zero `localStorage` fallback), live Shift status badge + `Shifts & cash` modal in POS / Billing, Open Shift form, Cash In / Cash Out log, Close & Reconcile discrepancy preview, and closed shift history + detail breakdown; rebuilt `SmartWeighing.Desktop/wwwroot`.
  - `SmartWeighing/SmartWeighing.Desktop.Tests/SaleStoreTests.cs`, `LocalPurchaseApiTests.cs`, `Program.cs`, & `SmartWeighing/smartweighing-ui/src/shell/services/shiftsService.test.ts` *(new)*: Added 2 C# end-to-end/API tests and 4 Vitest/SSR tests.
- **Verification Results (post-final-code-edit):**
  - `npm test` (`vitest run`): **65 passed, 0 failed** across 11 test files (including 4 new tests in `shiftsService.test.ts`).
  - `npm run lint` (`oxlint`): **0 errors** (`12` pre-existing warnings; `0` new warnings).
  - `npm run build:desktop`: **PASSED** (`601 ms`, synced `dist` -> `SmartWeighing.Desktop/wwwroot`).
  - `dotnet build "SmartWeighing.Desktop.Tests.csproj" -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `49 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely on sandbox socket/port-binding restriction: `The handle is invalid`).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **50 passed, 0 failed**.
- **Remaining Limitations & Decisions Pending Product Owner Input:**
  - Live interactive desktop + browser smoke testing in running `SmartWeighing.Desktop.exe` + Chrome `http://localhost:5173` has not yet been performed for Shifts.
  - **Open-shift checkout enforcement (`§11.1`):** Currently sales and returns attach to the active shift when open and remain allowed when no shift is open so existing checkout/returns stay preserved; requiring a mandatory open shift before POS checkout awaits explicit product-owner approval (or Roles implementation).
  - **Variance approval & `cash_out` overdraft (`§9 L275`, `§5`):** Manager sign-off / role gating on non-zero closing discrepancy and any hard cap on `cash_out` exceeding current drawer cash await **Users & Roles** (`Administration P0`).

---

## 31. Section 31.1 — Authentication Schema, Password Security, Owner Bootstrap & Audit Store (2026-12-10)

- **Scope & Blueprint Basis (§4 Administration P0, §5 Roles & Permissions, §11 Schema, §14 Security, §17 SEC01/BK01):** Implemented the backend authentication, role/permission, Owner bootstrap + recovery, lockout, attribution migration, and append-only audit event persistence layer in `SmartWeighing.Desktop/Data/AuthStore.cs` (`008_users_roles_audit`), with zero frontend authentication, no WebView2/HTTP session guards yet, and no changes to unrelated modules.
- **Database Migration & Schema Changes (`008_users_roles_audit` in `AuthStore.cs`):**
  - Created `users` (`id`, `username` `UNIQUE COLLATE NOCASE`, `display_name`, `password_hash`, nullable `pin_hash`, nullable `recovery_key_hash`, `is_active`, `failed_attempts`, `locked_until_utc`, `last_login_at_utc`, `password_changed_at_utc`, `created_at`, `updated_at`), `roles`, `permissions`, `role_permissions`, `user_roles`, and `audit_events`.
  - Seeded the 6 Blueprint system roles (`owner` -> `Owner/Admin`, `manager` -> `Manager`, `cashier` -> `Cashier`, `weighing_operator` -> `Weighing operator`, `inventory_clerk` -> `Inventory clerk`, `auditor` -> `Auditor`) plus 22 canonical permissions and `role_permissions` mappings.
  - Added SQLite triggers `trg_audit_events_no_update` and `trg_audit_events_no_delete` (`BEFORE UPDATE` / `BEFORE DELETE ... RAISE(ABORT, 'AUDIT_EVENTS_APPEND_ONLY')`) so `audit_events` is append-only at the database layer.
  - Safely added nullable attribution columns when operational tables exist (`sales`, `returns`, `carts`, `purchases`, `stock_movements`: `actor_user_id`, `actor_name`, `approved_by_user_id` / `terminal_id` on `sales`/`returns`; `cash_movements`: `actor_user_id`, `actor_name`; `shifts`: `opened_by_user_id`, `closed_by_user_id`, `variance_approved_by_user_id`), preserving all historical rows with zero data loss.
- **Files Changed:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/AuthStore.cs` *(new)*: Implemented portable PBKDF2-SHA256 hashing (`pbkdf2-sha256$<iters>$<saltB64>$<hashB64>` with 16-byte random salt, minimum `310,000` iterations, constant-time `CryptographicOperations.FixedTimeEquals`, zero machine-bound DPAPI secrets), `NeedsOwnerBootstrap`, `BootstrapOwner` (no hardcoded password; returns one-time `GWPOS-` recovery key once while persisting only its PBKDF2-SHA256 hash), `VerifyOwnerRecoveryKey`, `ResetOwnerPasswordWithRecoveryKey` (rotates one-time recovery key on use), `AuthenticateWithPassword`, `VerifyPin`, persistent `failed_attempts`/`locked_until_utc` lockout across DB reopen/restart, `CreateUser`, `SetUserActive`, `SetUserRoles` (blocking deactivation or demotion of the last active `'owner'` with `LAST_OWNER_PROTECTED`), `ResetPassword`, `GetUserPermissions`, `HasPermission`, `ListRoles`, `AppendAuditEvent`, and `ListAuditEvents`.
  - `SmartWeighing/SmartWeighing.Desktop.Tests/AuthStoreTests.cs` *(new)* & `SmartWeighing/SmartWeighing.Desktop.Tests/Program.cs`: Added and registered 8 focused tests covering empty DB migration `008_users_roles_audit`, existing populated DB migration preserving all operational rows + adding nullable attribution columns, PBKDF2-SHA256 verification and iteration enforcement, persistent lockout across DB reopen + expiry unlock, Owner bootstrap without hardcoded passwords + recovery key verification/rotation, last active Owner protection, 6-role least-privilege resolution + inactive-user permission clearing, and append-only `audit_events` enforcement.
- **Verification Results (post-final-code-edit):**
  - `dotnet build IFC-\SmartWeighing\SmartWeighing.Desktop\SmartWeighing.Desktop.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `dotnet build IFC-\SmartWeighing\SmartWeighing.Desktop.Tests\SmartWeighing.Desktop.Tests.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `57 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely on sandbox socket/port-binding restriction: `The handle is invalid`).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **58 passed, 0 failed** (all 50 existing regression tests + all 8 new `AuthStoreTests`).
- **Remaining Limitations (By Design for Next Slices):**
  - **Bridge & HTTP authorization not yet wired (Section 31.2):** `AuthStore` is not yet hooked into `MainWindow`, WebView2 dispatchers, `LocalPurchaseApiServer`, session tokens, or operational attribution population (`actor_user_id` / `approved_by_user_id`).
  - **Frontend login, bootstrap UI, and user management screens not yet implemented (Section 31.3).**
  - **Startup wiring note:** When `App`/desktop host wires `AuthStore`, ensure `AuthStore.EnsureSchema()` runs after `ProductStore`, `PurchaseStore`, and `SaleStore` (or invokes `AuthStore.EnsureAttributionColumns`) so attribution columns exist on freshly created operational tables as well as upgraded DBs.
  - **No live desktop UI verification** applies to this backend-only slice.

---

## 32. Section 31.2 — Native Session Authentication, Permission Enforcement & Actor Attribution (2026-12-10)

- **Scope & Blueprint Basis (§4, §5, §11, §14, §17):** Implemented native in-memory session lifecycle management, authoritative permission enforcement across both the WebView2 message bridge and the localhost HTTP API, owner privilege-escalation guards, and native actor attribution across SQLite store writes and append-only audit events. Frontend login/bootstrap/lock UI and user-management screens are deferred to Section 31.3.
- **Files Changed:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/AuthSessionManager.cs` *(new)*: Cryptographically random 256-bit tokens indexed by SHA-256 hash in native process memory (`DefaultSessionLifetime = 12h`, `DefaultIdleTimeout = 4h`), live `AuthStore` active-user and role re-validation on `ValidateToken`, `RevokeToken`, `InvalidateUserSessions`, `InvalidateAllSessions`, owner-escalation protection (`CreateUserAuthorized`, `SetUserActiveAuthorized`, `SetUserRolesAuthorized`, `ResetPasswordAuthorized` blocking non-owners from creating, promoting, deactivating, or resetting `owner` accounts), and structured security audit recording (`RecordUnauthorizedAttempt`, `RecordPermissionDenied`, `RecordSensitiveOperationSuccess`).
  - `SmartWeighing/SmartWeighing.Desktop/Data/AuthBridgeMapper.cs` *(new)*: Shared canonical permission gate (`AuthorizeOperation`), safe user/actor/role/audit DTO projections (omitting password/PIN/recovery hashes), and JSON input parsers.
  - `SmartWeighing/SmartWeighing.Desktop/Data/DesktopBridgeRouter.cs` *(new)*: Stateful WebView2 bridge router holding `_activeWebViewToken` strictly in native C# memory (`auth.status`, `auth.bootstrapOwner`, `auth.login`, `auth.verifyPin`, `auth.logout`, `auth.resetOwnerPassword`, `auth.listRoles`, `auth.listUsers`, `auth.createUser`, `auth.setUserActive`, `auth.setUserRoles`, `auth.resetPassword`, `auth.listAuditEvents`) and gating every `product.*`, `purchase.*`, `supplier.*`, `inventory.*`, and `pos.*` command by native session and permission.
  - `SmartWeighing/SmartWeighing.Desktop/MainWindow.xaml.cs`: Wired `Auth`, `Sessions`, and `BridgeRouter` (initializing `Products` -> `Purchases` -> `Sales` -> `Auth` so operational tables precede migration `008`), replaced direct unauthenticated domain handlers with unified `HandleBridgeMessageAsync` routing through `BridgeRouter.Dispatch` (preserving `weight` and `add-to-cart` non-mutating debug trace logs), and passed `getAuth`/`getSessions` into `LocalPurchaseApiServer`.
  - `SmartWeighing/SmartWeighing.Desktop/Data/LocalPurchaseApiServer.cs`: Enforced Bearer token validation on all protected `/api/*` routes alongside Host/Origin checks (kept non-wildcard CORS; added `Authorization` to `Access-Control-Allow-Headers`), limited unauthenticated endpoints to `GET /api/health`, `GET /api/auth/status`, `POST /api/auth/bootstrap-owner` (rejected `409` once any user exists), `POST /api/auth/login`, `POST /api/auth/verify-pin`, and `POST /api/auth/reset-owner-password` (no token issued on recovery reset), added protected `/api/auth/logout`, `/api/auth/roles`, `/api/auth/users*`, and `/api/auth/audit-events` routes, mapped `401`/`403`/`423`/`404`/`409` cleanly without logging tokens or passwords, and enforced `AuthorizeOperation` + compound checkout/held-bill permission checks (`pos.discount_override`, `pos.held_reprice`).
  - `SmartWeighing/SmartWeighing.Desktop/Data/AuthStore.cs`, `PurchaseStore.cs`, `SaleStore.cs`, `InventoryBridgeDispatcher.cs`, `PosBridgeDispatcher.cs`: Added `AuthenticatedActor` and transaction-scoped `StampRowAttribution` / `StampStockMovementsByDocument` / `StampShiftAttribution` so `sales`, `returns`, `carts`, `purchases`, `stock_movements`, `cash_movements`, and `shifts` stamp native session identity (`actor_user_id`, `actor_name`, `terminal_id`, `opened_by_user_id`, `closed_by_user_id`, `opened_by`) while ignoring any client-supplied user/approver fields (`approved_by_user_id` and `variance_approved_by_user_id` remain `NULL`).
  - `SmartWeighing/SmartWeighing.Desktop.Tests/SecuritySessionAndAuthTests.cs` *(new)*, `LocalPurchaseApiTests.cs`, `Program.cs`: Updated HTTP API fixture helpers to authenticate Bearer tokens in tests and added 5 comprehensive security tests covering session lifecycle, WebView2 role/escalation enforcement, HTTP Bearer/CORS/expiry validation, spoofing resistance + SQLite actor attribution, and denied audit logging with zero secret leakage.
- **Verification Results (post-final-code-edit):**
  - `dotnet build IFC-\SmartWeighing\SmartWeighing.Desktop\SmartWeighing.Desktop.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `dotnet build IFC-\SmartWeighing\SmartWeighing.Desktop.Tests\SmartWeighing.Desktop.Tests.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `62 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely on sandbox port-binding restriction: `The handle is invalid`).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **63 passed, 0 failed** (all 58 existing tests + all 5 new `SecuritySessionAndAuthTests`).
  - Frontend tests were not re-run because no files inside `smartweighing-ui/` were modified in this backend slice.
- **Authentication, Permission Boundaries & Documented Policy Gaps:**
  - **Manager approval boundary (`approved_by_user_id` & `variance_approved_by_user_id`):** No separate second-person manager credential challenge exists yet; therefore `returns.approved_by_user_id`, `sales.approved_by_user_id`, `purchases.approved_by_user_id`, and `shifts.variance_approved_by_user_id` remain `NULL` and can never be populated from client JSON. Additionally, `pos.postReturn` requires `pos.return_approve` (`manager`/`owner`) under deny-by-default because `PostReturn` immediately commits refunds and stock movements (leaving cashier `pos.return_request` pending-approval flow for a future slice).
  - **Catalog product create/update/delete (`product.save` / `product.delete`):** Mapped to `pricing.write` (`owner`/`manager` only), as `AuthStore` does not define a separate `products.write` permission.
  - **Live desktop & frontend pairing (Section 31.3 pending):** Until the Section 31.3 login/bootstrap UI and Bearer-token client wiring are implemented in `smartweighing-ui`, protected desktop bridge and HTTP API calls from the un-updated frontend will be rejected with `AUTH_REQUIRED` / `401`. No live interactive desktop UI testing was performed in this slice.

---

## 33. Section 31.3 — Owner Setup, Login UI & Frontend Authentication Integration (2026-12-10)

- **Scope & Blueprint Basis (§4, §5, §14, §17):** Connected the React frontend (`smartweighing-ui`) to the native `DesktopBridgeRouter` / `LocalPurchaseApiServer` authentication & authorization architecture implemented in Sections 31.1 and 31.2, applied Unslop visual craft across the setup/login/recovery gate, removed silent mock/`localStorage` product catalogue fallbacks, and enforced permission-aware UI controls while keeping native C# checks authoritative.
- **Files Changed:**
  - `SmartWeighing/smartweighing-ui/src/shell/desktopApi.ts`: Added module-memory-only Bearer token management (`setDesktopBearerToken`, `getDesktopBearerToken`, `clearDesktopBearerToken`), automatic `Authorization: Bearer` header injection on protected HTTP API calls, and `subscribeDesktopUnauthorized` on HTTP `401` responses for expired/revoked tokens.
  - `SmartWeighing/smartweighing-ui/src/webview.ts`: Added `subscribeBridgeUnauthorized` triggered cleanly when protected bridge commands return `AUTH_REQUIRED:` or `INVALID_TOKEN:`.
  - `SmartWeighing/smartweighing-ui/src/features/auth/types/index.ts` *(new)*, `services/authService.ts` *(new)*, `AuthContext.tsx` *(new)*, `AuthScreens.tsx` *(new)*, `auth.css` *(new)*: Implemented `AuthProvider` and `AuthGate` preventing the main POS application (`AppShell`) from rendering until authenticated via WebView2 (`auth.*`) or HTTP (`/api/auth/*`):
    - **First-run Owner Setup:** Checks `needsBootstrap`; collects username, display name, and password without hardcoded passwords; displays the one-time `GWPOS-...` recovery key once with copy support and a required save-acknowledgement checkbox before entering the workspace.
    - **Login & Lockout / Inactive Handling:** Password and Quick PIN mode switcher with clear error handling for invalid credentials, account lockout, and deactivated accounts.
    - **Owner Recovery Flow:** Dedicated recovery screen calling `resetOwnerPassword` (`POST /api/auth/reset-owner-password` / `auth.resetOwnerPassword`), clearing any active session token, requiring acknowledgement of the rotated replacement recovery key, and returning cleanly to sign in without bypassing login.
    - **Desktop Required Gate:** Displays explicit host-required status and `Reconnect desktop` action when the desktop API is unreachable (`desktop-unavailable`).
  - `SmartWeighing/smartweighing-ui/src/App.tsx`, `shell/AppShell.tsx`, `shell/pages.tsx`: Wrapped `AppShell` inside `<AuthProvider><AuthGate>`, replaced the `"Demo mode"` topbar badge with authentic transport (`Desktop SQLite` / `Desktop HTTP API`) + authenticated operator/role display + `Sign out`, and filtered navigation items (`POS / Billing`, `Orders`, `Products`, `Purchases`, `Inventory`, `Sales Returns`, `Wastage`, `Reports`, `Settings`) by live native `permissions` with automatic safe fallback routing.
  - `SmartWeighing/smartweighing-ui/src/shell/products/mock-data.ts`: Removed `.catch(() => loadBrowserSync())` fallback on desktop failure (clearing `loadPromise` and propagating errors), added authenticated `GET /api/products` SQLite loading via `fetchDesktopApiJson` for browser HTTP sessions instead of mock/`localStorage`, and ensured product mutations require WebView2 desktop SQLite.
  - `SmartWeighing/smartweighing-ui/src/shell/pages/products.tsx`, `purchases.tsx`, `inventory.tsx`, `sales-returns.tsx`, `DashboardPage.tsx`, `pos-billing.tsx`, `components/BillingPanel.tsx`, `features/purchases/PurchasesPage.tsx`: Added explicit product-catalogue error banners with `Retry`, and added permission-aware UI disabling/read-only advisories for `pricing.write`, `purchases.write`, `inventory.adjust`, `pos.sell`, `pos.discount_override`, `pos.held_reprice`, `pos.return_approve`, and shift permissions.
  - `SmartWeighing/smartweighing-ui/src/features/auth/services/authService.test.ts` *(new)* & `shell/products/mock-data.test.ts`: Added 5 auth/gate/Bearer/permission tests and updated product-loader tests to verify desktop error propagation + Bearer-authenticated HTTP `/api/products` without `localStorage` fallback; rebuilt `SmartWeighing.Desktop/wwwroot`.
- **Verification Results (post-final-code-edit):**
  - `npm test` (`vitest run`): **12 test files passed, 71 tests passed, 0 failed** (including 5 new tests in `authService.test.ts` and updated `mock-data.test.ts`).
  - `npm run lint` (`oxlint`): **0 errors** (`13` warnings).
  - `npm run build:desktop`: **PASSED** (`935 ms`, synced `dist` -> `SmartWeighing.Desktop/wwwroot`).
  - `dotnet build IFC-\SmartWeighing\SmartWeighing.Desktop\SmartWeighing.Desktop.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `dotnet build IFC-\SmartWeighing\SmartWeighing.Desktop.Tests\SmartWeighing.Desktop.Tests.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `62 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely due to sandbox socket restriction: `The handle is invalid`).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **63 passed, 0 failed**.
- **Remaining Work & Interactive Verification Note:**
  - All checks above are automated unit, SSR, API, and C# SQLite host tests; interactive live testing in the launched `SmartWeighing.Desktop.exe` WPF window and standalone `http://localhost:5173` browser has not yet been performed for Section 31.3.
  - User-management & audit-log viewer UI inside `Settings` (creating/activating/role-editing staff via the existing `/api/auth/users` and `/api/auth/audit-events` endpoints) remains as a subsequent admin UI slice (`Section 31.4`).




---

## 34. Section 31.3 Fix — Desktop Authentication Integration & Optional PIN Login (2026-12-10)

- **Root Causes Diagnosed:**
  1. **`"Desktop host required"` + `"Error: auth.status"`:**
     - `SmartWeighing/smartweighing-ui/src/features/auth/services/authService.ts` (`formatAuthError`) stripped everything before the first `:` whenever `colonIdx > 0 && colonIdx < 40`, turning `"Unhandled message type: auth.status"` (when an older desktop binary handled newly synced `wwwroot` assets, or on any message containing `:`) into literally `"auth.status"`.
     - `SmartWeighing/smartweighing-ui/src/features/auth/AuthContext.tsx` caught any `service.getStatus()` error and forced `transport = 'desktop-unavailable'`, causing `AuthScreens.tsx` inside WPF WebView2 to display `"Desktop host required"` even when `window.chrome.webview` was present.
     - `SmartWeighing/SmartWeighing.Desktop/MainWindow.xaml.cs` initialized `BridgeRouter` (SQLite startup, migrations, and store wiring) lazily on the first bridge message rather than before `WebView.CoreWebView2.Navigate(...)`.
  2. **Unconfigured Quick PIN Tab Shown on Login:**
     - `AuthScreens.tsx` unconditionally rendered the `Password` / `Quick PIN` mode selector even when no active user had a configured PIN (`users.pin_hash IS NULL`). On live `%LOCALAPPDATA%\SmartWeighing\weighpos.db` inspection (read-only), the active owner account (`growthenzymetech`) has `has_pin = 0`, 29 products, and migrations `001`–`008` applied.
- **Files Changed:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/AuthStore.cs`: Added `HasPin` (`bool`) to `UserRecord` and `AuthenticatedActor`, updated `ReadUserById` to project `(pin_hash IS NOT NULL AND pin_hash <> '') AS has_pin` without ever exposing `pin_hash`, and added `HasAnyPinConfigured()`.
  - `SmartWeighing/SmartWeighing.Desktop/Data/AuthSessionManager.cs` & `AuthBridgeMapper.cs`: Propagated `HasPin` / `hasPin` into `AuthenticatedActor`, `ToSafeActorDto`, and `ToSafeUserDto`.
  - `SmartWeighing/SmartWeighing.Desktop/Data/DesktopBridgeRouter.cs` & `LocalPurchaseApiServer.cs`: Kept `auth.status` and `GET /api/auth/status` safely callable before login and added `hasPin` and `pinLoginAvailable` booleans without exposing PINs or PIN hashes.
  - `SmartWeighing/SmartWeighing.Desktop/MainWindow.xaml.cs`: Updated `InitializeWebViewAsync()` to initialize `BridgeRouter` alongside `EnsureCoreWebView2Async()` before `Navigate(...)`.
  - `SmartWeighing/smartweighing-ui/src/features/auth/types/index.ts`, `services/authService.ts`, `AuthContext.tsx`, `AuthScreens.tsx`:
    - Restricted `formatAuthError()` colon prefix stripping to uppercase domain error codes (`/^[A-Z][A-Z0-9_]{2,39}$/`).
    - Preserved `transport: 'desktop-webview'` when WebView2 `auth.status` fails, surfacing a dedicated `"Desktop authentication error"` (or `"Desktop API authentication error"` in HTTP mode) screen with `Retry sign-in check` instead of falsely displaying `"Desktop host required"`.
    - Defaulted login mode to `'password'` and hid the `Quick PIN` selector whenever `pinLoginAvailable` is false; no default PIN is generated or assigned.
  - `SmartWeighing/SmartWeighing.Desktop.Tests/SecuritySessionAndAuthTests.cs`, `Program.cs`, and `SmartWeighing/smartweighing-ui/src/features/auth/services/authService.test.ts`: Added `AuthStatus_AndOptionalPin_TracksBootstrapLoginAndPinAvailabilitySafely` plus Vitest coverage for `pinLoginAvailable` (`false`/`true`), `"Desktop authentication error"` rendering, and preserving `'desktop-webview'` + untruncated `apiError` on failed `auth.status`.
- **Verification Results (post-final-code-edit):**
  - `npm test` (`vitest run`): **12 test files passed, 72 tests passed, 0 failed**.
  - `npm run lint` (`oxlint`): **0 errors** (`13` warnings).
  - `npm run build:desktop`: **PASSED** (`707 ms`, synced `dist` -> `SmartWeighing.Desktop/wwwroot`).
  - `dotnet build SmartWeighing/SmartWeighing.Desktop/SmartWeighing.Desktop.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `dotnet build SmartWeighing/SmartWeighing.Desktop.Tests/SmartWeighing.Desktop.Tests.csproj -c Release --no-restore`: **PASSED** (`0 Error(s)`, `1 Warning(s)` pre-existing `NU1903`).
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `63 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely on sandbox socket/port-binding restriction: `The handle is invalid`).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **64 passed, 0 failed**.
- **Remaining Limitations & Live Verification Status:**
  - **Live Desktop Launch Pending User Close of Existing Debug Process:** During verification, an older Debug `SmartWeighing.Desktop.exe` (`PID 39104`, launched via `dotnet.exe` `PID 32144`) was already running and holding `127.0.0.1:5174` and `bin\Debug\net10.0-windows`, so a second desktop instance was not launched over it and live UI inspection of the rebuilt Release app (`SmartWeighing.Desktop\bin\Release\net10.0-windows\SmartWeighing.Desktop.exe`) remains pending closing that Debug window first.
  - **Optional PIN Management UI:** Configuring or changing an operator PIN is deferred to a future account-settings slice; until configured for at least one active account, Password login remains the default and only shown sign-in method.

---

## 35. Section 32.1 — Shared Core and Database Foundation (Slice 1) (2026-12-11)

- **Scope:** Implemented Slice 1 of the multi-computer shared architecture plan by extracting shared SQLite persistence, stores, session/permission policy, and domain bridge dispatchers into a pure `net10.0` class library (`SmartWeighing.Core`), hardening SQLite transaction/concurrency safety, and adding online backup support—with zero standalone server, LAN networking, remote auth, new schema migrations, or frontend changes.
- **Files Created:**
  - `SmartWeighing/SmartWeighing.Core/SmartWeighing.Core.csproj` (`net10.0`, `Microsoft.Data.Sqlite` `10.0.0`, zero WPF/WebView2 dependencies)
  - `SmartWeighing/SmartWeighing.Core/AssemblyInfo.cs` (`InternalsVisibleTo` for `SmartWeighing.Desktop` and `SmartWeighing.Desktop.Tests`)
  - `SmartWeighing/SmartWeighing.Core/Data/DatabaseOptions.cs` (defaults to `%LOCALAPPDATA%\SmartWeighing\weighpos.db`, configurable busy timeout/WAL, rejects UNC `\\...` / `//...` and mapped network-drive paths with `NETWORK_SHARE_NOT_SUPPORTED`)
  - `SmartWeighing/SmartWeighing.Core/Data/DatabaseInitializer.cs` (`DatabaseInitializer.Initialize(...)` and `IDisposable` `InitializedDatabaseContext` running `001`–`008` in dependency order without silent empty-DB fallback)
  - `SmartWeighing/SmartWeighing.Desktop.Tests/CoreFoundationTests.cs` (5 focused tests for `DatabaseOptions`, `DatabaseInitializer` idempotency + data/Owner/sequence preservation, immediate transaction rollback, `ProductStore` concurrency, and WAL `BackupTo` + restore verification)
- **Files Moved (`SmartWeighing.Desktop/Data` -> `SmartWeighing.Core/Data`):**
  - `SqliteDatabase.cs`, `ProductStore.cs`, `PurchaseStore.cs`, `SaleStore.cs`, `AuthStore.cs`, `AuthSessionManager.cs`, `AuthBridgeMapper.cs`, `PurchaseBridgeMapper.cs`, `InventoryBridgeDispatcher.cs`, `PosBridgeDispatcher.cs`
- **Files Modified:**
  - `SmartWeighing/SmartWeighing.Core/Data/SqliteDatabase.cs`: Added `DatabaseOptions` constructor, changed `Write<T>` to `BEGIN IMMEDIATE` (`BeginTransaction(deferred: false)`), and added `BackupTo(string destinationPath)` via `SqliteConnection.BackupDatabase`.
  - `SmartWeighing/SmartWeighing.Core/Data/ProductStore.cs`: Routed `List`, `Get`, `CheckConflicts`, `PeekNextCodes`, `Save`, and `Delete` through `_db.Read` / `_db.Write` so all reads and write pre-checks execute inside the shared database gate/transaction.
  - `SmartWeighing/SmartWeighing.Desktop/SmartWeighing.Desktop.csproj`, `MainWindow.xaml.cs`: Referenced `SmartWeighing.Core` and initialized stores via `DatabaseInitializer.Initialize()`, keeping `DesktopBridgeRouter.cs` and `LocalPurchaseApiServer.cs` in `SmartWeighing.Desktop`.
  - `SmartWeighing/SmartWeighing.Desktop.Tests/SmartWeighing.Desktop.Tests.csproj` & `Program.cs`: Referenced `SmartWeighing.Core` and registered `CoreFoundationTests`.
- **Compatibility & Live Data Preservation:**
  - Preserved existing `SmartWeighing.Desktop.Data` namespaces across moved files, preserved `%LOCALAPPDATA%\SmartWeighing\weighpos.db` as default desktop path, and left the user's live database untouched (never opened, migrated, reset, or used in tests).
- **Verification Results (post-final-code-edit):**
  - `dotnet restore SmartWeighing.Desktop.Tests.csproj` (`BypassSandbox: true`): **Succeeded**.
  - `dotnet build SmartWeighing.Core.csproj -c Release --no-restore`: **0 Error(s)**.
  - `dotnet build SmartWeighing.Desktop.csproj -c Release --no-restore`: **0 Error(s)**.
  - `dotnet build SmartWeighing.Desktop.Tests.csproj -c Release --no-restore`: **0 Error(s)**.
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `68 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely on sandbox socket/port-binding restriction).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **69 passed, 0 failed** (all 64 existing regression tests + 5 new `CoreFoundationTests`).
- **Remaining Limitations:**
  - Standalone server (`SmartWeighing.Server`), LAN HTTPS transport, multi-terminal `009` schema (`terminals`, optimistic `version`, per-terminal shifts), and WPF `HttpClient` proxy are intentionally deferred to Slices 2–4.
  - **Live Compatibility Verification (2026-12-11):**
    - Read-only inspection of `%LOCALAPPDATA%\SmartWeighing\weighpos.db` confirmed all existing data and migration history remained completely intact (`001_products_baseline` through `008_users_roles_audit`, active Owner `growthenzymetech` with `has_pin = 0`, 29 products, 6 suppliers, 2 purchases, 5 sales, `sale_seq = 5`, `purchase_seq = 2`).
    - Inspected `DatabaseOptions.cs`, `DatabaseInitializer.cs`, and `MainWindow.xaml.cs` and verified the default DB path remains `%LOCALAPPDATA%\SmartWeighing\weighpos.db`, initialization runs `001`–`008` idempotently, and failures do not silently create an empty replacement database.
    - **Not verified interactively in live WPF window:** Launching the newly built Release `SmartWeighing\SmartWeighing.Desktop\bin\Release\net10.0-windows\SmartWeighing.Desktop.exe` and signing in interactively to inspect Products, Purchases, Inventory, POS, and Orders could not be completed without force-stopping the user's running Debug `SmartWeighing.Desktop.exe` (`PID 34216`, launched via `dotnet.exe` `PID 18024`, holding `127.0.0.1:5174`) or entering the Owner password. Interactive verification remains pending closing that Debug instance and launching the Release executable.

---

## 36. Section 32.2 — Standalone SmartWeighing Server (Slice 2) (2026-12-11)

- **Scope:** Implemented the standalone `net10.0` ASP.NET Core server host (`SmartWeighing.Server`) as an independently runnable executable reusing `SmartWeighing.Core` with zero duplicated business logic, zero database migrations, and zero changes to `SmartWeighing.Desktop` or `%LOCALAPPDATA%\SmartWeighing\weighpos.db`.
- **Files Created (`SmartWeighing/SmartWeighing.Server/` & Tests):**
  - `SmartWeighing.Server.csproj`, `appsettings.json`, `Program.cs` (Kestrel loopback HTTP or LAN HTTPS via PFX + env var password, `DatabaseInitializer` lifecycle).
  - `ServerOptions.cs` (defaults HTTPS port `5443`, rejects non-loopback plain HTTP `HTTPS_REQUIRED`, requires PFX `CertificatePath` when HTTPS enabled, resolves password from `SMARTWEIGHING_TLS_PFX_PASSWORD` / config without committed secrets).
  - `DatabasePreflight.cs` (when `AllowCreateDatabase == false`, verifies existing DB file + required tables + `001`–`008` migrations read-only and fails fast instead of creating a blank replacement DB).
  - `Security/HostAndOriginMiddleware.cs` & `Security/ServerRequestHelpers.cs` (enforces `Host` allowlist, validates `Origin` when supplied without blocking native WPF `HttpClient` requests that omit `Origin`, enforces `application/json` on mutations, 2 MB body cap, Bearer token validation, and domain error status mapping).
  - `Endpoints/AuthEndpoints.cs`, `ProductEndpoints.cs`, `PurchaseEndpoints.cs`, `InventoryEndpoints.cs`, `PosEndpoints.cs` (reports `mode: "standalone-server"` on `/api/health`; preserves `bootstrap-owner` single-run guard and `reset-owner-password` recovery-key rotation; adds `POST/PUT/DELETE /api/products`, `next-codes`, and `check-conflicts` with RBAC).
  - `SmartWeighing.Desktop.Tests/ServerHostTests.cs` (5 isolated temp-DB tests covering fail-fast preflight, non-loopback HTTPS enforcement, `/api/health` + Owner/sequence preservation, Host/Origin/native-request/recovery-key security, Product CRUD + concurrent FEFO checkout, and Kestrel PFX HTTPS binding).
- **Files Modified:**
  - `SmartWeighing/SmartWeighing.Core/AssemblyInfo.cs` (`InternalsVisibleTo("SmartWeighing.Server")`).
  - `SmartWeighing/SmartWeighing.Desktop.Tests/SmartWeighing.Desktop.Tests.csproj` & `Program.cs` (referenced `SmartWeighing.Server` and registered `ServerHostTests`).
- **Verification Results (post-final-code-edit):**
  - `dotnet restore SmartWeighing.Desktop.Tests.csproj` (`BypassSandbox: true`): **Succeeded**.
  - `dotnet build` (`-c Release --no-restore`) for `SmartWeighing.Core`, `SmartWeighing.Server`, `SmartWeighing.Desktop`, and `SmartWeighing.Desktop.Tests`: **0 Error(s)**.
  - `SmartWeighing.Desktop.Tests.exe` (sandboxed): `73 passed, 1 failed` (`HttpListener_RoundTripsAndHandlesPortConflictGracefully` failed solely on sandbox `HttpListener` restriction; all 5 `ServerHostTests` including Kestrel HTTPS passed).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **74 passed, 0 failed**.
- **Remaining Limitations & Explicit Exclusions:**
  - **Independent terminal shifts & verified terminal identities are NOT available yet:** `shifts` still enforces global `ux_shifts_single_open` and `AuthSessionManager` defaults `terminalId = "POS-01"` until migration `009` and terminal enrollment are implemented.
  - **WPF remote proxy & DB promotion:** `SmartWeighing.Desktop` remains in local SQLite mode; WPF `HttpClient` remote proxy, `009` schema, Windows Service packaging, and production DB promotion belong to subsequent slices.
  - **Live DB untouched:** `%LOCALAPPDATA%\SmartWeighing\weighpos.db` was not modified, migrated, or replaced.

---

## 37. Section 32.3 — Multi-terminal Database Foundation and Terminal Enrollment (Slice 3) (2026-12-11)

- **Scope:** Implemented SQLite migration `009_multi_terminal_enrollment`, cryptographic terminal enrollment/rotation/revocation, local Owner-authenticated CLI enrollment (`enroll-terminal`), IP-based rate limiting (`TerminalAuthRateLimiter`), session-to-terminal binding, per-terminal open shifts (`ux_shifts_open_per_terminal`), shared sequential `WP-xxxx` invoicing, optimistic `version` concurrency on products and purchases, and idempotency keys on `SaveDraft`/`SaveSupplier`, without modifying WPF remote proxy behavior (Slice 4) or touching `%LOCALAPPDATA%\SmartWeighing\weighpos.db`.
- **Files Created:**
  - `SmartWeighing/SmartWeighing.Core/Data/TerminalStore.cs` (`MigrationVersion009`, `LegacyTerminalId = "term-legacy-pos01"`, `LegacyTerminalCode = "POS-01"`, atomic `EnsureMigration009(beforeCommitHook)`, 256-bit `GenerateSecret()`, SHA-256 `HashSecret()`, `CryptographicOperations.FixedTimeEquals` verification, 5-attempt terminal lockout, `EnrollTerminal`, `RotateTerminalSecret`, `SetTerminalActive`, `ListTerminals`, `GetTerminalByIdOrCode`).
  - `SmartWeighing/SmartWeighing.Server/Security/TerminalAuthRateLimiter.cs` (thread-safe, bounded-memory sliding-window rate limiter with expiring buckets keyed strictly by `HttpContext.Connection.RemoteIpAddress`, ignoring spoofable `X-Forwarded-For` headers unless a trusted proxy is explicitly configured).
  - `SmartWeighing/SmartWeighing.Server/Cli/TerminalEnrollmentCli.cs` (`enroll-terminal` CLI command authenticating via `AuthStore.AuthenticateWithPassword` with PBKDF2/lockout/audit, rejecting `--password` CLI flags, requiring the `owner` role, upgrading `'term-legacy-pos01'` on `POS-01` enrollment, and printing generated secrets once).
  - `SmartWeighing/SmartWeighing.Server/Endpoints/TerminalEndpoints.cs` (`GET /api/terminals`, `POST /api/terminals/enroll`, `POST /api/terminals/{id}/rotate-secret`, `POST /api/terminals/{id}/active` with immediate session invalidation and zero secret/hash exposure).
  - `SmartWeighing/SmartWeighing.Desktop.Tests/MultiTerminalFoundationTests.cs` (4 end-to-end integration & unit tests covering `009` migration with `PRAGMA foreign_keys = ON`, rollback, idempotency, triggers, CLI enrollment/lockout, rate limiter, terminal session binding, revocation/rotation invalidation, simultaneous terminal shifts, shared invoice sequence, optimistic `version` concurrency, and idempotency conflicts).
- **Files Modified:**
  - `SmartWeighing/SmartWeighing.Core/Data/DatabaseInitializer.cs`, `AuthStore.cs`, `AuthSessionManager.cs`, `AuthBridgeMapper.cs` (bound permanent `terminals.id` onto `AuthenticatedActor.TerminalId`, `StoredSession.TerminalId`, and `audit_events.terminal_id`; added `InvalidateTerminalSessions` and terminal bridge operations).
  - `SmartWeighing/SmartWeighing.Core/Data/ProductStore.cs`, `PurchaseStore.cs`, `PurchaseBridgeMapper.cs`, `SaleStore.cs`, `PosBridgeDispatcher.cs` (added optimistic `version` checks, `IdempotencyKey` replay/conflict handling, terminal-scoped `OpenShift`/`GetActiveShift`/`ListShifts`, `EnsureShiftTerminalAccess` with pre-009 compatibility, and guarded `SaleStore.EnsureSchema` so `ux_shifts_single_open` is not recreated after migration `009`).
  - `SmartWeighing/SmartWeighing.Server/ServerOptions.cs`, `appsettings.json`, `Program.cs`, `Security/ServerRequestHelpers.cs`, `Endpoints/AuthEndpoints.cs`, `ProductEndpoints.cs`, `PurchaseEndpoints.cs`, `InventoryEndpoints.cs`, `PosEndpoints.cs` (wired `TerminalEnrollmentCli`, `TerminalAuthRateLimiter`, `VerifyTerminalIfRequired`, `expectedVersion` handling, and terminal-scoped shifts).
  - `SmartWeighing/SmartWeighing.Desktop.Tests/CoreFoundationTests.cs`, `Program.cs` (updated migration count expectation to `9` and registered `MultiTerminalFoundationTests`).
- **Migration 009 & Schema Notes:**
  - `shifts.terminal_id TEXT REFERENCES terminals(id)` is nullable at the SQLite DDL level (because SQLite with `PRAGMA foreign_keys = ON` forbids `ALTER TABLE ... ADD COLUMN ... NOT NULL REFERENCES ... DEFAULT ...`), and non-null/non-empty enforcement is provided atomically by `BEFORE INSERT` and `BEFORE UPDATE` SQLite triggers (`trg_shifts_require_terminal_id_insert`, `trg_shifts_require_terminal_id_update`) after backfilling historical shifts to `'term-legacy-pos01'`.
- **Verification Results (post-final-code-edit):**
  - `dotnet build IFC-\SmartWeighing\SmartWeighing.Desktop.Tests\SmartWeighing.Desktop.Tests.csproj -c Release --no-restore` (`BypassSandbox: true`, builds `Core`, `Server`, `Desktop`, `Desktop.Tests`): **0 Error(s)**.
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **78 passed, 0 failed** (all 74 existing regression tests + 4 `MultiTerminalFoundationTests`).
- **Remaining Work & Explicit Exclusions:**
  - **Slice 4 (WPF Remote Client Proxy):** `SmartWeighing.Desktop` remains in local SQLite mode; WPF `HttpClient` proxy routing and terminal credential storage on client terminals are deferred to Slice 4.
  - **Live DB untouched:** `%LOCALAPPDATA%\SmartWeighing\weighpos.db` was not modified, migrated, or replaced.

---

## 38. Section 32.3.1 — Slice 3 Security Hardening Patch (2026-12-11)

- **Scope:** Focused security-hardening patch addressing the confirmed findings from the Slice 3 read-only security review, with zero schema changes, zero live database access, and zero WPF client changes.
- **Changes Implemented:**
  1. **`ServerOptions.Validate()` (`SmartWeighing/SmartWeighing.Server/ServerOptions.cs`):**
     - Rejects every non-loopback configuration unless both `RequireTerminalEnrollment = true` (`TERMINAL_ENROLLMENT_REQUIRED`) and `RequireVersionOnUpdates = true` (`VERSION_CONCURRENCY_REQUIRED`), after `UseHttps` and PFX certificate validation, while preserving valid loopback development/test configurations.
  2. **`AuthEndpoints` (`SmartWeighing/SmartWeighing.Server/Endpoints/AuthEndpoints.cs`):**
     - `GET /api/auth/status` now runs `ServerRequestHelpers.VerifyTerminalIfRequired` and binds `ValidateToken(rawToken, verifiedTerminal?.Id)` whenever an `Authorization: Bearer` token is supplied and `RequireTerminalEnrollment` is enabled, rejecting missing/invalid terminal credentials and preventing cross-terminal tokens from authenticating or returning user/permission details.
     - `POST /api/auth/reset-owner-password` now enforces `ServerRequestHelpers.VerifyTerminalIfRequired` when terminal enrollment is required while preserving recovery-key verification and full session invalidation.
  3. **Optimistic Concurrency on `DELETE /api/products/{id}` & `POST /api/purchases/drafts/{id}/cancel`:**
     - Updated `ProductStore.Delete(...)` (`SmartWeighing/SmartWeighing.Core/Data/ProductStore.cs`) and `DELETE /api/products/{id}` (`SmartWeighing/SmartWeighing.Server/Endpoints/ProductEndpoints.cs`) to support `expectedVersion` (via query string or JSON body) atomically inside the write transaction, returning `400 INVALID_VERSION` when missing in versioned mode and `409 CONFLICT_VERSION` when stale.
     - Updated `PurchaseStore.CancelDraft(...)` (`SmartWeighing/SmartWeighing.Core/Data/PurchaseStore.cs`) and `POST /api/purchases/drafts/{id}/cancel` (`SmartWeighing/SmartWeighing.Server/Endpoints/PurchaseEndpoints.cs`) to enforce `expectedVersion` atomically and increment `version`.
  4. **Nullable Warning (`CS8604`) Fix (`SmartWeighing/SmartWeighing.Core/Data/SaleStore.cs`):**
     - Updated `ShiftRecord.TerminalId` to `string? TerminalId = TerminalStore.LegacyTerminalId` (after verifying all consumers including `EnsureShiftTerminalAccess` and `PosBridgeDispatcher.ToShiftDto`), preserving pre-009 compatibility and eliminating `CS8604`.
  5. **Regression Tests (`SmartWeighing/SmartWeighing.Desktop.Tests/MultiTerminalFoundationTests.cs`, `Program.cs`):**
     - Added `SecurityHardening_EnforcesNonLoopbackFlags_AuthEndpointsTerminalBinding_AndDeleteCancelVersioning` covering non-loopback flag validation, `/api/auth/status` terminal binding, `/api/auth/reset-owner-password` terminal enforcement + session invalidation, and `expectedVersion` checks on `DELETE /api/products/{id}` and `POST /api/purchases/drafts/{id}/cancel`.
- **Verification Results (post-final-code-edit):**
  - `dotnet build IFC-\SmartWeighing\SmartWeighing.Desktop.Tests\SmartWeighing.Desktop.Tests.csproj -c Release --no-restore` (`BypassSandbox: true`, building `Core`, `Server`, `Desktop`, `Desktop.Tests`): **0 Error(s)**, **0 C# compiler warnings** (`CS8604` resolved; 4 offline NuGet `NU1900` warnings only).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, host): **79 passed, 0 failed, 0 skipped**.
- **Live DB untouched:** `%LOCALAPPDATA%\SmartWeighing\weighpos.db` was not modified, migrated, or accessed.

---

## 39. Section 32.4.1 — WPF Remote Client Foundation (Slice 4.1) (2026-12-11)

- **Scope:** Implemented the local-safe foundation for WPF remote client integration without modifying `MainWindow` startup, `smartweighing-ui`, `RemoteApiClient`, or `%LOCALAPPDATA%\SmartWeighing\weighpos.db`.
- **Files Created:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/IBridgeRouter.cs` (`Task<object> DispatchAsync(string type, JsonElement payload, CancellationToken cancellationToken = default)`).
  - `SmartWeighing/SmartWeighing.Desktop/Security/DpapiTerminalSecretStore.cs` (Windows DPAPI `CurrentUser` encryption/decryption via `crypt32.dll` `CryptProtectData`/`CryptUnprotectData` with zero extra NuGet dependencies, atomic temp-file writes, zero plaintext/log exposure, and explicit `TERMINAL_SECRET_MISSING`, `TERMINAL_SECRET_CORRUPT`, `TERMINAL_SECRET_MISMATCH`, and `TERMINAL_SECRET_UNAVAILABLE` handling).
  - `SmartWeighing/SmartWeighing.Desktop/ClientConfig/RemoteClientConfig.cs` (`terminal-client.json` loader/saver with `ServerUrl`, `TerminalId`, `CertificatePinSha256`, `AllowSystemCaTrust`; rejects non-loopback `http://`, rejects plaintext `secret` properties in JSON, requires pin or explicit system CA trust for non-loopback `https://`, and fails fast with `REMOTE_CONFIG_MISSING` rather than falling back to local SQLite).
  - `SmartWeighing/SmartWeighing.Desktop.Tests/RemoteClientFoundationTests.cs` (4 unit tests covering Windows DPAPI round-trip + zero plaintext persistence, missing/corrupt/mismatched DPAPI payloads, `RemoteClientConfig` URL/pin/secret validation, and `IBridgeRouter.DispatchAsync` parity).
- **Files Modified:**
  - `SmartWeighing/SmartWeighing.Desktop/Data/DesktopBridgeRouter.cs` (implements `IBridgeRouter` via `DispatchAsync` delegating to existing `Dispatch`, preserving all local POS/bridge behavior).
  - `SmartWeighing/SmartWeighing.Desktop.Tests/Program.cs` (registered `RemoteClientFoundationTests`).
- **Verification Results (post-final-code-edit):**
  - `dotnet build IFC-\SmartWeighing\SmartWeighing.Desktop.Tests\SmartWeighing.Desktop.Tests.csproj -c Release --no-restore` (`BypassSandbox: true`, building `Core`, `Server`, `Desktop`, `Desktop.Tests`): **0 Error(s)**, **0 C# compiler warnings** (4 offline NuGet `NU1900` warnings only).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, Windows host): **83 passed, 0 failed, 0 skipped** — including all Windows-only DPAPI tests (`DpapiTerminalSecretStore_RoundTripsOnWindows_AndNeverWritesPlaintextToDisk` and `DpapiTerminalSecretStore_HandlesMissingCorruptMismatchedAndEmptyCredentialsSafely`).
- **Remaining Work:**
  - **Slice 4.2+ (`RemoteApiClient`, `RemoteBridgeRouter`, `MainWindow` mode switch, UI `expectedVersion` wiring):** Intentionally deferred to subsequent slices.
  - **Live DB untouched:** `%LOCALAPPDATA%\SmartWeighing\weighpos.db` was not modified, migrated, or accessed.

---

## 40. Section 32.4.2 — Remote API Client and Remote Bridge Router (Slice 4.2) (2026-12-11)

- **Scope:** Implemented `RemoteApiClient` and `RemoteBridgeRouter` (`IBridgeRouter`) mapping all WebView2 bridge domains to `SmartWeighing.Server` over HTTPS without modifying `MainWindow`, `smartweighing-ui`, local POS behavior, or `%LOCALAPPDATA%\SmartWeighing\weighpos.db`.
- **Files Created:**
  - `SmartWeighing/SmartWeighing.Desktop/Remote/RemoteApiClient.cs` (typed `HttpClient` using `RemoteClientConfig` and `DpapiTerminalSecretStore`; sends `X-Terminal-Id` using configured display code e.g. `POS-01` and `X-Terminal-Secret`; keeps Bearer session tokens in memory only; clears token on `401` and non-permission `403` e.g. `TERMINAL_REVOKED`; enforces SHA-256 certificate pinning or system CA trust without ever disabling TLS validation; zero silent retries; maps unreachable/timeout to `SERVER_UNAVAILABLE` / `SERVER_TIMEOUT`; never logs secrets, passwords, PINs, or Bearer tokens).
  - `SmartWeighing/SmartWeighing.Desktop/Remote/RemoteBridgeRouter.cs` (implements `IBridgeRouter` across `auth.*`, `terminal.*`, `product.*`, `supplier.*`, `purchase.*`, `inventory.*`, and `pos.*`; strips `accessToken` from `auth.login`/`auth.verifyPin`/`auth.bootstrapOwner` DTOs returned to WebView; unwraps `supplier` / `draft` envelopes to match `PurchaseEndpoints`; normalizes `404` resource-not-found on `purchase.get`, `pos.getSale`, `pos.getHeldBill`, and `pos.getShift` to `{ receipt: null }`, `{ context: null }`, `{ heldBill: null }`, and `{ shift: null }` to preserve `DesktopBridgeRouter` response shapes).
  - `SmartWeighing/SmartWeighing.Desktop.Tests/RemoteApiAndBridgeTests.cs` (2 integration suites over loopback HTTP & pinned HTTPS covering TLS pin rejection, `POS-01` display-code headers, RBAC `403` vs terminal-revocation `403` token clearing, invalid terminal credentials without secret leakage, `SERVER_UNAVAILABLE`, `SERVER_TIMEOUT`, all 7 bridge domains, `expectedVersion` conflicts, and idempotency).
- **Files Modified:**
  - `SmartWeighing/SmartWeighing.Desktop.Tests/Program.cs` (registered `RemoteApiAndBridgeTests`).
- **Unsupported / Local-Only Bridge Messages:**
  - `weight` and `add-to-cart` remain local hardware/UI messages handled inside `MainWindow` rather than server RPCs. All 48 server-backed bridge commands across `auth.*`, `terminal.*`, `product.*`, `purchase.*`, `supplier.*`, `inventory.*`, and `pos.*` are mapped and tested.
- **Verification Results (post-final-code-edit):**
  - `dotnet build IFC-\SmartWeighing\SmartWeighing.Desktop.Tests\SmartWeighing.Desktop.Tests.csproj -c Release --no-restore` (`BypassSandbox: true`, building `Core`, `Server`, `Desktop`, `Desktop.Tests`): **0 Error(s)**, **0 C# compiler warnings** (4 offline NuGet `NU1900` warnings only).
  - `SmartWeighing.Desktop.Tests.exe` (`BypassSandbox: true`, Windows host): **85 passed, 0 failed, 0 skipped**.
- **Remaining Work:**
  - **Slice 4.3+ (`MainWindow` mode switch, UI `expectedVersion` forwarding, and live multi-terminal rollout):** Deferred pending Slice 4.2 review.
  - **Live DB untouched:** `%LOCALAPPDATA%\SmartWeighing\weighpos.db` was not modified, migrated, or accessed.

---

## 41. Section 32.4.3 — Remote Client Security Corrections (Slice 4.2.1) (2026-12-11)

- **Scope:** Applied only the four corrective items from the Slice 4.2 read-only audit. No `MainWindow` startup, `smartweighing-ui`, server business logic, or database migrations were changed.
- **Corrections and regression coverage:**
  - The TLS callback continues to compare the leaf SHA-256 pin, reject hostname mismatches and invalid UTC validity windows, and allow chain errors only when a configured pin matches; system-CA mode still requires `SslPolicyErrors.None`. Existing callback certificate ownership behavior disposes only a newly created wrapper.
  - Bearer tokens are captured under the token lock for each request and invalidated conditionally against that exact token; permission-denied `403` responses continue preserving the session.
  - `auth.status` now clears a token only after a successful `authenticated: false` response, comparing against the token actually sent; server and network failures leave it intact.
  - Added seven regression tests for pinned hostname mismatch, expired and not-yet-valid certificates, untrusted self-signed certificates in system-CA mode, stale `401` responses, unauthenticated status, and temporary status failures.
- **Files Modified:**
  - `SmartWeighing/SmartWeighing.Desktop/Remote/RemoteApiClient.cs` (request-bound auth-status handling; retained existing pin validation and conditional invalidation).
  - `SmartWeighing/SmartWeighing.Desktop/Remote/RemoteBridgeRouter.cs` (routes `auth.status` through request-bound token handling).
  - `SmartWeighing/SmartWeighing.Desktop.Tests/RemoteApiAndBridgeTests.cs` (added the seven security regression tests using fixed certificate validity windows and synchronization gates).
  - `SmartWeighing/SmartWeighing.Desktop.Tests/Program.cs` (registers all seven tests).
  - `PROJECT_PROGRESS.md` (records Slice 4.2.1 corrections and verification).
- **Verification Results (post-final-code-edit):**
  - `dotnet build SmartWeighing\SmartWeighing.Desktop.Tests\SmartWeighing.Desktop.Tests.csproj -c Release --no-restore` built Core, Server, Desktop, and Desktop.Tests: **0 errors**. Four offline NuGet `NU1900` vulnerability-feed warnings were reported.
  - Complete Windows-host `SmartWeighing.Desktop.Tests.exe` suite: **92 passed, 0 failed**.
- **Database and deferred work:** Only isolated test databases were used; the real database was not changed. Slice 4.3 was not started.

---

## 42. Section 32.4.4 — WPF Remote/Local Mode Switching (Slice 4.3) (2026-12-11)

- **Configuration contract:**
  - `SMARTWEIGHING_MODE` unset or set to `local` selects the existing local SQLite mode.
  - Set `SMARTWEIGHING_MODE=remote` explicitly to select remote mode; any other value fails startup. A remote config file by itself never selects remote mode.
  - Remote mode reads `%LOCALAPPDATA%\SmartWeighing\terminal-client.json` (`serverUrl`, `terminalId`, and either `certificatePinSha256` or explicit system-CA trust) and the DPAPI-protected `%LOCALAPPDATA%\SmartWeighing\terminal-secret.dat`. Terminal secrets are not read from ordinary JSON.
- **Changes:**
  - Added `DesktopModeRuntime` and mode parsing. Remote configuration/client/router are created only in the remote branch; the selected runtime owns and disposes the `RemoteApiClient`.
  - Replaced automatic WPF `StartupUri` construction with explicit startup handling so invalid mode/configuration shows a startup error and does not fall back.
  - Local mode retains the existing local API and lazy database/router initialization. Remote mode does not construct/start `LocalPurchaseApiServer`, does not initialize `DatabaseInitializer`, and makes an initial `auth.status` request before navigating. Failure shuts remote mode down without local fallback. Remote mode also requires bundled `wwwroot` assets and will not navigate to the browser/Vite development preview.
  - WebView2 business and terminal commands route through the selected `IBridgeRouter`; `weight` and `add-to-cart` remain host-local. Local dispatch remains off the UI thread.
  - Remote errors show clear unavailable/timeout, authorization, and version-conflict guidance; uncertain operation outcomes are not reported as successes and are not automatically retried.
  - Added seven tests for mode selection, local behavior, remote router selection and isolation, invalid configuration, no fallback on server failure, hardware/business routing, and logout/shutdown disposal.
- **Files Created:**
  - `SmartWeighing/SmartWeighing.Desktop/DesktopModeRuntime.cs` (explicit mode configuration, runtime ownership, and shared bridge-message classification).
  - `SmartWeighing/SmartWeighing.Desktop.Tests/DesktopModeTests.cs` (isolated mode, routing, failure, and disposal regression tests).
- **Files Modified:**
  - `SmartWeighing/SmartWeighing.Desktop/App.xaml` and `App.xaml.cs` (explicit startup with configuration-error handling).
  - `SmartWeighing/SmartWeighing.Desktop/MainWindow.xaml.cs` (mode-specific resource setup, startup connectivity/auth check, router dispatch, and remote error presentation).
  - `SmartWeighing/SmartWeighing.Desktop.Tests/Program.cs` (registers the seven `DesktopModeTests`).
  - `PROJECT_PROGRESS.md` (records Slice 4.3 configuration and results).
- **Verification Results (post-final-code-edit):**
  - `dotnet build SmartWeighing\SmartWeighing.Core\SmartWeighing.Core.csproj -c Release --no-restore`: **succeeded, 0 errors, 1 NU1900 warning**.
  - `dotnet build SmartWeighing\SmartWeighing.Server\SmartWeighing.Server.csproj -c Release --no-restore`: **succeeded, 0 errors, 2 NU1900 warnings**.
  - `dotnet build SmartWeighing\SmartWeighing.Desktop\SmartWeighing.Desktop.csproj -c Release --no-restore`: **succeeded, 0 errors, 2 NU1900 warnings**.
  - `dotnet build SmartWeighing\SmartWeighing.Desktop.Tests\SmartWeighing.Desktop.Tests.csproj -c Release --no-restore`: **succeeded, 0 errors, 4 NU1900 warnings**.
  - Complete Windows-host `SmartWeighing.Desktop.Tests.exe` suite: **99 passed, 0 failed**.
- **Limitations and exclusions:** Remote terminal config/DPAPI secret must be provisioned before startup; no provisioning UI, production database promotion, second-PC configuration, LAN cutover, or interactive deployment was performed. The standalone browser-only preview remains a visibly labeled local development session and has no remote transport; it must not be used for remote-required operations. Remote-mode WPF requires the bundled UI and does not expose the loopback local database API. Only temporary isolated test databases were used; server business logic, migrations, and the real database were untouched.

---

## 43. Section 32.4.5 — Remote Shutdown Safety and Browser Preview Boundary (Slice 4.3.2) (2026-12-11)

- **Changes:**
  - Added a WPF window-lifetime cancellation source. Window closing marks the lifetime stopped, cancels in-flight bridge/startup requests, and detaches the WebView2 message callback; async initialization and bridge responses are guarded against posting or navigating after shutdown.
  - Preserved remote startup when the server is available but no user is authenticated. The startup status validation is testable and accepts both login and owner-bootstrap states.
  - Restricted `LocalPurchaseApiServer` startup to Debug builds. Standalone browser loopback HTTP and purchase-draft `localStorage` are permitted only in Vite development mode. Browser POS checkout remains unavailable when the desktop API cannot be reached; production builds have no browser business-data persistence.
  - Updated `SmartWeighing/PROJECT.md` to document the development-only boundary and correct the stale browser product-persistence claim.
- **Regression tests:**
  - Added unauthenticated login/bootstrap startup cases.
  - Added a synchronization-based in-flight dispatch cancellation test asserting late callbacks are rejected without timing-dependent sleeps.
  - Added Release-policy and Vite production-mode tests proving the local API, browser purchase localStorage, and POS loopback fetch are disabled outside their development builds.
- **Files changed for Slice 4.3.2:** `SmartWeighing/SmartWeighing.Desktop/MainWindow.xaml.cs`, `SmartWeighing/SmartWeighing.Desktop/DesktopModeRuntime.cs`, `SmartWeighing/SmartWeighing.Desktop.Tests/DesktopModeTests.cs`, `SmartWeighing/SmartWeighing.Desktop.Tests/Program.cs`, `SmartWeighing/smartweighing-ui/src/shell/desktopApi.ts`, `SmartWeighing/smartweighing-ui/src/features/purchases/services/purchaseService.ts`, `SmartWeighing/smartweighing-ui/src/features/purchases/services/purchaseService.test.ts`, `SmartWeighing/smartweighing-ui/src/shell/services/posCheckoutService.test.ts`, generated desktop bundle `SmartWeighing/SmartWeighing.Desktop/wwwroot/index.html` and `SmartWeighing/SmartWeighing.Desktop/wwwroot/assets/index-DHwBMjLU.js`, `SmartWeighing/PROJECT.md`, and `PROJECT_PROGRESS.md`.
- **Verification Results:**
  - Targeted frontend tests (`purchaseService.test.ts`, `posCheckoutService.test.ts`): **19 passed, 0 failed**.
  - `npm run build` (`tsc -b && vite build`): **passed**. Vite reported the existing large-chunk advisory (546.16 kB minified JS).
  - Core Release build: **succeeded, 0 errors, 1 NU1900 warning**.
  - Server Release build: **succeeded, 0 errors, 2 NU1900 warnings**.
  - Desktop Release build: **succeeded, 0 errors, 2 NU1900 warnings**.
  - Desktop.Tests Release build: **succeeded, 0 errors, 4 NU1900 warnings**.
  - Complete Windows-host suite: **102 passed, 0 failed**.
  - `git diff --check`: **passed**. NuGet vulnerability-data warnings indicate the environment could not reach `https://api.nuget.org/v3/index.json`.
- **Database/deployment:** No live SQLite database access, commit, push, deployment, server business-logic change, or migration change was performed.

## 44. Section 32.4.6 — Remote Terminal Provisioning and Configuration (Slice 4.4) (2026-12-11)

- **Changes:**
  - Added an explicit `--provision-remote-terminal` WPF setup window. It accepts the HTTPS server origin, enrolled terminal display code, certificate pin or Windows system-CA trust selection, and one-time terminal secret through a `PasswordBox`. This command provisions configuration only; it does not select remote mode.
  - Added `RemoteTerminalProvisioner` to validate the trust/configuration and non-empty secret before saving. Non-secret settings are written to `terminal-client.json`; the credential is persisted only through the existing Windows DPAPI `CurrentUser` store at `terminal-secret.dat`.
  - Hardened configuration loading: property names are case-insensitive, unknown fields and nested plaintext secret-named properties are rejected, and server URLs may not contain embedded credentials, paths, query strings, or fragments. Existing HTTPS, pin-format, hostname, certificate-validity, and system-CA validation remain in force.
  - The Owner enrollment CLI refuses to print the one-time terminal secret when standard output is redirected.
  - Added [the remote terminal provisioning runbook](./docs/remote-terminal-provisioning.md) and linked it from [SmartWeighing/PROJECT.md](./SmartWeighing/PROJECT.md). It documents host HTTPS/enrollment preparation, client trust setup, DPAPI scope, explicit remote-mode opt-in, rotation, and outstanding manual LAN verification.
- **Regression tests:** Added tests for valid provisioning and DPAPI round-trip, malformed and secret-bearing JSON, invalid certificate pin, missing secret, DPAPI store write failure, and missing-secret remote startup failing closed without local fallback.
- **Files changed for Slice 4.4:** `SmartWeighing/SmartWeighing.Desktop/ClientConfig/RemoteClientConfig.cs`, new `SmartWeighing/SmartWeighing.Desktop/ClientConfig/RemoteTerminalProvisioner.cs`, `SmartWeighing/SmartWeighing.Desktop/App.xaml.cs`, new `SmartWeighing/SmartWeighing.Desktop/RemoteTerminalProvisioningWindow.xaml`, new `SmartWeighing/SmartWeighing.Desktop/RemoteTerminalProvisioningWindow.xaml.cs`, `SmartWeighing/SmartWeighing.Server/Cli/TerminalEnrollmentCli.cs`, `SmartWeighing/SmartWeighing.Desktop.Tests/RemoteClientFoundationTests.cs`, `SmartWeighing/SmartWeighing.Desktop.Tests/DesktopModeTests.cs`, `SmartWeighing/SmartWeighing.Desktop.Tests/Program.cs`, `SmartWeighing/PROJECT.md`, new `docs/remote-terminal-provisioning.md`, and `PROJECT_PROGRESS.md`.
- **Verification Results:**
  - Core Release build: **succeeded**, 0 errors, 1 `NU1900` warning.
  - Server Release build: **succeeded**, 0 errors, 2 `NU1900` warnings.
  - Desktop Release build: **succeeded**, 0 errors, 2 `NU1900` warnings.
  - Desktop.Tests Release build: **succeeded**, 0 errors, 4 `NU1900` warnings.
  - Complete Windows-host test suite: **107 passed, 0 failed**.
  - `git diff --check`: **passed**. `NU1900` reports that NuGet vulnerability metadata could not be fetched from `https://api.nuget.org/v3/index.json` in this environment.
- **Outstanding manual verification:** No actual Owner enrollment, LAN connection, certificate installation/pinning, or second-PC/user provisioning was performed. Follow the runbook's manual checklist before deployment. No live SQLite database access, commit, push, or deployment was performed.

## 45. Section 32.5 — Controlled Two-Terminal Integration Test (Slice 5) (2026-12-11)

- **Isolation:** Added a Windows-only HTTPS integration scenario that creates a unique database at `%TEMP%\smartweighing-two-terminal-<guid>\isolated-integration.db`. It asserts the path differs from `%LOCALAPPDATA%\SmartWeighing\weighpos.db`, is on a fixed NTFS drive, and is passed explicitly to the in-process server. Initial startup may create this test database; restart requires it to exist. The test's PFX, per-terminal DPAPI credentials, client configuration, and database stay inside that unique directory, which the test removes after stopping the server and clearing SQLite connection pools.
- **Two-terminal coverage:** POS-01 and POS-02 use separate terminal enrollment identities, DPAPI-protected secrets, HTTPS client configurations, pinned loopback certificates, and independent `RemoteApiClient` / `RemoteBridgeRouter` instances against one server-owned database. The test verifies terminal-bound sessions and rejects cross-terminal token use.
- **Scenarios verified over HTTPS:** Cross-terminal product create/read and update visibility; stale product-version rejection; purchase receipt and shared stock; independent terminal shifts with cross-terminal read/list/write rejection for cashier sessions; sequential shared invoice numbering; cross-terminal idempotent checkout; synchronization-gated contention for the final stock unit (one success, one `INSUFFICIENT_STOCK`); server outage checkout failure without a local success; and product, purchase, shift, sale, and idempotency persistence after server restart.
- **Narrow corrective change:** Remote shift-list reads are constrained to the authenticated terminal; requesting another terminal's list or reading another terminal's shift is rejected. This closes the proven read-isolation gap needed for the integration scenario. Existing elevated write-side variance-approval behavior was not changed; cashier-level cross-terminal mutation is covered, while privileged override semantics remain an explicit business-rule caveat.
- **Automated verification:** Complete Windows-host suite: **108 passed, 0 failed**, including `RemoteHttps_TwoTerminalsShareDataAndSurviveServerRestart`. Four standalone Release builds succeeded: Core **0 errors / 1 warning**, Server **0 / 2**, Desktop **0 / 2**, Desktop.Tests **0 / 4**. Warnings are `NU1900` because NuGet vulnerability metadata at `https://api.nuget.org/v3/index.json` was unreachable. `git diff --check` passed; Git also emitted working-copy LF-to-CRLF normalization notices.
- **Files changed for Slice 5:** `SmartWeighing/SmartWeighing.Server/Endpoints/PosEndpoints.cs` (terminal-scoped shift reads); `SmartWeighing/SmartWeighing.Desktop.Tests/RemoteLanIntegrationTests.cs` (isolated pinned-HTTPS scenario and cleanup); `SmartWeighing/SmartWeighing.Desktop.Tests/Program.cs` (registers the integration test); `SmartWeighing/PROJECT.md`, `docs/remote-terminal-provisioning.md`, and `PROJECT_PROGRESS.md` (scope, results, and remaining LAN verification).
- **What this does not prove:** This is loopback HTTPS integration in one Windows test process, not communication between two physical PCs. LAN DNS/routing, firewall rules, host certificate deployment/trust, actual terminal enrollment/provisioning, and multi-PC operation remain pending. No production terminal was enrolled; the real business database was not opened, copied, migrated, or modified. The test uses existing schema initialization only against its isolated temporary database; no migration code was changed. No commit, push, or deployment occurred.

## 46. Read-only Product Requirements & Database Assessment (`2026-12-11`)

- **Scope decision:** The team has paused shared-database and two-PC work. This note records a read-only reassessment only; no implementation, migration, hardware configuration, deployment, commit, or live-data change was made.
- **Actual V1 product requirements:** A Windows offline-first retail weighing/POS application for a single store and initially one terminal; exact-price POS checkout; weigh/count/prepack catalog and barcode support; stock ledger with opening stock, purchases, FEFO batches/expiry, adjustments/wastage and returns; held bills, shifts/cash reconciliation, receipts/invoices and reprint; role-based authentication/audit; local backup/restore; and verified, model-specific scale/printer/scanner adapters. P2 LAN, Android, branch sync, cloud and payment-gateway integration are excluded.
- **Verified implementation state:** Product catalog and SQLite persistence; opening stock and purchase confirmation; ledger-derived stock, FEFO POS checkout, sales, returns, held bills, shifts/cash movements, invoice lookup/copy reprint, opening-stock/wastage/adjustments, users/roles/PBKDF2 sessions/audit, and migration `001`–`009` are implemented. The live database read-only integrity check reported `integrity_check=ok`, no foreign-key violations, migrations `001`–`009`, and existing data preserved.
- **Partial or not operational:** Live scale hardware and real printer/scanner integrations are not implemented; the scale remains simulated. Dashboard metrics, reports, Settings/store configuration, label/packing workflows, purchase returns/transfers/stock counts, split tenders/void controls, tax/price-history workflows, backup/restore UI, installer/update, and real hardware acceptance remain pending or only partially implemented. Live interactive end-to-end UI verification is not consistently recorded.
- **Database conclusion:** SQLite remains suitable for V1 single-terminal use when stored on local NTFS and protected by foreign keys, WAL/busy-timeout, exact integer money/mass values, migrations, controlled transactions and backups. It is not suitable as a network-shared WAL database.
- **Schema conclusion:** The existing migration set is a solid core for products, suppliers, purchases, stock ledger, sales/returns, carts, shifts, users/roles/audit and terminal infrastructure, but it is not yet a complete product blueprint schema. Missing or incomplete normalized areas include store/settings, category/unit/tax/price-version master data, customer data, scale devices/profiles and accepted weight captures, label templates/serialized labels, packing jobs, print jobs, backup history and test-vs-production separation.
- **Shared architecture assessment:** Preserved implementation such as `SmartWeighing.Core`, `SmartWeighing.Server`, migration `009`, terminal credentials, remote WPF routing and the loopback HTTPS integration test is unnecessary for the current single-PC requirement. It should remain intact but inactive, because it adds server, enrollment, TLS, remote-client, terminal, network and deployment surface. Browser-only HTTP and `localStorage` behavior should remain development-only.
- **Recommended database structure:** Keep SQLite but move from the current incremental table set toward a documented normalized V1 model:
  - `stores`, `terminals`, `settings` for store identity, active terminal and configuration.
  - `users`, `roles`, `permissions`, `user_roles` for identity and least-privilege authorization.
  - `categories`, `units`, `tax_categories`, `products`, `product_barcodes`, `price_versions` for normalized catalog and effective-dated exact paise pricing.
  - `suppliers`, `customers`, `purchases`, `purchase_lines`, `purchase_returns`, `purchase_return_lines` for procurement.
  - `stock_batches`/lot projection, `stock_balances`, `stock_movements`, `packing_jobs`, `packing_lines` for inventory.
  - `shifts`, `cash_movements`, `carts`, `cart_lines`, `sales`, `sale_lines`, `payments`, `returns`, `return_lines` for POS/cash.
  - `scale_devices`, `scale_profiles`, `weight_captures`, `label_templates`, `labels`, `print_jobs` for hardware and durable print/label state.
  - `audit_events`, `backup_history`, `schema_migrations` for audit and recovery.
  - P2 `outbox_events` remains deferred for later LAN/sync work.
- **Required keys and relationships:** Surrogate GUID/ULID text primary keys for mutable records, unique human-readable document numbers, FKs with `ON DELETE` chosen deliberately, unique SKU/barcode/PLU namespace, unique invoice/receipt/shift/held-bill/return/terminal codes, unique idempotency keys, and unique stock-source-line identities. Preserve immutable price/weight/quantity snapshots on sale and return lines. Do not store raw weighing streams; store accepted captures only.
- **Constraints and integrity rules:** Check non-negative paise/quantity and valid status/method/unit/sell-mode enums; enforce `foreign_keys=ON` per connection, integer `paise`/micro-unit storage, exact decimal/rational calculations, append-only movements/audit, no negative stock unless a documented approved override exists, FEFO allocation, immutable posted sales/ledger rows, optimistic versions on editable records and idempotent finalize/receipt/adjustment/reprint operations.
- **Required transaction rules:** One transaction for purchase confirm, stock movement/balance update and status; one transaction for sale invoice/payment/FEFO stock ledger/audit/print-job enqueue; one compensating transaction for returns/void/adjustment; print/reprint dispatch outside database transactions. Retries must resolve idempotency before returning success.
- **Indexes:** Search indexes on product name/SKU/PLU/category/barcode; purchase/sale/return/stock-movement date and status indexes; stock by product/batch/expiry; shift/terminal/status; audit occurred/type/actor/terminal; and report ranges. Primary foreign-key join indexes and all unique constraints remain mandatory.
- **Next development milestone:** Stop expanding shared deployment. Complete the blueprint M0 hardware/store discovery gate, then implement/verify the next local M2/M3 vertical slice: product search/PLU/barcode → validated stable weight capture snapshot → exact price/tax calculation → cart/held bill → atomic sale/payment/stock/audit/print job → invoice/return and local backup, with a real scale adapter only after a documented, tested device profile exists. Before implementation, finish or confirm effective-dated price/tax, cost valuation, open-shift enforcement, return/void, label, and backup policy decisions. This milestone restores product-first priorities while preserving every existing shared-database implementation for later use.

## 47. Phase A — Authoritative Product Price in Paise (`2026-12-11`)

- **Status:** **Implemented in source code; automated verification reported successful**
- **Scope:** Added migration 010 and synchronized product price reads/writes around integer paise for the existing single-computer SQLite POS. This phase did not implement database immutability triggers or hardware/network functionality.
- **Migration:** Added `010_product_selling_price_paise` in `SmartWeighing.Core/Data/ProductStore.cs`.
  - Adds nullable `products.selling_price_paise INTEGER`.
  - Uses an SQLite trigger to reject negative paise values.
  - Backfills only when legacy JSON `data.sellingPrice` and REAL `products.selling_price` are valid and consistent.
  - Supports JSON-only and REAL-only values only when the other representation is genuinely absent.
  - Stops the migration atomically on malformed JSON, invalid or missing prices, JSON/REAL conflicts or paise overflow.
  - Does not silently assign zero to unresolved existing products.
  - Records migration 010 only after all required backfill work succeeds.
  - Preserves migrations `001` through `009`, existing product metadata, stock history and historical sale-line paise snapshots.
- **Authoritative product price:** `selling_price_paise` is the new authoritative product price column.
  - [ProductStore.cs](./SmartWeighing/SmartWeighing.Core/Data/ProductStore.cs) now synchronizes paise with the compatibility REAL and JSON fields for product create/edit and bulk save operations.
  - [PurchaseStore.cs](./SmartWeighing/SmartWeighing.Core/Data/PurchaseStore.cs) provides the shared decimal-to-paise conversion policy using `decimal.Round(rupees * 100m, 0, MidpointRounding.AwayFromZero)`.
  - [SaleStore.cs](./SmartWeighing/SmartWeighing.Core/Data/SaleStore.cs) reads `selling_price_paise` during checkout instead of falling back to JSON/REAL for normal operation.
  - [LocalPurchaseApiServer.cs](./SmartWeighing/SmartWeighing.Desktop/Data/LocalPurchaseApiServer.cs) and the desktop bridge return paise-compatible product mapping.
  - [ProductForm.tsx](./SmartWeighing/smartweighing-ui/src/shell/products/ProductForm.tsx), [desktopStockMode.ts](./SmartWeighing/smartweighing-ui/src/shell/products/desktopStockMode.ts), [BulkImportExport.tsx](./SmartWeighing/smartweighing-ui/src/shell/products/BulkImportExport.tsx), [mock-data.ts](./SmartWeighing/smartweighing-ui/src/shell/products/mock-data.ts), [posCheckoutService.ts](./SmartWeighing/smartweighing-ui/src/shell/services/posCheckoutService.ts), and [pos-billing.tsx](./SmartWeighing/smartweighing-ui/src/shell/pages/pos-billing.tsx) now carry paise through product and held-bill flows while preserving legacy decimal fields for compatibility.
- **Existing compatibility fields:** Legacy `products.selling_price` and `products.data.sellingPrice` remain present and are synchronized with the paise value. Historical held-bill snapshots and posted sale-line `unit_price_paise`, pricing-base quantity and line-total values remain unchanged.
- **Tests added:** Added isolated migration tests in [ProductStoreTests.cs](./SmartWeighing/SmartWeighing.Desktop.Tests/ProductStoreTests.cs) for matching JSON/REAL backfill, JSON-only backfill, conflict rollback, invalid/negative price rollback and midpoint-away-from-zero paise conversion.
- **Automated verification reported:**
  - `.NET Release build`: **successful, 0 errors**
  - Windows test executable: **110 passed, 0 failed**
  - Frontend Vitest suite: **74 passed, 0 failed**
  - Frontend production build: **successful**
  - `git diff --check`: **passed**
  - Existing offline NuGet vulnerability metadata warnings (`NU1900`) were reported because `https://api.nuget.org/v3/index.json` could not be reached
- **Scope note:** These are reported automated test results. They are not physical scale/printer/scanner verification, live-store acceptance, or production-deployment verification.
- **Database status:**
  - Migration 010 is implemented in source code only.
  - The live business database has **not** been migrated.
  - The live database still requires a controlled backup and migration at the next authorized release step.
  - Existing migrations `001`–`009` remain recorded and preserved.
  - SQLite remains the database for the current single-computer product.
- **Remaining work:**
  1. Review the Phase A implementation and migration safety.
  2. Implement Phase B database integrity protections, including stock-movement and posted-transaction protections, after review.
  3. Implement Phase C regression coverage and complete backup/restore verification.
  4. Prepare the controlled release package and live migration checklist.
  5. Back up, migrate and verify the actual database in the controlled release process.

## 48. Phase B — Database Integrity Protections (`2026-12-11`)

- **Status:** **Implemented in isolated databases; automated verification reported successful**
- **Scope:** Added migration `011_database_integrity_protections` and SQLite triggers that protect historical financial, inventory and shift records without blocking existing draft, held-cart, confirmation, cancellation, attribution or close-shift workflows.
- **Migration:** Added [DatabaseIntegrityMigration.cs](./SmartWeighing/SmartWeighing.Core/Data/DatabaseIntegrityMigration.cs).
  - Migration version: `011_database_integrity_protections`
  - Requires migration `010_product_selling_price_paise` before installing integrity triggers.
  - Runs atomically under `SqliteDatabase.Write`.
  - Records migration 011 only after all required trigger DDL succeeds.
  - Validates required inventory, sales, purchase, return, cart and shift tables before creating triggers.
  - Migration and trigger installation failures roll back without a partial migration record.
- **Stock movement protections:**
  - Blocks updates to movement type, product, snapshots, quantity, lot, cost, source document, reason or timestamp.
  - Allows attribution-only updates through `actor_user_id`, `actor_name` and `approved_by_user_id`.
  - Blocks deletion of historical stock movements.
- **Sales protections:**
  - Blocks posted sale accounting updates and deletion.
  - Allows attribution-only updates.
  - Blocks sale-line updates/deletion and payment updates/deletion.
  - Initial sale, line and payment inserts remain allowed inside normal checkout transactions.
- **Purchase protections:**
  - Preserves `draft → draft`, `draft → received` and `draft → cancelled` workflows.
  - Protects accounting fields after received or cancelled status.
  - Blocks invalid status transitions and posted/cancelled purchase deletion.
  - Purchase-line insert/update/delete operations remain allowed only while both OLD and NEW purchase parents are draft where applicable.
- **Return protections:**
  - Allows normal return creation.
  - Blocks return and return-line updates/deletes.
  - Preserves attribution-only return updates.
- **Held-bill protections:**
  - Preserves held-bill editing.
  - Preserves `held → held`, `held → completed` and `held → discarded` transitions.
  - Blocks mutations of completed/discarded carts.
  - Blocks cart deletion.
  - Cart-line insert/update/delete operations require a held OLD/NEW parent cart.
- **Shift and cash protections:**
  - Preserves open-shift updates and `open → closed` transitions.
  - Blocks reopening closed shifts, closed-shift accounting mutation and shift deletion.
  - Allows closed-shift attribution updates.
  - Blocks cash-movement accounting updates/deletion while allowing attribution updates.
- **Database initializer:** [DatabaseInitializer.cs](./SmartWeighing/SmartWeighing.Core/Data/DatabaseInitializer.cs) now runs migration 011 after migrations 001–010 and the existing terminal initialization.
- **Tests added:** Added [DatabaseIntegrityMigrationTests.cs](./SmartWeighing/SmartWeighing.Desktop.Tests/DatabaseIntegrityMigrationTests.cs) with isolated temporary database coverage for:
  - Migration 011 application and migration 001–010 preservation
  - Migration rollback when migration 010 is missing
  - Stock-movement accounting, attribution and deletion
  - Posted sale, sale-line and payment protection
  - Purchase draft edit/cancel and posted protection
  - Held-bill editing, completion/discard and cart-line protection
  - Shift opening/closure and closed-shift protection
  - Cash-movement protection
  - Return and return-line protection
- **Automated verification reported:**
  - `.NET Release build`: **successful, 0 errors**
  - Windows test executable: **118 passed, 0 failed**
  - Frontend Vitest suite: **74 passed, 0 failed**
  - Frontend production build: **successful**
  - `git diff --check`: **passed**
  - Existing offline NuGet vulnerability metadata warnings (`NU1900`) were reported because `https://api.nuget.org/v3/index.json` could not be reached
- **Scope note:** These are automated temporary-database test results. They do not represent live migration, live-store acceptance or physical hardware verification.
- **Database status:**
  - Migration 011 is implemented in source code only.
  - The live business database has **not** been migrated.
  - Migration 010 and migration 011 both remain unexecuted against the live business database.
  - SQLite remains the database for the single-computer POS.
- **Remaining work:**
  1. Complete Phase C backup/restore and final regression verification.
  2. Review the migration against a controlled copy of the live database.
  3. Prepare an atomic release backup and migration procedure.
  4. Stop the application before controlled migration.
  5. Run migrations 010 and 011 on the live database only through the authorized release process.

## 49. Phase C — Full Regression and Migration Rehearsal (`2026-12-11`)

- **Status:** **Automated verification reported successful in isolated databases**
- **Scope:** Reviewed migration 010/011 implementation and registration, rehearsed migrations 010/011 with representative historical records, ran POS/purchase/held-bill/return/shift service regressions, and verified SQLite backup/restore behavior.
- **Implementation review:** Verified migration 010 and migration 011 run from [DatabaseInitializer.cs](./SmartWeighing/SmartWeighing.Core/Data/DatabaseInitializer.cs) after migrations 001–009.
  - Migration 010 backfills `products.selling_price_paise`.
  - Migration 011 installs database integrity triggers only after migration 010 is present.
  - Migration 011 validates the required inventory, sales, purchase, return, cart and shift tables before trigger installation.
  - Migration/trigger failures remain atomic under `SqliteDatabase.Write`.
- **Migration rehearsal:** Added representative historical migration coverage in [DatabaseIntegrityMigrationTests.cs](./SmartWeighing/SmartWeighing.Desktop.Tests/DatabaseIntegrityMigrationTests.cs).
  - Migration 010 and migration 011 execute successfully in isolated databases.
  - Migration 010 and migration 011 are each recorded once.
  - Existing sale-line paise snapshots remain unchanged.
  - Representative products, purchases, sales, held bills and shifts remain accessible.
  - Migration rollback is verified when migration 010 is missing.
  - `PRAGMA integrity_check` returned `ok`.
  - `PRAGMA foreign_key_check` returned no violations.
- **Full POS regression:** The complete Windows suite passed existing product, purchase, POS, FEFO, held-bill, return, shift, auth and remote-foundation paths.
- **Frontend rounding correction:** [formatCurrency.ts](./SmartWeighing/smartweighing-ui/src/shell/formatCurrency.ts) and [posCheckoutService.test.ts](./SmartWeighing/smartweighing-ui/src/shell/services/posCheckoutService.test.ts) now have decimal paise rounding coverage for midpoint and scientific-number cases.
- **Backup and restore verification:** [CoreFoundationTests.cs](./SmartWeighing/SmartWeighing.Desktop.Tests/CoreFoundationTests.cs) verifies that SQLite Online Backup captures active WAL data, restored databases pass integrity and foreign-key checks, products and ledger stock remain readable, migration history remains intact, migration 010/011 rows remain recorded once, and integrity triggers remain present.
- **Automated verification reported:**
  - `.NET Release build`: **successful, 0 errors**
  - Windows test executable: **119 passed, 0 failed**
  - Frontend Vitest suite: **75 passed, 0 failed**
  - Frontend production build: **successful**
  - `git diff --check`: **passed**
  - NuGet vulnerability metadata reported existing `NU1900` warnings and `NU1903` warnings for `SQLitePCLRaw.lib.e_sqlite3` 2.1.11
- **Defects found and corrected:** A duplicate frontend test import was removed. No test assertion was weakened to obtain a passing result.
- **Live database status:**
  - A read-only live database preflight confirmed `integrity_check=ok` and no foreign-key violations.
  - The live database currently reports migrations `001` through `011`.
  - The live `products` table currently contains `selling_price_paise`.
  - No migration 010 or migration 011 SQL was executed against the live database during this Phase C session.
  - The database file metadata was not changed by the read-only preflight.
  - The prior controlled-live-migration mechanism or earlier application startup is the unresolved point if migration timing/cause must be established for release audit; no live deployment or live migration command was run here.
- **Release readiness:**
  - Automated migration rehearsal, trigger behavior and backup/restore tests pass.
  - Controlled live migration is not required as the next phase if migrations 010/011 are already present, but a live data reconciliation and backup audit remains required before release.
  - Verify live product JSON/REAL/paise values, representative sale/purchase/return/shift records and trigger installation on the live copy before production deployment.
  - Hardware, live-store and physical printer/scanner verification remain outside this database phase.

## 50. Phase D — Read-Only Live Database Reconciliation (`2026-12-11`)

- **Status:** **Read-only reconciliation completed; no live database changes made**
- **Scope:** Inspected `%LOCALAPPDATA%\SmartWeighing\weighpos.db` through a read-only SQLite connection. This phase did not run migrations or application workflows, and did not create, alter or delete database objects or records.
- **Live database identity:** `C:\Users\LOQ\AppData\Local\SmartWeighing\weighpos.db`
  - Live file length: **475,136 bytes**
  - SQLite journal mode: **WAL**
  - `integrity_check`: **ok**
  - `foreign_key_check`: **no violations**
- **Database writer state:** At inspection time, `SmartWeighing.Desktop.exe` was running, with process ID `5356` and start time `2026-12-11 21:00:42` local time. The process may keep WAL/SHM files open, but this reconciliation used read-only SQLite access and did not issue an application mutation.
- **Migration history table:**
  - `schema_migrations.version`: `TEXT PRIMARY KEY`
  - `schema_migrations.applied_at`: `TEXT NOT NULL`
  - Migration rows contain timestamps, but the table does not identify the executable, process, user or migration source.
- **Exact recorded migrations:**
  - `001_products_baseline` — `2026-12-08T14:50:42.4368714+00:00`
  - `002_purchases_draft_schema` — `2026-12-08T14:51:13.8587202+00:00`
  - `003_purchases_confirmation_stock` — `2026-12-09T06:10:28.4969507+00:00`
  - `004_pos_sales_fefo` — `2026-12-09T15:05:18.9095794+00:00`
  - `005_pos_sales_returns` — `2026-12-09T15:05:18.9105165+00:00`
  - `006_pos_held_bills` — `2026-12-10T12:08:16.0969138+00:00`
  - `007_pos_shifts_cash` — `2026-12-10T12:34:06.0392458+00:00`
  - `008_users_roles_audit` — `2026-12-10T14:04:56.4260084+00:00`
  - `009_multi_terminal_enrollment` — `2026-12-11T12:44:46.3073936+00:00`
  - `010_product_selling_price_paise` — `2026-12-11T15:30:43.6179697+00:00`
  - `011_database_integrity_protections` — `2026-12-11T15:30:43.6416392+00:00`
- **Migration provenance:**
  - It is confirmed that migrations 010 and 011 were recorded on `2026-12-11`.
  - The applied-at values are `2026-12-11T15:30:43.6179697+00:00` and `2026-12-11T15:30:43.6416392+00:00`.
  - In India Standard Time these are approximately `2026-12-11 21:00:43`.
  - The running desktop process started at `2026-12-11 21:00:42` local time, within approximately one second of migration 010/011 application time.
  - This timing strongly suggests application startup was when migrations 010 and 011 ran. It is not direct command/log proof, and the migration table alone cannot identify the executable or exact initiating action.
  - Project progress, source code and migration timestamps are consistent with migrations running through `DatabaseInitializer`, which initializes migration 010 through `ProductStore` and migration 011 through `DatabaseIntegrityMigration`.
  - No application log or standalone backup metadata was available under `%LOCALAPPDATA%\SmartWeighing` to establish stronger provenance.
  - No `backup_history` table or backup files were found in the live data directory.
- **Migration 010 live verification:**
  - `products.selling_price_paise` exists as `INTEGER`.
  - The live database contains 29 products.
  - JSON and REAL legacy prices matched all 29 products during conversion.
  - `paise` values match legacy JSON and REAL values for all 29 products.
  - 29 `MATCH`
  - 0 `JSON_ONLY`
  - 0 `REAL_ONLY`
  - 0 `CONFLICT`
  - 0 `INVALID_JSON`
  - 0 `INVALID_PRICE`
  - 0 `MISSING_PRICE`
  - 0 `PAISE_MISMATCH`
- **Migration 011 live verification:**
  - The live database contains 36 triggers.
  - Migration 010 and migration 011 define 32 expected trigger names:
    - 2 paise validation triggers
    - 30 database integrity protection triggers
  - All 32 expected migration 010/011 trigger names are present.
  - No duplicate trigger names are present.
  - No migration 010/011 trigger is missing.
  - Additional triggers are existing infrastructure triggers, not unexpected migration 011 duplicates:
    - `trg_audit_events_no_update`
    - `trg_audit_events_no_delete`
    - `trg_shifts_require_terminal_insert`
    - `trg_shifts_require_terminal_update`
- **Trigger definitions:** Live trigger SQL matches the migration source behavior for the observed `BEFORE UPDATE` and `BEFORE DELETE` accounting protections, status transitions, draft purchase and held-cart parent checks, and terminal/shift requirements. Trigger text can differ in line ending/whitespace, but operation and `RAISE` behavior match.
- **Business record counts:**
  - 29 products
  - 2 purchases
  - 2 purchase lines
  - 5 sales
  - 5 sale lines
  - 5 payments
  - 0 returns
  - 0 return lines
  - 1 cart
  - 1 cart line
  - 1 shift
  - 1 cash movement
  - 9 stock movements
  - 4 stock-balance rows
- **Relationship consistency:**
  - No orphan purchase/supplier relationship
  - No orphan purchase line/purchase/product relationship
  - No orphan sale/shift relationship
  - No orphan sale line/sale relationship
  - No orphan payment/sale relationship
  - No orphan return/sale relationship
  - No orphan return line/return relationship
  - No orphan cart line/cart relationship
  - No orphan cash movement/shift relationship
  - No orphan stock movement/product relationship
- **Historical sale-line verification:**
  - 5 sale-line snapshots found
  - No negative or invalid snapshot quantity, base quantity or paise values
  - Sale-line total sums reconcile to current sales `subtotal_paise` in the sampled live consistency check
  - Historical snapshot values are not reproducibly attributable to a pre-migration baseline, so this reconciliation verifies internal consistency but not a historical byte-for-byte comparison.
- **SQLite vulnerability warning:**
  - Direct dependency: `Microsoft.Data.Sqlite` `10.0.0`
  - Dependency path:
    `Microsoft.Data.Sqlite 10.0.0 → SQLitePCLRaw.bundle_e_sqlite3 2.1.11 → SQLitePCLRaw.lib.e_sqlite3 2.1.11`
  - `SQLitePCLRaw.lib.e_sqlite3` versions up to `2.1.11` are affected by the reported SQLite vulnerability GHSA-2m69-gcr7-jv3q / CVE-2025-6965.
  - The advisory states that SQLite versions before `3.50.2` are vulnerable.
  - The project should not be upgraded automatically.
  - Safe remediation is to test a compatible native SQLite update in an isolated build, preferably through a supported `Microsoft.Data.Sqlite` upgrade that resolves to a modern SQLitePCLRaw bundle and SQLite `>= 3.50.2`.
  - A staged first option is to evaluate `Microsoft.Data.Sqlite 11.0.1`, which is available for net10.0 and resolves to `SQLitePCLRaw.bundle_e_sqlite3 3.0.5` / SQLite `3.53.4`.
  - Alternative compatibility testing should include maintenance release `SQLitePCLRaw 2.1.12`, which updates the native SQLite dependency but is not the preferred long-term upgrade path.
  - Before release, run full database regression tests and confirm the native library reports the intended SQLite version.
- **Resolved live state:**
  - Migration 010 is correctly installed.
  - Migration 011 is correctly installed.
  - All expected migration triggers are present.
  - No missing or duplicate migration trigger was found.
  - No live data inconsistency or orphaned core business relationship was found.
- **Remaining release risks:**
  - Migration provenance lacks direct application-log evidence.
  - No persisted backup-history metadata or backup file was found.
  - The live database should be backed up before any future change.
  - The SQLite native package warning should be remediated and retested before production release.
  - Live personal/customer/sales details were not inspected or exported.
- **Live database unchanged:** This Phase D session used read-only SQLite connections and read-only process/package/file checks. It did not execute migration SQL, create or alter triggers, insert/update/delete records, or replace the live database. The live database file length and timestamp remained unchanged.

---

## 51. Dashboard Live Metrics Vertical Slice (`2026-12-11`)

- **Scope:** Replaced the static Dashboard placeholders with real SQLite-backed metrics. No reports, settings, migrations, schema changes, hardware, or deployment work was started.
- **Backend aggregation (`SmartWeighing.Core/Data/DashboardStore.cs`, new):**
  - Sales Today: completed sales `grand_total_paise` for the business date minus returns `total_refund_paise`, exposed as gross/refunds/net; net is floored at zero.
  - Items Sold: completed `sale_lines.quantity_micros` minus `return_lines.quantity_micros`; net is floored at zero.
  - Low Stock: delegates to the catalogue low-stock rule (`minStockAlert` present and `sellableStock ?? currentStock <= minimum`); no invented threshold.
  - Gross Margin: net revenue minus historical cost from `stock_movements` (`unit_cost_paise`, `total_value_paise`), with return cost reversed proportionally against the original sale-line lot allocations. If cost snapshots or quantities are incomplete, returns `available=false` with a clear reason instead of substituting current purchase cost.
  - Recent Activity: latest sales, returns, received purchases, and grouped wastage/adjustments, capped at 8 and ordered by timestamp. No customer names or PII are exposed.
- **Low-stock helper (`ProductStore.CountLowStock`):** Returns `(LowStockCount, TrackedCount)` using the same rule as `ProductTable.tsx`; products without a minimum alert are ignored.
- **Bridges and APIs:**
  - Added `dashboard.get` permission mapping using the union of orders, inventory, and product read permissions plus `users.manage` / `audit.read`.
  - Added `DashboardBridgeDispatcher` DTO mapping with integer paise/micros.
  - Wired `dashboard.get` through `DesktopBridgeRouter`, `LocalPurchaseApiServer` (`GET /api/dashboard`), `RemoteBridgeRouter`, and server `GET /api/dashboard`.
  - `InitializedDatabaseContext` now constructs and exposes `DashboardStore`; `MainWindow` passes it to the local bridge and loopback API.
- **Frontend:**
  - Added `shell/services/dashboardService.ts` with desktop WebView2, loopback HTTP, and desktop-unavailable modes; normalizes integer values and activity arrays.
  - Replaced `DashboardPage.tsx` placeholders with real metrics, loading/error/retry states, recent activity rendering, empty state with POS CTA, and permission-aware quick actions.
  - Added dashboard activity/error styling in `dashboard.css`.
- **Tests added:**
  - `SmartWeighing.Desktop.Tests/DashboardStoreTests.cs`: sale/return/low-stock/margin/activity aggregation and empty-date behavior.
  - `SmartWeighing.Desktop.Tests/LocalPurchaseApiTests.cs`: authenticated `GET /api/dashboard` shape and missing-bearer rejection.
  - `smartweighing-ui/src/shell/services/dashboardService.test.ts`: normalization, WebView2 dispatch, loopback HTTP, and unavailable-host handling.
- **Verification Results:**
  - `dotnet build SmartWeighing.Desktop.Tests.csproj`: **PASSED**, `0 errors` (`NU1903` SQLitePCLRaw vulnerability warning remains pre-existing).
  - Backend test runner: **122 passed, 0 failed**, including both new `GetSummary_*` tests and `HttpApi_DashboardReturnsAuthenticatedSummaryAndRejectsMissingBearer`.
  - `npm test`: **13 files passed, 79 tests passed, 0 failed**.
  - `npm run lint`: **0 errors**; no new Dashboard warnings.
  - `npm run build`: **PASSED** (`tsc -b` + `vite build`; existing chunk-size warning only).
- **Remaining limitations:**
  - Live interactive WPF + WebView2 / Chrome smoke testing of the new Dashboard has not been recorded.
  - Recent activity currently exposes non-PII operational details only and is intentionally capped at 8 entries.
  - Dashboard reflects the current business date; no date-picker or report-range selection is included in this slice.
  - The pre-existing `SQLitePCLRaw.lib.e_sqlite3 2.1.11` vulnerability warning still requires a controlled dependency upgrade and regression test before release.

## 52. Reports Vertical Slice (`2026-12-12`)

- **Scope:** Replaced the Reports placeholder with real SQLite-backed reports for sales, purchases, stock valuation, shifts, returns, discounts, and expiry/wastage. Added date/payment/status/source/category filters, totals, generic tables, CSV export, permission-aware report choices, and Local/Remote bridge plus loopback/server API support.
- **Backend report data layer (`ReportsStore.cs`, new):**
  - Integer-paise money and integer-micro quantity calculations; no floating-point financial aggregation.
  - Date presets are resolved in the UI, while the store accepts exact `yyyy-MM-dd` dates, validates both endpoints, defaults omitted ranges to the current month, and ignores dates for stock.
  - `reports.read_all` sees all rows; `reports.read_stock` is limited to stock/expiry; `reports.read_own` is limited to the actor's sales, returns, shifts, and sales-source discounts. Purchases require `read_all`.
  - Full-scope reports pass an empty actor filter; owner/admin reports no longer hide rows with other or `NULL` actor attribution.
  - Stock uses `products LEFT JOIN stock_balances`; `includeZeroStock` includes products without balance rows, and lots count only real balance rows. Value uses recorded `stock_balances.avg_unit_cost_paise` with no inferred tax basis.
  - Expiry combines manual wastage, returned stock, and expired on-hand lots. Manual wastage date filtering uses UTC ledger timestamps and is disclosed in the report note.
  - Row payloads are capped at 2,000 using `LIMIT 2001`; totals aggregate the full filtered set and `Truncated` flags the capped result.
- **Bridge and API integration:**
  - `ReportsBridgeDispatcher` provides `reports.get`, JSON/dictionary query parsing, and a column-ordered generic DTO.
  - `AuthBridgeMapper.AuthorizeReports` maps report types to permissions, records denials, and rejects unknown report types.
  - Wired through `DesktopBridgeRouter`, authenticated loopback `GET /api/reports`, `RemoteBridgeRouter`, and server `GET /api/reports`.
- **Frontend:**
  - `reportsService.ts` supports desktop WebView2, loopback HTTP, and unavailable modes; normalizes columns/rows/metrics safely and builds filter-aligned CSV files with money/quantity formatting and spreadsheet-formula protection.
  - `ReportsPage.tsx` adds permission-aware report tabs, Today/Yesterday/This Week/This Month/Custom date presets, conditional filters, loading/error/retry/empty states, metric cards, a generic table, truncation warnings, report notes, and CSV download.
  - Wired `ReportsPage` into `pages.tsx`; added responsive report/filter/table styling in `reports.css`.
  - Rebuilt and synced packaged assets to `SmartWeighing.Desktop/wwwroot` (`index-CgsPmkNn.js`, `index-6rJdIZVD.css`).
- **Tests added:**
  - `SmartWeighing.Desktop.Tests/ReportsStoreTests.cs`: all report families, filtering/totals, stock/expiry composition, date/payment/permission validation, scope enforcement, and 2,001-row truncation.
  - `LocalPurchaseApiTests.HttpApi_ReportsReturnsAuthenticatedStockReportAndRejectsMissingBearer`: authenticated report endpoint shape and missing-bearer rejection.
  - `smartweighing-ui/src/shell/services/reportsService.test.ts`: normalization, date presets, query strings, CSV escaping/precision, WebView2 dispatch, HTTP loading, and unavailable-host behavior.
- **Verification Results:**
  - Backend Release test runner: **129 passed, 0 failed**; existing `NU1903` SQLitePCLRaw warning remains.
  - `npm test`: **14 files passed, 85 tests passed, 0 failed**.
  - `npm run lint`: **0 errors**; existing warnings only, no new ReportsPage warnings.
  - `npm run build` / `npm run build:desktop`: **PASSED** (`tsc -b` + `vite build`; existing >500 kB chunk-size warning only).
- **Remaining limitations:**
  - Live interactive WPF + WebView2 / Chrome smoke testing of Reports has not been recorded.
  - CSV export contains the first 2,000 rows when truncation occurs; totals still cover the full result, and the UI explains how to narrow filters.
  - Store-wide stock valuation tax basis remains unconfirmed (recorded lot cost is shown, with no tax inferred).
  - The pre-existing `SQLitePCLRaw.lib.e_sqlite3 2.1.11` vulnerability warning still requires a controlled dependency upgrade and regression test before release.

## 53. Purchase Returns Vertical Slice (`2026-12-12`)

- **Status:** Implemented in source code and verified in isolated databases and frontend test suites.
- **Scope:** Added partial and full supplier returns linked only to `received` purchase receipts. Returns are constrained by cumulative received quantity and current on-hand quantity in the original receipt lot. The workflow records exact integer-paise valuation and integer-micro quantities, reverses the matching lot through a negative `purchase-return` stock movement, posts append-only audit/attribution history, and supports idempotent retries.
- **Blueprint rules implemented:**
  - Purchase return context is read-only until an operator posts a return against a received receipt.
  - Returned quantities cannot exceed the original received quantity for a purchase line.
  - Returned quantities cannot exceed the current on-hand balance of the original batch/expiry lot.
  - Partial returns retain the remaining returnable balance; full returns reconcile only the final remaining quantity.
  - Lot reversal uses the purchase line's original unit-cost snapshot and integer-paise quantity valuation.
  - Draft, cancelled or unknown receipts are rejected; mismatched idempotency reuse is rejected.
  - Posted purchase-return headers and lines are append-only and purchase-return movements are protected by existing stock-ledger immutability rules.
  - The native actor is stamped on the purchase return and stock movements; request payload user/actor fields are not trusted.
- **Persistence and bridge/API parity:**
  - Migration `012_purchase_returns` tables/triggers are applied by [PurchaseStore.cs](./SmartWeighing/SmartWeighing.Core/Data/PurchaseStore.cs).
  - `GetPurchaseReturnContext`, `PostPurchaseReturn`, cumulative line state and lot-balance checks are implemented in the purchase store.
  - [PurchaseBridgeMapper.cs](./SmartWeighing/SmartWeighing.Core/Data/PurchaseBridgeMapper.cs) provides shared Local/Remote DTO and decimal-to-micro conversion shapes.
  - Added `purchase.getReturnContext` and `purchase.postReturn` to `DesktopBridgeRouter`, `RemoteBridgeRouter`, authenticated `PurchaseEndpoints`, and `LocalPurchaseApiServer`.
  - Added `GET /api/purchases/{id}/return-context` and `POST /api/purchases/returns`.
  - Added `purchase.postReturn` to `purchases.write` authorization in `AuthBridgeMapper`.
- **Frontend:**
  - [ReceiptForm.tsx](./SmartWeighing/smartweighing-ui/src/features/purchases/components/ReceiptForm.tsx) now loads received-return context and exposes per-line partial quantities, on-hand/returnable quantities, supplier reason capture, posted-return receipts and idempotent retry behavior.
  - [purchaseService.ts](./SmartWeighing/smartweighing-ui/src/features/purchases/services/purchaseService.ts) supports return context/post operations in Desktop WebView2 and loopback HTTP modes, while browser-memory preview remains desktop-required.
  - Purchase return types and responsive styling were added without changing unrelated purchase, POS or report workflows.
- **Tests added:**
  - `PurchaseStoreTests.PostPurchaseReturn_PartialAndFull_ReturnOriginalLotsWithPaiseValuationAndIdempotency`
  - `PurchaseStoreTests.PostPurchaseReturn_RejectsOverReturnAndMismatchedIdempotencyWithoutStockMutation`
  - `PurchaseStoreTests.PostPurchaseReturn_RejectsDraftAndInsufficientLotWithoutPartialWrites`
  - Updated the existing database re-initialization migration count assertion for migrations `001` through `012`.
- **Verification:**
  - Desktop test executable: **132 passed, 0 failed**
  - Frontend Vitest suite: **14 files passed, 85 tests passed**
  - Server and frontend production builds: **passed**
  - Existing `NU1903` SQLitePCLRaw package vulnerability warning remains; no dependency was changed.
- **Limitations:**
  - No live database was modified, migrated or backed up.
  - No commit, push, deployment or live-store UI smoke test was performed.

## 54. Urgent Desktop Login Fix and Local-Only Deployment (`2026-12-12`)

- **Observed root cause:** A friend could receive `WebView2 auth.status failed: Unknown message type: auth.status` when the legacy `src/WeighPOS` host was launched or used to load the current SmartWeighing frontend. The legacy `BridgeMessageHandler` implemented only product commands and had no authentication contract. The legacy host also navigated to `http://localhost:5173` and watched the current SmartWeighing React source tree.
- **Legacy/current application distinction:** `src/WeighPOS/WeighPOS.exe` is the separate static legacy preview; `SmartWeighing/SmartWeighing.Desktop/SmartWeighing.Desktop.exe` is the current local/remote desktop application with `DesktopBridgeRouter` authentication support.
- **Legacy isolation changes:** Removed the legacy WebView2 control, `localhost:5173` navigation, React file watcher, and legacy bridge initialization from [MainWindow.xaml](./src/WeighPOS/MainWindow.xaml) and [MainWindow.xaml.cs](./src/WeighPOS/MainWindow.xaml.cs). The legacy project had no existing `SyncUiDistToWwwroot` target and now also contains no `smartweighing-ui` synchronization reference.
- **Local-only default:** `SMARTWEIGHING_MODE` unset or `local` selects the existing local SQLite database. Remote mode remains explicitly opt-in through `SMARTWEIGHING_MODE=remote`; no remote configuration is inferred. The normal installation remains local and uses the existing `%LOCALAPPDATA%\SmartWeighing\weighpos.db`.
- **Correct packaging:** The existing `build:desktop` command builds the frontend and replaces the correct [SmartWeighing.Desktop/wwwroot](./SmartWeighing/SmartWeighing.Desktop/wwwroot) bundle. The desktop project remains the only packaged application that syncs and serves the current authentication UI.
- **Authentication contract:** The local `DesktopBridgeRouter` implements `auth.status`, owner bootstrap, login, PIN login, logout and recovery operations. `auth.status` returns `needsBootstrap`, `authenticated`, `hasPin`, `pinLoginAvailable`, `user` and `permissions`, matching `authService.ts`.
- **Tests added:**
  - `DesktopModeTests.LegacyHost_IsNotWiredToCurrentFrontendOrSmartWeighingAuth` verifies the legacy host and project contain no current frontend, localhost development, or sync-target wiring.
  - Existing `DesktopModeTests.OperatingMode_RequiresExplicitRemoteAndDefaultsToLocal` and `LocalMode_InitializesAndDispatchesThroughTheExistingLocalRouter` verify local default and `auth.status`.
- **Verification:**
  - Frontend auth tests: **6 passed**
  - Release desktop test executable: **133 passed, 0 failed**
  - Legacy `WeighPOS` Release build: **passed**
  - Frontend `build:desktop`: **passed**
  - Desktop Release publish: **passed**
  - Packaged `wwwroot/index.html` contains the current bundled JavaScript and CSS; the bundle contains `auth.status` and `auth.bootstrapOwner`.
  - Existing `NU1903` SQLitePCLRaw vulnerability warning remains; no package or live database change was made.
- **Published executable:** [SmartWeighing.Desktop.exe](./artifacts/publish/SmartWeighing.Desktop/SmartWeighing.Desktop.exe)
- **Friend installation:** Copy the complete `artifacts/publish/SmartWeighing.Desktop` folder to the computer, ensure `.NET 10 Windows Desktop Runtime` and Microsoft Edge WebView2 Runtime are present, then launch `SmartWeighing.Desktop.exe` from that folder. Do not launch `WeighPOS.exe`. Leave `SMARTWEIGHING_MODE` unset (or set it to `local`) and do not copy the database or users from another computer.
- **Database/security boundary:** No live database was read for migration, modified, reset or copied. Existing users, passwords, owner records and business data were not changed.
