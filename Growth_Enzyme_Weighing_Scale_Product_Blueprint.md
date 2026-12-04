# Growth Enzyme  — Smart Weighing, Inventory & Retail POS

**Document:** Product requirements, architecture and implementation blueprint  
**Version:** 1.0 — proposed scope  
**Date:** 4 December 2026  
**Product name:** Working title; final commercial name not selected  
**Primary platform:** Windows desktop, offline-first  
**Primary market:** Indian retail and weighing-based businesses  
**Status:** Planning specification; no hardware compatibility or statutory certification is claimed.

---

## 1. Product vision

Build an installable desktop application that connects directly to commercial electronic weighing scales, receives reliable live weight, calculates item prices from a local product catalog, prints labels and receipts, manages purchases and inventory, and provides complete retail billing and reporting. Core operations must continue without internet, subscriptions to third-party cloud infrastructure, or an open command prompt.

The application is a standalone retail operating system for weighing-based businesses, not merely a serial-port reader. It must also handle count-based and prepackaged goods, so a mixed supermarket can use one checkout system.

### 1.1 Target customers

- Supermarkets, groceries, produce and provision stores.
- Meat, fish, poultry, dairy, sweets, bakery and dry-fruit shops.
- Wholesale traders, bulk-food stores, packaging counters and small distributors.
- Future verticals: mills, spice shops and non-food variable-measure retail. Industrial weighbridges and regulated non-retail applications require a separate scope.

### 1.2 Product principles

1. The weighing instrument is the source of measured weight; the application does not alter its calibration or fabricate measurements.
2. The local database is the source of product prices, stock and financial records in single-store mode.
3. Price calculation is automatic after product selection and validated weight capture. Weight alone cannot identify an item.
4. Weighing, billing, inventory, reporting, authentication, printing and backups work offline.
5. Every stock-changing or financial transaction is traceable and reversible via controlled compensating transactions.
6. Hardware support is model- and firmware-specific, implemented through tested adapters rather than assumed universal compatibility.
7. Fast, keyboard-friendly, touchscreen-friendly, Tamil/English capable interface.

## 2. Hardware and operating system decision

A weighing scale and a POS terminal are separate concepts. Conventional digital scales commonly use embedded firmware, not a general-purpose desktop OS. A store may connect them to a Windows computer, use an Android smart terminal, or use a standalone label-printing scale with its own product memory. The OS must be selected for the host application, not inferred from the scale connector.

| Configuration | How it works | Product decision |
|---|---|---|
| Digital scale + Windows PC | Scale sends readings over RS232, USB virtual COM, supported HID or TCP | Initial target; first certified compatibility matrix entry after testing |
| Windows all-in-one POS | Application installed on Windows terminal; peripheral or embedded scale interface | Support where vendor exposes a documented compatible interface |
| Android integrated scale/POS | Android app uses USB Host, supported Bluetooth or vendor SDK | Later release; cannot run Windows EXE on Android |
| Standalone label scale | Operator selects PLU, device computes price and prints barcode; checkout scans label | Initially import compatible labels; catalog push only through documented vendor adapter |
| Network scale | Device exposes vendor-specific TCP protocol or SDK | Model-specific expansion |
| Scale with no accessible data output | Only physical display is available | Not supported for automatic weight capture; use compatible hardware or approved manual-entry workflow |

Examples worth evaluating, not guaranteed integrations: Essae RX-850EV (RS232/Ethernet and label printing), Bizerba devices supported by their integration kit, and other retail scales for which a supplier provides protocol documentation and a test unit.

### 2.1 Procurement and discovery checklist (mandatory before coding a real adapter)

- Exact manufacturer, model, firmware version, serial number and product manual.
- Picture of ports, connector type, cable part number and pinout. RS232 and TTL serial are electrically different; do not connect them interchangeably. Verify straight-through/null-modem requirements.
- Legal-for-trade approval, verification/stamp, capacity (Max), minimum load (Min), divisions and units; confirm external indication/price computing is permitted for the intended setup.
- Interface and driver: USB CDC/virtual COM, RS232 converter, HID report descriptor, Ethernet or vendor SDK; supported Windows architecture, licensing and redistribution rights.
- Communication parameters: baud, data bits, parity, stop bits, flow control, encoding, delimiters, checksum, stream vs request/response, polling limits and error/status flags.
- Sample raw frames for zero, unstable, stable, tare, negative, overload, disconnected and device restart; obtain manufacturer meaning for gross/net and tare fields.
- Confirm whether read-only measurement, zero/tare, PLU upload, printing and stable status are available and authorized. A port alone does not prove these features.
- Printer model, media width, resolution, command language, scanner symbologies, customer-display requirements and number of counters.
- Test real hardware with known reference weights through an authorized verification process. Record test results and approved configurations.

**Initial procurement preference:** a verified commercial scale with a documented RS232/USB virtual COM output, Windows 11 PC, supported receipt printer and USB scanner. A 30 kg scale is an example only; choose capacity and resolution according to customer requirements and legal suitability.

## 3. Technology stack and architecture

