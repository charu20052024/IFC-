# ADR-001: Desktop Architecture, Repository Layout, and Offline Data Topology

- **Status:** PROPOSED (Blueprint Recommendation — pending M0 hardware & store confirmation)
- **Date:** 2026-12-05
- **Scope:** V1 Single-Terminal Offline-First Weighing, Inventory & Retail POS
- **Source of Truth:** [Growth_Enzyme_Weighing_Scale_Product_Blueprint.md](../../Growth_Enzyme_Weighing_Scale_Product_Blueprint.md)
- **Deliverable Tier:** Primary M0 Deliverable

---

## 1. Context

The product is an installable, offline-first retail operating system for weighing-based Indian businesses (supermarkets, groceries, produce, meat/fish/poultry, dairy, sweets, bakery, dry fruits, and bulk retail). Core operations—live scale weighing, billing, inventory ledger updates, receipt/label printing, user authentication, reporting, and local backups—must operate without internet connectivity, cloud subscriptions, or an open command prompt.

Per blueprint §19, actual target hardware (scale brand/model/firmware, interface, printer, scanner, and whether the store uses a Windows PC + peripheral scale or an integrated Android appliance) is currently **UNCONFIRMED**. This ADR separates the owner-confirmed repository-root decision from the **PROPOSED** desktop architecture and unconfirmed platform choices so M0 discovery and M1 spikes have explicit boundaries.

---

## 2. Decisions

### 2.1 Repository Layout
- **CONFIRMED by Project Owner:** The repository root (`IFC-`) is the project root; **do not** create a nested `weighpos/` wrapper directory.
- **PROPOSED (contingent on confirming the Windows `.NET` + `WebView2` stack):** Top-level directories at the repository root follow the blueprint's modular layout when implementation begins:
  - `src/` (`Desktop.Host`, `Domain`, `Application`, `Infrastructure`, `Hardware.Abstractions`, `Hardware.Serial`, `Hardware.Tcp`, `Hardware.Simulator`, `Hardware.Printing`, `Hardware.Vendor`, `Frontend`)
  - `tests/` (`Domain.Tests`, `Integration.Tests`, `Hardware.Protocol.Tests`, `Hardware.InLoop`, `UI.Tests`)
  - `fixtures/` (synthetic and sanitized captured scale/label frames)
  - `installer/` (offline Windows installer packaging)
  - `docs/` (discovery checklists, ADRs, compatibility matrix, compliance checklist, runbooks)

### 2.2 Desktop Host, UI Bridge & Packaging (PROPOSED — Unconfirmed Platform)
- **Proposed Desktop Host:** C# `.NET 10 LTS`, `WPF`, Windows x64 (Windows 11 supported edition initially).
  - *Unresolved platform alternatives (Blueprint §3, §19):* Pure `WPF` UI if embedded `WebView2` is unsuitable, or `Android` (Kotlin + USB Host / vendor SDK) if M0 discovery selects an integrated Android scale appliance. The `WPF` + `WebView2` + `React` split is **not final** until target hardware and OS are confirmed.
- **Proposed UI Layer:** `React`, `TypeScript`, `Vite`, locally bundled fonts/icons/assets, CSS/Tailwind, and an accessible component library, rendered inside **Microsoft Edge WebView2**.
- **Proposed Native Bridge:** Allowlisted, versioned typed JSON message contract (`requestId`, `method`, `payload`, `contractVersion`) with typed result/error envelopes.
- **Proposed Hard Isolation Boundaries:**
  - No local HTTP server for the single-terminal V1 desktop app.
  - WebView2 must not navigate to remote content; developer tools are restricted in production builds.
  - The frontend must never execute arbitrary SQL, access the local filesystem directly, or open hardware ports/drivers directly.
  - Authorization, input validation, idempotency, and state-machine enforcement run natively in C# regardless of UI state.
- **Proposed Packaging & Paths (if Windows host is confirmed):** Signed offline installer (blueprint notes `Inno Setup`), self-contained `.NET` publish, offline WebView2 prerequisite handling, binaries under `Program Files`, and machine/store data under ACL-restricted `ProgramData` (uninstall preserves customer data by default).

### 2.3 Modular Monolith & Dependency Direction (PROPOSED)
- Start as a single-process modular monolith (no microservices, Docker, or cloud backend in V1).
- `Domain` remains independent of `WPF`, `WebView2`, `EF Core`, and serial/hardware SDK dependencies.
- `Hardware.Abstractions` uses proposed illustrative contracts (`IScaleAdapter`, `IScaleTransport`, `IScaleProtocol`, `ScaleReading`, `ScaleStatus`, `StabilityStatus`, and capability flags from Blueprint §7.1–§7.2); concrete hardware integrations plug in via DI.
- If a verified vendor SDK exposes only a 32-bit DLL or older runtime, isolate it in a dedicated local helper process over authenticated named pipes rather than downgrading the host architecture.

