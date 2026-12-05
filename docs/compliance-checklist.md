# India Retail, Legal Metrology & Operational Compliance Checklist

- **Status:** UNCONFIRMED — Pre-Launch Discovery & Review Gates
- **Date:** 2026-12-05
- **Blueprint Reference:** [§14 Security, backup, compliance and deployment](../../Growth_Enzyme_Weighing_Scale_Product_Blueprint.md#L398-L424)
- **Deliverable Tier:** Supporting M0 Document

> **Disclaimer:** This checklist tracks mandatory legal, accounting, licensing, and operational verification gates required before commercial pilot or launch. Software implementation alone does not confer statutory or Legal Metrology certification.

---

## 1. Legal Metrology & Weighing Compliance (India)

- [ ] **Stamped & Verified Instrument (`UNCONFIRMED`):** Confirm each commercial scale has valid Legal Metrology verification/stamping and intact calibration seals.
- [ ] **External Display & Tare Workflow (`UNCONFIRMED`):** Confirm with Legal Metrology specialist / supplier whether external PC display, container tare handling, and PC price computing are permitted for the store's specific scale configuration.
- [ ] **Non-Tampering Boundaries (`PROPOSED` in software):** Software must never modify scale calibration, write unauthorized firmware commands, or substitute manual/simulated weights as machine readings.
- [ ] **Loose Retail, Prepackaged & Food-Label Declarations (`UNCONFIRMED`):** Distinguish counter-weighed loose sales from prepacked inventory production; confirm mandatory Legal Metrology declarations (packer/manufacturer details, net quantity, dates, MRP/unit sale price, exemptions) and any applicable food-category statutory label obligations with a qualified specialist before label launch (`LEG01`).
- [ ] **Manual-Weight Contingency Governance (`UNCONFIRMED`):** Confirm whether store procedure permits manual weight entry at all; if permitted, enforce manager-controlled approval, visible non-scale labeling on UI/receipts/reports, and audit logging—never disguise manual entries as machine readings.

---

## 2. GST, Tax & Invoicing Review

- [ ] **GST Registration & Supply Type (`UNCONFIRMED`):** Confirm store GSTIN status (regular / composition / unregistered), B2C vs. B2B invoice requirements, and customer GSTIN capture rules.
- [ ] **HSN & Tax Categories (`UNCONFIRMED`):** Confirm applicable HSN codes and tax slabs; ensure zero hard-coded universal GST rates.
- [ ] **Inclusive vs. Exclusive Tax & Rounding (`PROPOSED` — requires accountant sign-off):** Verify proposed nearest-paise (midpoint away from zero) rounding, invoice-level discount allocation, and credit-note / return tax reversal rules against golden test fixtures (`PR02`).
- [ ] **Invoice Series & Fiscal Year (`UNCONFIRMED`):** Confirm legal series format, terminal prefixing, fiscal-year rollover rules, and non-renumbering invariants.
- [ ] **E-Invoicing / E-Way Bill Applicability (`UNCONFIRMED`):** Confirm whether store turnover triggers e-invoicing/e-way bill mandates (note: network-dependent statutory submission cannot be promised offline and requires separate scoped workflow if applicable).

---

## 3. Data Protection, Security & Recovery

- [ ] **Local Access Control & Roles (`PROPOSED`):** Confirm store role assignments (Owner/Admin, Manager, Cashier, Weighing operator, Inventory clerk, Auditor) and absence of any universal master backdoor password.
- [ ] **Data-at-Rest Protection & Directory ACLs (`UNCONFIRMED` / `PROPOSED`):** Evaluate whether Windows disk encryption + ACL-restricted `ProgramData` storage suffice or whether DB-level encryption (`SQLCipher` and its licensing) is required; confirm `Program Files` vs. `ProgramData` ACLs and default preservation of store data on uninstall.
- [ ] **Authentication & Key Separation (`PROPOSED`):** Argon2id or suitably configured PBKDF2 for local passwords/PINs with rate limiting; OS-protected key storage (Windows DPAPI) for local secrets only; no hard-coded secrets.
- [ ] **Auditability & Redaction (`PROPOSED`):** Append-only audit events (`audit_events` in proposed schema) for sensitive actions (price overrides, manual weight contingencies if enabled, stock adjustments, voids/returns, restores); redact sensitive fields from diagnostic logs and support bundles.
- [ ] **Portable Backup & Cross-Machine Recovery Drill (`PROPOSED` targets: 24h RPO / 30m RTO — unverified until drilled):** Confirm customer external/secondary backup destination, authenticated encryption with recoverable customer-controlled credentials (not solely machine-bound DPAPI keys), and successful restore onto a spare machine (`BK01`).
- [ ] **Offline Updates, Failed Migration & Rollback (`PROPOSED`):** Verify pre-upgrade backup, signed offline/USB update package integrity checks, safe disk-full/migration failure handling, and documented rollback (`UP01`).
- [ ] **Privacy Scope (`UNCONFIRMED`):** Review applicable Indian data-protection requirements for customer directory and employee records; confirm no mandatory telemetry or external uploads.

---

## 4. Third-Party, Licensing & Distribution Gates

- [ ] **Vendor Scale / Printer SDK Licenses (`UNCONFIRMED`):** Obtain written redistribution rights for any manufacturer DLLs/drivers bundled with the installer.
- [ ] **Open-Source Dependency Audit (`PROPOSED` / `TBD`):** Audit third-party package licenses (e.g., NuGet and npm if the proposed `.NET` + `React` stack is confirmed) and generate third-party notices prior to distribution.
- [ ] **Code Signing & Installer Verification (`TBD`):** Confirm Windows Authenticode signing workflow and clean offline installation verification (including offline WebView2 prerequisite handling if the proposed Windows WebView2 host is confirmed).
- [ ] **Offline Licensing Non-Lockout Policy (`PROPOSED` if licensing is added):** Ensure any future software licensing supports offline signed license files, recovery/transfer, and never locks a store out of historical sales records or data exports.