| Layer | Recommended technology / decision |
|---|---|
| Desktop host | C# .NET 10 LTS, WPF, Windows x64; Windows 11 supported edition initially |
| UI | React, TypeScript, Vite, locally bundled assets, CSS/Tailwind and accessible component library |
| Native bridge | Microsoft Edge WebView2, allowlisted typed JSON message contract |
| Domain/application | C# modular monolith; dependency injection, async I/O, cancellation tokens |
| Database | SQLite on local NTFS, EF Core with explicit transactions and migrations |
| Scale communication | System.IO.Ports, TCP sockets, model-specific HID or vendor SDK adapters |
| Printing | Windows spooler/driver or verified native command adapter; ESC/POS, ZPL, TSPL where supported |
| Barcode | ZXing.Net or equivalent vetted library; USB keyboard-wedge and supported scanner adapters |
| Exports | ClosedXML or vetted Excel library, CSV, licensed PDF renderer or local print-to-PDF |
| Logging | Structured local logs with rotation and redaction (e.g. Serilog) |
| Tests | xUnit, frontend Vitest, React Testing Library, Playwright for UI, hardware-in-loop test harness |
| Packaging | Inno Setup signed EXE; offline prerequisites/installer bundle; no developer tooling required |
| Security | Local user roles, adaptive salted password hashes, OS-protected secrets, file ACLs, encrypted backup |
| Optional future LAN | ASP.NET Core local server/service, authenticated clients, PostgreSQL for larger multi-terminal deployments |
| Future Android | Kotlin, Android USB Host and supported manufacturer SDK; reuse contracts and test fixtures, not Windows drivers |

.NET 10 is an LTS release; review current security patches and vendor SDK compatibility before pinning dependencies. WPF + WebView2 enables the existing web UI skill set and native hardware I/O. If a vendor exposes only a 32-bit DLL or older runtime, isolate that driver in a compatible local helper process with authenticated named-pipe communication; do not force the entire application onto an unsupported OS. A pure WPF UI is an alternative if embedded web UI is not suitable. Electron and Tauri can also support local peripherals but are not the baseline because Windows vendor integration and .NET are the primary selection criteria.

```mermaid
flowchart TD
    UI[Local React UI in WPF WebView2] --> BR[Validated native message bridge]
    BR --> APP[Application services]
    APP --> DOM[Domain pricing, stock, billing, permissions]
    DOM --> DB[(Local SQLite)]
    APP --> HW[Hardware adapter manager]
    HW --> S[Weighing scale]
    HW --> P[Receipt and label printers]
    HW --> B[Barcode scanner and customer display]
    APP --> BK[Backup and export service]
    APP --> AUD[Audit and diagnostics]
```

No local HTTP server is needed for the single-terminal version. The frontend must not access arbitrary SQL, the filesystem or hardware directly. Native methods enforce validation and permissions independently of UI. Do not navigate WebView2 to remote content; bundle fonts/icons and restrict external navigation, host messages and production developer tools. If online integrations are introduced later, isolate them behind explicit services.

### 3.1 Offline data topology

- **V1 single terminal:** one desktop process owns the local DB; single instance lock; background I/O within application. Use WAL where appropriate, foreign keys, busy timeout, controlled write transactions and durability settings validated by crash tests.
- **Multi-counter LAN (later):** one store server owns the authoritative database; checkout terminals use authenticated API. SQLite can remain server-local for a small deployment after load testing; PostgreSQL for larger concurrent workloads. Never place a live SQLite WAL database on an SMB/network share. Reserve stock atomically and assign unique transaction identities.
- **WAN/multi-branch (later):** each store can continue local operations; outbox, event IDs, deduplication, conflict rules and reconciliation. Explicitly distinguish store-local offline operation from LAN-server outage; disconnected multi-counter writes are not a V1 promise.

## 4. Feature roadmap and scope

P0 = pilot/MVP; P1 = complete single-store commercial edition; P2 = expansion. Every P0 feature is required for an operational pilot, not a UI-only prototype.

| Module | P0 | P1 | P2 |
|---|---|---|---|
| Device integration | Simulator + one validated real scale, diagnostics | Additional verified adapters, customer display | Android, vendor PLU sync |
| Product catalog | SKU, PLU, category, unit, prices, barcode | Bulk Excel import, images, variants, price history | Branch catalog |
| Weighing | Live capture, stable gating, tare awareness | Packing, labels, approved presets | Self-service kiosk |
| Inventory | Opening stock, purchase receipt, sale deduction, adjustment | Batch/expiry, waste, counts, transfers within store | Multi-branch transfers |
| POS | Cash/recorded UPI/card, invoices, receipts, void/return | Held bills, split payment, discounts, shift reconciliation | Loyalty, gateway integration |
| Suppliers | Basic supplier and goods receipt | Purchase orders, returns, supplier dues | Accounting integration |
| Reports | Sales, stock, audit, daily cash | Margin, expiry, stock valuation, tax exports | Central analytics |
| Administration | Users, roles, setup, backup/restore | Configurable label templates, update rollback, support bundle | Central management |

P0 and P1 together define the proposed complete initial product; P2 is deliberately not required for the first launch. Do not advertise an unimplemented adapter or payment integration.

## 5. Roles and permissions

| Capability | Owner/Admin | Manager | Cashier | Weighing operator | Inventory clerk | Auditor |
|---|---|---|---|---|---|---|
| User and device configuration | Yes | Delegated | No | No | No | Read only |
| Product pricing | Yes | Delegated | No | No | No | Read only |
| Live weighing and labels | Yes | Yes | Yes | Yes | No by default | Read only |
| Billing/payment | Yes | Yes | Yes | No | No | Read only |
| Returns/discount overrides | Yes | Authorized | Request/limited | No | No | Read only |
| Purchases and adjustments | Yes | Yes | No | No | Assigned | Read only |
| Reports | All | Assigned | Own shift | Own activity | Stock | Assigned |
| Backup/restore | Yes | Backup only if assigned | No | No | No | Read only |

