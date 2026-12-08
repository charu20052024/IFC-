# Project Progress

**Last Updated:** 2026-12-08  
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
