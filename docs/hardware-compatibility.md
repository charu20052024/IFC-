# Hardware Compatibility Matrix

- **Status:** UNCONFIRMED — No Production Hardware Verified at M0
- **Date:** 2026-12-05
- **Blueprint Reference:** [§2 Hardware and operating system decision](../../Growth_Enzyme_Weighing_Scale_Product_Blueprint.md#L36-L50), [§17 Quality and acceptance test matrix](../../Growth_Enzyme_Weighing_Scale_Product_Blueprint.md#L475-L505)
- **Deliverable Tier:** Supporting M0 Document

> **Important:** Per blueprint §4 and §20, **do not** advertise or mark any device as supported without physical hardware testing against known reference weights, documented protocol verification, and passing acceptance tests.

---

## 1. Weighing Scales

| Brand / Model | Firmware | Interface & Transport | Capability Scope | Driver / SDK Version | OS / Arch | Legal-for-Trade Status | Adapter Status | Verified Tests | Notes |
|---|---|---|---|---|---|---|---|---|---|
| `Software Simulator` (`Hardware.Simulator` — proposed) | Synthetic | In-process synthetic frames | Simulated weight frames only (non-production) | N/A | N/A | Non-production | **PLANNED (M1 — `TEST` ONLY)** | Pending (`HW02`–`HW06`, `QA01`) | Strictly non-production; cannot finalize production sales or mutate production stock |
| *Physical Scale #1 (TBD)* | `UNCONFIRMED` | `UNCONFIRMED` | `UNCONFIRMED` (live read-only vs. tare/zero vs. standalone PLU sync/readback) | `UNCONFIRMED` | `UNCONFIRMED` | `UNCONFIRMED` | **UNCONFIRMED** | None | Blocked on [M0 Hardware Discovery Checklist](./hardware-discovery-checklist.md) |

*(Note: Blueprint §2 cites Essae RX-850EV and Bizerba RetailIntegratorsKit strictly as public evaluation examples, not verified or selected integrations.)*

---

## 2. Receipt & Label Printers

| Category | Brand / Model | Interface / Language | Driver / SDK Version | OS / Arch | Status | Verified Tests | Notes |
|---|---|---|---|---|---|---|---|
| Receipt Printer | `UNCONFIRMED` | `UNCONFIRMED` | `UNCONFIRMED` | `UNCONFIRMED` | **UNCONFIRMED** | None (`PT01`–`PT02`, `UI01` pending) | Driver-first fallback vs. verified ESC/POS to be decided after discovery |
| Label Printer | `UNCONFIRMED` | `UNCONFIRMED` | `UNCONFIRMED` | `UNCONFIRMED` | **UNCONFIRMED** | None (`PT01`–`PT02`, `LB04`, `UI01` pending) | Media size, DPI, quiet zones, and ZPL/TSPL/driver behavior pending physical unit |

---

## 3. Scanners, Cash Drawers & Customer Displays

| Peripheral | Brand / Model | Interface / Mode | Driver / SDK Version | OS / Arch | Status | Verified Tests | Notes |
|---|---|---|---|---|---|---|---|
| Barcode Scanner | `UNCONFIRMED` | `UNCONFIRMED` | `UNCONFIRMED` | `UNCONFIRMED` | **UNCONFIRMED** | None (`UI01`, `LB04` pending) | Interface mode (keyboard-wedge / HID / serial), focus protection, and terminator config pending physical test |
| Cash Drawer | `UNCONFIRMED` | `UNCONFIRMED` | `UNCONFIRMED` | `UNCONFIRMED` | **UNCONFIRMED** | None (`SEC01` / role-gated kick pending) | Role-controlled kick command pending printer confirmation |
| Customer Display | `UNCONFIRMED` | `UNCONFIRMED` | `UNCONFIRMED` | `UNCONFIRMED` | **UNCONFIRMED** | None (`LEG01` pending) | Optional; must comply with Legal Metrology indication rules |

---

## 4. Promotion Criteria to Mark a Device "Verified"

Before any row above can be changed from `UNCONFIRMED` to `Verified`:
1. [M0 Hardware Discovery Checklist](./hardware-discovery-checklist.md) completed with protocol manual, pinout/electrical check, driver/SDK version, and target OS/architecture (`x64` or confirmed platform).
2. Vendor SDK redistribution license (if applicable) recorded in [Compliance Checklist](./compliance-checklist.md).
3. Device-specific acceptance tests pass on physical hardware and the exact target OS/driver version:
   - **Weighing scales:** Sanitized raw byte fixtures saved in `fixtures/` (zero, stable, unstable, tare, negative, under-minimum, overload, disconnect), automated protocol tests (`HW02`–`HW06`), hardware-in-loop reference-weight verification (`HW01`), and `TEST`/simulator isolation (`QA01`).
   - **Receipt & label printers:** Offline/paper-out retry without duplicate sale (`PT01`), crash-before-acknowledgement recovery (`PT02`), Tamil Unicode/media/cutter output (`UI01`), and physical barcode scan verification (`LB04` for labels).
   - **Barcode scanners:** Focus isolation and terminator handling (`UI01`) plus variable-measure label parsing/rejection (`LB04`) where used.
   - **Customer displays & cash drawers:** Role-controlled drawer kick and Legal Metrology external indication verification (`LEG01`).
4. Verified driver/SDK version, OS build, test results, and known caveats documented in this matrix.