Enforce least privilege, manager approval for sensitive operations, local session lock, rate-limited PIN/password authentication, and reason capture for adjustments/overrides. An authenticated user and terminal ID are recorded on all important actions. Owner recovery must not introduce a universal master password.

## 6. Product catalog and pricing

### 6.1 Product master

- Unique internal ID, SKU and scale PLU (price look-up number), multiple barcodes, name in English/Tamil, short label name, category, brand and optional image.
- Sell mode: weight (kg/g), count (piece/pack), fixed-weight prepack. Additional units such as litre require explicit non-scale conversion logic.
- Purchase cost, selling price, pricing base quantity, optional MRP for packaged items, tax category and HSN where applicable, inclusive/exclusive tax flag.
- Min/max sale quantity, reorder threshold, active/inactive status, optional batch/expiry tracking, approved tare preset metadata and supplier mapping.
- Product search by name/SKU/PLU/barcode, favorites, fast keys, category tiles and duplicate validation.
- Bulk import with preview, field mapping, errors and transactional commit; export catalog to CSV/Excel. No implicit replacement of existing IDs.

### 6.2 Calculation and money rules

Store mass as integer milligrams (or another fixed integer unit explicitly selected for supported device resolution); store final currency values as integer paise. Use exact rational/decimal intermediate calculations, never binary floating-point for billing. Store price numerator and base quantity, and keep an immutable price/tax/discount snapshot on the sold line. Reject unsupported units or readings that cannot be represented without unauthorized rounding.

Example: Tomato at ₹60/kg, gross 1.300 kg, tare 0.050 kg, net 1.250 kg -> ₹75.00 before additional discounts or exclusive tax. If the scale already reports net, do not subtract tare again. A validated net reading is preferred; derived net is permitted only for a confirmed compliant setup.

- Price = validated net quantity / pricing base quantity × unit price.
- ₹60/kg = ₹6/100 g, but unit display and base quantity must remain explicit.
- Select a consistent currency rounding policy (proposed: round final line values to nearest paise, midpoint away from zero; tax and invoice rounding verified with accountant and test fixtures).
- Inclusive GST: derive taxable value and tax from inclusive price using the configured rate; exclusive GST: add tax after eligible discounts. Allocate invoice discounts/rounding deterministically; reconcile sum of lines and tax totals. No hard-coded universal GST rate.
- Effective-dated price history, manager-approved overrides and optional retail/wholesale price tiers; a selected/captured line retains its confirmed price until an explicit authorized repricing action.
- Prevent negative amounts, invalid discounts and accidental MRP violations. Returns reverse original price, tax and quantity proportionately; partial returns cannot exceed sold quantity.

## 7. Hardware integration design

### 7.1 Adapter contract (illustrative C#)

```csharp
public interface IScaleAdapter : IAsyncDisposable
{
    ScaleCapabilities Capabilities { get; }
    Task ConnectAsync(ScaleConfiguration config, CancellationToken ct);
    IAsyncEnumerable<ScaleReading> ReadAsync(CancellationToken ct);
    Task DisconnectAsync(CancellationToken ct);
}

public sealed record ScaleReading(
    string DeviceId, Guid ReadingId, long? NetMilligrams,
    long? GrossMilligrams, long? TareMilligrams,
    ScaleStatus Status, StabilityStatus Stability,
    DateTimeOffset ReceivedAt, long ConnectionEpoch,
    string OriginalUnit, string? DiagnosticFrame);
```

`ScaleStatus` includes Valid, NoData, Invalid, Negative, UnderMinimum, Overload, Disconnected; `StabilityStatus` includes Unknown, Unstable, Stable. Zero/tare are separate optional interfaces gated by device capability, operator permission and compliance approval; do not send guessed commands. Raw frames may be retained in bounded, redacted diagnostic logs; accepted reading snapshots belong to business records.

### 7.2 Transport vs protocol

`IScaleTransport` handles byte I/O; `IScaleProtocol` handles framing, parsing and device-specific semantics. Implement independent layers for serial, TCP and simulator. USB HID/vendor SDK can implement adapters directly if byte-stream abstraction is unsuitable. Config profiles contain serial parameters, protocol, unit, capacity, minimum, interval, timeout and freshness values approved per model. Do not assume all devices use 9600/8N1 or a newline-terminated message.

Serial reader uses a background loop, buffering partial frames, handling concatenated frames, checking checksums where defined, invariant parsing, bounded buffers, reconnect backoff and cancellation. TCP read framing must not assume one read equals one packet. Device disconnect resets the buffer and invalidates all live readings. Identify COM port with device metadata where available and confirm unexpected port changes; only one process should own the port.

### 7.3 Reading state machine

```mermaid
stateDiagram-v2
    [*] --> Disconnected
    Disconnected --> Connecting
    Connecting --> Waiting: connected
    Connecting --> Disconnected: failure
    Waiting --> Unstable: changing or not confirmed
    Unstable --> Stable: approved stability criteria
    Stable --> Unstable: weight changes
    Stable --> Captured: operator confirms
    Captured --> Waiting: next item / rearm
    Waiting --> Fault: invalid or stale
    Unstable --> Fault: overload or stale
    Stable --> Fault: stale or invalid
    Fault --> Waiting: valid new data
    Fault --> Disconnected: connection lost
```

