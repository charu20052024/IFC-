# Preliminary UI/UX Direction & Craft Baseline

- **Status:** PRELIMINARY BASELINE (Subject to store usability testing, Tamil/English typography validation, and final design review — not a final UI design)
- **Date:** 2026-12-05
- **Blueprint Reference:** [§10 UI/UX and screen map](../../Growth_Enzyme_Weighing_Scale_Product_Blueprint.md#L287-L329)
- **Deliverable Tier:** Supporting M0 Document (derived from `unslop` skill review + blueprint §10)

> **Purpose:** Establish a shared visual and interaction baseline before `src/Frontend/` is created so future screens look like a deliberate, high-reliability retail POS workstation rather than a generic SaaS/AI template.

---

## 1. Preliminary Design Direction (`PROPOSED`)

- **Product:** Offline-first desktop weighing, inventory, and retail POS application for Indian grocery, produce, meat/fish/dairy, and bulk-retail counters (primary Windows target unconfirmed vs. Android appliance per Blueprint §19).
- **Character (`PROPOSED`):** Crisp, exact, unhurried.
- **World (`PROPOSED`):** Retail checkout counter—receipt paper, calibrated metal scale pans, printed shelf/item labels, and bright daylight store lighting.
- **Moments (`PROPOSED`):**
  1. **Live Scale Readout Card:** Prominent tabular net weight (`kg`/`g`), explicit stability state, tare indicator, selected item, rate, and live calculated line total.
  2. **Active Bill & Receipt Panel:** Scannable itemized bill with aligned quantities, prices, tax/discount summary, and clear total/tender action.
- **Signature Detail (`PROPOSED`):** Quiet live scale status indicator paired with tabular weight/price figures and compact illustrative/configurable keyboard keycaps (`F2`, `F4`, `F6`, `F9`, `ESC`, per Blueprint §10) along the bottom action bar.

---

## 2. Preliminary Visual & Layout Guardrails (`PROPOSED`)

### 2.1 Spacing & Counter Layout (`PROPOSED`)
- Base grid (`PROPOSED`): **4 px** scale (`4, 8, 12, 16, 20, 24, 32, 40, 48`) with touch-ready targets (`40–44 px` proposed minimum; verify ergonomics on store touch terminals).
- Primary viewport targets from blueprint §10: **`1366×768`** and **`1920×1080`** (verify Windows DPI scaling on actual terminal hardware).
- Keep the 3-column POS workspace structure from blueprint §10:
  - Left: Search / PLU / Barcode input + quick category/favorite item tiles.
  - Center: Live scale weight readout (`5–10 Hz` proposed display cadence per Blueprint §7.3), active gross/tare/net indicators, product rate, `Add to bill` / `Print label` actions.
  - Right: Current bill lines, totals, payment & `Complete sale`.
  - Top bar: Store, terminal/counter, signed-in user, live scale connection/stability status, shift status (plus an unmistakable **`TEST MODE`** banner whenever `Hardware.Simulator` is active).
  - Bottom bar: Illustrative/configurable shortcut keycaps (`F2` Search, `F4` Capture, `F6` Label, `F9` Pay, `ESC` Cancel — validated against scanner input).
- **Navigation Shell (`TBD`):** Secondary modules from Blueprint §10 (`Dashboard`, `Weigh & Label`, `Products`, `Inventory`, `Purchases`, `Sales`, `Reports`, `Hardware` diagnostics, `Settings`) require a compact navigation pattern that does not crowd the 3-column POS view at `1366×768`.

### 2.2 Color Ramp & Semantic Restraint (`PROPOSED`)
- **Surface mode:** Bright neutral light ramp by default (optional dark mode later, per Blueprint §10):
  - Proposed tokens: page background `#fafafa`, card surface `#ffffff`, raised/active surface `#f4f4f5`, hairline borders `rgba(23, 23, 23, 0.08)`.
  - Proposed text roles: primary `#171717`, secondary `#525252`, muted `#737373` on `#ffffff`/`#fafafa` (on `#f4f4f5` raised surfaces, `#737373` drops below 4.5:1, so use a darker contrast-verified muted token such as `#525252` or `#666666`, `PROPOSED`).
- **Single UI accent (`TBD`):** Used sparingly for primary confirmation actions and active selections (`>= 4.5:1` contrast).
- **Semantic status colors (`PROPOSED`, never relied on alone—always paired with icon + text):**
  - Valid / Stable: `#16a34a` (non-text dot/border) with darker accessible text (`#15803d`, `PROPOSED`)
  - Unstable / Settling: `#d97706` **only** as a non-text indicator (dot/fill paired with `#171717` text); do **not** use `#d97706` as normal text on `#ffffff`/`#fafafa` (contrast < 4.5:1). For amber status text on light surfaces, use a darker accessible amber such as `#92400e` (`PROPOSED`, contrast-verified before implementation).
  - Fault / Overload / Disconnected / Error: `#dc2626` (`PROPOSED` — verify >= 4.5:1 text contrast on target surface)
- **Explicitly excluded:** Hue gradients, glowing pills/borders, decorative blobs, `animate-pulse` on non-live elements, and emoji icons.

### 2.3 Typography, Numerals & Bilingual Support (English / Tamil)
- **Bundled local assets only:** No Google Fonts or external CDN requests at runtime.
- **Type pairing (`PROPOSED` — requires Tamil glyph & thermal raster verification):**
  - Clean sans-serif for Latin UI + Tamil Unicode script support + monospace (using CSS `tabular-nums` if the proposed web UI is confirmed, or equivalent platform font features) for weights, PLUs, barcodes, timestamps, and currency figures.
- **Hierarchy & Case:** Sentence case for all labels, headers, and navigation items (no `UPPERCASE` wide-tracked labels); weights `400`–`500` (`600` at most for rare emphasis).
- **Numeric consistency:** Uniform decimal formatting across a screen (e.g., `1.250 kg`, `₹60.00 / kg`, `₹75.00`) using aligned tabular figures (`tabular-nums` in CSS if the proposed web UI is confirmed, or equivalent).

### 2.4 Icons & Copy (`PROPOSED`)
- Single line-icon set (e.g., `lucide` if React/WebView2 stack is confirmed, `16 px` or `18 px`, `1.5` stroke) aligned in fixed-width columns; zero emojis in navigation, buttons, or status indicators.
- Concise operational copy: `Search` (not `Search anything...`), no exclamation marks, no marketing/hype terms, and explicit actionable error copy mapped to native error codes (`SCALE_STALE`, `SCALE_UNSTABLE`, `SCALE_OVERLOAD`, `INSUFFICIENT_STOCK`, `LABEL_ALREADY_REDEEMED`, `PERMISSION_DENIED`).

---

## 3. Mandatory Non-Happy-Path States (Blueprint §10)

Every interactive POS/weighing screen must explicitly design and test:
1. **No-device / Disconnected:** Live price invalidated; capture disabled; clear reconnect/diagnostics path.
2. **Unstable / Zero / Under-minimum:** Weight shown without capture eligibility; `Add to bill` blocked.
3. **Stale / Fault / Overload:** Amber/red state banner; last valid price cleared; cannot capture.
4. **Simulator (`TEST MODE`):** Persistent non-dismissible `TEST` indicator; production checkout blocked (`QA01`).
5. **Scanner Focus Guard:** Barcode wedge input routed safely without stealing focus during payment or triggering accidental checkout on terminator keys.
6. **Printer Failure / Unknown Print State:** Sale stays committed; clear retry/reprint prompt without duplicating stock movements (`PT01`, `PT02`).
7. **Permission Denied / Locked Shift:** Manager approval prompt or clear role restriction message (`SEC01`).

---

## 4. Open UI Decisions (Pending M0/M1 Confirmation)

- Exact Tamil + Latin font family selection, bilingual item-tile truncation/wrapping, and runtime language-switching UX verified on WebView2 and thermal printers (`UNCONFIRMED`).
- Shell navigation pattern across all 10 blueprint §10 modules without crowding `1366×768` (`TBD`).
- Touch-only numeric/PLU entry ergonomics, manual-weight contingency UI visibility (if permitted), and Hardware Diagnostics raw/parsed frame layout (`TBD`).
- Visual branding / store logo / accent color if the commercial brand selects a specific palette (`TBD`).

---
*Direction structure and design tokens adapted from `unslop` by Damir Sokolovsky ([@heydamir](https://x.com/heydamir)), licensed under CC BY 4.0.*