### 2.4 Local Database, Security & Offline Topology (PROPOSED)
- **Engine:** `SQLite` on local NTFS (never on an SMB/network share), accessed via `EF Core` with explicit migrations and controlled write transactions.
- **Connection & Durability Settings:** Single-instance process lock, WAL mode (subject to crash-recovery validation), `PRAGMA foreign_keys = ON` per connection, `busy_timeout`, and online-backup API / consistent snapshot backups.
- **Data-at-Rest & Auth Boundaries (PROPOSED):** Local role enforcement (`Owner/Admin`, `Manager`, `Cashier`, `Weighing operator`, `Inventory clerk`, `Auditor`), Argon2id or suitably configured PBKDF2 password/PIN hashing with rate limiting, no universal master recovery password, Windows DPAPI (`PROPOSED` for local machine secrets only), and NTFS ACLs/OS disk encryption (with `SQLCipher` and portable backup encryption using recoverable customer-controlled credentials evaluated separately from machine-bound DPAPI keys).
- **Exact Arithmetic Storage:**
  - Mass stored as integer **milligrams** (or another fixed integer unit explicitly matching verified device resolution).
  - Currency stored as integer **paise** (INR).
  - No binary floating-point arithmetic for billing, tax, discounts, or ledger balances; rounding policy proposed as nearest paise, midpoint away from zero (pending accountant & tax fixture review).
- **Atomic Sale Transaction (`finalize-sale`, proposed schema):**
  - Resolve idempotency key (return existing committed result on retry).
  - Authorize operator/open shift; validate accepted weight snapshots, label states, and stock availability.
  - Compute exact totals, allocate unique invoice number, write proposed `sales`, `sale_lines`, `payments`, append-only `stock_movements`, update `stock_balances`, mark serialized labels `Redeemed`, append `audit_events`, and enqueue `print_jobs` in one DB transaction.
  - Dispatch physical printing **outside** the DB transaction so printer failures do not roll back or duplicate committed sales; handle crash-between-send-and-ack (`PT02`) with explicit operator confirmation.

### 2.5 Hardware & Safety Separation (PROPOSED)
- Simulator mode (proposed module `Hardware.Simulator`) uses synthetic frames, must clearly mark UI and outputs as `TEST`, and **must be blocked natively from finalizing production sales or mutating production stock**.
- Do not invent or guess serial protocols, commands, or vendor barcode prefixes before M0 discovery provides manufacturer documentation and captured frames.
- Multi-counter LAN (`ASP.NET Core` + `PostgreSQL` or server-local SQLite) and WAN/multi-branch sync (`outbox_events`) are **later scope / M6 Expansion** and excluded from V1.

---

## 3. Open Items & Unconfirmed Prerequisites

| Item | Status | Impact / Blocking Gate |
|---|---|---|
| Target hardware (scale brand, model, firmware, port, printer, scanner) | **UNCONFIRMED** | Blocks real adapter coding (`M1`) and hardware acceptance (`HW01`–`HW06`) |
| Host OS confirmation (Windows PC + peripheral scale vs. Android appliance; WPF+WebView2 vs. pure WPF) | **UNCONFIRMED** | Confirms whether `.NET 10 WPF + WebView2` proceeds as V1 host |
| `.NET 10 LTS` SDK local installation & patch/SDK compatibility review | **MISSING ON DEV HOST** | Verified absent during initial repo inspection (`node v24.16.0`, `npm 11.13.0`, and Edge WebView2 Runtime are present) |
| Accounting / GST / rounding / Legal Metrology review | **UNCONFIRMED** | Confirms invoice series, rounding policy, tare/external display rules, and label declarations |
| Target store sizing, Tamil/English copy, scanner/customer-display needs, and thermal media specs | **UNCONFIRMED** | Confirms UI layout targets (`1366x768` vs `1920x1080`) and receipt/label dimensions |

---

## 4. Consequences

- **Positive:** Clean domain isolation, strict hardware safety guarantees (`TEST` vs. production separation, monotonic freshness, no double tare), and offline durability without web/cloud infrastructure overhead.
- **Trade-offs / Risks:** Windows-specific (`WPF` + `WebView2`) host does not transfer directly to Android if discovery selects an integrated Android terminal (though domain specs, JSON contracts, and test fixtures can be shared).
- **Next Gate:** Complete [Hardware Discovery Checklist](../hardware-discovery-checklist.md) and confirm M0 prerequisites before scaffolding code or implementing any real device protocol.