- Use manufacturer-reported stable status wherever available. If absent, software stability inference (window/tolerance/duration) is a candidate only until validated for the specific legally acceptable configuration; unknown stability blocks capture by default.
- Proposed UX: display updated readings at up to 5–10 Hz if device supports it; stable badge and last-read age. Example stale timeout 1–2 seconds is a configurable engineering target, not a universal protocol rule. Use monotonic time for freshness checks.
- Never accept stale, negative, overloaded, below-minimum, unknown-unit or invalid readings. Zero is displayed but not sold as a weighted item. Invalidate displayed price on disconnect or error.
- Capture validates selected product, valid price version, connection epoch, freshness, weight status and quantity at the native boundary. Freeze accepted weight into a line; changing live weight does not modify existing lines.
- One capture per intended item: idempotency key, debounce, capture lock and rearm after removal/near-zero or a separately confirmed next-item action. Continuous stream must not automatically generate duplicate sales.
- Auto-capture is optional and off by default. Manual entry is a separate, visibly marked, manager-controlled contingency only when the store's approved procedure permits it; never disguise manual weights as machine readings.
- Simulator mode uses synthetic frames, clearly marks UI and printouts as TEST, and cannot finalize production sales or mutate production stock.

### 7.4 Hardware setup and diagnostics screen

Scan available ports, choose adapter, configure parameters, connect/disconnect, live raw and parsed data, capability badges, timestamp, current weight/status, timeout and reconnect diagnostics. Export a sanitized support bundle. Include wizard for test receipt/label, scanner input and approved reference-weight checks. Do not add an unauthorized calibration or firmware-writing screen.

## 8. Operating workflows

### 8.1 Direct scale-to-POS checkout

1. Operator signs in, opens shift and searches/selects product or PLU.
2. Place container/product on approved scale, apply tare through approved workflow where necessary.
3. Native adapter receives data, verifies stable net weight and shows live pricing.
4. Operator confirms Add to Bill. Capture snapshot contains price version, weight, device, timestamp and operator.
5. Repeat for weighted items, scan normal barcodes for packaged products or enter piece quantity.
6. Apply permitted discounts, review tax and totals, record payment (cash, external UPI, card, split in P1).
7. Commit invoice, payment records, stock movements, audit and print job in one database transaction.
8. Print receipt from durable print job. On printer failure the completed sale remains committed; retry/reprint without new deduction.

### 8.2 Packing and label printing

1. Select PLU, capture stable weight, choose label template and relevant batch/expiry data.
2. For loose goods being labeled at a service counter, issue a unique serialized internal label with immutable weight/price data and status `Issued`; no sale or duplicate stock deduction at printing.
3. At checkout scan the label, validate its status, product and snapshot; mark `Redeemed` atomically with final sale. Reprints use same ID and audit; void/expiry prevents future redemption.
4. For actual production of prepacked stock, use a separate packing transformation: consume bulk input and create packaged output inventory with linked lot, yield and waste. Sale deducts output only; never deduct the original bulk quantity twice. Validate packaging rules before use.
5. Printed labels must show correct product, net weight, unit price, total, date/time and barcode; additional statutory declarations are conditional on packaging and legal review.

### 8.3 Existing standalone barcode scale

Scan vendor-supported variable-measure barcodes using a configured format parser. Distinguish ordinary product barcodes, internal unique labels, and vendor weight/price-encoded labels. Validate prefix, length, checksum, PLU and numeric range; reject ambiguity rather than guessing. For weight-encoded labels, compute using defined price policy; for price-encoded labels, do not assume exact weight can be recovered by division after rounding. Obtain authoritative weight or use a separately approved workflow before stock deduction. External non-serialized labels cannot reliably prevent duplicate redemption; do not claim that protection without device support. Catalog upload, label template sync and PLU readback are separate vendor-specific features with acknowledgments and mismatch reports.

GS1 variable-measure formats vary by market and numbering scheme. Do not reserve arbitrary global GTINs or hard-code a generic EAN-13 prefix as universal. Confirm GS1 India/customer numbering requirements and scanner capabilities. Internal Code 128/QR with a unique opaque label ID is suitable for closed-loop use where supported; it is not automatically a GS1 trade identifier.

### 8.4 Purchase and inventory receipt

Create supplier/purchase receipt; select product, enter measured or invoiced quantity, unit cost, batch, expiry and tax as applicable; compare received vs ordered quantity; confirm and create inbound stock movement. Purchase corrections/returns are linked compensating movements. Optional PO and supplier payable tracking are P1.

### 8.5 Returns, wastage and stock count

Find original invoice, select line and permissible return quantity, record refund and condition. Restock only resellable goods; spoiled returns go to waste/quarantine. Record wastage with reason, weight and operator; physical count records expected and actual stock and creates approved variance adjustment. Never delete posted invoices or ledger entries to fix stock.

## 9. Inventory, billing and back office

### Inventory

- Opening balance, goods receipt, direct sale, pack input/output, return, purchase return, waste, transfer and count adjustment movement types.
- Append-only stock ledger; balance projection updated transactionally. Available = on-hand minus applicable reservations; quarantine/damaged stock separate. Draft cart does not deduct stock; P1 held cart reservation policy explicit, with expiry.
- Negative stock blocked by default. If a business permits an override, require authorization, reason and exception report. Concurrency protection at commit, not just UI checks.
- Batch/lot, expiry, FIFO/FEFO picking where appropriate, low-stock and near-expiry alerts, supplier and stock movement history.
- Weighted-average costing proposed for V1 margin/valuation; later FIFO costing optional. Use documented rounding, preserve historical cost snapshots and reconcile adjustments. Physical FEFO selection and valuation method are separate.

### POS and cash management

