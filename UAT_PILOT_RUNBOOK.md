# Pilot UAT Runbook — First Real Project on Production
_G&R Enterprise ERP · prepared 2026-07-13 · system: https://cms.mashayeikhconstruction.com_

**Goal:** run ONE real project end-to-end on production with the real team, real client, real money figures — and prove every stage: data entry, approvals, budget control, procurement, billing, collections, and reporting.

---

## 0 · Cast & ground rules

| Role in the pilot | Person | Login | Why them |
|---|---|---|---|
| **Maker** (creates everything, submits) | Raji Faraj *(or Abdallah Harbi)* | `rajifaraj` / `abdallah` | Project Manager role, **not** a super admin → approvals genuinely route |
| **Checker** (approves) | Mohammed Korany | `mkorany` | Finance Manager + Admin — the approval manager for both PMs |
| **Management** (watches dashboards/reports) | Mubarak / Talal | `Mubarak` / `talghanim` | Read the numbers the way management will |
| **System admin** (standby) | Yusuf | `admin` | Project membership, fixes, monitoring with Claude |

**Ground rules**
1. **Real data only** — a real client, real scope, real prices. This data stays; it is the first real record of the company in the system.
2. **Makers must be Raji or Abdallah.** Anything created by a super admin auto-approves (by design) and skips the approval test.
3. **Never delete to fix a mistake on an approved document** — use the correction paths (Void on expenses/invoices/custody, Cancel on POs/custody). Drafts can simply be deleted.
4. Everyone: hard-refresh the browser once before starting (**Ctrl+F5**).
5. Emails are LIVE (Outlook SMTP) — approval emails go to the approval manager; the 🔔 bell notifies everyone relevant.
6. After each phase, tell Claude/Yusuf "phase N done" — the database is reconciled read-only before the next phase starts.

**Known state going in:** production has 9 old projects (PRJ-00004…PRJ-00012) left from setup days — ignore them during the pilot; they can be archived after.

---

## ★ ADOPTED-PROJECT MODE (decided 2026-07-13)

No new client deal existed at pilot start, so the pilot **adopts the real ongoing job PRJ-00011 · Hawalli** (contract 1,320 KD, budget seeded, Raji = PM, 250 KD custody spend already posted). **Phases 1–3 are deferred** — they run for real the day the next client inquiry arrives. The pilot = Phases 4–7 on Hawalli, using real transactions **as they actually happen**:

- Every purchase for Hawalli → PO (≤1,000 KD direct; above that via the RFQ wizard) → GRN on delivery → vendor invoice → vendor payment.
- Every site expense → Expense or Custody expense, same day it happens.
- When it's time to bill the client → progress invoice → record the collection when money arrives.
- Duplicate setup-era copies (PRJ-00004…00008) are ignored; archive after the pilot.

One-time prep (Yusuf/admin): set Hawalli Status = In Progress, set the end date, set retention % if the contract has one.

---

## Phase 1 — Client & Inquiry *(Maker: Raji)*
1. **Sales → Clients → Add**: enter the real client (name, contact, phone, email).
2. **Sales → Inquiries → Add**: pick that client, describe the requested scope, set the date.

**✅ Checkpoint 1 (Claude):** client + inquiry rows exist, linked, audit-logged.

## Phase 2 — BOQ *(Maker: Raji · Checker: Korany)*
1. **Sales → BOQ → Add**: link the inquiry; add every line with real quantity, unit and client rate.
2. **Submit.** Korany gets bell + email → opens **Approval Center** → **Approve** (1 step).

**✅ Checkpoint 2:** BOQ Approved; totals = Σ lines; approval history shows Raji submitted / Korany approved (SoD).

## Phase 3 — Quotation → WIN → Project *(Maker: Raji · Checker: Korany)*
1. **Sales → Quotations → Add**: pick the approved BOQ — lines auto-load. Enter the **internal cost** and **client rate** per line (this seeds the project budget later). Set VAT/discount/terms as per the real deal.
2. **Submit** → Korany **approves**.
3. On the approved quotation: **Mark as WON** → the system creates the **Project**, seeds the **Budget** from line costs, and creates the **General cost center** automatically.
4. **Yusuf (admin):** open the project → set start/end dates, confirm Raji is Project Manager, add any team members.

**✅ Checkpoint 3:** Project exists with correct ContractValue; budget lines = quotation UnitCost×Qty; every cost code sits in a cost center; sibling quotations of the same BOQ auto-closed.

## Phase 4 — Procurement *(Maker: Raji · Checker: Korany)*
Pick the path that matches the real purchase:
- **A. Purchase ≤ 1,000 KD** → **Procurement → Purchase Orders → Add** (direct PO): vendor (create the real vendor first under Procurement → Vendors), lines with cost codes, submit → approve (≤5,000 = 1 step).
- **B. Purchase > 1,000 KD** → **Procurement → RFQs → New (guided)**: 4-step wizard → invite real vendor(s) → record their quotes → **Award** with justification → award approval → the Approved PO is generated automatically.
1. Goods arrive: **Procurement → Goods Receipts → Add** against the PO, enter accepted quantities → submit → approve (maker-checker).
2. **Vendor Invoices → from PO** (3-way match: invoice cannot exceed received) → submit → approve → **actual cost posts to the ledger**.
3. **Vendor Payments → Add** against the invoice → 2-step approval (Finance → Admin).

**✅ Checkpoint 4:** Committed rose on PO approval and fell on invoice (commitment relief); Actual = invoice amount; budget-gate messages sane; PO shows Delivered/Partial correctly; AP outstanding = invoice − payment.

## Phase 5 — Site money *(optional but recommended)*
- **Expense** (Raji): Finance → Expenses → real site expense with cost code → submit → approve (≤1,000 = 1 step).
- **Custody** (Korany funds → Raji spends): Finance → Custody → Korany assigns a float to Raji → Raji records a custody expense (project + cost code) → Korany approves → watch the running balance.

**✅ Checkpoint 5:** custody Available = Assigned − Spent exactly; each approval posted exactly one ledger entry.

## Phase 6 — Billing & Collection *(Maker: Raji · Checker: Korany)*
1. **Finance → Client Invoices → Add**: progress invoice with the real retention % → submit → **2-step approval**.
2. Print the **Client Copy PDF** — check branding, retention lines, Arabic if needed.
3. Money received: **Finance → Payments → Add** against the invoice → 2-step approval.

**✅ Checkpoint 6:** NetPayable = Gross − Retention − Advance; Outstanding = NetPayable − Received; over-billing beyond contract is refused if attempted.

## Phase 7 — Management verification *(Mubarak / Talal / Yusuf)*
1. **Executive Dashboard**: contract, billed, collected, actual, margin tiles reflect the pilot project. Click a tile → it opens the matching report.
2. **Reports → Reporting Center**: Company Performance → drill into the project → cost centers → cost codes → ledger → click through to a source document. Export one report to PDF and Excel.
3. Switch to **العربية** and repeat one report.

**✅ Checkpoint 7 (Claude, final):** full financial reconciliation — every figure on every report ties to the underlying transactions; audit trail complete for every actor; zero orphans.

---

## Issue log (fill during the pilot)

| # | Phase | Who | What happened | Expected | Severity |
|---|---|---|---|---|---|
| 1 | | | | | |

**Exit criteria:** all 7 checkpoints green, issue log contains no Critical/High, management confirms the numbers match reality → the pilot project stays as the first production record and the system is cleared for full go-live.
