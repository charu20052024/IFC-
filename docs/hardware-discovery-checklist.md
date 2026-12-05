# M0 Hardware & Store Workflow Discovery Checklist

- **Status:** UNCONFIRMED — M0 Field Discovery Template (No hardware selected or verified)
- **Date:** 2026-12-05
- **Blueprint Reference:** [§2.1 Procurement and discovery checklist](../../Growth_Enzyme_Weighing_Scale_Product_Blueprint.md#L51-L63), [§19 Open decisions](../../Growth_Enzyme_Weighing_Scale_Product_Blueprint.md#L523-L529)
- **Deliverable Tier:** Primary M0 Deliverable

> **Policy:** Keep every field marked **`UNCONFIRMED`** until verified directly against physical hardware, manufacturer documentation, and store sign-off. Do **not** assume baud rates (`9600/8N1`), newline delimiters, GS1 prefixes, or command sets.

---

## 1. Store & Terminal Environment

| Field | Value | Verification Status |
|---|---|---|
| Business / Store Name | `TBD` | UNCONFIRMED |
| Store Vertical (Grocery / Meat & Fish / Bakery / Wholesale / Mixed) | `TBD` | UNCONFIRMED |
| Target Architecture (Windows PC + Digital Scale / Windows All-in-One / Android Appliance / Standalone Label Scale) | `TBD` | UNCONFIRMED |
| Number of Weighing Counters & Checkout Counters | `TBD` | UNCONFIRMED |
| Host OS & Edition (e.g., Windows 11 x64 version/build) | `TBD` | UNCONFIRMED |
| Terminal CPU / RAM / Storage (SSD) | `TBD` | UNCONFIRMED |
| Display Resolution & Windows DPI Scaling (e.g., `1366x768`, `1920x1080`) | `TBD` | UNCONFIRMED |
| Touch Screen Present? (Yes / No) | `TBD` | UNCONFIRMED |
| Physical Keyboard Attached at Counter? (Yes / No) | `TBD` | UNCONFIRMED |
| Primary UI & Receipt Languages (English / Tamil / Both) | `TBD` | UNCONFIRMED |
| Backup Power / UPS Installed? | `TBD` | UNCONFIRMED |

---

## 2. Weighing Scale Identification & Metrology

*No scale brand, model, or protocol is selected or confirmed at M0.*

| Field | Value | Verification Status |
|---|---|---|
| Manufacturer | `TBD` | UNCONFIRMED |
| Exact Model Number | `TBD` | UNCONFIRMED |
| Firmware Version | `TBD` | UNCONFIRMED |
| Serial Number (test unit) | `TBD` | UNCONFIRMED |
| Official Product / Protocol Manual Obtained? (Attach path/ref) | `No / TBD` | UNCONFIRMED |
| Physical Test Unit Available for Lab/In-Loop Testing? | `No / TBD` | UNCONFIRMED |
| Legal Metrology Approval / Verification Stamp Present? | `TBD` | UNCONFIRMED |
| Maximum Capacity (`Max`) | `TBD` | UNCONFIRMED |
| Minimum Load (`Min`) | `TBD` | UNCONFIRMED |
| Verification Scale Interval (`e`) & Actual Scale Interval (`d`) | `TBD` | UNCONFIRMED |
| Reported Units (kg / g / switchable) | `TBD` | UNCONFIRMED |
| External Display / PC Price Computing Permitted Under Approved Setup? | `TBD` | UNCONFIRMED |

---

## 3. Electrical Interface & Driver Details

| Field | Value | Verification Status |
|---|---|---|
| Physical Port on Scale (DB9 RS232 / USB-B / USB-CDC / RJ45 / Other) | `TBD` | UNCONFIRMED |
| Electrical Signal Level Confirmed (RS232 vs. TTL — **do not mix**) | `TBD` | UNCONFIRMED |
| Cable Part Number & Pinout / Null-Modem vs. Straight-Through Verified? | `TBD` | UNCONFIRMED |
| Photo of Scale Ports & Nameplate Captured? | `No / TBD` | UNCONFIRMED |
| USB-to-Serial Converter Chipset / Driver (if used) | `TBD` | UNCONFIRMED |
| USB Device Identity Metadata (VID / PID / Serial / PnP ID for COM port pinning) | `TBD` | UNCONFIRMED |
| Driver / Vendor SDK Name, Version & Windows x64 Support | `TBD` | UNCONFIRMED |
| SDK Redistribution Rights & License Verified? | `TBD` | UNCONFIRMED |
| 32-bit DLL Isolation Required? (Yes / No / N/A) | `TBD` | UNCONFIRMED |

---

## 4. Scale Communication & Raw Frame Capture

| Parameter | Value | Verification Status |
|---|---|---|
| Transport Type (Serial COM / USB HID / TCP Socket / Vendor SDK) | `TBD` | UNCONFIRMED |
| Serial Settings (Baud / Data Bits / Parity / Stop Bits / Flow Control) | `TBD` | UNCONFIRMED |
| TCP Endpoint / Port / Framing (if network scale) | `TBD` | UNCONFIRMED |
| Transmission Mode (Continuous Stream / On-Stable / Request-Response Poll) | `TBD` | UNCONFIRMED |
| Polling Rate / Update Rate (Hz) & Polling Limits | `TBD` | UNCONFIRMED |
| Character Encoding (ASCII / Binary / UTF-8) | `TBD` | UNCONFIRMED |
| Frame Start / End Delimiters | `TBD` | UNCONFIRMED |
| Checksum / CRC Algorithm (if defined) | `TBD` | UNCONFIRMED |
| Manufacturer Definition of Gross / Net / Tare Fields (both sent, or net-only?) | `TBD` | UNCONFIRMED |
| Tare Behavior (auto-clear on item removal vs. persistent; preset tare limits) | `TBD` | UNCONFIRMED |
| Hardware-Reported Stability Flag Present? | `TBD` | UNCONFIRMED |
| If No Stability Flag: Software Window/Tolerance Legally Acceptable? | `TBD` | UNCONFIRMED |
| Under-Minimum (`< Min`) vs. Zero Reporting Behavior | `TBD` | UNCONFIRMED |
| Model-Specific Freshness / Stale Timeout & Reconnect Backoff Targets | `TBD` | UNCONFIRMED |
| Permitted Host Commands (Read-only vs. Zero / Tare / PLU / Print) | `TBD` | UNCONFIRMED |

### 4.1 Required Raw Frame Samples (Capture Before Coding Proposed `IScaleProtocol`)
Record exact hex + ASCII raw bytes from the physical test scale into a proposed `fixtures/` directory for every condition below:

- [ ] **Zero reading** (`UNCONFIRMED — not yet captured`)
- [ ] **Stable positive net weight** (`UNCONFIRMED — not yet captured`)
- [ ] **Unstable / settling weight** (`UNCONFIRMED — not yet captured`)
- [ ] **Active container tare + net reading** (`UNCONFIRMED — not yet captured`)
- [ ] **Negative weight** (`UNCONFIRMED — not yet captured`)
- [ ] **Under-minimum load** (`UNCONFIRMED — not yet captured`)
- [ ] **Overload** (`UNCONFIRMED — not yet captured`)
- [ ] **Device power cycle / restart sequence** (`UNCONFIRMED — not yet captured`)
- [ ] **Cable disconnect / reconnect behavior** (`UNCONFIRMED — not yet captured`)

---

## 5. Peripherals Discovery

### 5.1 Receipt Printer
| Field | Value | Verification Status |
|---|---|---|
| Manufacturer & Model | `TBD` | UNCONFIRMED |
| Interface (USB / Serial / Ethernet / Windows Spooler) | `TBD` | UNCONFIRMED |
| Media Width (58 mm / 80 mm / Other) & DPI | `TBD` | UNCONFIRMED |
| Command Language (Windows Driver / ESC/POS / Other) | `TBD` | UNCONFIRMED |
| Status Readback Capability (Paper-out / Offline / Print-complete vs. Spooler-only Ack) | `TBD` | UNCONFIRMED |
| Tamil Unicode / Raster Print Tested on Hardware? | `No / TBD` | UNCONFIRMED |
| Auto-Cutter & Cash Drawer Kick Supported? | `TBD` | UNCONFIRMED |

### 5.2 Label Printer (if separate from receipt or standalone scale)
| Field | Value | Verification Status |
|---|---|---|
| Manufacturer & Model | `TBD` | UNCONFIRMED |
| Interface & Driver | `TBD` | UNCONFIRMED |
| Label Dimensions (Width x Height, Gap/Black-mark, DPI) | `TBD` | UNCONFIRMED |
| Command Language (ZPL / TSPL / Windows Driver / Vendor SDK) | `TBD` | UNCONFIRMED |
| Status Readback Capability (Paper/Ribbon-out / Offline / Print-complete) | `TBD` | UNCONFIRMED |
| Tamil Unicode / Barcode Quiet Zone Scannability Verified? | `No / TBD` | UNCONFIRMED |

### 5.3 Barcode Scanner & Variable-Measure Label Formats
| Field | Value | Verification Status |
|---|---|---|
| Manufacturer & Model | `TBD` | UNCONFIRMED |
| Interface Mode (USB Keyboard-Wedge / USB HID-POS / Serial COM) | `TBD` | UNCONFIRMED |
| Terminator Suffix (CR / LF / CRLF / Tab / None) | `TBD` | UNCONFIRMED |
| Supported Symbologies (EAN-13, UPC-A, Code 128, QR, GS1 DataBar) | `TBD` | UNCONFIRMED |
| Existing Standalone Label Scale Used? (PLU Capacity / Upload / Sync / Readback Needed?) | `TBD` | UNCONFIRMED |
| Variable-Measure Barcode Layout (Weight- vs. Price-Encoded, Prefix, PLU Digits, Multiplier, Check Digit) | `TBD` | UNCONFIRMED |

### 5.4 Customer Display & Cash Drawer
| Field | Value | Verification Status |
|---|---|---|
| Customer-Facing Display Present? (None / Pole Display / Secondary Monitor) | `TBD` | UNCONFIRMED |
| Pole Display Protocol / Interface (if applicable) | `TBD` | UNCONFIRMED |
| Cash Drawer Connection (RJ11 via Receipt Printer / Direct USB / Manual) | `TBD` | UNCONFIRMED |

---

## 6. Store Workflow & Operations Discovery (Blocking M0 Scope Inputs)

| Workflow Question | Value | Verification Status |
|---|---|---|
| Expected SKU / PLU Count & Pricing Tiers (Retail / Wholesale / Price Overrides) | `TBD` | UNCONFIRMED |
| Batch / Lot & Expiry Tracking Required? | `TBD` | UNCONFIRMED |
| Counter Label-and-Checkout vs. Prepacking Transformation Workflows Needed? | `TBD` | UNCONFIRMED |
| Accepted Payment Methods (Cash / External UPI / Card / Split) & Cash Drawer Policy | `TBD` | UNCONFIRMED |
| Return & Refund Policy (Restock vs. Quarantine/Spoiled Disposition) | `TBD` | UNCONFIRMED |
| Spoilage / Waste Recording & Reason Policy | `TBD` | UNCONFIRMED |
| Negative-Stock Override Policy (Blocked by Default vs. Authorized Override) | `TBD` | UNCONFIRMED |
| Manual-Weight Contingency Policy (Permitted / Prohibited & Manager Approval) | `TBD` | UNCONFIRMED |
| Receipt / Invoice Statutory Content (Store Logo, GSTIN, Tax Breakdown, A4 PDF vs. Thermal) | `TBD` | UNCONFIRMED |
| Customer Backup Destination (Secondary Internal Disk / USB Removable / Offsite) | `TBD` | UNCONFIRMED |

---

## 7. Reference-Weight & Acceptance Verification Log (M0/M1 Gate)

| Check | Reference Weight | Scale Display | App Raw/Parsed Reading | Pass/Fail | Date & Verifier |
|---|---|---|---|---|---|
| Zero baseline | `0 (displayed zero in native unit)` | `TBD` | `TBD` | `UNCONFIRMED` | `TBD` |
| Minimum load threshold | `TBD` | `TBD` | `TBD` | `UNCONFIRMED` | `TBD` |
| Mid-range reference weight #1 | `TBD` | `TBD` | `TBD` | `UNCONFIRMED` | `TBD` |
| Mid-range reference weight #2 | `TBD` | `TBD` | `TBD` | `UNCONFIRMED` | `TBD` |
| Container tare + net weight | `TBD` | `TBD` | `TBD` | `UNCONFIRMED` | `TBD` |
| Overload / disconnect fault handling | `N/A` | `TBD` | `TBD` | `UNCONFIRMED` | `TBD` |

---

## 8. M0 Sign-Off Gate

- **Hardware Procurement / Store Contact Sign-Off:** `UNCONFIRMED`
- **Protocol & Fixture Readiness Verified By:** `UNCONFIRMED`
- **Date Completed:** `TBD`