- Touch product grid, rapid PLU entry, barcode input, cart, quantity/price display, subtotal/tax/discount/grand total, customer optional.
- Hold/resume bills, duplicate prevention, manager-controlled void, authorized line edits, split tender, change due, refund and receipt reprint with copy indicator where appropriate.
- Cash register shifts: opening cash, cash-in/out, cash sales/refunds, expected vs actual closing, variance approval.
- Cash is fully offline. UPI/card initially recorded only after operator confirms an external payment; a QR code or reference alone is not verified payment. Online payment gateway, refund API and webhook reconciliation are P2; never store full card numbers, CVV or UPI PIN.
- Invoice numbering unique per configured legal series, fiscal year and terminal/store rules; no silent renumbering of posted invoices. Customer GSTIN and tax invoice fields conditional on registration and supply type.

### Administration, customers and reports

- Store profile, logo, currency INR, business timezone Asia/Kolkata, invoice/label template, printer mapping, roles, tax rules, unit/rounding settings.
- Suppliers, optional customer directory, purchase order and payable ledger; no claim to be a full statutory accounting package.
- Dashboard: today sales, weight sold, low stock, gross margin estimate, pending print jobs and device status.
- Reports: day/month sales, weighted vs count goods, product/category sales, tender totals, shifts and variances, inventory balance/valuation, stock movements, purchases, expiry/waste, discounts, returns, price changes, audit and tax summaries. Filters, local PDF/Excel/CSV export, totals reconciled to ledger.
- Optional customer-facing display: selected item, live stable weight, price/kg, line total and bill total. Follow approved weighing indication requirements; not a substitute for a required verified display.

## 10. UI/UX and screen map

Design direction: bright, professional retail interface; neutral light background, high-contrast text, green for valid/stable status, amber for unstable and red for fault, with text/icons so color is not the only indicator. Dark mode optional. Local Tamil/English resources, Unicode fonts tested on receipt/label output; offer keyboard navigation and large touch targets. Target 1366×768 and 1920×1080; verify actual terminal resolution and scaling.

```text
Dashboard
POS / Billing
Weigh & Label
Products
  Product list / categories / units / price history / import
Inventory
  Stock overview / movements / batches / wastage / stock count
Purchases
  Suppliers / purchase receipts / purchase orders / returns
Sales
  Invoices / returns / held bills / shifts
Reports
Hardware
  Scales / printers / scanners / diagnostics
Settings
  Store / users & roles / tax / numbering / templates / backups / updates
```

### Main weighing/POS layout

```text
+-------------------------------------------------------------------+
| Store | Counter 01 | User | Scale: Connected / Stable | Shift open |
+-------------------------+-----------------------+-----------------+
| Search / PLU / barcode  | NET WEIGHT            | Current bill    |
| Category quick filters  |     1.250 kg          | Tomato  75.00   |
|                         | Tomato                | Rice    65.00   |
| [Tomato] [Apple] [Rice]  | Rs 60.00 / kg         | Subtotal 140.00 |
| [Onion ] [Cashew] [...]  | Total Rs 75.00        | Tax/discount    |
|                         | [Add to bill]         | Total / payment |
|                         | [Print label]         | [Complete sale] |
+-------------------------+-----------------------+-----------------+
| F2 Search | F4 Capture | F6 Label | F9 Pay | ESC Cancel dialog     |
+-------------------------------------------------------------------+
```

Illustrative shortcut assignments, configurable and validated against scanner input. Do not move focus during scanning or execute payment on barcode terminators. Empty, loading, no-device, invalid, unstable, stale, printer-failure, permission-denied and recovery states must be designed, not just happy path.

## 11. Local database model

Use explicit FKs, unique keys, CHECK constraints, UTC timestamps plus business date/timezone, ULIDs/GUIDs for internal IDs and human-readable document numbers separately. Index common search fields and ledger/report date ranges. Persist monetary and mass precision consistently. Avoid EF Core SQLite provider precision pitfalls by using integer storage for values requiring exact ordering/calculation.

| Table | Key fields / responsibility |
|---|---|
| stores, terminals, settings | store profile, terminal code, timezone, config version |
| users, roles, permissions, user_roles | identity, password hash, role bindings, active state |
| categories, units, products | SKU, PLU, sale mode, base unit, tracking flags |
| product_barcodes | unique barcode and format/type, product FK |
| price_versions, tax_categories | effective dates, integer price/base quantity, rate/tax flags |
| suppliers, customers | optional contact data, identifiers |
| purchases, purchase_lines | supplier, status, qty, costs, batch |
| stock_batches, stock_balances | lot/expiry/location, quantity projection |
| stock_movements | signed qty, movement type, source document/line, batch, reason, cost snapshot |
| shifts, cash_movements | opening, closing, tender/variance, actor |
| carts, cart_lines | optional durable draft, accepted reading and price reference |
| sales, sale_lines | invoice number, total/tax/status, immutable quantity/price/reading snapshots |
| payments | sale FK, method, integer amount, external reference, status |
| returns, return_lines | original line FK, quantity, refund, disposition |
| scale_devices, scale_profiles | transport and protocol config, capabilities, version |
| weight_captures | device, reading ID/epoch, net/gross/tare, accepted time, actor/source |
| label_templates, labels | label ID, captured qty/price, state, redemption sale FK |
| packing_jobs, packing_lines | input/output, yields, waste, lot linkage |
| print_jobs | unique document/job key, status, attempts, error, reprint metadata |
| audit_events | actor, terminal, action, target, reason, safe before/after summary |
| backup_history, schema_migrations | backup metadata, hash, schema/app version |
| outbox_events (P2) | event ID, payload, delivery status, retries |

Constraints: unique SKU and barcode per catalog; PLU unique within its configured namespace; unique invoice number per legal series; unique finalize idempotency key; unique serialized label redemption; unique source line/movement identity to prevent duplicate stock postings. Product deactivation rather than deleting referenced data. Do not store every streaming frame in the main DB; only accepted readings and bounded diagnostics. Enforce foreign keys on each connection.

### 11.1 Finalize-sale transaction

```text
BEGIN controlled write transaction
  Resolve idempotency key; return existing committed result if retry
  Authorize user and open shift; validate accepted lines and snapshots
  Revalidate serialized label state and available stock
  Compute totals using exact money rules; validate payment allocation
  Allocate invoice number, insert sale/lines/payment records
  Insert stock ledger movements and update balances/cost projection
  Redeem serialized labels, append audit event, enqueue receipt print job
COMMIT
Dispatch print job outside DB transaction
```

Printer failure is not sale failure. A spooler acknowledgement does not always mean paper printed; distinguish queued, sent, confirmed where supported, failed and unknown. If crash happens after send but before acknowledgement, require operator confirmation before retry to avoid duplicate physical prints. Printed duplicates never create new stock movements. If commit fails, no successful sale message or receipt is issued. If commit succeeded but UI response was lost, retry using the same key.

## 12. Native message contracts

Use versioned request/response envelopes (`requestId`, `method`, `payload`, `contractVersion`) and typed result/error objects. Domain validation, authorization and idempotency enforced natively. Example method names:

- `device.list`, `scale.connect`, `scale.disconnect`, `scale.getStatus`, `scale.capture`, `device.testPrint`.
- `product.search`, `product.save`, `product.importPreview`, `product.importCommit`, `pricing.getEffectivePrice`.
- `cart.create`, `cart.addCapturedWeight`, `cart.addBarcode`, `cart.removeLine`, `sale.finalize`, `sale.getByIdempotencyKey`, `sale.return`.
- `label.issue`, `label.validate`, `label.void`, `print.retry`, `print.reprint`.
- `inventory.receive`, `inventory.adjust`, `inventory.count`, `reports.query`, `backup.create`, `backup.restore`.

Native events: `scale.readingUpdated`, `scale.statusChanged`, `printer.jobChanged`, `inventory.changed`, `backup.completed`. Throttle high-rate updates; use monotonically ordered sequence/epoch to prevent older events replacing new ones. Errors such as `SCALE_STALE`, `SCALE_UNSTABLE`, `SCALE_OVERLOAD`, `INSUFFICIENT_STOCK`, `LABEL_ALREADY_REDEEMED`, `PAYMENT_MISMATCH`, `PERMISSION_DENIED` have actionable UI messages. Do not expose arbitrary native method invocation or SQL.

## 13. Printing and peripheral support

- Receipt: 58/80 mm thermal templates where supported; store/invoice details, lines with units, unit price, net weight, discounts/tax, payment, total and optional return policy. A4 invoice/PDF as alternate.
- Label: configurable actual media dimensions, printer DPI, margins, orientation and barcode quiet zones. Product name, weight, rate, price, dates/lot and conditional legal declarations. Preview/test and physical scan verification.
- Driver-first for unsupported printers; direct ESC/POS for verified receipt printers, ZPL/TSPL or documented SDK for verified label printers. Validate Tamil font/raster support, throughput and cutter behavior; no universal direct-print guarantee.
- USB keyboard-wedge scanner handles normal and compatible variable-measure codes; configure terminator/timing and prevent scan entering unintended fields. Optional USB/HID or serial scanner adapter.
- Optional cash drawer via supported printer kick command, role-controlled no-sale opening; customer display via documented adapter or second monitor.

## 14. Security, backup, compliance and deployment

### Local security and recovery

- Password hashing with Argon2id or appropriately configured PBKDF2; protect any separate encryption key using Windows DPAPI/appropriate OS key store. Never hard-code secrets or license signing keys in app.
- SQLite is not encrypted by default. Use Windows disk encryption/access controls; if DB-level encryption is required, evaluate SQLCipher or supported equivalent and licensing. Encrypt portable backups using authenticated encryption and recoverable customer-controlled credentials.
- Restrict local file permissions and installation directories. Audit trail is application-level append-only, not immune to a machine administrator; optional chained integrity checks and external backup improve detection, not absolute tamper proofing.
- Backup with SQLite online backup API or consistent controlled snapshot, not a raw copy of active WAL DB. Include schema/version manifest, hash, settings and required assets. Daily automatic backup while app/service runs, before migration and manual backup; proposed retention 7 daily + 4 weekly + 6 monthly. Customer chooses secondary disk or removable/offsite destination; same-drive backup alone is insufficient.
- Restore wizard validates hash/schema, creates pre-restore backup, requires admin and maintenance lock, restores atomically, checks integrity and reconciles ledger. Test restore onto another machine; avoid storing only machine-bound keys for portable data.
- Proposed targets: RPO 24h for daily backup (less with frequent backups), RTO 30 minutes for typical tested store dataset with available replacement hardware and credentials; not guaranteed until drills pass. Protect against disk-full, corrupt DB and abrupt power loss; recommend UPS.
- Keep sensitive data minimal; redact logs, allow local data export, retention policy and controlled access. No mandatory telemetry or upload of customer records.

### India compliance gates

- Verify and stamp commercial weighing instruments through relevant Legal Metrology authority; confirm the approved configuration allows the intended external display, tare and price-computing behavior. Do not alter calibration/seals or claim the software itself has regulatory approval.
- For prepackaged items, determine applicable Legal Metrology declarations, packer details, net quantity, dates, MRP/unit sale price and exceptions with a qualified specialist; loose retail weighing and prepacking are different workflows.
- Validate GST registration status, invoice particulars, HSN, rates, tax rounding, financial year/series and any applicable e-invoicing/e-way bill obligations with accountant. Network-dependent statutory submission cannot be promised offline; if applicable, implement explicit pending/acknowledgement/reconciliation workflow and legal time limits in a separate scoped release.
- Review applicable Indian privacy/data protection requirements for customer/employee data and any later cloud sync. Food-related label fields and regulatory obligations depend on product/packer context; confirm before launch.
- Obtain vendor SDK redistribution licenses and audit OSS dependencies; publish notices. No certification claim without actual approval.

### Installation and updates

- Signed Windows installer bundles app, compatible .NET runtime (self-contained publish) and offline WebView2 prerequisite or supported deployment distribution; test clean offline Windows installation. Hardware drivers installed only from vetted vendor sources with appropriate privileges.
- Suggested paths: binaries in `Program Files/Growth Enzyme /WeighPOS`; machine data under ACL-restricted `ProgramData/Growth Enzyme /WeighPOS` with per-store DB, backups, logs and templates. Installer sets permissions; uninstall preserves customer data by default.
- Setup wizard: create owner, store profile, tax/numbering, device profiles, printer tests, backup destination, opening stock, test vs production mode.
- Versioned migrations, pre-upgrade backup, signed update packages for USB/offline installation, integrity checks and documented rollback plan including compatible database restoration. Never silently update during checkout or require internet activation for day-to-day sales.
- GitHub Actions build/test, dependency audit, Windows runner packaging, checksums and signed releases. Test x64 and explicitly supported OS versions. Keep driver versions and compatibility matrix with each release.

## 15. Proposed repository structure

```text
weighpos/
  src/
    Desktop.Host/           # WPF, WebView2, native bridge
    Domain/                 # products, money, weight, stock, sales
    Application/            # use cases, authorization, transactions
    Infrastructure/         # EF Core SQLite, backup, logs
    Hardware.Abstractions/  # interfaces, readings, capabilities
    Hardware.Serial/        # serial transport + tested protocols
    Hardware.Tcp/
    Hardware.Simulator/
    Hardware.Printing/
    Hardware.Vendor/        # isolated model adapters when licensed
    Frontend/               # React/Vite UI, contracts, translations
  tests/
    Domain.Tests/
    Integration.Tests/
    Hardware.Protocol.Tests/
    Hardware.InLoop/
    UI.Tests/
  fixtures/                 # synthetic and sanitized captured frames
  installer/
  docs/
    product-blueprint.md
    hardware-compatibility.md
    protocol-profiles/
    compliance-checklist.md
    deployment-runbook.md
    decisions/
```

Keep domain independent of WPF/WebView2/serial/EF dependencies. Add adapters through interfaces and DI. Start with a modular monolith rather than microservices, Docker or an unnecessary cloud backend.

## 16. Implementation milestones and release gates

| Milestone | Deliverable | Exit condition |
|---|---|---|
| M0: Discovery | Hardware model/protocol, store workflow, legal and receipt requirements | Physical test scale available and protocol confirmed |
| M1: Hardware spike | Windows shell, simulator, raw serial reader, real adapter | Known stable/unstable/negative/overload/disconnect cases verified against actual machine |
| M2: Product & weight | Local DB/catalog, pricing, capture UI, roles | Exact arithmetic, tare and price snapshot tests pass |
| M3: POS & inventory | Atomic billing, receipts, stock ledger, purchases, basic reports | End-to-end offline sale/return and crash recovery tests pass |
| M4: Packing & commercial features | Labels, batch/expiry, stock count, shifts, imports, advanced reports | Real printer/scanner tests; no double stock deduction; compliance review |
| M5: Packaging & pilot | Installer, backup/restore, support tooling, training | Clean offline install, real-store pilot, sign-off on compatibility and statutory workflow |
| M6: Expansion | Further brands, LAN, Android, sync, optional integrations | Separate validated release gates per platform/device |

Do not fix an implementation calendar or quotation until M0/M1 hardware complexity is known. Prioritize a real working vertical slice before building the entire UI. A simulator demo is not hardware acceptance.

## 17. Quality and acceptance test matrix

| ID | Scenario | Expected result |
|---|---|---|
| HW01 | Connect documented device | Correct port/profile, live readings match approved indication |
| HW02 | Fragmented/concatenated frames, malformed bytes | Correct parsing, no stale/invalid capture, bounded buffer |
| HW03 | Unstable/negative/overload/below minimum | Clear status; capture blocked |
| HW04 | USB unplug while stable, reconnect | Price invalidated; no stale acceptance; new epoch |
| HW05 | Container tare + already-net reading | No double subtraction; expected net |
| HW06 | Same weight frame repeated / double click | Exactly one intended capture/finalized transaction |
| PR01 | 1.250 kg × ₹60/kg | ₹75.00 before additional adjustments |
| PR02 | Fractional weight, discounts, inclusive/exclusive tax | Golden rounding fixtures and totals reconcile |
| PR03 | Price changes while cart open | Original snapshot retained or explicitly repriced with audit |
| IN01 | Opening 50 kg, sale 1.250 kg | 48.750 kg balance after commit only |
| IN02 | Failed commit or repeated finalize request | No partial or duplicated stock/payment/invoice writes |
| IN03 | Partial return, spoiled return, count variance | Correct compensating movement and disposition |
| LB01 | Label print/reprint before sale | Same serialized label ID; no duplicate stock change |
| LB02 | Redeem same serialized label twice | Second redemption blocked |
| LB03 | Bulk packing then sell output | Input deducted at transformation; output deducted at sale only |
| LB04 | Invalid checksum or unknown external label format | Reject and explain; no guessed weight |
| PT01 | Printer offline/paper out during committed sale | Job retained; retry/reprint without second sale |
| PT02 | Crash between print send and acknowledgement | Unknown state surfaced; explicit operator recovery |
| SEC01 | Cashier calls admin action through bridge | Native permission denial; audited as appropriate |
| OFF01 | Disconnect internet for full shift | Sign-in, weight, cash sales, reports and backup continue |
| OFF02 | Crash/restart during checkout | DB integrity and transaction reconciliation; safe draft recovery |
| BK01 | Restore on spare machine from backup | Successful verification, matching ledger totals and settings |
| UP01 | Failed migration / disk full | Safe failure, backup preserved, documented rollback |
| UI01 | Touch, keyboard, Tamil text, scanner input | Readable, predictable UI and correct printed output |
| QA01 | Production vs simulator separation | Test frames cannot be used to post production sales |
| LEG01 | Actual scale/label/invoice workflow reviewed | Required legal and customer sign-off before commercial use |

### Performance targets (proposed, benchmark required)

- On agreed baseline Windows PC with SSD, 8 GB RAM, 20,000 products and 100,000 sales: warm product search p95 under 200 ms; finalize local sale p95 under 500 ms excluding external payment/printing; startup under 5 seconds after runtime initialization where practical.
- Scale event-to-UI p95 under 200 ms after complete valid frame received; physical stabilization depends on device. No UI freeze during I/O/reconnect/report generation.
- Soak test a full shift with device reconnects, repeated captures, reports, backup and printing; monitor memory, logs and disk growth. Test with real device throughput, not simulator alone.

## 18. Commercial packaging (optional proposal)

| Edition | Scope |
|---|---|
| Weigh Basic | Catalog, scale capture, pricing, simple inventory and labels/receipts |
| Retail POS | Full single-store billing, purchases, batch stock, reports, roles and shifts |
| Store Pro | LAN multi-counter after implementation and validation |
| Enterprise | Future multi-branch/Android integrations and custom adapters |

Possible business model: one-time local license per store/terminal, separate optional annual maintenance and paid custom hardware integration. No pricing is assumed. If licensing is implemented, support signed offline license files, clear recovery/transfer process, and accessible customer data/export even when support ends. Never lock a store out of existing sales records because internet is unavailable.

## 19. Open decisions and known limitations

- Actual scale brand/model/firmware, protocol and SDK availability are unknown; this is the main implementation blocker for live hardware integration.
- Windows-first and hybrid UI are recommendations, not confirmed customer hardware choices. Android-first may be required if the intended scale is an integrated Android appliance.
- Target store size, number of counters, pricing tiers, barcode/label format, actual printer/scanner, GST registration, return policy, batch needs, languages, minimum hardware, and legal jurisdiction-specific procedures must be confirmed at discovery.
- V1 assumes one store and one terminal with local SQLite. LAN, Android, direct payment verification, cloud and multi-branch features are later scope, not included by default.
- Real hardware tests, electrical interface verification, vendor licenses, packaging compliance and accountant review are not yet completed. No universal compatibility, measured performance, or legal certification is claimed.

## 20. Developer handoff / master implementation instruction

Use this Markdown file as the source of truth for planning. First create an architecture decision record and hardware discovery form. Build a runnable WPF/WebView2 shell with bundled React assets, local SQLite migrations, simulator and protocol test harness. Implement one real documented scale adapter and verify it on hardware before declaring device support. Deliver a working product -> weight -> price -> cart -> atomic sale -> receipt -> inventory vertical slice. Then implement all remaining P0 and P1 modules in dependency order, with tests, role enforcement, migration/backup, installer and diagnostics.

Do not fake device connections or silently substitute simulated weight in production. Do not invent serial commands or vendor protocols. Do not use floating point for monetary totals, subtract tare twice, deduct stock at cart creation or label print, or finalize duplicate sales during retries. Keep P2 features behind explicit scope approval. Document blockers and completed acceptance tests at every release. A feature is done only when its actual workflow, errors, persistence, permissions and tests are implemented—not when its screen exists.

## 21. Reference links

Public documentation consulted for architecture and hardware examples (accessed 4 December 2026). These links do not establish compatibility with an unspecified scale.

1. Essae Teraoka RX-850EV product specifications: https://www.essae.com/product/rx-850ev-label-printing-weighing-scale/
2. Bizerba RetailIntegratorsKit: https://www.bizerba.com/in/en/products/rik_integration_software
3. Microsoft WebView2 WPF guide: https://learn.microsoft.com/en-us/microsoft-edge/webview2/get-started/wpf
4. Microsoft WebView2 local content: https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/working-with-local-content
5. Microsoft SerialPort API: https://learn.microsoft.com/dotnet/api/system.io.ports.serialport
6. .NET releases and support: https://learn.microsoft.com/en-us/dotnet/core/releases-and-support
7. SQLite WAL restrictions: https://www.sqlite.org/wal.html
8. GS1 variable measure item guidance: https://support.gs1.org/support/solutions/articles/43000734396-what-is-a-variable-measure-trade-item-
9. GS1 retail barcode guideline: https://ref.gs1.org/guidelines/2d-in-retail/
10. Department of Consumer Affairs, Legal Metrology overview: https://consumeraffairs.gov.in/index.php/pages/legal-metrology-overview
11. Government of India PIB, Legal Metrology framework: https://www.pib.gov.in/PressReleasePage.aspx?PRID=2263113&lang=1&reg=1

---
**End of specification.**
